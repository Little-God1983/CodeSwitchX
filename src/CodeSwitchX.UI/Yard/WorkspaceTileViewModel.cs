using System.Collections.ObjectModel;
using System.Diagnostics;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Paths;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Hosting;
using CodeSwitchX.Hosting.VsCode;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeSwitchX.UI.Yard;

public sealed partial class WorkspaceTileViewModel : ObservableObject
{
    /// <summary>The tile left the Yard; a git pass that started before still holds it.</summary>
    internal volatile bool Removed;

    /// <summary>
    /// On a tile VS Code keeps no tab list for, stale chats fall off after this long; they come back as soon as the
    /// session shows activity again.
    /// </summary>
    public static readonly TimeSpan StaleRowLifetime = TimeSpan.FromMinutes(30);

    /// <summary>
    /// How long after a chat's end VS Code must have written its tabs for a tab still in them to be open: as a tab closes,
    /// VS Code may write a list that still has it (seen on screen, a third of a second after). One written well after is
    /// VS Code's own, after a Reload Window ended every chat and brought their tabs back.
    /// </summary>
    internal static readonly TimeSpan ListedAfterEnd = TimeSpan.FromSeconds(5);

    /// <summary>An ended chat that shows no more is forgotten after this long: longer than a closed chat is ever kept.</summary>
    internal static readonly TimeSpan ForgetEndedAfter = TimeSpan.FromHours(1);

    /// <summary>When the workspace's VS Code was last seen to run (UI thread); null while it does not.</summary>
    private DateTimeOffset? _runningSince;

    /// <summary>Every chat the engine put on this tile, shown or not: what shows changes with the tabs, the settings and the time.</summary>
    private readonly Dictionary<string, SessionSnapshot> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The chat tabs of the workspace's VS Code window (#164); null when VS Code keeps no list for it.</summary>
    private OpenChatTabs? _tabs;

    /// <summary>What is on disk of the chats of tabs the app knows no chat of; one that is missing has nothing there yet.</summary>
    private IReadOnlyDictionary<string, TabConversation> _tabActivity = new Dictionary<string, TabConversation>();

    /// <summary>
    /// The chats whose Claude Code runs in a VS Code tab right now, with whether the tab waits on the user: a tab the app
    /// knows no chat of is idle or waiting then, not ended.
    /// </summary>
    private IReadOnlyDictionary<string, bool> _runningTabs = new Dictionary<string, bool>();

    private PricingTable? _pricing;

    private readonly YardViewModel _owner;

    [ObservableProperty] private HostState _hostState = HostState.NotStarted;
    [ObservableProperty] private bool _needsAttention;
    [ObservableProperty] private bool _hasInferredChats;

    /// <summary>The tile's git lines: one per repository its folders are in, the root folder's first; see <see cref="GitLine"/>.</summary>
    [ObservableProperty] private IReadOnlyList<GitLine> _gitLines = [GitLine.Unknown];

    /// <summary>The installed stable builds under the chats (#452): one row per app the lines' scripts install, in the order of the lines.</summary>
    [ObservableProperty] private IReadOnlyList<StableBuildRow> _stableRows = [];

    /// <summary>The ComfyUI packs under the chats (#481): one row per pack of the lines that the Comfy registry knows, in the order of the lines.</summary>
    [ObservableProperty] private IReadOnlyList<ComfyRegistryRow> _registryRows = [];

    /// <summary>
    /// The rows follow the lines. A checkout and its worktree install one app: one row. The rows carry the app's name only where there are
    /// several. The same rows again keep the list, so a tooltip the user has open stays. A row's buttons (#454) take the state of its
    /// repository's menu entry: the greying follows the round, with no git read of its own.
    /// </summary>
    partial void OnGitLinesChanged(IReadOnlyList<GitLine> value)
    {
        var lines = value.Where(l => l is { Stable: not null, StableBuild.MarkerPath: not null }).DistinctBy(l => PathNormalizer.Normalize(l.StableBuild!.MarkerPath!)).ToList();
        // The entries read GitLines, which holds the new value here already. Made once per round, and only for a tile with rows.
        IReadOnlyList<StableBuildEntry> entries = lines.Count > 0 ? StableBuildEntries() : [];
        List<StableBuildRow> rows = [.. lines.Select(l =>
        {
            var name = lines.Count > 1 ? StableBuildEntry.NameOf(l) : null;
            var entry = EntryOf(entries, l.StableBuild!.RepoPath);
            return new StableBuildRow(StableBuildRow.TitleOf(l.Stable!, name), l.Stable!, entry is null ? null : StableBuildButtons.Of(entry, StableBuildButtons.RunEntryOf(entries, entry)), StableBuildRow.LeadOf(l.Stable!, name));
        })];
        if (!StableRows.SequenceEqual(rows))
        {
            StableRows = rows;
        }

        var registryRows = ComfyRegistryRow.Of(value);
        if (!RegistryRows.SequenceEqual(registryRows))
        {
            RegistryRows = registryRows;
        }
    }

