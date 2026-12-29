using System.Collections.ObjectModel;
using System.Globalization;
using CodeSwitchX.Chats;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Project;

/// <summary>
/// A chat's conversation on screen (#516), read from its transcript and followed while it is open. The file is read on the pool, one read at
/// a time; everything else is on the UI thread.
/// </summary>
public sealed partial class ChatViewModel : ObservableObject, IDisposable
{
    /// <summary>How often what the chat wrote on is looked for. No file watcher: Windows does not reliably tell of a file that is held open.</summary>
    public static readonly TimeSpan LookInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>How long an answer that was written to its end stays without the transcript having it: one stopped in the middle may never come there.</summary>
    public static readonly TimeSpan LiveStays = TimeSpan.FromSeconds(2);

    /// <summary>How long an item pointed at has its frame: Raven says a sentence or two first, and the user looks for it then.</summary>
    public static readonly TimeSpan PointedFor = TimeSpan.FromSeconds(12);

    private readonly ConversationFile _file;
    private readonly Func<string, bool> _fromRaven;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly ILogger<ChatViewModel> _logger;
    private readonly SemaphoreSlim _reads = new(1, 1);
    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<string, ChatItemViewModel> _byId = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource _read = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _olderLock = new();
    private ITimer? _looks;
    private ITimer? _unpoints;

    /// <summary>The answer being written (#530), the last of <see cref="Items"/>, until the transcript has it: then it is that item.</summary>
    private ChatItemViewModel? _live;
    private ITimer? _liveEnds;
    private string? _lastAnswerId;
    private (DateTimeOffset From, DateTimeOffset To)? _closedWhile;
    private ChatItemViewModel? _firstWhileClosed;
    private Task _older = Task.CompletedTask;
    private bool _failed;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _hasOlder;

    /// <summary>Why there is nothing to read; null when there is something.</summary>
    [ObservableProperty]
    private string? _problem;

    /// <summary>The chat works or waits for the user: a step without an end still runs.</summary>
    [ObservableProperty]
    private bool _isAtWork;

    /// <summary>It runs in CodeSwitchX, and is answered below the conversation (#530).</summary>
    [ObservableProperty]
    private bool _isHosted;

    /// <summary>The item Raven points at (#517), for a moment; null for none.</summary>
    [ObservableProperty]
    private ChatItemViewModel? _pointed;

    /// <param name="fromRaven">Whether a messaging socket is one of Raven's.</param>
    public ChatViewModel(string sessionId, ConversationFile file, Func<string, bool> fromRaven, IUiDispatcher ui, TimeProvider time, ILogger<ChatViewModel> logger)
    {
        SessionId = sessionId;
        _file = file;
        _fromRaven = fromRaven;
        _ui = ui;
        _time = time;
        _logger = logger;
    }

    public string SessionId { get; }

    /// <summary>Nothing is read any more.</summary>
    public bool IsClosed => _closed.IsCancellationRequested;

    /// <summary>The user is to see the end of the conversation.</summary>
    public event Action? EndWanted;

    public void ShowEnd() => EndWanted?.Invoke();

    public ObservableCollection<ChatItemViewModel> Items { get; } = [];

