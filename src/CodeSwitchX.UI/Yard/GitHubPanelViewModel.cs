using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.GitHub;
using CodeSwitchX.UI.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Yard;

/// <summary>The kind of tab in front in the GitHub panel.</summary>
public enum PanelTab
{
    /// <summary>One of the two GitHub lists, <see cref="GitHubPanelViewModel.Shown"/>.</summary>
    List,

    /// <summary>The line's changed files (#444).</summary>
    Changes,

    /// <summary>The checkout's commit graph (#441).</summary>
    Graph,
}

/// <summary>
/// The panel a click on a repository line or a pill opens (#335, #406): the repository's open pull requests and open issues in two
/// tabs. The heading opens the repository's main page (#382), each tab's arrow its <c>/pulls</c> or <c>/issues</c> page, a row its
/// item, all in the account's browser; the panel stays open. Opened from a line it has two more tabs on that line's checkout: the changed
/// files (#444) and the commit graph (#441).
/// </summary>
public sealed partial class GitHubPanelViewModel : ObservableObject
{
    private readonly RepoActivity _repo;
    private readonly GitHubBrowsers _browsers;
    private readonly ITextClipboard _clipboard;
    private readonly IUiDispatcher _ui;
    private readonly TimeProvider _time;
    private readonly Action<GitHubPanelViewModel> _closed;
    private readonly PanelCheckout? _checkout;
    // Opens Explorer for the Changes tab (#444); a test notes what was asked instead.
    private readonly Func<ProcessStartInfo, bool> _start;
    // Where it is not a GitHub list, the one behind it is read only when it is first shown (#444).
    private readonly PanelTab _openedOn;
    // Ends a read a tab starts later, when the panel has closed by then. No timer and no wait handle is taken from it.
    private readonly CancellationTokenSource _stop = new();
    // The tab the panel opened on, read by LoadAsync; the other is read when it is first shown.
    private readonly GitHubListViewModel _first;
    private ITimer? _copyMessageTimer;
    private int _copies;

    /// <summary>The GitHub list in front, or the one that was while another kind of tab is (<see cref="Front"/>).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyAllLinksCommand))]
    private GitHubListViewModel _shown;

    /// <summary>Why the browser could not open the repository, a tab's page or a row, or none; any of them that opens clears it.</summary>
    [ObservableProperty] private string? _openMessage;

    // Counts what the panel says on the failure line, Open folder aside, also the same text again: an Open folder that worked but
    // ended later leaves a line said meanwhile alone (review of #446).
    private int _said;

    private void Say(string? message)
    {
        _said++;
        OpenMessage = message;
    }

    /// <summary>What the last copy did, for a moment. It has a place of its own in the header, so the rows do not move under the pointer.</summary>
    [ObservableProperty] private string? _copyMessage;

    /// <summary>How long <see cref="CopyMessage"/> stays.</summary>
    internal static readonly TimeSpan CopyMessageLifetime = TimeSpan.FromSeconds(4);

    /// <summary>The checkout's branch: as the line has it (the Yard keeps it up to date, <see cref="FollowBranch"/>), and the default branch once a pull has gone through.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PullText))]
    [NotifyPropertyChangedFor(nameof(PullAutomationName))]
    private string? _branch;

    /// <summary>A pull or a merge of the checkout runs, from this panel or an earlier one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PullText))]
    [NotifyPropertyChangedFor(nameof(PullAutomationName))]
    private bool _isBusy;

    /// <summary>The strip a row's Merge button opened (#408); null when none is open. One at a time.</summary>
    [ObservableProperty] private MergeStrip? _mergeStrip;

    /// <summary>What the last pull or merge came to, or why it was refused; none before the first press.</summary>
    [ObservableProperty] private string? _actionMessage;

    /// <summary><see cref="ActionMessage"/> is a refusal or a failure, not progress or success.</summary>
    [ObservableProperty] private bool _isActionFailed;