    public WorkspaceTileViewModel(Workspace workspace, YardViewModel owner)
    {
        Workspace = workspace;
        _owner = owner;
    }

    public Workspace Workspace { get; }
    public Guid Id => Workspace.Id;
    public string Name => Workspace.Name;

    /// <summary>The workspace's number, in the tile's upper left corner: what the user says and presses for it.</summary>
    public int Number => Workspace.Number;
    public string AccentColor => Workspace.AccentColor;
    public string RootPath => Workspace.RootPath;
    public ObservableCollection<ChatRowViewModel> Chats { get; } = [];

    /// <summary>The rows the tile draws (#295): the first <see cref="YardViewModel.MaxChats"/> of <see cref="Chats"/>.</summary>
    public ObservableCollection<ChatRowViewModel> ShownChats { get; } = [];

    /// <summary>How many chats do not fit on the tile: its "+N more" line, none when 0.</summary>
    [ObservableProperty]
    private int _moreChats;

    /// <summary>A chat of the window works (#182): Raven's chat list marks the window's chat with it. Summed up in <see cref="Recompute"/>.</summary>
    [ObservableProperty]
    private bool _isWorking;

    /// <summary>
    /// When a chat of the window last did something (#276), null while none was seen: what puts the tile in its group of
    /// the Yard. It only moves on: a chat the tile forgets (ended an hour ago) leaves it as it was.
    /// </summary>
    [ObservableProperty]
    private DateTimeOffset? _lastUsedAt;

    /// <summary>A chat of the window did something at <paramref name="at"/>; an earlier time than the one known changes nothing.</summary>
    public void SawUse(DateTimeOffset at)
    {
        if (LastUsedAt is not { } known || at > known)
        {
            LastUsedAt = at;
        }
    }

    /// <summary>
    /// Shows a git round's lines. The same lines again change nothing: a new list would rebuild every line on the tile each
    /// round, and close the tooltip the user has open.
    /// </summary>
    public void ShowGit(IReadOnlyList<GitLine> lines)
    {
        if (!GitLines.SequenceEqual(lines))
        {
            GitLines = lines;
        }
    }

    private long _gitReadsStarted;
    private long _gitReadShown;

    /// <summary>For each folder shown, the read whose look at it the line is from (#431); a line carried over keeps the number of the look it came from. UI thread.</summary>
    private readonly Dictionary<string, long> _gitReadOfFolder = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A read of this tile's git starts (#425): its number, for <see cref="ShowGit(IReadOnlyList{GitLine}, long, IReadOnlyList{bool})"/>. Any thread.</summary>
    internal long StartGitRead() => Interlocked.Increment(ref _gitReadsStarted);

    /// <summary>
    /// Shows the lines of the read <paramref name="read"/>, unless one that started later is shown already (#425): a menu's read of one
    /// tile runs beside the 30 s round, and the round's older lines must not put back what the menu's read found. A line the later read
    /// only carried over (its folder could not be looked at) is no newer than the earlier read's look, which then takes its place (#431).
    /// UI thread.
    /// </summary>
    /// <param name="looked">For each line, whether this read looked at its folder; false for a line carried over. Null: all of them.</param>
    /// <returns>For each line, whether it is on screen now from this read; null when none is, and nothing changed.</returns>
    internal bool[]? ShowGit(IReadOnlyList<GitLine> lines, long read, IReadOnlyList<bool>? looked = null)
    {
        var applied = new bool[lines.Count];
        var newer = read >= _gitReadShown;
        // The shown line of each folder, by its key, worked out once.
        var shownAt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < GitLines.Count; i++)
        {
            if (GitLines[i].Path is { } p)
            {
                shownAt.TryAdd(YardGitJobs.Key(p), i);
            }
        }