    /// <summary>Shows the newest page and follows the chat from then on. Never throws for a file that cannot be read: <see cref="Problem"/> says it.</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        IsLoading = true;
        await ReadAsync(_file.ReadNewest, page =>
        {
            Apply(page, older: false);
            IsLoading = false;
            _looks ??= _time.CreateTimer(_ => _ = LookAsync(), null, LookInterval, LookInterval);
            _read.TrySetResult();
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Shows what was said before; nothing when none is left. Asked for while that is on its way, it is done with it.</summary>
    public Task LoadOlderAsync()
    {
        lock (_olderLock)
        {
            return !HasOlder || !_older.IsCompleted ? _older : _older = Task.Run(LoadOlderPageAsync);
        }
    }

    /// <summary>
    /// Shows the item with a frame around it for a moment (#517), <see cref="Pointed"/> until then; what was said before is loaded until it is there. False when the
    /// conversation's newest <see cref="ConversationFile.MostPagesBack"/> pages have no such item, or it is closed meanwhile.
    /// </summary>
    /// <param name="ct">Nobody waits for it any more: then nothing is pointed at.</param>
    public async Task<bool> PointAtAsync(string itemId, CancellationToken ct)
    {
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
            await _read.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            for (var page = 1; ; page++)
            {
                var (found, goOn) = (false, false);
                await OnUiAsync(() => (found, goOn) = stop.IsCancellationRequested ? (false, false) : (PointAt(itemId), HasOlder && !_failed && page < ConversationFile.MostPagesBack)).ConfigureAwait(false);
                stop.Token.ThrowIfCancellationRequested();
                if (found || !goOn)
                {
                    return found;
                }

                await LoadOlderAsync().WaitAsync(stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false; // closed: nobody looks at it any more
        }
    }

    /// <summary>
    /// The answer as far as it is written (#530), "" when none is. It stands last, until the transcript has it, and is never there twice: whichever comes
    /// first, the same item goes from the one to the other.
    /// </summary>
    /// <param name="lastAnswerId">The transcript's id of the last answer that is whole.</param>
    public void ShowLive(string text, string? lastAnswerId)
    {
        if (IsClosed)
        {
            return;
        }

        var isNew = lastAnswerId is not null && lastAnswerId != _lastAnswerId;
        _lastAnswerId = lastAnswerId;
        if (string.IsNullOrWhiteSpace(text))
        {
            if (_live is not null && _liveEnds is null)
            {
                _liveEnds = _time.CreateTimer(_ => _ui.Post(EndLive), null, LiveStays, Timeout.InfiniteTimeSpan);
            }
        }
        else if (!HasAlready(text))
        {
            _liveEnds?.Dispose();
            _liveEnds = null;
            var item = new AnswerItem("", null, text);
            if (_live is not null)
            {
                _live.Item = item;
            }
            else
            {
                Items.Add(_live = Shown(item));
                Problem = null;
            }
        }

        if (isNew)
        {
            _ = LookNowAsync();
        }
    }

    /// <summary>The app was closed from then to then (#530): the first item of that time is marked, once it is read.</summary>
    public void MarkClosed(DateTimeOffset from, DateTimeOffset to)
    {
        _closedWhile = (from, to);
        FindFirstWhileClosed();
    }

    /// <summary>Whether the item is there.</summary>
    public bool Shows(string itemId) => _byId.ContainsKey(itemId);

    /// <summary>The look of every half second, at once; done when what was written until now shows.</summary>
    public Task LookNowAsync() => ReadAsync(_file.ReadNew, page => Apply(page, older: false), CancellationToken.None);

    public void Dispose()
    {
        _closed.Cancel();
        _looks?.Dispose();
        _unpoints?.Dispose();
        _liveEnds?.Dispose();
    }

    private void EndLive()
    {
        if (_liveEnds is null || _live is null || IsClosed)
        {
            return; // the next answer began meanwhile
        }

        Items.Remove(_live);
        ForgetLive();
    }

    private void ForgetLive()
    {
        _liveEnds?.Dispose();
        (_live, _liveEnds) = (null, null);
    }

    /// <summary>The transcript was first: its last answer is the one still said to be written. One known to be whole is another, though it begins with the same words.</summary>
    private bool HasAlready(string text) =>
        _live is null && Items.LastOrDefault(i => i.Item is AnswerItem) is { } last && !IsLastWhole(last.Item) && last.Text.StartsWith(text.Trim(), StringComparison.Ordinal)
        && Items.IndexOf(last) > Items.IndexOf(Items.LastOrDefault(i => i.Item is AnswerItem && IsLastWhole(i.Item))!);

    private bool IsLastWhole(ChatItem item) => _lastAnswerId is { } id && item.Id.StartsWith(id + "#", StringComparison.Ordinal);

    /// <summary>Whether the transcript's answer is the one that was written before the user's eyes.</summary>
    private bool IsLive(ChatItem item) => _live is not null && item is AnswerItem answer
        && (_liveEnds is not null ? IsLastWhole(item) : !IsLastWhole(item) && answer.Markdown.StartsWith(_live.Text.Trim(), StringComparison.Ordinal));

    private async Task LoadOlderPageAsync()
    {
        var goOn = true;
        while (goOn)
        {
            goOn = false; // unless a page comes that holds nothing to show, and there are more
            await ReadAsync(_file.ReadOlder, page =>
            {
                Apply(page, older: true);
                goOn = page is { Items.Count: 0, HasOlder: true };
            }, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private bool PointAt(string itemId)
    {
        if (!_byId.TryGetValue(itemId, out var item))
        {
            return false;
        }

        Unpoint(); // the same one again is pointed at anew
        item.IsPointedAt = true;
        item.IsExpanded |= item.Item is StepItem; // what came of a step is what is to be seen
        Pointed = item;
        _unpoints = _time.CreateTimer(_ => _ui.Post(() =>
        {
            if (Pointed == item)
            {
                Unpoint();
            }
        }), null, PointedFor, Timeout.InfiniteTimeSpan);
        return true;
    }

    private void Unpoint()
    {
        _unpoints?.Dispose();
        if (Pointed is { } item)
        {
            item.IsPointedAt = false;
            Pointed = null;
        }
    }

    partial void OnIsAtWorkChanged(bool value)
    {
        foreach (var item in Items)
        {
            item.IsAtWork = value;
        }
    }

    /// <summary>A tick that finds a read going on is passed over: the next one is half a second away.</summary>
    private async Task LookAsync()
    {
        if (_reads.CurrentCount > 0)
        {
            await ReadAsync(_file.ReadNew, page => Apply(page, older: false), CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <summary>Reads a page and shows it with <paramref name="show"/>; done once it shows, or the chat is closed.</summary>
    private async Task ReadAsync(Func<ConversationPage> read, Action<ConversationPage> show, CancellationToken ct)
    {
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
            await _reads.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                var page = await Task.Run(read, stop.Token).ConfigureAwait(false);
                await OnUiAsync(() => show(page)).ConfigureAwait(false);
                _failed = false;
            }
            finally
            {
                _reads.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // closed: nobody looks at it any more
        }
        catch (Exception ex)
        {
            if (!_failed)
            {
                _failed = true; // it is looked for twice a second: said once
                _logger.LogWarning(ex, "The conversation of chat {SessionId} could not be read", SessionId);
            }

            await OnUiAsync(() =>
            {
                Problem = Items.Count == 0 ? $"The conversation could not be read: {ex.Message}" : null;
                IsLoading = false;
                _read.TrySetResult();
                _looks ??= _time.CreateTimer(_ => _ = LookAsync(), null, LookInterval, LookInterval);
            }).ConfigureAwait(false);
        }
    }

    private Task OnUiAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(() =>
        {
            try
            {
                if (!_closed.IsCancellationRequested)
                {
                    action();
                }

                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task;
    }

    private void Apply(ConversationPage page, bool older)
    {
        if (page.Reset)
        {
            Restart(page.Items);
        }
        else
        {
            var place = 0;
            foreach (var item in page.Items)
            {
                if (_byId.TryGetValue(item.Id, out var shown))
                {
                    shown.Item = item;
                }
                else if (!older && IsLive(item))
                {
                    _live!.Item = item;
                    _byId[item.Id] = _live;
                    ForgetLive();
                }
                else
                {
                    Items.Insert(older ? place++ : Items.Count - (_live is null ? 0 : 1), _byId[item.Id] = Shown(item));
                }
            }
        }

        if (page.Reset || page.Items.Count > 0)
        {
            FindFirstWhileClosed();
        }

        HasOlder = page.HasOlder;
        Problem = Items.Count == 0 && !HasOlder ? "This chat has no conversation yet." : null;
    }

    /// <summary>Another one when older pages are read: the mark goes up with them.</summary>
    private void FindFirstWhileClosed()
    {
        if (_closedWhile is not { } closed)
        {
            return;
        }

        var first = Items.FirstOrDefault(i => i.Item.At is { } at && at > closed.From && at < closed.To);
        if (first == _firstWhileClosed)
        {
            return;
        }

        if (_firstWhileClosed is not null)
        {
            _firstWhileClosed.IsFirstWhileClosed = false;
        }

        _firstWhileClosed = first;
        if (first is not null)
        {
            first.IsFirstWhileClosed = true;
        }
    }

    /// <summary>The file was written anew: what is still in it stays as the user left it.</summary>
    private void Restart(IReadOnlyList<ChatItem> items)
    {
        var before = _byId.ToDictionary();
        _byId.Clear();
        Items.Clear();
        foreach (var item in items)
        {
            if (before.TryGetValue(item.Id, out var shown))
            {
                shown.Item = item;
            }

            Items.Add(_byId[item.Id] = shown ?? Shown(item));
        }

        if (_live is not null)
        {
            Items.Add(_live);
        }
    }

    private ChatItemViewModel Shown(ChatItem item) => new(item, SenderOf(item), TimeOf(item.At), IsAtWork);

    private string SenderOf(ChatItem item) => item is not PromptItem prompt ? ""
        : prompt.SenderSocket is { } socket && _fromRaven(socket) ? "Raven"
        : prompt.FromChat ? "Another chat"
        : "You";

    /// <summary>"14:32", with its day when that is not today.</summary>
    private string? TimeOf(DateTimeOffset? at)
    {
        if (at is not { } utc)
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTime(utc, _time.LocalTimeZone);
        return local.ToString(local.Date == _time.GetLocalNow().Date ? "HH:mm" : "d MMM HH:mm", CultureInfo.InvariantCulture);
    }
}