    /// <param name="front">The tab it opens on; the list of <paramref name="shown"/> where the panel has no such tab, as without a <paramref name="checkout"/>.</param>
    /// <param name="start">Starts Explorer for a changed file's folder; <see cref="ShellStart.TryStart"/> when null.</param>
    public GitHubPanelViewModel(RepoActivity repo, GitHubItemKind shown, GitHubReader reader, GitHubActivity activity, GitHubBrowsers browsers,
        ITextClipboard clipboard, IUiDispatcher ui, TimeProvider time, ILogger logger, Action<GitHubPanelViewModel> closed, PanelCheckout? checkout = null,
        PanelTab front = PanelTab.List, Func<ProcessStartInfo, bool>? start = null)
    {
        _checkout = checkout;
        _start = start ?? ShellStart.TryStart;
        Changes = checkout is null ? null : new ChangesTabViewModel(checkout.Files);
        Graph = checkout?.History is { } history ? new GraphTabViewModel(history, ui, time, logger) : null;
        _openedOn = (front == PanelTab.Changes && Changes is null) || (front == PanelTab.Graph && Graph is null) ? PanelTab.List : front;
        _graphOf = (checkout?.Branch, checkout?.Head);
        _branch = checkout?.Branch;
        _changedFiles = checkout?.ChangedFiles;
        _repo = repo;
        _browsers = browsers;
        _clipboard = clipboard;
        _ui = ui;
        _time = time;
        _closed = closed;
        PullRequests = new GitHubListViewModel(new GitHubPill(repo, GitHubItemKind.PullRequest), reader, activity, ui, time, logger);
        Issues = new GitHubListViewModel(new GitHubPill(repo, GitHubItemKind.Issue), reader, activity, ui, time, logger);
        _first = ListOf(shown);
        _shown = _first;
        _front = _openedOn;
        ShowTabs();
        Tabs = [PullRequests, Issues];
        PullRequests.PropertyChanged += OnListChanged;
        Issues.PropertyChanged += OnListChanged;
        // Worked out once: the browser's name is read from the registry and files, which a binding would repeat.
        AccountLine = $"Read with {repo.Account}. Opens in {browsers.NameFor(repo.Account)}.";
        if (checkout is not null)
        {
            checkout.Jobs.Changed += OnJobChanged;
            // A job started from an earlier panel of this line: still running, or ended while no panel was open (#407). Its branch is not
            // taken from such an outcome: the line, read again since, knows better.
            ShowJob(opening: true);
        }
    }

    /// <summary>
    /// The button above the tabs (#407): "Switch to main and pull", or "Pull main" when the checkout is on it, with the branch GitHub calls
    /// the default; what runs ("Pulling main…", "Merging #405…") while a job of the checkout runs. Null, and no button, when the panel has no
    /// checkout or the repository has no default branch.
    /// </summary>
    public string? PullText => _checkout is null || _repo.DefaultBranch is not { } main ? null
        : IsBusy && _checkout.Jobs.RunningText(_checkout.Key) is { } running ? running
        : Branch == main ? $"Pull {main}"
        : $"Switch to {main} and pull";

    /// <summary>A screen reader hears what the button does and where.</summary>
    public string? PullAutomationName => PullText is { } text ? $"{text} in {_repo.Repo.Name}" : null;

    public GitHubListViewModel PullRequests { get; }

    public GitHubListViewModel Issues { get; }

    /// <summary>The two tabs in their order, for the one tab template (#410).</summary>
    public IReadOnlyList<GitHubListViewModel> Tabs { get; }

    /// <summary>The Changes tab (#444): the line's changed files. Null when the panel has no checkout, so no line to list them for.</summary>
    public ChangesTabViewModel? Changes { get; }

    /// <summary>The Graph tab (#441): the checkout's last commits. Null when the panel has no checkout to read them of.</summary>
    public GraphTabViewModel? Graph { get; }

    /// <summary>The kind of tab in front. While it is not a list, <see cref="Shown"/> keeps the GitHub list that was, and shows it again when picked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListShown), nameof(IsChangesShown), nameof(IsGraphShown))]
    private PanelTab _front;

    /// <summary>One of the two GitHub lists is in front.</summary>
    public bool IsListShown => Front == PanelTab.List;

    /// <summary>The Changes tab is in front (#444).</summary>
    public bool IsChangesShown => Front == PanelTab.Changes;

    /// <summary>The Graph tab is in front (#441).</summary>
    public bool IsGraphShown => Front == PanelTab.Graph;

    partial void OnShownChanged(GitHubListViewModel value) => ShowTabs();

    partial void OnFrontChanged(PanelTab value) => ShowTabs();