        // A newer read: its own lines, in its order, where a line it only carried over gives way to what is shown for that folder, which is
        // at least as new (an earlier read may have looked since this one started). An older read: only its looks at folders no later read
        // looked at take their place (#431).
        // A newer read that carried over a line no longer shown holds a folder list from before the one on screen, which an earlier read
        // found by looking (a folder left the workspace file, another came): only its own looks count, as an older read's do (#431).
        if (newer && looked is not null && lines.Where((l, i) => !looked[i] && (l.Path is not { } p || !shownAt.ContainsKey(YardGitJobs.Key(p)))).Any())
        {
            newer = false;
        }

        var next = newer ? new List<GitLine>(lines) : [.. GitLines];
        for (var i = 0; i < lines.Count; i++)
        {
            var key = lines[i].Path is { } path ? YardGitJobs.Key(path) : null;
            var shown = key is not null && shownAt.TryGetValue(key, out var at) ? at : -1;
            var didLook = looked is null || looked[i];
            if (newer)
            {
                if (!didLook && shown >= 0)
                {
                    next[i] = GitLines[shown];
                    continue;
                }

                applied[i] = true;
                if (key is not null && didLook)
                {
                    _gitReadOfFolder[key] = read;
                }
            }
            else if (didLook && shown >= 0 && _gitReadOfFolder.GetValueOrDefault(key!) < read)
            {
                next[shown] = lines[i];
                _gitReadOfFolder[key!] = read;
                applied[i] = true;
            }
        }

        if (newer)
        {
            _gitReadShown = read;
        }

        if (!applied.Any(a => a))
        {
            // Nothing of this read is shown; a newer one that carried every line over leaves the lines as they are.
            return null;
        }

        // Only the folders shown: one that comes back starts afresh.
        var shownFolders = next.Select(l => l.Path).OfType<string>().Select(YardGitJobs.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _gitReadOfFolder.Keys.Where(k => !shownFolders.Contains(k)).ToList())
        {
            _gitReadOfFolder.Remove(gone);
        }

