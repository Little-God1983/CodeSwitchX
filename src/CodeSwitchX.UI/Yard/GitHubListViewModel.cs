using System.Globalization;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// One tab of the GitHub panel (#335, #406): every open issue or every open pull request of the repository. It shows what the
/// tile knew at once and swaps in the full list when the account has read it. What the user does with the rows (open, copy) is
/// the panel's, <see cref="GitHubPanelViewModel"/>.
/// </summary>
public sealed partial class GitHubListViewModel : ObservableObject
{
    private readonly GitHubPill _pill;
    private readonly GitHubReader _reader;
    private readonly GitHubActivity _activity;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    // Cancelled when the panel closes, which ends the gh run instead of leaving it to run out its timeout. It has no timer and
    // no wait handle is taken from it, so there is nothing to dispose.
    private readonly CancellationTokenSource _stop = new();
    // 1 once a read has started: a tab is read once, however often it is shown.
    private int _started;
    // Counts the reads started: the newest one shows its rows and ends the loading. Where it failed, an older one shows its rows instead, and
    // ends the loading if it is still on its way then (review of #414, #472).
    private int _generation;
    // The read the rows are from; 0 while they are the tile's preview. UI thread, as the two below.
    private int _shown;
    // The read that was the newest when it failed; it counts only while it still is the newest. An older read's list that comes in
    // after it is the last one read (#472).
    private int _failed;
    // The newest list that came in while a newer read was on its way, with the read it is from: shown if that newer read fails (#472).
    private (GitHubList List, int? Stored, int Generation)? _kept;
    // The reads that have not ended, under its own lock: one is added where it is asked for, which need not be the UI thread.
    private readonly HashSet<int> _reading = [];
    // The pull requests merged from the panel (#408); UI thread. A full list read before the merge still holds them.
    private readonly HashSet<int> _dropped = [];

    /// <summary>How many are open: the tile's count at first, then what the full list says.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    [NotifyPropertyChangedFor(nameof(TabAutomationName))]
    private int _count;

    /// <summary>The tab is in front: its rows show, and it has its pill's colours (#410).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabAutomationName))]
    private bool _isShown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private IReadOnlyList<GitHubRow> _rows;

    /// <summary>Why the full list could not be read, or none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string? _loadMessage;

    /// <summary>Says the list is cut short when the repository holds more than the read gave, or none. Kept apart from <see cref="LoadMessage"/>: the list did load.</summary>
    [ObservableProperty] private string? _cutShortMessage;

    /// <summary>Says how many rows of the list could not be made sense of and are left out, or none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private string? _skippedMessage;

    /// <summary>The fresh read has not ended yet; a large repository's can take minutes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadingMessage))]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    private bool _isLoading = true;

    public string? LoadingMessage => IsLoading ? "Loading the full list..." : null;

    private const string FailedMessage = "Couldn't load the latest list. Showing what was last read.";

    public GitHubListViewModel(GitHubPill pill, GitHubReader reader, GitHubActivity activity, IUiDispatcher ui, TimeProvider time, ILogger logger)
    {
        _pill = pill;
        _reader = reader;
        _activity = activity;
        _ui = ui;
        _time = time;
        _logger = logger;
        _count = pill.Count;
        _rows = RowsOf(pill.Kind == GitHubItemKind.Issue ? pill.Activity.NewestIssues : pill.Activity.NewestPullRequests);
    }

    public GitHubItemKind Kind => _pill.Kind;

    /// <summary>The tab's name without its count: "Pull requests", "Issues".</summary>
    public string TabName => Kind == GitHubItemKind.PullRequest ? "Pull requests" : "Issues";