    /// <summary>Exactly one tab is in front: Changes, Graph, or the GitHub list <see cref="Shown"/>.</summary>
    private void ShowTabs()
    {
        PullRequests.IsShown = IsListShown && ReferenceEquals(Shown, PullRequests);
        Issues.IsShown = IsListShown && ReferenceEquals(Shown, Issues);
        Changes?.IsShown = IsChangesShown;
        Graph?.IsShown = IsGraphShown;
    }

    /// <summary>The repository's name; the tabs carry the counts.</summary>
    public string Heading => _repo.Repo.Name;

    public string AccountLine { get; }

    /// <summary>What the heading does when clicked: its tooltip, and its name for a screen reader.</summary>
    public string OpenRepositoryText => $"Open {_repo.Repo.Slug} on GitHub";

    /// <summary>The tab a click on the repository line opens: pull requests when any are open, they are what gets acted on (#406).</summary>
    public static GitHubItemKind DefaultKind(RepoActivity repo) => repo.OpenPullRequests > 0 ? GitHubItemKind.PullRequest : GitHubItemKind.Issue;

    /// <summary>The kind of tab a click on the repository line opens (#441): the graph when neither list has anything to show.</summary>
    public static PanelTab DefaultTab(RepoActivity repo) => repo is { OpenPullRequests: 0, OpenIssues: 0 } ? PanelTab.Graph : PanelTab.List;

    /// <summary>Completes when the read of the GitHub list the panel opened on has ended, however it ended; opened on another tab, once that list was first shown.</summary>
    internal Task Loaded => _first.Loaded;

    /// <summary>
    /// Reads the tab the panel opened on. The other tab is read when it is first shown, at once, even while this read runs: a list of
    /// a large repository takes minutes, and a tab that is never looked at costs no read (review of #406).
    /// </summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        if (_openedOn == PanelTab.Changes)
        {
            // A tab that is not looked at costs no read (#406); Show reads it when it is.
            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        if (_openedOn == PanelTab.Graph)
        {
            await Graph!.ReadAsync(linked.Token).ConfigureAwait(false);
            return;
        }

        await _first.LoadAsync(linked.Token).ConfigureAwait(false);
    }

    private GitHubListViewModel ListOf(GitHubItemKind kind) => kind == GitHubItemKind.PullRequest ? PullRequests : Issues;