        ShowGit(next);
        return applied;
    }

    /// <summary>Where a chat is in its turn (#287); a chat with neither has no turn running and none unseen.</summary>
    private enum Turn
    {
        /// <summary>From working, through any wait for the user, until a hook tells the turn's end.</summary>
        Running,

        /// <summary>The turn ended while the Cab did not show the workspace: the user has not seen it.</summary>
        Finished,
    }

    /// <summary>
    /// Each chat's turn (#287). A finished one is taken off by the chat's next turn, its end or its leaving the tile;
    /// opening the workspace takes every finished one. Not stored: after a restart no tile is finished.
    /// </summary>
    private readonly Dictionary<string, Turn> _turns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A chat of the window finished a turn the user has not seen (#287): the tile shimmers. With a chat that asks and one
    /// that works, the window shows all three at once: each chat adds its own sign.
    /// </summary>
    [ObservableProperty]
    private bool _isFinished;

    /// <summary>The project view shows the chat (#516): what finished in it is seen.</summary>
    public void Seen(string sessionId)
    {
        if (_turns.TryGetValue(sessionId, out var turn) && turn == Turn.Finished)
        {
            _turns.Remove(sessionId);
            Recompute();
        }
    }

    /// <summary>The Cab shows the workspace (#287): what finished there is seen.</summary>
    public void Seen()
    {
        foreach (var id in _turns.Where(t => t.Value == Turn.Finished).Select(t => t.Key).ToList())
        {
            _turns.Remove(id);
        }

        Recompute();
    }

    /// <summary>A chat works, and not only on the app's own ping (#386): what puts the tile in Now &amp; today before its use is known.</summary>
    internal bool IsInUse => Chats.Any(c => Works(c) && !c.WorksOnPing);

    /// <summary>A chat that works, on whatever: it marks its project's number in Raven's panel (#182).</summary>
    private static bool Works(ChatRowViewModel chat) => chat.State == SessionState.Working;

    /// <summary>
    /// Takes the chat's latest state and shows what the tile shows then (<see cref="Arrange"/>). A chat that runs again
    /// after it was closed on purpose is forgotten no more.
    /// </summary>
    public void Upsert(SessionSnapshot snapshot, PricingTable pricing)
    {
        _pricing = pricing;
        if (!_sessions.TryGetValue(snapshot.SessionId, out var known) || snapshot.Version >= known.Version)
        {
            TrackTurn(snapshot);
            _sessions[snapshot.SessionId] = snapshot;
        }

        // The engine stamps a chat's use (a prompt, a tool, an ask) from its own events and stores it, so a restored chat
        // tells the same use as the stored read at startup (#278).
        if (snapshot.LastUseAt is { } used)
        {
            SawUse(used);
        }

        Chats.FirstOrDefault(c => Same(c.SessionId, snapshot.SessionId))?.Update(snapshot, pricing);
        Arrange(_owner.Now);
    }

    /// <summary>
    /// A chat whose turn ends finished it (#287), unseen unless the Cab shows the workspace. A turn runs from the chat's
    /// working through any wait for the user to idle: a permission denied, then Stop, ends it waiting. A chat that waits
    /// having held a conversation is in a turn too (one restored waiting); one that waits without (a window loading) is
    /// not. Only a hook tells the end: an idle that inference told (a quiet chat restored at startup) ends the turn
    /// unfinished, for a later hook that finds it idle may be a window's SessionStart as well as a Stop. A finished turn
    /// stays unseen through going stale and through the chat's end (a Reload Window brings its tab back); a turn still
    /// running when the chat ends or crashes has nothing finished to see.
    /// </summary>
    private void TrackTurn(SessionSnapshot now)
    {
        var id = now.SessionId;
        var running = _turns.TryGetValue(id, out var turn) && turn == Turn.Running;
        switch (now.State)
        {
            // The app's own ping, which keeps the chat's cache warm (#386), is no turn of the user's: what the tile showed stays.
            case SessionState.Working or SessionState.Idle when now.KeepAliveTurn:
                break;
            case SessionState.Working:
            case SessionState.Waiting when now.HeldConversation:
                _turns[id] = Turn.Running;
                break;
            case SessionState.Idle when running && now.HookSeen && !_owner.IsLookedAt(Id, id):
                _turns[id] = Turn.Finished;
                break;
            case SessionState.Idle or SessionState.Ended or SessionState.Errored when !running:
            case SessionState.Stale:
                break;
            default:
                _turns.Remove(id);
                break;
        }
    }

    /// <summary>The chat is another tile's now, or no tile's: this one knows it no more.</summary>
    public void Remove(string sessionId)
    {
        _turns.Remove(sessionId);
        // Its row goes with it: one kept for a tab of it here would show the chat's last state for good.
        var row = Chats.FirstOrDefault(c => Same(c.SessionId, sessionId));
        if (_sessions.Remove(sessionId) | (row is not null && Chats.Remove(row)))
        {
            Arrange(_owner.Now);
        }
    }

    /// <summary>Whether the engine put this chat on this tile.</summary>
    public bool Knows(string sessionId) => _sessions.ContainsKey(sessionId);

    /// <summary>Whether the tile shows the chat, be it for a tab alone.</summary>
    internal bool HasRowOf(string sessionId) => Chats.Any(c => Same(c.SessionId, sessionId));

    /// <summary>The chats that are on the Yard, on any tile (#548): those with a row, and those VS Code has a tab of, though the tile hides it.</summary>
    internal IReadOnlyList<string> ListedOnYard => _owner is null ? Listed : _owner.ListedChats;

    /// <summary>Those of this tile. A tab the user closed is still in VS Code's list for a while (<see cref="InTab"/>), and is none.</summary>
    internal IReadOnlyList<string> Listed => [.. Chats.Select(c => c.SessionId), .. (_tabs?.Tabs ?? []).Select(t => t.SessionId)
        .Where(id => !_owner.ClosedOnPurpose(id) && (!_sessions.TryGetValue(id, out var session) || InTab(session)))];

    /// <summary>
    /// The chat tabs VS Code lists for the workspace, null when it keeps no list; with when the chats of tabs the app
    /// knows no chat of were last written in.
    /// </summary>
    /// <param name="running">The chats whose Claude Code runs in a VS Code tab right now, with whether the tab waits on the user.</param>
    public void ShowTabs(OpenChatTabs? tabs, IReadOnlyDictionary<string, TabConversation> lastActivity, IReadOnlyDictionary<string, bool>? running = null)
    {
        _tabs = tabs;
        _tabActivity = lastActivity;
        _runningTabs = running ?? new Dictionary<string, bool>();
        Arrange(_owner.Now);
    }

    public void Tick(DateTimeOffset now)
    {
        Arrange(now);
        foreach (var row in Chats)
        {
            row.Tick(now);
        }
    }

    /// <summary>
    /// Makes the rows what the tile shows now (#164): the chat tabs open in the workspace's VS Code window, and the chats
    /// that run. The latest turn leads (#295), unless the pointer holds the order: then rows keep their place, and a new
    /// one goes last.
    /// </summary>
    private void Arrange(DateTimeOffset now)
    {
        _hosted = _owner.HostedOf(Id);
        // One whose tab is still listed is kept: forgotten, its tab would bring it back as a tab nothing is known of,
        // the idle time that hides it with it.
        foreach (var ended in _sessions.Values.Where(s => !SessionStateMachine.IsLive(s.State) && now - s.StateSince >= ForgetEndedAfter
                     && TabOf(s.SessionId) is null && !Shows(s, now)).ToList())
        {
            _sessions.Remove(ended.SessionId);
        }

        var shown = _sessions.Values.Where(s => Shows(s, now)).Select(s => s.SessionId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tabsAlone = (_tabs?.Tabs ?? []).Where(t => !_sessions.ContainsKey(t.SessionId) && !_owner.ClosedOnPurpose(t.SessionId)
            && !_owner.OnAnotherTile(this, t.SessionId) && !IdleTooLong(t, now) && !_owner.IsHosted(t.SessionId)).ToList();
        var hostedAlone = _hosted.Where(c => !_sessions.ContainsKey(c.Id)).ToList();
        foreach (var row in Chats.Where(c => !shown.Contains(c.SessionId) && !tabsAlone.Exists(t => Same(t.SessionId, c.SessionId))
                     && !hostedAlone.Exists(h => Same(h.Id, c.SessionId))).ToList())
        {
            Chats.Remove(row);
        }

        foreach (var id in shown)
        {
            var session = _sessions[id];
            var row = Chats.FirstOrDefault(c => Same(c.SessionId, id));
            if (row is null)
            {
                row = NewRow(id);
                row.Update(session, _pricing!);
                Chats.Add(row);
            }

            // Ended with its tab open: the tab does not run. One that crashed keeps its red dot.
            // A closed chat kept a while (Keep a closed chat) holds no tab: the one still listed was closed.
            var inTab = InTab(session);
            row.ShowTab(inTab ? TabOf(id) : null, notRunning: session.State == SessionState.Ended && inTab && HostedChatOf(id) is null);
        }

        foreach (var tab in tabsAlone)
        {
            var row = Chats.FirstOrDefault(c => Same(c.SessionId, tab.SessionId));
            if (row is null)
            {
                Chats.Add(row = NewRow(tab.SessionId));
            }

            var runs = _runningTabs.TryGetValue(tab.SessionId, out var waits);
            row.ShowTab(tab, notRunning: !runs, _tabActivity.GetValueOrDefault(tab.SessionId), _tabs!.WrittenAt, waits);
        }

        foreach (var chat in hostedAlone)
        {
            var row = Chats.FirstOrDefault(c => Same(c.SessionId, chat.Id));
            if (row is null)
            {
                Chats.Add(row = NewRow(chat.Id));
            }

            // One nothing was said in yet counts from when it was opened, so it stands first.
            row.ShowTab(TabOf(chat.Id), notRunning: false, _tabActivity.GetValueOrDefault(chat.Id) ?? new TabConversation(chat.AddedAt, Title: null),
                waits: chat.Status is { State: HostedState.Waiting });
        }

        foreach (var row in Chats)
        {
            row.IsHosted = HostedChatOf(row.SessionId) is not null;
        }

        if (!_owner.OrderHeld)
        {
            Order();
        }

        ShowRows();
        Recompute();
    }

    /// <summary>The latest turn first; rows of the same time keep their places. One that came to CodeSwitchX after its last turn counts from then (#548): the user has just gone on with it.</summary>
    private void Order()
    {
        var ordered = Chats.OrderByDescending(c => HostedChatOf(c.SessionId) is { } here && here.AddedAt > c.LastTurnAt ? here.AddedAt : c.LastTurnAt).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            var current = Chats.IndexOf(ordered[i]);
            if (current != i)
            {
                Chats.Move(current, i);
            }
        }
    }

    /// <summary>
    /// Makes <see cref="ShownChats"/> the first rows that fit, moving rather than rebuilding: this runs each second, and a
    /// row drawn anew would close the tooltip the user has open.
    /// </summary>
    private void ShowRows()
    {
        var shown = Chats.Take(_owner.MaxChats).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            var current = ShownChats.IndexOf(shown[i]);
            if (current < 0)
            {
                ShownChats.Insert(i, shown[i]);
            }
            else if (current != i)
            {
                ShownChats.Move(current, i);
            }
        }

        while (ShownChats.Count > shown.Count)
        {
            ShownChats.RemoveAt(ShownChats.Count - 1);
        }

        MoreChats = Chats.Count - shown.Count;
    }

    private ChatRowViewModel NewRow(string sessionId) =>
        new(sessionId, id => _owner.RequestOpenChat(Id, id), _owner.RowMenu)
        {
            VoiceLabel = _owner.VoiceLabelOf(sessionId),
            LastTurnTip = _owner.LastTurnTipOf(sessionId),
        };

    /// <summary>
    /// Whether the chat has a row. A chat with a tab in the workspace's VS Code window has one, whatever it said so far. One
    /// without shows while it runs (its tab is not written down yet, or it runs outside a tab), and after that for as long
    /// as the user keeps closed chats. A session that is no chat (<see cref="SessionSnapshot.ShowsAsChat"/>) and has no tab
    /// gets none: Claude Code opens and closes such a session each time a VS Code window loads. A chat idle longer than
    /// the user set is hidden, tab or not. One that runs in CodeSwitchX (#530) has its row until the user closes it, idle or not: no other list has it.
    /// </summary>
    private bool Shows(SessionSnapshot session, DateTimeOffset now)
    {
        if (HostedChatOf(session.SessionId) is not null)
        {
            return true;
        }

        if (session.State is not (SessionState.Working or SessionState.Waiting) && _owner.HideIdleAfter is { } idle && now - session.LastEventAt >= idle)
        {
            return false;
        }

        if (InTab(session))
        {
            return true;
        }

        if (!session.ShowsAsChat)
        {
            return false;
        }

        // Without a tab it runs elsewhere (VS Code's side bar, a terminal) or its tab is not written down yet: shown while
        // it reports, and as long as before once it went stale. Ended, it is closed.
        return SessionStateMachine.IsLive(session.State)
            ? session.State != SessionState.Stale || now - session.StateSince < StaleRowLifetime
            : now - session.StateSince < _owner.KeepClosed;
    }

    /// <summary>
    /// Whether the chat's tab is open. While VS Code runs, its list says nothing of tabs closed since: VS Code writes it when
    /// idle, which a window hidden in the Cab never is (seen on screen: minutes later a closed tab was still listed). So a
    /// chat that ended while VS Code ran had its tab closed, unless VS Code wrote it down again well after (a Reload Window
    /// ends every chat and brings their tabs back); one that ended before VS Code was seen to run is a tab it brought
    /// back. A VS Code that does not run wrote its list as it closed, and comes back with those tabs. A
    /// chat whose Claude Code went without saying it ends (it crashed) left its tab open: closing a tab is said.
    /// </summary>
    private bool InTab(SessionSnapshot session) =>
        HostedChatOf(session.SessionId) is not null
        || (_tabs is { } tabs && TabOf(session.SessionId) is not null
        && (session.State != SessionState.Ended || HostState != HostState.Running || session.StateSince < _runningSince
            || tabs.WrittenAt >= session.StateSince + ListedAfterEnd));

    /// <summary>
    /// VS Code started or stopped: what its list means changes with it (<see cref="InTab"/>). Seen to run since now: a chat
    /// that ended before is a tab VS Code brought back.
    /// </summary>
    partial void OnHostStateChanged(HostState oldValue, HostState newValue)
    {
        _runningSince = newValue == HostState.Running ? _owner.Now : null;
        if (newValue == HostState.Running)
        {
            Arrange(_owner.Now);
        }
        else
        {
            // Closed, VS Code wrote the tabs it comes back with: read before the tile changes, or a tab closed earlier,
            // still in the list read before, would show again for a moment. A window that ran and stopped writes it as it
            // goes, so that one is read again a moment later (#248); not one that starts again.
            _owner.RefreshTabsSoon(closed: oldValue == HostState.Running && newValue == HostState.Stopped);
        }
    }

    /// <summary>The chat's tab in VS Code, or for one that runs in CodeSwitchX its place there, which has no title.</summary>
    private OpenChatTab? TabOf(string sessionId) =>
        HostedChatOf(sessionId) is { } hosted ? new OpenChatTab(hosted.Id, Title: null) : _tabs?.Tabs.FirstOrDefault(t => Same(t.SessionId, sessionId));

    /// <summary>The workspace's chats that run in CodeSwitchX (#530), as of the last <see cref="Arrange"/>.</summary>
    private IReadOnlyList<HostedChat> _hosted = [];

    private HostedChat? HostedChatOf(string sessionId) => _hosted.FirstOrDefault(c => Same(c.Id, sessionId));

    private bool IdleTooLong(OpenChatTab tab, DateTimeOffset now) =>
        _owner.HideIdleAfter is { } idle && _tabActivity.TryGetValue(tab.SessionId, out var last) && now - last.WrittenAt >= idle;

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Recompute()
    {
        NeedsAttention = Chats.Any(c => c.NeedsUser);
        HasInferredChats = Chats.Any(c => c.Inferred && c.IsLive);
        IsWorking = Chats.Any(Works);
        IsFinished = _turns.ContainsValue(Turn.Finished);
    }

    [RelayCommand]
    private void Open() => _owner.RequestOpen(Id);

    /// <summary>"Opens in" on the tile's menu (#520): the first entry names where Settings send it.</summary>
    public string AsInSettingsHeader => $"As in Settings ({ProjectPlaceChoice.LabelOf(_owner.PlaceInSettings)})";

    public bool OpensAsInSettings => _owner.OwnPlaceOf(Id) is null;

    public bool OpensInVsCode => _owner.OwnPlaceOf(Id) == ProjectPlace.VsCode;

    public bool OpensInCodeSwitchX => _owner.OwnPlaceOf(Id) == ProjectPlace.CodeSwitchX;

    [RelayCommand]
    private void OpenIn(ProjectPlace? place)
    {
        _owner.ChoosePlace(Id, place);
        PlacesChanged(); // a click turns the entry's tick over by itself: the place that held already gets it back
    }

    /// <summary>Where projects open changed, for this one or for all: its menu follows.</summary>
    internal void PlacesChanged()
    {
        OnPropertyChanged(nameof(AsInSettingsHeader));
        OnPropertyChanged(nameof(OpensAsInSettings));
        OnPropertyChanged(nameof(OpensInVsCode));
        OnPropertyChanged(nameof(OpensInCodeSwitchX));
    }

    /// <summary>
    /// The tile's menu opens (#425): its Build / Run entries as of now, and its git is read again at once where it has a repository, since
    /// the lines the precheck reads can be a round old, and scripts added since, or a tile registered a moment ago, have no entries yet
    /// (#431). One git status of this tile, off the UI thread, joined by a read under way. The menu follows <see cref="GitLines"/> while it
    /// is open.
    /// </summary>
    /// <returns>The entries, and whether git may be read for the menu, which then follows it.</returns>
    public (IReadOnlyList<StableBuildEntry> Entries, bool Reads) OpenBuildMenu()
    {
        var entries = StableBuildEntries();
        // A tile with entries, or not read yet (the unknown line, which may well be a repository), is read at once (#431).
        if (entries.Count > 0 || GitLines.Any(l => ReferenceEquals(l, GitLine.Unknown)))
        {
            _owner.RefreshGitOf(this);
            return (entries, true);
        }

        // A repository without entries is read only where the scripts are there now, added a moment ago (#431): a look for the two files
        // at the top of each checkout, off the UI thread (a share gone offline blocks a look for about 20 s), one at a time, not git for
        // every folder of every right-click.
        var folders = GitLines.Where(l => l.IsRepository).Select(l => l.Path).OfType<string>().ToList();
        if (folders.Count == 0)
        {
            return (entries, false);
        }

        if (ScriptLook is not { IsCompleted: false })
        {
            ScriptLook = Task.Run(() =>
            {
                if (!Removed && folders.Any(f => StableBuildRepo.Find(GitInspector.TopOf(f) ?? f) is not null))
                {
                    _owner.Post(() =>
                    {
                        if (!Removed)
                        {
                            _owner.RefreshGitOf(this);
                        }
                    });
                }
            });
        }

        return (entries, true);
    }

    /// <summary>The look for scripts a menu started on a repository without entries (#431), while it runs or since it ended. UI thread.</summary>
    internal Task? ScriptLook { get; private set; }

    /// <summary>The read of this tile's git a menu started, while it runs: a menu opened again, or Build pressed, waits for it (#425). UI thread.</summary>
    internal Task<IReadOnlyList<GitLine>?>? MenuGitRead { get; set; }

    /// <summary>A read of git as it is now was asked for while <see cref="MenuGitRead"/> ran, which may have run git before (#433): one follows it. UI thread.</summary>
    internal bool GitReadAgain { get; set; }

    /// <summary>
    /// The Build new version / Run entries for the menu that opens now (#423): one per repository with the stable-build
    /// scripts, in the order of the lines. Made afresh each time, so a shortcut the last build wrote counts at once. One Run per
    /// shortcut (#425): a checkout and a worktree of the same app build apart, but start the one app that is installed.
    /// </summary>
    public IReadOnlyList<StableBuildEntry> StableBuildEntries()
    {
        var lines = GitLines.Where(l => l.StableBuild is not null).DistinctBy(l => PathNormalizer.Normalize(l.StableBuild!.RepoPath)).ToList();
        var shortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // file names, as Windows compares them
        var named = lines.Select(l => l.StableBuild!.ShortcutName).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 ? StableBuildRun.Named : StableBuildRun.Plain;
        return [.. lines.Select(l => new StableBuildEntry(l, named: lines.Count > 1, run: shortcuts.Add(l.StableBuild!.ShortcutName) ? named : StableBuildRun.None,
            _owner.StableBuilds, _owner.Dialogs, _owner.FreshLineAsync))];
    }

    /// <summary>
    /// A stable row's Build button (#454): does what the menu's Build entry does, with the entry made at the press, so the lines as they
    /// are now decide, not the round the row was made in.
    /// </summary>
    [RelayCommand]
    private async Task BuildStableAsync(StableBuildRow? row)
    {
        if (row?.Buttons is not { } buttons)
        {
            return;
        }

        if (EntryOf(StableBuildEntries(), buttons.RepoPath) is not { } entry)
        {
            _owner.Dialogs.Tell($"Not building {buttons.Name}: its build scripts are not there any more.");
            return;
        }

        if (entry.BuildBlock is { } block)
        {
            _owner.Dialogs.Tell($"Not building {entry.Name}: {block}.");
            return;
        }

        await entry.BuildCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    /// <summary>A registry row's pill (#481): opens the pack's page on the Comfy registry.</summary>
    [RelayCommand]
    private void OpenRegistry(ComfyRegistryRow? row)
    {
        if (row is not null && !_owner.Start(new ProcessStartInfo(row.Url)))
        {
            _owner.Dialogs.Tell($"Could not open {row.Url}.");
        }
    }

    /// <summary>A stable row's Run button (#454): the menu's Run entry, made at the press.</summary>
    [RelayCommand]
    private async Task RunStableAsync(StableBuildRow? row)
    {
        if (row?.Buttons is not { } buttons)
        {
            return;
        }

        var entries = StableBuildEntries();
        if (EntryOf(entries, buttons.RepoPath) is not { } own)
        {
            _owner.Dialogs.Tell($"Not starting {buttons.Name}: its build scripts are not there any more.");
            return;
        }

        // The Run of the row's app may be another line's entry: the one the row showed.
        var entry = StableBuildButtons.RunEntryOf(entries, own);
        if (!entry.CanRun)
        {
            _owner.Dialogs.Tell($"Not starting {entry.Name}: no stable build yet.");
            return;
        }

        await entry.RunCommand.ExecuteAsync(null).ConfigureAwait(true);
    }

    /// <summary>The entry of the repository at <paramref name="repoPath"/>; null when the entries have none (#454).</summary>
    private static StableBuildEntry? EntryOf(IReadOnlyList<StableBuildEntry> entries, string repoPath)
    {
        var key = PathNormalizer.Normalize(repoPath);
        return entries.FirstOrDefault(e => PathNormalizer.Normalize(e.RepoPath) == key);
    }

    [RelayCommand]
    private void RevealInExplorer() => TryStart("explorer.exe", $"\"{RootPath}\"");

    [RelayCommand]
    private void OpenTerminal()
    {
        if (!TryStart("wt.exe", $"-d \"{RootPath}\""))
        {
            TryStart("cmd.exe", $"/K cd /d \"{RootPath}\"");
        }
    }

    [RelayCommand]
    private Task UnregisterAsync() => _owner.UnregisterAsync(Id);

    private static bool TryStart(string file, string arguments) => ShellStart.TryStart(new ProcessStartInfo(file, arguments));
}
