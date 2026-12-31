using CodeSwitchX.Chats;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Hosting;
using CodeSwitchX.Hosting.Win32;
using CodeSwitchX.Ingest.Hooks;
using CodeSwitchX.UI.Cab;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Telemetry;
using CodeSwitchX.UI.Yard;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Shell;

/// <summary>
/// Owns the Yard/Cab/Project/Settings mode switch and drives the HostManager for the active workspace. It is also the window
/// Raven's actions act on (<see cref="IRavenShell"/>).
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IRavenShell
{
    private readonly HostManager _host;
    private readonly ChatSettings _chats;
    private readonly IssueChats _issueChats;
    private readonly IVsCodeChats? _vsCode;
    private readonly IHostedChats? _hosted;
    private readonly LastVisits? _visits;
    private readonly ILogger<ShellViewModel> _logger;

    [ObservableProperty]
    private ShellMode _mode = ShellMode.Yard;

    [ObservableProperty]
    private Guid? _activeWorkspaceId;

    [ObservableProperty]
    private string? _statusMessage;

    private bool _shellMinimized;

    /// <summary>
    /// The shell is back from minimised and its window has not handed the foreground over yet: its restore may still be
    /// under way. Until that hand-over, or another raise with the foreground, a VS Code first shown by the Cab's place
    /// leaves the foreground alone (#464, <see cref="SetShellMinimized"/>).
    /// </summary>
    private bool _restoring;

    /// <summary>
    /// What a chat's question is taken and kept by (<see cref="TakesAsks"/>, <see cref="KeepsAsks"/>), kept for the hook
    /// threads that ask: the panel is open, and the workspace the Cab shows.
    /// </summary>
    private readonly Lock _askGate = new();
    private bool _ravenOpen;
    private Guid? _cabShowing;
    private string? _chatShowing;

    /// <summary>The workspaces with a Raven chat (#148): only their chats' questions are taken. Under <see cref="_askGate"/>.</summary>
    private HashSet<Guid> _tiled = [];

    /// <summary>Counts the opens; the status strip belongs to the latest one (see <see cref="ReportFor"/>).</summary>
    private int _openAttempt;

    /// <summary>Ends the showing of a chat (#115) the user has moved on from: another open, or back to the Yard.</summary>
    private CancellationTokenSource? _chatShow;

    public ShellViewModel(YardViewModel yard, CabViewModel cab, ProjectViewModel project, SettingsViewModel settings, PerformanceBarViewModel performanceBar,
        RavenPanelViewModel raven, ChatSettings chats, IssueChats issueChats, HostManager host, ILogger<ShellViewModel> logger, IVsCodeChats? vsCode = null,
        IHostedChats? hosted = null, LastVisits? visits = null)
    {
        _hosted = hosted;
        _visits = visits;
        _vsCode = vsCode;
        _chats = chats;
        _issueChats = issueChats;
        Yard = yard;
        Cab = cab;
        Project = project;
        Settings = settings;
        PerformanceBar = performanceBar;
        Raven = raven;
        _host = host;
        _logger = logger;
        Yard.OpenRequested += id => _ = OpenProjectAsync(id);
        Yard.OpenChatRequested += (id, chat) => _ = OpenProjectAsync(id, chat);
        Yard.TileRemoved += OnTileRemoved;
        Yard.HostStopped += OnHostStopped;
        Yard.TilesChanged += () =>
        {
            Raven.SetWorkspaces(Yard.Tiles);
            TrackTiles();
        };
        Yard.BeforeRemove = MayRemoveAsync;
        Cab.BackRequested += BackToYard;
        Cab.SwitchRequested += id => _ = OpenProjectAsync(id); // each where it opens (#520)
        Yard.PlaceChosen += (id, place) => Settings.SetPlaceOf(id, place);
        Project.BackRequested += BackToYard;
        Project.VsCodeRequested += (id, chat) => _ = EnterCabAsync(id, chat);
        Project.AnswerRequested += id =>
        {
            Raven.IsOpen = true;
            Raven.ShowCardOf(id);
        };
        Project.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ProjectViewModel.ChatId))
            {
                TellYardWhichChatShows();
            }
        };
    }

    /// <summary>The window title: the only place on screen that tells a stable build from a Debug build of the same version.</summary>
    public string Title { get; } = $"CodeSwitchX {AppVersion.Display}";

    public YardViewModel Yard { get; }
    public CabViewModel Cab { get; }
    public ProjectViewModel Project { get; }
    public SettingsViewModel Settings { get; }
    public PerformanceBarViewModel PerformanceBar { get; }
    public RavenPanelViewModel Raven { get; }

    /// <summary>Raven opens a workspace: the window comes forward, from behind other windows or minimised.</summary>
    public event Action? ForwardRequested;

    /// <summary>
    /// Opens Settings → Voice with its welcome line if the Raven panel is open, no engine is picked, and it never opened
    /// by itself: the first use of the panel. The window calls this once it shows, and the panel's unfolding does.
    /// </summary>
    public void OfferVoiceSetup()
    {
        if (!Raven.IsOpen || !Settings.NeedsVoiceSetup)
        {
            return;
        }

        Settings.RavenVoiceSetupShown = true;
        Settings.VoicePage.ShowWelcome = true;
        OpenSettingsAt(SettingsPage.Voice);
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        await Yard.InitializeAsync(ct);
        await PerformanceBar.InitializeAsync(ct);
        await Settings.LoadAsync(ct);
        await _issueChats.LoadAsync(ct); // before the window shows, and so before a brain is asked anything (#507)
        Settings.BudgetChanged += PerformanceBar.SetBudget;
        Settings.CloseRequested += CloseSettings;
        // The Yard's "Hooks not installed" banner follows the installer, so it goes when Install hooks is clicked.
        Yard.HooksInstalled = HooksReachUs(Settings.HookState);
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.HookState))
            {
                Yard.HooksInstalled = HooksReachUs(Settings.HookState);
            }
        };
        // The Yard owns its tile and font size and the settings store them. The window shows only after this method, so
        // the tiles are never drawn at the default size first.
        Yard.TileScale = Settings.TileScale;
        Yard.FontScale = Settings.FontScale;
        ShowYardPlaces();
        ShowYardRules();
        Yard.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(YardViewModel.TileScale))
            {
                Settings.TileScale = Yard.TileScale;
            }
            else if (e.PropertyName == nameof(YardViewModel.FontScale))
            {
                Settings.FontScale = Yard.FontScale;
            }
        };
        // The same for the Raven panel: it owns its open state and microphone choice, the settings store them. Only the
        // user's choice is stored, never a fallback to the default, so the choice comes back when its device does.
        Raven.IsOpen = Settings.RavenPanelOpen;
        TrackRavenOpen();
        Raven.PreferredMicrophone = Settings.RavenMicrophone;
        Raven.IsMuted = Settings.RavenMuted;
        Raven.SpeakNews = Settings.RavenSpeakNews;
        Raven.Reminds = Settings.RavenReminds;
        Raven.OffersToClose = Settings.RavenOffersToClose;
        (Raven.ShowsSign, Raven.PhoneAddress, Raven.PhoneNames) = (Settings.RavenShowsSign, Settings.RavenPhoneAddress, Settings.RavenPhoneNames);
        Raven.AskBeforeSending = Settings.RavenAskBeforeSending;
        Raven.StopsAsking += () => Settings.RavenAskBeforeSending = false;
        Raven.BargeIn = Settings.RavenBargeIn;
        Raven.FollowUpSeconds = Settings.RavenFollowUpSeconds;
        Raven.SetMutedWindows(Settings.RavenMutedWindows);
        Raven.MutedWindowsChanged += (_, _) => Settings.RavenMutedWindows = Raven.MutedWindows;
        ShowTraffic();
        // The mode is stored as the user chose it: a fall back to push to talk after a failure is not their choice.
        Raven.PreferredMicMode = Enum.TryParse<MicMode>(Settings.RavenMicMode, out var mode) && Enum.IsDefined(mode) ? mode : MicMode.PushToTalk;
        // Now that the tiles are in Raven's list, and Raven is as muted as the user left it: what it followed before the app was closed (#503).
        await Raven.RestoreFollowUpsAsync();
        Raven.ChatRequested += (_, line) => OpenNewsChat(line);
        // As the brain opens a workspace: the window comes forward, from behind VS Code or minimised. A click on a
        // project in Raven's list or on the strip comes here too (#311), and a click on 0 goes back to the Yard.
        Raven.CabRequested += (_, workspaceId) => _ = ((IRavenShell)this).OpenProjectAsync(workspaceId, null);
        Raven.YardRequested += (_, _) => BackToYard();
        Raven.AskingChatRequested += (workspace, chat) => _ = OpenProjectAsync(workspace, chat);
        _ = Raven.RefreshMicrophonesAsync(); // listed off the UI thread: a slow endpoint must not hold up the first frame
        if (Raven.Speakers is { } speakers)
        {
            // The output the same way: only the default picked in Settings is stored, never a trial on the panel.
            speakers.PreferredSpeaker = Settings.RavenSpeaker;
            speakers.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SpeakerChoice.PreferredSpeaker))
                {
                    Settings.RavenSpeaker = speakers.PreferredSpeaker;
                }
            };
            _ = speakers.RefreshAsync();
        }

        Raven.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RavenPanelViewModel.IsOpen))
            {
                Settings.RavenPanelOpen = Raven.IsOpen;
                TrackRavenOpen();
                Fold();
                OfferVoiceSetup();
            }
            else if (e.PropertyName == nameof(RavenPanelViewModel.PreferredMicrophone))
            {
                Settings.RavenMicrophone = Raven.PreferredMicrophone;
            }
            else if (e.PropertyName == nameof(RavenPanelViewModel.IsMuted))
            {
                Settings.RavenMuted = Raven.IsMuted;
            }
            else if (e.PropertyName == nameof(RavenPanelViewModel.PreferredMicMode))
            {
                Settings.RavenMicMode = Raven.PreferredMicMode.ToString();
            }
        };
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SettingsViewModel.RavenSpeakNews))
            {
                Raven.SpeakNews = Settings.RavenSpeakNews;
            }
            else if (e.PropertyName == nameof(SettingsViewModel.RavenReminds))
            {
                Raven.Reminds = Settings.RavenReminds;
            }
            else if (e.PropertyName is nameof(SettingsViewModel.RavenShowsSign) or nameof(SettingsViewModel.RavenPhoneAddress) or nameof(SettingsViewModel.RavenPhoneNames))
            {
                (Raven.ShowsSign, Raven.PhoneAddress, Raven.PhoneNames) = (Settings.RavenShowsSign, Settings.RavenPhoneAddress, Settings.RavenPhoneNames);
            }
            else if (e.PropertyName == nameof(SettingsViewModel.RavenOffersToClose))
            {
                Raven.OffersToClose = Settings.RavenOffersToClose;
            }
            else if (e.PropertyName == nameof(SettingsViewModel.RavenAskBeforeSending))
            {
                Raven.AskBeforeSending = Settings.RavenAskBeforeSending;
            }
            else if (e.PropertyName == nameof(SettingsViewModel.RavenBargeIn))
            {
                Raven.BargeIn = Settings.RavenBargeIn;
            }
            else if (e.PropertyName == nameof(SettingsViewModel.RavenFollowUpSeconds))
            {
                Raven.FollowUpSeconds = Settings.RavenFollowUpSeconds;
            }
            else if (e.PropertyName is nameof(SettingsViewModel.YardKeepClosedMinutes) or nameof(SettingsViewModel.YardHideIdleHours)
                or nameof(SettingsViewModel.YardMaxChats))
            {
                ShowYardRules();
            }
            else if (e.PropertyName is nameof(SettingsViewModel.YardOpenProjectsIn) or nameof(SettingsViewModel.YardProjectPlaces))
            {
                ShowYardPlaces();
            }
            else if (e.PropertyName == nameof(SettingsViewModel.RavenPauseSeconds))
            {
                ShowTraffic();
            }
        };
        if (Settings.StableBuilds is { } stableBuilds)
        {
            // Another folder for the stable builds (#478): the tiles look for the installed versions there at once, not a round later.
            stableBuilds.Changed += () => _ = Yard.RefreshGitAsync(CancellationToken.None);
        }

        // The chips show what a chat Raven starts runs with; Settings holds it, and Raven changes it there by voice.
        ShowChatDefaults();
        Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SettingsViewModel.RavenChatModel) or nameof(SettingsViewModel.RavenChatEffort)
                or nameof(SettingsViewModel.RavenModelAliases))
            {
                ShowChatDefaults();
            }
        };
        Raven.ScheduleWarmUp();
        await ComeBackAsync(ct);
        _ = AutoStartAsync();
    }

    /// <summary>A start soon after the app was closed, a rebuild say, goes on at the project and the chat that were on screen (#530).</summary>
    private async Task ComeBackAsync(CancellationToken ct)
    {
        if (_visits is null || await _visits.TakeAsync(ct) is not { } last)
        {
            return;
        }

        var now = _visits.Now;
        Project.Closed = (last.At, now);
        if (last.WorkspaceId is { } project && now - last.At <= LastVisits.ComesBackWithin)
        {
            ShowProject(project, last.Chat);
        }
    }

    /// <summary>The app ends, however it was closed: where the user was is kept for the next start.</summary>
    public Task LeaveAsync(CancellationToken ct) =>
        _visits?.KeepAsync(Mode == ShellMode.Project ? Project.Tile?.Id : null, Mode == ShellMode.Project ? Project.ChatId : null, ct) ?? Task.CompletedTask;

    private void ShowChatDefaults()
    {
        // What the next chat really starts with: a name the alias table no longer knows starts Claude Code's default.
        Raven.ChatModelChip = _chats.DefaultModelId is { } id ? ChatModels.DisplayName(id) : "Default model";
        Raven.ChatEffortChip = _chats.Defaults.Effort is { } effort ? $"{effort} effort" : "Default effort";
    }

    /// <summary>Installed, or Partial (every installed event reaches us); Outdated entries point elsewhere and reach nobody.</summary>
    private static bool HooksReachUs(HookInstallState state) => state is HookInstallState.Installed or HookInstallState.Partial;

    /// <summary>
    /// The Cab cannot show a workspace that is gone: its pip goes whichever workspace is active; when it is the active one,
    /// the strip's name, the pips and the jump target are cleared, an open of it still running reports nowhere, and the Yard is shown.
    /// </summary>
    private void OnTileRemoved(Guid workspaceId)
    {
        Settings.SetPlaceOf(workspaceId, null);
        Cab.RemovePip(workspaceId);
        if (ActiveWorkspaceId != workspaceId)
        {
            return;
        }

        _openAttempt++;
        ActiveWorkspaceId = null;
        StatusMessage = null;
        Cab.Clear();
        Project.Clear();
        if (ShowsProject)
        {
            LeaveCab();
        }
    }

    /// <summary>
    /// The VS Code the Cab shows was closed (its X button, File > Close Window): the Cab would stay empty, so the Yard is
    /// shown. A workspace that is not active, or an open that never got a window, leaves the Cab alone.
    /// </summary>
    private void OnHostStopped(Guid workspaceId)
    {
        if (Mode == ShellMode.Cab && ActiveWorkspaceId == workspaceId)
        {
            LeaveCab();
        }
    }

    /// <summary>"Start with CodeSwitchX": launch those workspaces now; their windows stay cloaked until a tile is opened.</summary>
    private async Task AutoStartAsync()
    {
        foreach (var tile in Yard.Tiles.Where(t => t.Workspace.AutoStart).ToList())
        {
            try
            {
                await _host.OpenAsync(tile.Workspace, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Auto-start of {Workspace} failed", tile.Name);
            }
        }
    }

    /// <summary>A project is on screen: its VS Code in the Cab, or the app's own view of it.</summary>
    public bool ShowsProject => Mode is ShellMode.Cab or ShellMode.Project;

    /// <summary>
    /// Opens the project where it opens, in its own place (#520) or as set for all (#516): the one way in from a tile, a chat row, a hotkey,
    /// Raven's numbers, the Cab's strip, a news line and by voice. A chat that runs in CodeSwitchX has no other place than the app's own view (#530).
    /// </summary>
    /// <param name="chat">A chat's session id, to open it at that chat; null for the project alone.</param>
    public Task OpenProjectAsync(Guid workspaceId, string? chat = null)
    {
        if (!OpensHere(workspaceId, chat))
        {
            return EnterCabAsync(workspaceId, chat);
        }

        ShowProject(workspaceId, chat);
        return Task.CompletedTask;
    }

    /// <summary>Shows the project in the app's own view. No VS Code is started for it, and one shown so far goes away.</summary>
    private void ShowProject(Guid workspaceId, string? chat)
    {
        if (Yard.FindTile(workspaceId) is not { } tile)
        {
            return;
        }

        _openAttempt++; // an open in the Cab still on its way reports nowhere
        LeaveChatShow();
        _host.HideAll();
        StatusMessage = null;
        Project.Show(tile, chat);
        Mode = ShellMode.Project; // before the workspace: the Cab is not to wait for its VS Code
        ActiveWorkspaceId = workspaceId;
        Raven.Shows(workspaceId); // the project opened is the one the user talks about
    }

    /// <summary>The chat in front of the user is seen, and no other of its project (#516).</summary>
    private void TellYardWhichChatShows()
    {
        var shows = !_shellMinimized && Mode == ShellMode.Project;
        var chat = shows ? Project.ChatId : null;
        Yard.ChatShows(shows ? Project.Tile?.Id : null, chat);
        bool changed;
        lock (_askGate)
        {
            changed = chat != _chatShowing;
            _chatShowing = chat;
        }

        if (changed)
        {
            AskRulesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand]
    public Task EnterCabAsync(Guid workspaceId) => EnterCabAsync(workspaceId, null);

    /// <param name="chat">A chat's session id, to bring its tab to the front in that VS Code too (#115); null for the workspace alone.</param>
    public async Task EnterCabAsync(Guid workspaceId, string? chat)
    {
        var tile = Yard.FindTile(workspaceId);
        if (tile is null)
        {
            return;
        }

        if (ActiveWorkspaceId != workspaceId)
        {
            // The strip names the new workspace from here on; the VS Code shown so far must not stay in the Cab while
            // the new one starts, or for good when it does not.
            _host.HideAll();
        }

        if (chat is not null && Project.RunsHere(chat))
        {
            chat = null; // it has no tab there, and must not get one
        }

        LeaveChatShow();
        var showing = chat is null ? null : _chatShow = new CancellationTokenSource();
        ActiveWorkspaceId = workspaceId;
        Raven.Shows(workspaceId); // the window opened is the one the user talks about
        Cab.SetActive(tile, Yard.Tiles.OrderBy(t => t.Number)); // by number: the Yard's order changes as windows come into use (#276)
        Mode = ShellMode.Cab;
        StatusMessage = null;
        var attempt = ++_openAttempt;

        try
        {
            var hosted = await _host.OpenAsync(tile.Workspace, CancellationToken.None);
            if (hosted.State != HostState.Running)
            {
                ReportFor(attempt, hosted.Error ?? "VS Code did not start.");
                return;
            }

            if (ActiveWorkspaceId == workspaceId)
            {
                RaiseHostedWindow();
            }

            // The workspace shows either way; a chat that cannot be shown is said on the strip.
            if (chat is not null && showing is { IsCancellationRequested: false } && _vsCode is { } vsCode)
            {
                // Off this thread: finding the window reads the companions' records.
                var token = showing.Token;
                await Task.Run(() => vsCode.ShowAsync(tile.Workspace, chat, token), token);
            }
        }
        catch (OperationCanceledException)
        {
            // The user moved on: the chat is not shown behind their back.
        }
        catch (YardActionException ex)
        {
            if (showing is not { IsCancellationRequested: true })
            {
                ReportFor(attempt, ex.Message);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Opening workspace {Workspace} failed", tile.Name);
            ReportFor(attempt, ex.Message);
        }
    }

    /// <summary>
    /// Tells the host where a new VS Code window of the active workspace goes as it appears: the Cab, while it can show
    /// VS Code (the rule of <see cref="RaiseHostedWindow()"/>). Told on every change of any part of that rule, not asked:
    /// the host's discovery runs on another thread.
    /// </summary>
    private void TellHostWhereTheCabWaits()
    {
        _host.WaitInCab(!_shellMinimized && Mode == ShellMode.Cab && ActiveWorkspaceId is { } id && Cab.LastHostRect is { } rect
            ? (id, rect)
            : null);
        bool changed;
        var cabShowing = !_shellMinimized && Mode == ShellMode.Cab ? ActiveWorkspaceId : null;
        lock (_askGate)
        {
            changed = cabShowing != _cabShowing;
            _cabShowing = cabShowing;
        }

        if (changed)
        {
            Yard.CabShows(cabShowing); // what finished in the workspace shown is seen (#287)
            AskRulesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// The tiles changed: a chat of a workspace removed is on no tile now, and its questions held go to VS Code (#148).
    /// UI thread.
    /// </summary>
    private void TrackTiles()
    {
        HashSet<Guid> tiled = [.. Raven.Chats.Select(c => c.WorkspaceId).OfType<Guid>()]; // as the panel lists them
        bool changed;
        lock (_askGate)
        {
            changed = !tiled.SetEquals(_tiled);
            _tiled = tiled;
        }

        if (changed)
        {
            AskRulesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Whether Raven takes a chat's question (<c>ChatAsks.Takes</c>): while its panel is open and it is kept
    /// (<see cref="KeepsAsks"/>). Asked on the hook's thread.
    /// </summary>
    /// <param name="workspaceId">The chat's workspace on the Yard; null when it is on none.</param>
    /// <param name="chatHere">The chat, when it runs in CodeSwitchX.</param>
    public bool TakesAsks(Guid? workspaceId, string? chatHere = null)
    {
        lock (_askGate)
        {
            return _ravenOpen && Keeps(workspaceId, chatHere);
        }
    }

    /// <summary>
    /// Whether Raven keeps a question it holds (<c>ChatAsks.Keeps</c>): only a chat's on a tile, which has a Raven chat to
    /// read it in; a chat on no tile, its folder never added or its workspace removed, is asked in its VS Code tab (#148).
    /// Not once the Cab shows the chat's own VS Code either, where the user answers it in the tab. A collapsed panel keeps
    /// it: the rail counts it. A minimised window keeps it too: push-to-talk answers what Raven reads out. One of a chat that runs in CodeSwitchX (#531) is not
    /// kept while that chat is on screen, where it stands with its buttons.
    /// </summary>
    /// <param name="chatHere">The chat, when it runs in CodeSwitchX.</param>
    public bool KeepsAsks(Guid? workspaceId, string? chatHere = null)
    {
        lock (_askGate)
        {
            return Keeps(workspaceId, chatHere);
        }
    }

    /// <summary>Under <see cref="_askGate"/>.</summary>
    private bool Keeps(Guid? workspaceId, string? chatHere) =>
        workspaceId is { } id && _tiled.Contains(id) && (chatHere is null ? id != _cabShowing : chatHere != _chatShowing);

    /// <summary>Whether this chat is in front of the user in the app's own view. Asked on any thread.</summary>
    public bool ShowsChat(string chat)
    {
        lock (_askGate)
        {
            return chat == _chatShowing;
        }
    }

    /// <summary>
    /// Whether the Cab shows this workspace's VS Code now (<c>ChatAsks.OpenInVsCode</c>): a question let go then was let go
    /// because the user opened its chat there, and its card says so (#298). Asked on any thread.
    /// </summary>
    public bool CabShows(Guid? workspaceId)
    {
        lock (_askGate)
        {
            return workspaceId is { } id && id == _cabShowing;
        }
    }

    /// <summary>The window changed what <see cref="KeepsAsks"/> or <see cref="TakesAsks"/> says. Raised on the UI thread.</summary>
    public event EventHandler? AskRulesChanged;

    /// <summary>The tiles follow the Yard page: how long a closed chat is kept, when an idle one is hidden (#164), and how many show (#295).</summary>
    private void ShowYardRules()
    {
        Yard.MaxChats = Settings.YardMaxChats;
        Yard.KeepClosed = TimeSpan.FromMinutes(Settings.YardKeepClosedMinutes);
        Yard.HideIdleAfter = Settings.YardHideIdleHours > 0 ? TimeSpan.FromHours(Settings.YardHideIdleHours) : null;
    }

    /// <summary>The tiles' menus follow where projects open, all of them and single ones (#520).</summary>
    private void ShowYardPlaces() => Yard.ShowPlaces(Settings.YardOpenProjectsIn, Settings.YardProjectPlaces);

    /// <summary>The traffic watcher follows the Voice page's pause.</summary>
    private void ShowTraffic() => Raven.Traffic.Pause = TimeSpan.FromSeconds(Settings.RavenPauseSeconds);

    private void TrackRavenOpen()
    {
        bool changed;
        lock (_askGate)
        {
            changed = Raven.IsOpen != _ravenOpen;
            _ravenOpen = Raven.IsOpen;
        }

        if (changed)
        {
            AskRulesChanged?.Invoke(this, EventArgs.Empty); // what a chat that runs here asks waits for her
        }
    }

    partial void OnModeChanged(ShellMode value)
    {
        Project.IsOnScreen = value == ShellMode.Project;
        TellHostWhereTheCabWaits();
        TellYardWhichChatShows();
        Yard.ProjectShows(ShowsProject ? ActiveWorkspaceId : null);
        Fold();
    }

    private double? _scrollBar;

    /// <summary>The width of a scroll bar, as the system draws it now (it follows the user's settings); set otherwise in tests.</summary>
    internal double ScrollBar
    {
        get => _scrollBar ?? System.Windows.SystemParameters.VerticalScrollBarWidth;
        set => _scrollBar = value;
    }

    /// <summary>The width of the window's content, as the window last reported it; NaN before it did.</summary>
    private double _width = double.NaN;

    /// <summary>The window's content is this wide now (device-independent pixels): what folds follows it (#162).</summary>
    public void SetWidth(double width)
    {
        _width = width;
        Fold();
    }

    /// <summary>
    /// In the Cab and the project view on a narrow window Raven's list folds to its numbers so the project keeps its width. In Settings on a narrow
    /// window, the list and then the sidebar fold so the page keeps room to read (<see cref="NarrowLayout"/>).
    /// </summary>
    private void Fold()
    {
        var (list, sidebar) = Mode switch
        {
            ShellMode.Settings => NarrowLayout.Folds(_width, Raven.IsOpen, ScrollBar),
            ShellMode.Cab or ShellMode.Project => (NarrowLayout.FoldsInCab(_width, Raven.IsOpen), false),
            _ => (false, false),
        };
        Raven.IsListFolded = list;
        Settings.IsSidebarFolded = sidebar;
    }

    /// <summary>
    /// Settings left any way (Back to Yard, a workspace opened by Raven or a jump hotkey): a sample playing stops, and the
    /// first-run welcome line has had its turn.
    /// </summary>
    partial void OnModeChanged(ShellMode oldValue, ShellMode newValue)
    {
        // The Yard's GitHub list is loaded once, when a pill opens it: left open behind the Cab or Settings it would come back
        // with old rows, and Settings can change the browser it names. It is opened again from a repository line or a pill.
        if (newValue != ShellMode.Yard)
        {
            Yard.GitHubPanel?.CloseCommand.Execute(null);
        }

        if (oldValue == ShellMode.Settings && newValue != ShellMode.Settings)
        {
            Settings.Closed();
        }
    }

    partial void OnActiveWorkspaceIdChanged(Guid? value)
    {
        TellHostWhereTheCabWaits();
        Yard.ProjectShows(ShowsProject ? value : null);
    }

    private void LeaveChatShow()
    {
        _chatShow?.Cancel();
        _chatShow?.Dispose();
        _chatShow = null;
    }

    /// <summary>
    /// The status strip belongs to the latest open: one the user has moved on from, to another workspace or to a retry of
    /// this one, does not report there. Which workspace is active cannot tell a retry apart from the open before it.
    /// </summary>
    private void ReportFor(int attempt, string message)
    {
        if (attempt == _openAttempt)
        {
            StatusMessage = message;
        }
    }

    /// <summary>
    /// Asks the user what becomes of a window's open cards before it is removed (#135): the workspace's name and how many
    /// wait. Set by the main window; null in tests that do not ask, which keeps the workspace.
    /// </summary>
    public Func<string, int, Task<RemoveChoice>>? AskBeforeRemove { get; set; }

    /// <summary>
    /// Whether the workspace may be removed now. With open cards in its Raven chat the user chooses: answer them first (the
    /// panel shows that chat, nothing is removed), leave them to VS Code (then it is removed), or cancel.
    /// </summary>
    private async Task<bool> MayRemoveAsync(Guid workspaceId)
    {
        var cards = Raven.OpenCardsOf(workspaceId);
        if (cards == 0)
        {
            return true;
        }

        var name = Yard.FindTile(workspaceId)?.Name ?? "This workspace";
        if (AskBeforeRemove is not { } ask)
        {
            _logger.LogWarning("Not removing {Workspace}: {Cards} card(s) of it wait on Raven's panel and there is no window to ask in", name, cards);
            return false;
        }

        var choice = await ask(name, cards);
        switch (choice)
        {
            case RemoveChoice.AnswerFirst:
                Raven.IsOpen = true; // a folded panel shows no cards
                Raven.ShowCardOf(workspaceId);
                return false;
            case RemoveChoice.LeaveToVsCode:
                // Once removed, the window's open cards go to VS Code (Raven.SetWorkspaces); a removal that fails keeps them.
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Asks the user what Exit does with the open VS Code windows (#420): the question and the line under it. Set by the main
    /// window; null in tests that do not ask, which closes nothing.
    /// </summary>
    public Func<string, string, ExitChoice>? AskBeforeExit { get; set; }

    private bool _exiting;

    /// <summary>
    /// Asks the user what Exit does with the chats at work in CodeSwitchX (#530), as <see cref="AskBeforeExit"/> does about VS Code. Null in tests that do
    /// not ask: the chats run on.
    /// </summary>
    public Func<string, string, ChatsExitChoice>? AskAboutChats { get; set; }

    /// <summary>
    /// Exit, from the Yard's bar and the tray (#420). With a chat at work here it asks whether that one goes on (#530), and with VS Code windows open whether
    /// they close too; nothing is done before both are answered. The window's own X never asks: the chats run on, and VS Code stays open.
    /// </summary>
    [RelayCommand]
    private async Task ExitAsync()
    {
        // The tray's menu stays live while a question is open: a second Exit would stack a second question over it.
        if (_exiting)
        {
            return;
        }

        // Checked before asking: "Close all" must not close VS Code while CodeSwitchX itself stays (and launches no more).
        if (Window is not { } window)
        {
            _logger.LogWarning("Not exiting: there is no window to close yet");
            return;
        }

        _exiting = true;
        try
        {
            string? notStopped = null;
            while (true)
            {
                if (AskChats(notStopped) is var chats && chats == ChatsExitChoice.Cancel || AskWindows() is var windows && windows == ExitChoice.Cancel)
                {
                    return;
                }

                if (chats == ChatsExitChoice.Stop)
                {
                    try
                    {
                        await _hosted!.StopAllAsync(CancellationToken.None);
                    }
                    catch (YardActionException ex)
                    {
                        _logger.LogWarning("Exit: the chats were not stopped: {Reason}", ex.Message);
                        notStopped = ex.Message; // the user said stop: they decide what to do now
                        continue;
                    }
                }

                if (windows == ExitChoice.CloseAll)
                {
                    var closed = _host.CloseAll();
                    _logger.LogInformation("Exit: asked {Closed} VS Code window(s) to close", closed);
                }

                window.Close();
                return;
            }
        }
        finally
        {
            _exiting = false;
        }
    }

    private ChatsExitChoice AskChats(string? notStopped)
    {
        var working = _hosted?.AtWork.Count ?? 0;
        return working == 0 || AskAboutChats is not { } ask
            ? ChatsExitChoice.Keep
            : ask(ExitQuestion.Chats(working), notStopped is null ? ExitQuestion.ChatsDetail(working) : $"They were not stopped: {notStopped}");
    }

    private ExitChoice AskWindows()
    {
        var open = _host.OpenWorkspaces();
        if (open.Count == 0)
        {
            return ExitChoice.CloseOnly;
        }

        if (AskBeforeExit is not { } ask)
        {
            _logger.LogWarning("Not exiting: {Open} VS Code window(s) are open and there is no window to ask in", open.Count);
            return ExitChoice.Cancel;
        }

        // Waiting for the user mid-turn counts too: closing VS Code cuts that turn off as well (as the Yard's pull guard counts). A chat that runs here is
        // none of VS Code's.
        var working = open.Count(id => Yard.FindTile(id) is { } tile && tile.Chats.Any(c => !c.IsHosted && (c.State == SessionState.Working || c.NeedsUser)));
        return ask(ExitQuestion.Question(open.Count, working), ExitQuestion.Detail(working));
    }

    /// <summary>The window, set by it once it is made; null before, and in tests that do not need one.</summary>
    public IShellWindow? Window { get; set; }

    string IRavenShell.SetWindow(WindowRequest request)
    {
        if (Window is not { } window)
        {
            throw new YardActionException("CodeSwitchX has no window to change yet: it is still starting.");
        }

        if (request == WindowRequest.Minimize)
        {
            if (window.State == ShellWindowState.Minimized)
            {
                return "CodeSwitchX is already minimized.";
            }

            window.Minimize();
            // Open mic that is paused hears nothing: the key is the way back then too.
            return Raven.MicMode == MicMode.OpenMic && Raven.State != RavenState.AttendingPaused
                ? "CodeSwitchX is minimized. I'm still listening: say \"bring it back\" to see it again."
                : $"CodeSwitchX is minimized. Hold {HotkeyService.PushToTalk.Keys} and say \"bring it back\" to see it again.";
        }

        // Restored from minimized, it comes back as it was before, maximized too, as from the taskbar. Asked to come back
        // while covered, it comes to the front as it is; only asked to restore while in front, a maximized one shrinks.
        // Asked to the front, it never changes size (#222).
        var inFront = window.IsInFront;
        var (state, word) = request == WindowRequest.Maximize ? (ShellWindowState.Maximized, "maximized")
            : window.State == ShellWindowState.Minimized ? (window.Restored, "back")
            : !inFront || request == WindowRequest.Front ? (window.State, "back")
            : (ShellWindowState.Normal, "at its normal size");
        if (window.State == state && inFront)
        {
            return request == WindowRequest.Maximize ? "CodeSwitchX is already maximized." : "CodeSwitchX is already there, in front.";
        }

        window.Show(state);
        return window.IsInFront
            ? $"CodeSwitchX is {word}."
            : $"CodeSwitchX is {word}, but Windows kept another window in front: click it on the taskbar to see it.";
    }

    /// <summary>Brings the window forward, from behind other apps or minimised: what Raven shows by voice is seen.</summary>
    public void BringForward() => ForwardRequested?.Invoke();

    /// <summary>
    /// A line of Raven's digest card was clicked (#275): its chat opens as a tile's chat row opens it (#115). A window
    /// removed while its card is still on screen says it cannot, rather than nothing.
    /// </summary>
    private void OpenNewsChat(ChatNewsLine line)
    {
        if (Yard.FindTile(line.WorkspaceId) is null)
        {
            Raven.Note($"{line.Workspace} is not on the Yard any more: its chat \"{line.Title}\" cannot be opened from here.");
            return;
        }

        _ = OpenProjectAsync(line.WorkspaceId, line.SessionId);
    }

    bool IRavenShell.OpensHere(Guid workspaceId, string? chat) => OpensHere(workspaceId, chat);

    /// <summary>By the project's place; a chat that runs in CodeSwitchX has no other than the app's own view (#530).</summary>
    private bool OpensHere(Guid workspaceId, string? chat) => Settings.PlaceOf(workspaceId) == ProjectPlace.CodeSwitchX || (chat is not null && Project.RunsHere(chat));

    string? IRavenShell.SetPlace(Guid workspaceId, ProjectPlace? place)
    {
        if (Yard.FindTile(workspaceId) is not { } tile)
        {
            return null;
        }

        Settings.SetPlaceOf(workspaceId, place);
        var opensIn = ProjectPlaceChoice.LabelOf(Settings.PlaceOf(workspaceId));
        return place is null ? $"{tile.Name} opens as Settings say again: in {opensIn}." : $"{tile.Name} opens in {opensIn} from now on.";
    }

    async Task<string?> IRavenShell.OpenProjectAsync(Guid workspaceId, string? chat, bool inVsCode)
    {
        if (Yard.FindTile(workspaceId) is null)
        {
            return "it is not on the Yard any more.";
        }

        if (!inVsCode && OpensHere(workspaceId, chat))
        {
            ShowProject(workspaceId, chat);
            ForwardRequested?.Invoke();
            return null;
        }

        // Forward once the Cab has switched to it, which it does before it waits for VS Code (and shows a VS Code that runs
        // already): forward before that, the shell's activation raised the VS Code the Cab showed so far, which flashed up
        // first (#224); forward after the wait, nothing showed while VS Code started, and an open that finished late took the
        // keyboard from whatever came since.
        var entering = EnterCabAsync(workspaceId, chat);
        ForwardRequested?.Invoke(); // never throws (MainWindow), so the open is always awaited and said
        await entering;
        return Mode == ShellMode.Cab && ActiveWorkspaceId == workspaceId && StatusMessage is null ? null : StatusMessage ?? "VS Code did not show it.";
    }

    string? IRavenShell.ShowHere(Guid workspaceId, string chat)
    {
        if (Yard.FindTile(workspaceId) is null)
        {
            return "it is not on the Yard any more.";
        }

        ShowProject(workspaceId, chat);
        ForwardRequested?.Invoke();
        return null;
    }

    async Task<string?> IRavenShell.PointAtAsync(Guid workspaceId, string chat, string itemId, bool open, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); // the window was slow, and nobody waits for it any more

        if (Yard.FindTile(workspaceId) is null)
        {
            return "it is not on the Yard any more.";
        }

        if (open)
        {
            ShowProject(workspaceId, chat);
            ForwardRequested?.Invoke();
        }
        else if (!Yard.IsOnScreen(workspaceId, chat))
        {
            return "that chat is not on screen.";
        }

        return await Project.PointAtAsync(chat, itemId, ct) ? null : "that place is not in the conversation any more.";
    }

    string IRavenShell.ReadOut(string? askedIn, YardChat chat, string markdown) => Raven.ReadOut(askedIn, chat, markdown);

    void IRavenShell.ShowYard()
    {
        if (Mode != ShellMode.Yard)
        {
            LeaveCab();
        }
    }

    Task<string> IRavenShell.NextQuestionAsync(string? askedIn) => Raven.NextQuestionForBrainAsync(askedIn);

    string IRavenShell.Watch(string? askedIn, YardChat chat) => Raven.Watch(askedIn, chat);

    Task<string?> IRavenShell.ChangeFollowUpAsync(string? askedIn, string? chat, bool drop) => Raven.ChangeFollowUpAsync(askedIn, chat, drop);

    Task<string> IRavenShell.WhatsNewAsync(string? askedIn, int? number) => Raven.WhatsNewWithHeldAsync(askedIn, number);

    Task<string> IRavenShell.PlaceOrdersAsync(string? askedIn, IReadOnlyList<RavenOrder> orders) => Raven.PlaceOrdersAsync(askedIn, orders);

    Task<string> IRavenShell.SendCardAsync(string? askedIn, int? card, bool drop) => Raven.SendCardAsync(askedIn, card, drop);

    void IRavenShell.WriteSummary(string? askedIn, string text, bool late) => Raven.WriteSummary(askedIn, text, late);

    string? IRavenShell.MuteChat(int number, bool muted) =>
        Raven.MuteChat(number, muted) is { } chat ? RavenPanelViewModel.MuteLine(chat, Raven.IsMuted) : null;

    Task<string> IRavenShell.SnoozeAsync(YardChat? chat, TimeSpan? time) => Raven.SnoozeAsync(chat, time);

    void IRavenShell.SetChatDefaults(ChatDefaults defaults) => Settings.SetChatDefaults(defaults);

    void IRavenShell.MarkVoice(string sessionId, string? label) => Yard.MarkVoice(sessionId, label);

    void IRavenShell.ForgetChat(string sessionId) => Yard.ForgetChat(sessionId);

    void IRavenShell.Tell(Guid workspaceId, string text, bool failed) => Raven.Tell(workspaceId, text, failed);

    void IRavenShell.TalkedAbout(Guid? workspaceId, string? sessionId) => Raven.TalkedAbout(workspaceId, sessionId);

    /// <summary>
    /// The user goes back to the Yard (Back, its key or mouse button, the tray, a click on 0 in Raven's list).
    /// </summary>
    [RelayCommand]
    public void BackToYard()
    {
        LeaveCab();
    }

    /// <summary>Shows the Yard instead of the project. Also when the window shown went away.</summary>
    private void LeaveCab()
    {
        LeaveChatShow();
        _host.HideAll();
        Mode = ShellMode.Yard;
        Raven.Shows(null);
    }

    [RelayCommand]
    public void ToggleMode()
    {
        if (ShowsProject)
        {
            BackToYard();
        }
        else if (ActiveWorkspaceId is { } id)
        {
            _ = OpenProjectAsync(id);
        }
    }

    /// <summary>Opens workspace number <paramref name="number"/>, wherever its tile is; nothing when no workspace has it.</summary>
    [RelayCommand]
    public async Task JumpToAsync(int number)
    {
        if (number > 0 && Yard.Tiles.FirstOrDefault(t => t.Number == number) is { } tile)
        {
            await OpenProjectAsync(tile.Id);
        }
    }

    [RelayCommand]
    public void OpenSettings()
    {
        _host.HideAll();
        Settings.Refresh();
        Mode = ShellMode.Settings;
    }

    /// <summary>Opens Settings on <paramref name="page"/>: a model's dot on the bottom bar, the New chats chips on Raven's panel.</summary>
    [RelayCommand]
    public void OpenSettingsAt(SettingsPage page)
    {
        Settings.OpenPage(page);
        OpenSettings();
    }

    [RelayCommand]
    public void CloseSettings() => Mode = ShellMode.Yard;

    /// <summary>
    /// Called by the window when it is minimised or restored. A minimised shell stands off screen; docking VS Code there
    /// would leave an invisible window holding keyboard focus, so it is hidden instead and docked again on restore.
    /// Docked without the foreground: the window says it is back while its restore is still running, and VS Code given
    /// the foreground there, the restore's end activated the shell once more, without the foreground. The shell then
    /// counted as active while VS Code had the keyboard, no activation arrived the next time it came forward, and the
    /// keyboard stayed in the shell (#462). The window hands the foreground over once its restore is done, by
    /// <see cref="RaiseHostedWindow()"/>. Until then a VS Code not shown here (the Cab has no place yet, or its VS Code
    /// was not running yet) that the Cab's place shows (<see cref="UpdateCabRect"/>) is shown without the foreground as
    /// well: that place can come inside the restore (#464).
    /// </summary>
    public void SetShellMinimized(bool minimized)
    {
        if (_shellMinimized == minimized)
        {
            return;
        }

        _shellMinimized = minimized;
        _restoring = !minimized;
        TellHostWhereTheCabWaits();
        TellYardWhichChatShows();
        if (Mode != ShellMode.Cab)
        {
            return;
        }

        if (minimized)
        {
            _host.HideAll();
        }
        else
        {
            RaiseHostedWindow(focus: false);
        }
    }

    /// <summary>
    /// Shows the active workspace's VS Code in the Cab and raises it, when the shell can show it: in Cab mode, not
    /// minimised, with a known Cab rectangle. The one place for that rule: an open that finishes, a restore, and a
    /// keyboard activation of the shell all come here. A click on the shell tucks the shell under VS Code instead, as
    /// Windows leaves VS Code under the shell then (#213, <see cref="CodeSwitchX.Hosting.Win32.ZOrder.TuckUnder"/>).
    /// </summary>
    public void RaiseHostedWindow() => RaiseHostedWindow(focus: true);

    /// <param name="focus">False puts VS Code on top without the foreground: a click on the shell that activated it is still going on, or the shell's restore is (#462).</param>
    public void RaiseHostedWindow(bool focus)
    {
        if (focus)
        {
            // Asked for by the window once its restore is done, or by what cannot come inside one (an activation's
            // hand-over, an open that finishes): the restore is over (#464).
            _restoring = false;
        }

        if (!_shellMinimized && Mode == ShellMode.Cab && ActiveWorkspaceId is { } id && Cab.LastHostRect is { } rect)
        {
            // A dialog of the shell's up (Add workspace): VS Code comes in right under it, and the dialog keeps the foreground (#215).
            _host.ShowInCab(id, rect, focus, under: Window?.Dialog ?? 0);
        }
    }

    /// <summary>
    /// Called by the Cab view whenever the host area's screen rectangle changes: a move only, never a raise. The view
    /// tells none of a minimised window, which stands off screen. One that comes while the shell still counts as
    /// minimised is the window's on its way back, told before its state is: kept, it is where the restore shows VS Code.
    /// Dropped, the restore showed it at the place before (#462).
    /// </summary>
    public void UpdateCabRect(ScreenRect rect)
    {
        Cab.LastHostRect = rect;
        if (_shellMinimized)
        {
            return; // VS Code is hidden: nothing to move
        }

        TellHostWhereTheCabWaits();
        if (Mode == ShellMode.Cab && ActiveWorkspaceId is { } id)
        {
            // A window shown here for the first time comes in under a dialog of the shell's, as in RaiseHostedWindow (#215),
            // and without the foreground while the shell's restore may still be under way (#464).
            _host.Dock(id, rect, focus: !_restoring, under: Window?.Dialog ?? 0);
        }
    }
}