    private void OnListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GitHubListViewModel.Rows) && ReferenceEquals(sender, Shown))
        {
            CopyAllLinksCommand.NotifyCanExecuteChanged();
        }

        // The read it spoke of has ended, with a list or without: the line must not stand on, least of all beside "Couldn't load the latest
        // list", which is likelier after a merge GitHub's server failed on (#469).
        if (e.PropertyName == nameof(GitHubListViewModel.IsRereading) && ReferenceEquals(sender, PullRequests) && !PullRequests.IsRereading
            && ActionMessage == ReadingAgainText)
        {
            ActionMessage = null;
        }
    }

    private const string ReadingAgainText = "Reading the pull requests again. Merge when the list is there.";

    [RelayCommand]
    private void Show(GitHubItemKind kind)
    {
        var comesForward = !IsListShown || !ReferenceEquals(Shown, ListOf(kind));
        Shown = ListOf(kind);
        // Picking the list that was in front before Changes or Graph sets no new Shown: this is what brings it back to the front.
        Front = PanelTab.List;
        if (comesForward)
        {
            // A failure line belongs to the tab it happened on (#446); the tab already in front keeps it (review of #446).
            Say(null);
        }

        // Even before LoadAsync has run: the Yard starts it on the pool, and a quick click can come first (review of #406).
        if (!Shown.HasStarted)
        {
            var list = Shown;
            // Not on the UI thread: the read starts its gh before its first await. The panel's close stops it, as the Yard's does:
            // leaving the Yard closes the panel.
            _ = Task.Run(() => list.LoadAsync(_stop.Token));
        }
    }

    /// <summary>The Changes tab to the front (#444), with its files read again now: the last round may be up to 30 s old.</summary>
    [RelayCommand]
    private void ShowChanges()
    {
        if (Changes is null)
        {
            return;
        }

        if (!IsChangesShown)
        {
            // A failure line belongs to the tab it happened on (#446); the tab already in front keeps it (review of #446).
            Front = PanelTab.Changes;
            Say(null);
        }

        _checkout?.ReadGit?.Invoke();
    }

    /// <summary>The Graph tab to the front (#441), with its commits read now: a short read of the disk, so it is made each time.</summary>
    [RelayCommand]
    private void ShowGraph()
    {
        if (Graph is null)
        {
            return;
        }

        if (!IsGraphShown)
        {
            // A failure line belongs to the tab it happened on (#446); the tab already in front keeps it.
            Front = PanelTab.Graph;
            Say(null);
        }

        ReadGraph();
    }

    /// <summary>Reads the graph again while it is in front; one that is not is read when it comes there.</summary>
    private void ReadGraph()
    {
        if (IsGraphShown)
        {
            _ = Graph?.ReadAsync(_stop.Token);
        }
    }

    /// <summary>The branch and the commit the checkout is at as last read (#441).</summary>
    private (string? Branch, string? Head) _graphOf;

    /// <summary>
    /// The line was read again (#441): a commit or a switch made outside the panel shows in the graph, also a switch to a new branch at the
    /// same commit. A git that could not tell the commit moved nothing.
    /// </summary>
    public void FollowGraph(string? branch, string? head)
    {
        if (head is null || (branch, head) == _graphOf)
        {
            return;
        }

        _graphOf = (branch, head);
        ReadGraph();
    }

    /// <summary>The line was read again (#444): the Changes tab lists its files as git has them now; null when git could not tell.</summary>
    public void FollowChanges(ChangedFileList? files)
    {
        Changes?.Follow(files);
        CopyAllPathsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Explorer on the row's folder (#444), the file selected in it; a changed submodule, a folder git lists like a file, is selected too
    /// (#446). A file deleted, or a folder gone with it, opens the nearest folder above that is there; the panel says so when none is, or
    /// Explorer did not start. The disk is looked at off the UI thread (#446): a checkout on an offline share blocks a look for about 20 s.
    /// Meanwhile the buttons stay enabled, as WPF drops the keyboard from a button it disables. The outcome is shown only on the Changes
    /// tab still in front: a failure as it comes, the last word as one after the other would be; a press that worked clears the line only
    /// when nothing else was said on it since. A panel closed meanwhile starts no Explorer (review of #446).
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task OpenFolderAsync(ChangedFileRow row)
    {
        var said = _said;
        var message = await Task.Run(() => OpenFolderOf(row)).ConfigureAwait(false);
        _ui.Post(() =>
        {
            if (IsChangesShown && (message is not null || _said == said))
            {
                OpenMessage = message;
            }
        });
    }

    /// <summary>Starts Explorer for the row; why it could not, or null when it did.</summary>
    private string? OpenFolderOf(ChangedFileRow row)
    {
        var file = row.File;
        var selects = !file.IsFolder && (File.Exists(file.FullPath) || Directory.Exists(file.FullPath));
        if ((selects ? row.FolderPath : NearestFolder(row.FolderPath)) is not { } folder)
        {
            return $"Can't open a folder for {file.Path}: it is gone.";
        }

        if (_stop.IsCancellationRequested)
        {
            return null; // the panel closed while the disk was looked at: no window out of the blue
        }

        var start = new ProcessStartInfo("explorer.exe", selects ? $"/select,\"{file.FullPath}\"" : $"\"{folder}\"");
        return _start(start) ? null : $"Explorer did not open {folder}.";
    }

    /// <summary>The folder, or the nearest one above it that is there; null when none is.</summary>
    private static string? NearestFolder(string folder)
    {
        for (var at = folder; !string.IsNullOrEmpty(at); at = Path.GetDirectoryName(at))
        {
            if (Directory.Exists(at))
            {
                return at;
            }
        }

        return null;
    }

    private bool HasChangeRows() => Changes is { Rows.Count: > 0 };

    /// <summary>The row's folder, full path, on the clipboard (#444).</summary>
    [RelayCommand]
    private void CopyFolderPath(ChangedFileRow row) => Copy(row.FolderPath, $"Copied {row.FolderPath}.");

    /// <summary>Every changed file's full path (#444), one to a line, in the tab's order. Off with none: an empty copy would wipe the clipboard.</summary>
    [RelayCommand(CanExecute = nameof(HasChangeRows))]
    private void CopyAllPaths()
    {
        if (Changes is not { } changes)
        {
            return;
        }

        var count = changes.Rows.Count;
        Copy(string.Join(Environment.NewLine, changes.Rows.Select(r => r.FullPath)),
            count == 1 ? "Copied 1 path." : string.Create(CultureInfo.InvariantCulture, $"Copied {count} paths."));
    }

    /// <summary>The checkout's folder, for the Yard to keep <see cref="Branch"/> up to date; null when the panel has none.</summary>
    public string? CheckoutPath => _checkout?.Path;

    /// <summary>Changed files git tracks in the checkout as last read (#429); null when git could not tell. A pull stops at them.</summary>
    private int? _changedFiles;

    /// <summary>The line was read again: the button names what a press does now, not what it did when the panel opened.</summary>
    /// <param name="changedFiles">The line's changed files git tracks; null when git could not tell.</param>
    public void FollowBranch(string? branch, int? changedFiles)
    {
        var recounted = changedFiles != _changedFiles;
        _changedFiles = changedFiles;
        // An open strip worked out its choices from the branch the checkout was on (review of #408).
        if (branch != Branch)
        {
            MergeStrip = null;
        }
        // Its words and whether it pulls go by the changed files (#429): worked out again where it is, so a count read after it opened (the
        // read its opening asks for, a commit made meanwhile) shows in it. A strip that comes out the same stays as it is.
        else if (recounted && MergeStrip is { } open && _checkout is not null)
        {
            MergeStrip = StripFor(open.Row, _checkout);
        }

        Branch = branch;
    }

    /// <summary>
    /// Switches the line's checkout to the default branch and pulls (#407), in the Yard's jobs, so closing the panel lets it finish. A chat
    /// working in the workspace refuses it: the Yard never switches a branch under a working chat. A press while a pull runs does nothing;
    /// the button stays enabled for it, as Refresh does: WPF would drop the keyboard to the window from a button it disables while focused.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanPull))]
    private void Pull()
    {
        if (_checkout is null || _repo.DefaultBranch is not { } main || IsBusy)
        {
            return;
        }

        if (_checkout.ChatIsWorking())
        {
            ShowAction("A chat is working here. Pull when it is done.", failed: true);
            return;
        }

        ActionMessage = null;
        // An open strip worked out its choices from the branch the pull is about to change (review of #408).
        MergeStrip = null;
        _ = _checkout.Jobs.PullAsync(_checkout.Path, main, _repo.Repo.Name, _checkout.ChatIsWorking, _checkout.Key, _checkout.Tree);
    }

    private bool CanPull() => _checkout is not null && _repo.DefaultBranch is not null;

    /// <summary>Pull request rows have a Merge button (#408): there is a checkout to say what happens to, and the Yard can merge.</summary>
    public bool CanMerge => _checkout is not null && _checkout.Jobs.CanMerge;

    /// <summary>
    /// A row's Merge button (#408): opens the strip under the row, and does nothing else. Merge and pull is offered when the workspace is on
    /// the pull request's branch (not a fork's) or on the branch it merges into (#426), the default one or another (#428), with no changed
    /// files (#429), and no chat is working here. A press while a job of the checkout runs does nothing, as Pull does.
    /// </summary>
    [RelayCommand]
    private void OpenMerge(GitHubRow row)
    {
        if (_checkout is null || !CanMerge || IsBusy)
        {
            return;
        }

        // While the list is read again after a refused move, the rows still hold the old head: a Merge now would be refused again (review of #414).
        if (PullRequests.IsRereading)
        {
            ShowAction(ReadingAgainText, failed: false);
            return;
        }

        MergeStrip = StripFor(row, _checkout);
        ActionMessage = null;
        // The changed files are as the last git round read them, up to 30 s ago (#429): read again now, and the strip follows.
        _checkout.ReadGit?.Invoke();
    }

    /// <summary>The strip for <paramref name="row"/>'s Merge as the checkout is now: its branch, its changed files, a chat working there.</summary>
    private MergeStrip StripFor(GitHubRow row, PanelCheckout checkout)
    {
        var item = row.Item;
        var main = _repo.DefaultBranch;
        var into = item.BaseBranch ?? main ?? "its base branch";
        var onBranch = !item.IsCrossRepository && item.Branch is not null && item.Branch == Branch;
        // The workspace is on the branch the merge lands on (#426), the default one or another (#428): the merge alone would leave it behind
        // GitHub, with nothing on the tile to say so until the next read. Wherever the pull request comes from, a fork too.
        var onBase = Branch is not null && Branch == (item.BaseBranch ?? main);
        // From the pull request's own branch, the switch goes to the branch it merges into, the default one or another (#428).
        var pullable = onBase || (onBranch && (item.BaseBranch ?? main) is not null);
        var busy = pullable && checkout.ChatIsWorking();
        // A pull stops at changes to tracked files, and would leave the branch behind after promising otherwise (#429): said here, before the
        // merge. Untracked files go along with the switch, as the pull lets them.
        var changed = pullable && !busy && _changedFiles is > 0 ? (_changedFiles == 1 ? "1 changed file" : $"{_changedFiles} changed files") : null;
        var stays = Branch is { } branch ? $"This workspace stays on {branch}." : "This workspace stays as it is.";
        var line = onBase ? (busy ? "A chat is working here, so the pull is left out."
                : changed is not null ? $"This workspace is on {into} with {changed}, so the pull is left out."
                : $"This workspace is on {into}. Merge and pull brings it up to date.")
            : !onBranch ? (item.IsCrossRepository ? $"It comes from a fork. {stays}" : stays)
            : busy ? "A chat is working here, so the switch is left out."
            : changed is not null ? $"This workspace is on its branch with {changed}, so the switch is left out."
            : pullable ? $"This workspace is on its branch. Merge and pull switches it to {into} and pulls."
            : stays;
        return new MergeStrip(row, $"Merge {row.NumberText} into {into}?", line, pullable && !busy && changed is null, pullable ? "Merge only" : "Merge", into,
            item.IsDraft ? "It is a draft. Merging marks it ready for review first." : null);
    }

    /// <summary>The merge, then the switch to the branch it landed on and the pull (#408, #428).</summary>
    [RelayCommand]
    private void MergeAndPull() => Merge(pull: true);

    /// <summary>The merge alone: the checkout stays as it is.</summary>
    [RelayCommand]
    private void MergeOnly() => Merge(pull: false);

    [RelayCommand]
    private void CancelMerge() => MergeStrip = null;

    /// <summary>The head the panel holds for the pull request now: the full list may have replaced the row the strip opened on.</summary>
    private string? HeadNow(GitHubRow row) =>
        PullRequests.Rows.FirstOrDefault(r => r.Item.Number == row.Item.Number)?.Item.HeadSha ?? row.Item.HeadSha;

    private void Merge(bool pull)
    {
        if (_checkout is null || MergeStrip is not { } strip || IsBusy)
        {
            return;
        }

        MergeStrip = null;
        // The merge goes for the head the strip was opened on, what the user looked at (#414). A list that has read another head since says
        // the pull request moved: refused here, as GitHub would refuse it, without merging a commit nobody looked at (review of #414).
        var opened = strip.Row.Item.HeadSha;
        if (opened is not null && HeadNow(strip.Row) is { } now && now != opened)
        {
            ShowAction($"Can't merge {strip.Row.NumberText}: it changed since you opened Merge. Look at it, then merge again.", failed: true);
            return;
        }

        ActionMessage = null;
        _ = _checkout.Jobs.MergeAsync(_checkout.Path, _repo.Repo.Name, _repo.Repo, _repo.Account, strip.Row.Item.Number, strip.BaseBranch,
            // The branch the merge lands on: the one the workspace is on (#428), or the default one it switches to from the pull request's own.
            pull && strip.OffersPull ? strip.BaseBranch : null, _checkout.ChatIsWorking, _checkout.Key, _checkout.Tree, opened,
            onPullBranch: Branch == strip.BaseBranch,
            // What the strip said, not what a list read since says (#528): marking one ready that is ready by now does nothing.
            markReady: strip.DraftLine is not null);
    }

    private void OnJobChanged(string key)
    {
        if (_checkout is not null && key == _checkout.Key)
        {
            ShowJob(opening: false);
        }
    }

    /// <summary>The checkout's job as it is now: running, or its outcome, which this panel takes so no other shows it again.</summary>
    private void ShowJob(bool opening)
    {
        var jobs = _checkout!.Jobs;
        var busy = jobs.IsRunning(_checkout.Key);
        if (busy)
        {
            // A job from another panel of the line: the strip's choices may not hold when it ends.
            MergeStrip = null;
        }

        // The outcome first, then the button back: the panel is never idle without saying what the job came to.
        if (!busy && jobs.TakeOutcome(_checkout.Key, _checkout.Tree) is { } outcome)
        {
            ShowAction(outcome.Message, failed: !outcome.Succeeded);
            if (outcome.PulledBranch is { } pulled && !opening)
            {
                // Where the pull left it: develop after a Merge and pull into develop (#428).
                Branch = pulled;
            }

            // A pull request that moved since it was read: the list is read again, so the next Merge goes for its new head (#414). One
            // whose merge may have gone through (gh out of time, GitHub's server failed) too: merged, its row leaves (#469).
            // Only in a panel that was open for it, and only a tab read before: a panel opened later, and a tab shown for the first time, read
            // their lists afresh anyway, and a tab not looked at costs no read (#406).
            if (outcome.Reread && !opening && PullRequests.HasStarted)
            {
                _ = PullRequests.RereadAsync(_stop.Token);
            }

            // The merged row leaves the list at once; the Yard reads the repository again for the counts and pills.
            if (outcome.Merged is { } number)
            {
                PullRequests.Drop(number);
            }
        }

        IsBusy = busy;
        if (!busy && !opening)
        {
            // A pull moves the remote branches (#441), also one that stopped after its fetch; the checkout's own commit need not move.
            ReadGraph();
        }
    }

    private void ShowAction(string message, bool failed)
    {
        ActionMessage = message;
        IsActionFailed = failed;
    }

    [RelayCommand]
    private void Close()
    {
        if (_checkout is not null)
        {
            _checkout.Jobs.Changed -= OnJobChanged;
        }

        _stop.Cancel();
        PullRequests.Stop();
        Issues.Stop();
        _copyMessageTimer?.Dispose();
        _closed(this);
    }

    /// <summary>Opens the item and keeps the panel open; a browser that cannot open it says why in the panel.</summary>
    [RelayCommand]
    private void OpenRow(GitHubRow row) => Say(_browsers.Open(_repo.Account, row.Item.Url));

    /// <summary>Opens the repository's main page and keeps the panel open.</summary>
    [RelayCommand]
    private void OpenRepository() => Say(_browsers.Open(_repo.Account, _repo.Repo.Url));

    /// <summary>Opens every open pull request or issue of the repository on GitHub, the tab's arrow (#406).</summary>
    [RelayCommand]
    private void OpenOnGitHub(GitHubItemKind kind) =>
        Say(_browsers.Open(_repo.Account, $"{_repo.Repo.Url}/{(kind == GitHubItemKind.PullRequest ? "pulls" : "issues")}"));

    /// <summary>The row's address on the clipboard; opens nothing.</summary>
    [RelayCommand]
    private void CopyRowLink(GitHubRow row) => Copy(row.Item.Url, $"Copied the link to {row.NumberText}.");

    /// <summary>The address of every row of the tab in front, one to a line, in the list's order.</summary>
    [RelayCommand(CanExecute = nameof(HasRows))]
    private void CopyAllLinks() => Copy(string.Join(Environment.NewLine, Shown.Rows.Select(r => r.Item.Url)), CopiedAllText());

    private bool HasRows() => Shown.Rows.Count > 0;

    /// <summary>Says so when the rows are not the whole list, since a pasted list looks complete.</summary>
    private string CopiedAllText()
    {
        var list = Shown;
        var count = list.Rows.Count.ToString(CultureInfo.InvariantCulture);
        var copied = list.CutShortMessage is not null ? $"Copied the newest {count} links. The rest are on GitHub."
            : list.Rows.Count == 1 ? "Copied 1 link."
            : $"Copied {count} links.";
        if (list.IsLoading)
        {
            return $"{copied} The full list is still loading.";
        }

        if (list.LoadMessage is not null)
        {
            return $"{copied} The full list could not be loaded.";
        }

        return list.SkippedMessage is null ? copied : $"{copied} {list.SkippedMessage}";
    }

    private void Copy(string text, string done)
    {
        CopyMessage = _clipboard.TrySetText(text) ? done : "Couldn't reach the clipboard. Try again.";
        _copyMessageTimer?.Dispose();
        // Disposing does not call back a clear already posted: a held clipboard keeps the UI thread here long enough for one.
        var copy = ++_copies;
        _copyMessageTimer = _time.CreateTimer(_ => _ui.Post(() =>
        {
            if (copy == _copies)
            {
                CopyMessage = null;
            }
        }), null, CopyMessageLifetime, Timeout.InfiniteTimeSpan);
    }
}