    /// <summary>The count as the tab shows it: at most "999+", so the tab beside it never moves (#416). The screen reader hears the whole number.</summary>
    public string CountText => Count > 999 ? "999+" : Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>What a screen reader hears for the tab (#410): its count, and whether it is in front, which only its colours show.</summary>
    public string TabAutomationName => string.Create(CultureInfo.InvariantCulture, $"{TabName}, {Count} open, {(IsShown ? "shown" : "not shown")}");

    /// <summary>The tab's arrow: its tooltip and its name for a screen reader.</summary>
    public string OpenAllText => $"Open all {(Kind == GitHubItemKind.PullRequest ? "pull requests" : "issues")} on GitHub";

    /// <summary>Says the tab is empty once the read has ended with nothing; none while it loads, when it could not load, or when rows were left out.</summary>
    public string? EmptyText => !IsLoading && Rows.Count == 0 && LoadMessage is null && SkippedMessage is null
        ? Kind == GitHubItemKind.PullRequest ? "No open pull requests." : "No open issues."
        : null;

    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the read of <see cref="LoadAsync"/> has ended, however it ended.</summary>
    internal Task Loaded => _loaded.Task;

    /// <summary>A read has started (or ended): showing the tab again reads nothing.</summary>
    public bool HasStarted => Volatile.Read(ref _started) == 1;

    /// <summary>A pull request merged from the panel (#408) leaves the list, and the count with it.</summary>
    public void Drop(int number)
    {
        // Once: the count goes down whether or not the row is among those shown (the tile's preview holds the newest five).
        if (!_dropped.Add(number))
        {
            return;
        }

        Rows = Rows.Where(r => r.Item.Number != number).ToList();
        Count = Math.Max(0, Count - 1);
    }

    /// <summary>Ends the read: nothing it would have found reaches the list or the tile.</summary>
    public void Stop() => _stop.Cancel();

    /// <summary>
    /// Reads the full list, once: a later call waits for the first read. <see cref="Stop"/> cancels the read: nothing it would have
    /// found reaches the panel or the tile.
    /// </summary>
    public Task LoadAsync(CancellationToken ct) =>
        Interlocked.Exchange(ref _started, 1) == 1 ? Loaded : ReadNewestAsync(Begin(), ct);

    /// <summary>A read is asked for: its number, which makes every read before it an older one.</summary>
    private int Begin()
    {
        var mine = Interlocked.Increment(ref _generation);
        lock (_reading)
        {
            _reading.Add(mine);
        }

        return mine;
    }

    /// <summary>
    /// Reads the full list again (#414): a pull request moved since it was read, and the next Merge must go for its new head. On the UI thread;
    /// the read runs off it, and the panel's close stops it.
    /// </summary>
    public Task RereadAsync(CancellationToken ct)
    {
        Interlocked.Exchange(ref _started, 1);
        // Taken here, on the UI thread, before any older read's answer can be shown: that one is older from now on (review of #414).
        var mine = Begin();
        IsLoading = true;
        IsRereading = true;
        return Task.Run(() => ReadNewestAsync(mine, ct));
    }

    /// <summary>A read <see cref="RereadAsync"/> started has not ended: the rows still hold the heads read before, so Merge waits (review of #414).</summary>
    [ObservableProperty] private bool _isRereading;

    /// <summary>
    /// The one read path: a first load and a read again both come here. A read started later wins: an older one that ends after it shows
    /// nothing and leaves the loading line alone, unless the later one fails: then the older one's list is shown (see <see cref="Show"/>),
    /// and the loading line waits for it. <see cref="Loaded"/> completes when the first read ends, however it ended.
    /// </summary>
    /// <param name="mine">This read's number, taken where it was asked for.</param>
    private async Task ReadNewestAsync(int mine, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        try
        {
            if (!linked.IsCancellationRequested)
            {
                await ReadAsync(linked.Token, mine).ConfigureAwait(false);
            }
        }
        finally
        {
            _ui.Post(() =>
            {
                // Another read still on its way whose list would be shown: one newer than the rows.
                bool moreToCome;
                lock (_reading)
                {
                    _reading.Remove(mine);
                    moreToCome = _reading.Any(read => read > _shown);
                }

                var newest = Volatile.Read(ref _generation);
                if (mine == newest)
                {
                    // Where it failed and an older read is still on its way, that one's list is shown when it comes (#472): the loading
                    // line stays until then, so the rows do not change without a word.
                    IsLoading = _failed == mine && moreToCome;
                    IsRereading = false;
                }
                else if (_failed == newest && !moreToCome)
                {
                    IsLoading = false;
                }
            });
            _loaded.TrySetResult();
        }
    }

    private async Task ReadAsync(CancellationToken ct, int generation)
    {
        var activity = _pill.Activity;
        GitHubList? all;
        var since = _activity.Latest(activity.Repo);
        try
        {
            all = await _reader.ListAsync(activity.Repo, activity.Account, _pill.Kind, ct).ConfigureAwait(false);
            // An answer that was already on its way when the panel closed does not exist.
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // The type only: a message could carry a repository's name or a title.
            _logger.LogWarning("Reading the GitHub list failed: {ExceptionType}", ex.GetType().Name);
            all = null;
        }

        // The total the tile now holds when the list was applied; a list that lost to a newer result shows its own total, and the tile keeps the newer one.
        int? stored = null;
        if (all is not null)
        {
            if (_activity.Replace(activity.Repo, _pill.Kind, all, since, out var total))
            {
                stored = total;
            }

            if (all.Skipped > 0)
            {
                _logger.LogWarning("{Skipped} rows of a GitHub list could not be read", all.Skipped);
            }
        }

        _ui.Post(() => Show(all, stored, generation));
    }

    private void Show(GitHubList? all, int? stored, int generation)
    {
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        var newest = Volatile.Read(ref _generation);
        if (generation != newest)
        {
            // A newer read was started: an older answer, which may hold a head from before a push, does not replace it. Its list is the
            // last one read all the same if that newer read fails (#472): shown now where it has failed already, kept for it otherwise.
            // An older read that failed says nothing, and neither does a list older than the rows.
            if (all is null || generation <= _shown)
            {
                return;
            }

            if (_failed == newest)
            {
                Apply(all, stored, generation);
                LoadMessage = FailedMessage;
            }
            else if (_kept is not { } kept || generation > kept.Generation)
            {
                // The newest of them, should two older reads ever be on their way at once; today a read again waits for the one before it.
                _kept = (all, stored, generation);
            }

            return;
        }

        var older = _kept;
        _kept = null;
        if (all is null)
        {
            _failed = generation;
            if (older is { } last)
            {
                Apply(last.List, last.Stored, last.Generation);
            }

            LoadMessage = FailedMessage;
            return;
        }

        Apply(all, stored, generation);
    }

    /// <summary>The rows, the count and the lines above the rows become the list's; the loading line is left to the read's end.</summary>
    /// <param name="generation">The read the list is from.</param>
    private void Apply(GitHubList all, int? stored, int generation)
    {
        _shown = generation;
        // A list at the limit keeps the count GraphQL gave (see TotalGiven). A pull request merged from the panel while the list was read
        // stays out of it (review of #408).
        var gone = all.Items.Count(item => _dropped.Contains(item.Number));
        var total = Math.Max(0, (stored ?? all.TotalGiven(_pill.Count)) - gone);
        Count = total;
        var items = gone == 0 ? all.Items : all.Items.Where(item => !_dropped.Contains(item.Number)).ToList();
        Rows = RowsOf(items);
        SkippedMessage = all.Skipped switch { 0 => null, 1 => "1 row could not be shown.", var n => $"{n} rows could not be shown." };
        CutShortMessage = all.ReachedLimit && total > items.Count + all.Skipped ? $"Showing the newest {items.Count} of {total}. The rest are on GitHub." : null;
        LoadMessage = null;
    }

    private IReadOnlyList<GitHubRow> RowsOf(IReadOnlyList<GitHubItem> items)
    {
        var now = _time.GetUtcNow();
        return items.Select(item => GitHubRow.From(item, _pill.Activity.Account, now)).ToList();
    }
}
