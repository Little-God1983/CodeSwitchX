using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using Microsoft.Extensions.Logging;
using Path = System.IO.Path;
using CodeSwitchX.Core.ComfyRegistry;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Usage;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Data;
using CodeSwitchX.Hosting;
using CodeSwitchX.Hosting.Browsers;
using CodeSwitchX.Hosting.VsCode;
using CodeSwitchX.Hosting.VsCode.Companion;
using CodeSwitchX.Hosting.Win32;
using CodeSwitchX.Ingest;
using CodeSwitchX.Ingest.Hooks;
using CodeSwitchX.Ingest.Live;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Cab;
using CodeSwitchX.UI.GitHub;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Shell;
using CodeSwitchX.UI.Telemetry;
using CodeSwitchX.UI.Voice;
using CodeSwitchX.UI.Workspaces;
using CodeSwitchX.UI.Yard;
using CodeSwitchX.Voice;
using CodeSwitchX.Voice.Audio;
using LittleGod.Llm.ClaudeCli;
using LittleGod.Speech.Listening;
using LittleGod.Speech.Whisper;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Extensions.Logging;

namespace CodeSwitchX.UI;

public partial class App : Application
{
    private IHost? _host;
    private SingleInstance? _instance;
    private IDisposable? _crashLogging;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Set when a chat that runs in CodeSwitchX started this one. Handed on, every chat of the VS Codes opened from here would pass for such a chat.
        Environment.SetEnvironmentVariable(HostPipe.HostedVariable, null);
        // Before the log, the database or the pipe is opened: a second instance brings the running one forward and ends.
        var claim = SingleInstance.Claim(SingleInstance.DefaultName, SingleInstance.AnswerTimeout);
        if (claim.Result is not (ClaimResult.Claimed or ClaimResult.Unavailable))
        {
            if (AnotherInstanceMessage(claim.Result) is { } message)
            {
                MessageBox.Show(message, "CodeSwitchX", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            Shutdown();
            return;
        }

        _instance = claim.Instance;
        var paths = AppPaths.Default();
        try
        {
            paths.EnsureCreated();
        }
        catch (Exception ex)
        {
            // Before the log exists and before any handler is attached, a message box is the only place this can be said;
            // without it CodeSwitchX just ended. Whatever the cause (a redirected, malformed LOCALAPPDATA included), all
            // that is done with it is to say so and exit.
            MessageBox.Show($"CodeSwitchX cannot create its data folder:\n\n{paths.Root}\n\n{ex.Message}", "CodeSwitchX", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(Path.Combine(paths.LogsDirectory, "codeswitchx-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
            .WriteTo.Debug()
            .CreateLogger();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        _crashLogging = UnhandledExceptionLogging.Attach(new SerilogLoggerFactory(Log.Logger).CreateLogger<App>());
        if (claim.Problem is { } problem)
        {
            Log.Warning(problem, "Could not check whether CodeSwitchX is already running; starting without that check");
        }

        try
        {
            _host = CreateHostBuilder(paths).Build();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => ReleaseHostedWindows();

            await _host.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(CancellationToken.None);
            await _host.StartAsync();

            var shell = _host.Services.GetRequiredService<ShellViewModel>();
            await shell.InitializeAsync(CancellationToken.None);
            await _host.Services.GetRequiredService<GitHubBrowsers>().LoadAsync(CancellationToken.None);
            // The installed browsers are read now, off the UI thread, so the first pill click finds the list. List never throws and logs a failure;
            // a failed read keeps nothing, so the first click then reads again.
            var browserCatalog = _host.Services.GetRequiredService<CodeSwitchX.Hosting.Browsers.BrowserCatalog>();
            _ = Task.Run(browserCatalog.List);
            // From now on Raven takes a chat's question while its panel is open (#74); before, every one goes to VS Code.
            var engine = _host.Services.GetRequiredService<SessionEngine>();
            // One it holds goes to VS Code once the Cab shows the chat's own VS Code.
            var asks = _host.Services.GetRequiredService<ChatAsks>();
            asks.Takes = ask => shell.TakesAsks(engine.Get(ask.SessionId)?.WorkspaceId, ask.RunsHere ? ask.SessionId : null);
            asks.Keeps = ask => shell.KeepsAsks(engine.Get(ask.SessionId)?.WorkspaceId, ask.RunsHere ? ask.SessionId : null);
            asks.OpenInVsCode = ask => ask.RunsHere ? shell.ShowsChat(ask.SessionId) : shell.CabShows(engine.Get(ask.SessionId)?.WorkspaceId);
            // A permission prompt held here closes once the chat's tab shows none: answered there (#102).
            asks.ShowsPrompt = _host.Services.GetRequiredService<ClaudeLiveSessions>().ShowsPrompt;
            var prompts = _host.Services.GetRequiredService<HostedPrompts>();
            shell.AskRulesChanged += (_, _) =>
            {
                asks.Recheck();
                prompts.OfferAgain();
            };
            prompts.OfferAgain(); // what a chat asked before the app was started anew
            // The dots: the engines and the speech-to-text model say whether they are on disk (after Settings picked the engine).
            _host.Services.GetRequiredService<VoiceStatusViewModel>().Start();

            var window = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
            _instance?.OnActivationRequested(() => BringForward(window));
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "CodeSwitchX failed to start");
            MessageBox.Show($"CodeSwitchX failed to start:\n\n{ex.Message}\n\nSee {paths.LogsDirectory}", "CodeSwitchX", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static string? AnotherInstanceMessage(ClaimResult result) => result switch
    {
        ClaimResult.NoAnswer => "CodeSwitchX is already running, but its window did not come forward. It may still be starting "
            + "or closing. If it does not appear, end CodeSwitchX.exe in Task Manager and start it again.",
        ClaimResult.InAnotherSession => "CodeSwitchX is already running in another Windows session of this account. Close it there first.",
        _ => null,
    };

    /// <summary>For a later start: true once the window has come forward on the UI thread, which a hung shell never does.</summary>
    private bool BringForward(Window window)
    {
        var done = false;
        Dispatcher.Invoke(() =>
        {
            WindowActivation.BringUp(window);
            done = true;
        }, DispatcherPriority.Normal, CancellationToken.None, SingleInstance.AnswerTimeout);
        return done;
    }

    /// <summary>
    /// The app's host, with every service registered, logging through Serilog. It reads no configuration: the defaults
    /// take the current directory as the content root and parse the appsettings.json there and the environment, and
    /// started from an ASP.NET Core project's terminal, a malformed file in that project failed the start. Nothing in
    /// CodeSwitchX reads configuration.
    /// </summary>
    internal static HostApplicationBuilder CreateHostBuilder(AppPaths paths)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.Services.AddSerilog(Log.Logger);
        ConfigureServices(builder.Services, paths);
        return builder;
    }

    /// <summary>The chats that run in CodeSwitchX itself (#530): the list of them, and the program they run in.</summary>
    private static void AddHostedChats(IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(new ChatHostFiles(Path.Combine(AppContext.BaseDirectory, "chathost"), paths.ChatHostDirectory));
        services.AddSingleton<IChatHostClient>(sp =>
        {
            using var user = WindowsIdentity.GetCurrent();
            return new ChatHostClient(HostPipe.NameFor(user.User!.Value), sp.GetRequiredService<ChatHostFiles>(), AppVersion.Display, sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<ChatHostClient>>(), exe => ChatHostClient.StartProgram(exe, paths.LogsDirectory));
        });
        services.AddSingleton(sp =>
        {
            TimeSpan? restAfter = null;
#if DEBUG
            // The on-screen check of a chat that rests: nobody waits an hour for it.
            if (double.TryParse(Environment.GetEnvironmentVariable("CODESWITCHX_REST_AFTER_MINUTES"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
            {
                restAfter = TimeSpan.FromMinutes(minutes);
            }
#endif
            var live = sp.GetRequiredService<ClaudeLiveSessions>();
            var elsewhere = new ChatsElsewhere(id => live.RunningNow().Any(c => c.SessionId.Equals(id, StringComparison.OrdinalIgnoreCase)), live.RunsOutsideVsCode);
            return new HostedChats(sp.GetRequiredService<IChatHostClient>(), sp.GetRequiredService<IHostedChatStore>(), () => sp.GetRequiredService<SessionEngine>(), elsewhere,
                () => ClaudeCliLocator.Default().Find(), id => VsCodeChats.HasConversation(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id),
                sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<HostedChats>>(), restAfter,
                async (id, ct) => (await sp.GetRequiredService<ISessionStore>().FindAsync(id, ct).ConfigureAwait(false))?.ToSnapshot());
        });
        services.AddSingleton<IHostedChats>(sp => sp.GetRequiredService<HostedChats>());
        services.AddHostedService(sp => sp.GetRequiredService<HostedChats>());
    }

    private static void ConfigureServices(IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton(ClaudeCodePaths.Default());
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IEventBus, EventBus>();
        services.AddSingleton<IUiDispatcher>(_ => new WpfUiDispatcher(Current.Dispatcher));

        services.AddSingleton<WorkspaceResolver>();
        services.AddSingleton<IWorkspaceResolver>(sp => sp.GetRequiredService<WorkspaceResolver>());
        services.AddSingleton<WorkspaceRegistry>();
        services.AddSingleton<GitInspector>();
        services.AddSingleton<WorkspaceProbe>();
        services.AddSingleton<SessionEngineOptions>();
        services.AddSingleton<SessionEngine>();
        services.AddSingleton<IProcessProbe, SystemProcessProbe>();

        // Hosted services start in registration order, and the flows depend on it (AppHostTests pins the pairs that
        // matter): the writer listens before the coordinator starts the engine, so what restore, re-resolve and the first
        // sweep change is saved; the engine listens before the pipe opens and before the first scan; the pipe opens before
        // telemetry loads seven days of usage, so a hook fired during the start does not wait for that; and telemetry
        // listens before the indexer's first scan, so the usage that scan finds reaches it. The app's own chats come before
        // the coordinator: the engine asks what they do as it restores.
        services.AddCodeSwitchXData(paths.DatabaseFile);
        AddHostedChats(services, paths);
        services.AddHostedService<StartupCoordinator>();
        services.AddHostedService<ProcessLivenessMonitor>();
        services.AddCodeSwitchXEventApi();
        services.AddCodeSwitchXTelemetry();
        services.AddCodeSwitchXTranscriptIndexer();
        services.AddCodeSwitchXHosting();
        services.AddCodeSwitchXVoice(paths.ModelsDirectory, paths.VoiceDirectory);
        services.AddSingleton(new SoundLibrary(paths.SoundsDirectory)); // the shipped sounds and the user's own (#307)
#if DEBUG
        // The on-screen check of Open mic: nobody but the user can talk into their microphone, so a debug build can play
        // a 16 kHz mono 16-bit PCM file into Open mic instead.
        if (Environment.GetEnvironmentVariable("CODESWITCHX_OPEN_MIC_FILE") is { Length: > 0 } openMicFile)
        {
            services.AddSingleton<IMicrophoneStream>(_ => new FileMicrophoneStream(openMicFile, realTime: true));
        }
#endif
        services.AddSingleton<IDictationVocabularyProvider>(sp =>
            new WorkspaceVocabularyProvider(sp.GetRequiredService<IWorkspaceStore>(), WorkspaceProbe.FoldersOf,
                sp.GetRequiredService<IEventBus>(), sp.GetRequiredService<TimeProvider>()));

        // Raven's brain, and the Yard it looks at through the MCP tools the Event API serves.
        services.AddSingleton<BrainSettings>();
        // One Raven for every project (#534), its conversation kept, and picked up again after a restart. The panel sends it a briefing with every question
        // (#487), made from the chat ledger below.
        services.AddSingleton<IConductorBrain>(sp =>
        {
            var paths = sp.GetRequiredService<AppPaths>();
            ChatMcpConfig.Reset(ClaudeCliBrain.McpDirectory(paths)); // a crash left them, and it is the user's alone; each process writes its own
            return new ClaudeCliBrain(paths, sp.GetRequiredService<BrainSettings>(), sp.GetRequiredService<ILogger<ClaudeCliBrain>>(), BrainRole.Raven,
                new BrainChat(new BrainSessionFile(Path.Combine(paths.RavenDirectory, "sessions.json"))), sp.GetRequiredService<UnaskedTurns>(),
                sp.GetRequiredService<AskedChats>(), sp.GetRequiredService<TimeProvider>()) { RestartSettle = TimeSpan.FromSeconds(1) };
        });
        // What a brain says in a turn of its own (a chat messaged it, #181), shown on the panel.
        services.AddSingleton<UnaskedTurns>();
        // Whether Raven is in its user's question: the Yard's tools act for it only then (#193). And whether it is in the turn of a report of the
        // app's, in which start_chat does too (#489).
        services.AddSingleton<AskedChats>();
        // The teller words chat news with no tools and a conversation of its own: what other chats said never reaches a brain
        // that acts.
        services.AddKeyedSingleton<IConductorBrain>(RavenPanelViewModel.TellerKey, (sp, _) => ToollessBrain(sp, BrainRole.Teller));
        // Another teller for the chat ledger (#486), which asks it as the turns end: the two never wait for each other. The line it
        // makes of a turn, what came of it and what it asks, does reach the brains that act, in their briefing (#487).
        services.AddKeyedSingleton<IConductorBrain>(ChatLedger.BrainKey, (sp, _) => ToollessBrain(sp, BrainRole.Teller));
        // Sums a Claude Code chat up from its conversation when Raven is asked to (#234).
        services.AddKeyedSingleton<IConductorBrain>(ChatSummaries.BrainKey, (sp, _) => ToollessBrain(sp, BrainRole.ChatSummarizer));
        // Sums the user's last working session up when Raven is asked to (#237).
        services.AddKeyedSingleton<IConductorBrain>(SessionRecaps.BrainKey, (sp, _) => ToollessBrain(sp, BrainRole.Recapper));
        services.AddSingleton<ISessionRecaps>(sp => new SessionRecaps(sp.GetRequiredKeyedService<IConductorBrain>(SessionRecaps.BrainKey),
            sp.GetRequiredService<IUsageStore>(), sp.GetRequiredService<ISessionStore>(), () => sp.GetRequiredService<SessionEngine>().Snapshots, sp.GetRequiredService<IYardDirectory>(),
            GitInspector.RunGitAsync, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<SessionRecaps>>()));
        services.AddSingleton<IChatSummaries>(sp => new ChatSummaries(sp.GetRequiredKeyedService<IConductorBrain>(ChatSummaries.BrainKey),
            id => VsCodeChats.ConversationPathOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ChatSummaries>>()));
        // Answers a question about a Claude Code chat from its conversation (#517): a brain of its own, for what the chat wrote must not reach one that acts.
        services.AddKeyedSingleton<IConductorBrain>(ChatAnswers.BrainKey, (sp, _) => ToollessBrain(sp, BrainRole.ChatReader));
        services.AddSingleton<IChatAnswers>(sp => new ChatAnswers(sp.GetRequiredKeyedService<IConductorBrain>(ChatAnswers.BrainKey),
            id => VsCodeChats.ConversationPathOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ChatAnswers>>()));
        // Notes what was decided in the talk with Raven once it has paused (#536), for the record of the day.
        services.AddKeyedSingleton<IConductorBrain>(RavenTalk.BrainKey, (sp, _) => ToollessBrain(sp, BrainRole.TalkNoter));
        services.AddSingleton(sp => new RavenTalk(Path.Combine(sp.GetRequiredService<AppPaths>().RavenDirectory, "talk.json"), sp.GetRequiredKeyedService<IConductorBrain>(RavenTalk.BrainKey),
            sp.GetRequiredService<IDayRecord>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<RavenTalk>>()));
        // Writes the reports of the days and weeks that are over (#537).
        services.AddKeyedSingleton<IConductorBrain>(DayReports.BrainKey, (sp, _) => ToollessBrain(sp, BrainRole.Reporter));
        services.AddSingleton<IDayReports>(sp => new DayReports(sp.GetRequiredService<IDayReportStore>(), sp.GetRequiredService<IDayRecord>(), sp.GetRequiredKeyedService<IConductorBrain>(DayReports.BrainKey),
            sp.GetRequiredService<RavenTalk>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<DayReports>>()));
        static ClaudeCliBrain ToollessBrain(IServiceProvider sp, BrainRole role) => new(sp.GetRequiredService<AppPaths>(),
            sp.GetRequiredService<BrainSettings>(), sp.GetRequiredService<ILogger<ClaudeCliBrain>>(), role);
        // Which chats run right now, and the name Raven's brain messages each by.
        services.AddSingleton<ClaudeLiveSessions>();
        // The engine asks it whether a chat no hook told of waits for the user or only runs a long command (#456).
        services.AddSingleton<IChatTabs>(sp => new HostedChatTabs(sp.GetRequiredService<IHostedChats>(), sp.GetRequiredService<ClaudeLiveSessions>()));
        // A chat that Raven's brain messages is told to ask the user, not Raven (#181); its brains run in Raven's folder.
        services.AddSingleton(sp => new RavenMessages(sp.GetRequiredService<AppPaths>(), sp.GetRequiredService<ClaudeLiveSessions>().RanIn));
        // The chats Raven keeps for GitHub issues (#507): the panel says of what a chat is given whether it is a job for one, the user's own prompts come by their
        // hooks, and the brains are told of the mark.
        services.AddSingleton<IssueChats>();
        services.AddSingleton<IYardDirectory>(sp => new YardDirectory(sp.GetRequiredService<YardViewModel>(), sp.GetRequiredService<SessionEngine>().Get,
            sp.GetRequiredService<IUiDispatcher>(), WorkspaceProbe.FoldersOf, id => sp.GetRequiredService<IYardActions>().StartedByRaven(id),
            sp.GetRequiredService<ClaudeLiveSessions>().NameOf, sp.GetRequiredService<IssueChats>().Has, sp.GetRequiredService<IHostedChats>().Has,
            id => HostedChatWork.ClosingCosts(sp.GetRequiredService<IHostedChats>(), id),
            id => sp.GetRequiredService<IHostedChats>().Get(id) is { IsBusy: true }, sp.GetRequiredService<EarlierChats>()));
        // What the tiles and the bar show beyond the board (#488), for the tools the Event API serves only when it is given this.
        services.AddSingleton<IYardInsight>(sp => new YardInsight(sp.GetRequiredService<YardViewModel>(), sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<GitInspector>(), sp.GetRequiredService<GitHubReader>(), sp.GetRequiredService<PlanLimitsViewModel>(),
            sp.GetRequiredService<TelemetryService>(), sp.GetRequiredService<ILogger<YardInsight>>()));

        // The chats Raven starts, as tabs of the workspace's VS Code through the companion extension, and what else it does
        // on the Yard through the MCP tools. The shell is asked for when an action first needs it: the Event API that serves
        // the tools starts before the window is made.
        services.AddSingleton<ChatSettings>();
        services.AddSingleton<ICompanionWindows>(_ => new CompanionWindows(CompanionWindows.DefaultDirectory));
        services.AddSingleton<ICompanionInstaller>(sp => new CompanionInstaller(sp.GetRequiredService<AppPaths>().Root,
            sp.GetRequiredService<ILogger<CompanionInstaller>>()));
        services.AddHostedService(sp => new CompanionSetup(sp.GetRequiredService<ICompanionInstaller>(), sp.GetRequiredService<IWorkspaceStore>(),
            sp.GetRequiredService<AppPaths>().StartSettingsDirectory, sp.GetRequiredService<IUiDispatcher>(), () => sp.GetRequiredService<RavenPanelViewModel>(),
            sp.GetRequiredService<ILogger<CompanionSetup>>()));
        services.AddSingleton<IVsCodeChats>(sp => new VsCodeChats(sp.GetRequiredService<ICompanionWindows>(), sp.GetRequiredService<ICompanionInstaller>(),
            async (workspace, ct) =>
            {
                // Opened, not shown: the window stays hidden until the user opens the workspace in the Cab.
                var hosted = await sp.GetRequiredService<HostManager>().OpenAsync(workspace, ct).ConfigureAwait(false);
                return hosted.State == HostState.Running ? null : hosted.Error ?? "VS Code did not show its window.";
            },
            sp.GetRequiredService<ClaudeLiveSessions>().RunningNow, ProcessParents.Snapshot,
            id => VsCodeChats.HasConversation(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id),
            sp.GetRequiredService<ClaudeLiveSessions>().RunsOutsideVsCode,
            sp.GetRequiredService<AppPaths>().StartSettingsDirectory,
            // Claude Code compacts a conversation whose tab is closed (#226), through the shared package (#324).
            new ChatCompactor(new ClaudeCliChatClient(ChatCompactor.Options()), sp.GetRequiredService<TimeProvider>(),
                sp.GetRequiredService<ILogger<ChatCompactor>>()),
            id => VsCodeChats.StartOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<VsCodeChats>>(),
            id => sp.GetRequiredService<IHostedChats>().Has(id)));
        services.AddSingleton<IYardActions>(sp => new RavenActions(sp.GetRequiredService<IVsCodeChats>(), sp.GetRequiredService<IHostedChats>(), sp.GetRequiredService<ChatSettings>(),
            sp.GetRequiredService<IEventBus>(), sp.GetRequiredService<SessionEngine>().Claim, () => sp.GetRequiredService<ShellViewModel>(), sp.GetRequiredService<IUiDispatcher>(),
            async (id, ct) => (await sp.GetRequiredService<IWorkspaceStore>().GetAllAsync(ct).ConfigureAwait(false)).FirstOrDefault(w => w.Id == id),
            sp.GetRequiredService<TurnStops>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<RavenActions>>(),
            sp.GetRequiredService<IChatSummaries>(), sp.GetRequiredService<ISessionRecaps>(), sp.GetRequiredService<IChatAnswers>(),
            id => VsCodeChats.ConversationPathOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id), sp.GetRequiredService<ChatMove>()));
        // Sends what the user said yes to (#535): the panel says when.
        services.AddSingleton<IOrderDelivery>(sp => (RavenActions)sp.GetRequiredService<IYardActions>());

        // The app's own settings by voice (#126): the tools read and change them as the Settings page does.
        services.AddSingleton<IAppSettings>(sp => new AppSettings(() => sp.GetRequiredService<ShellViewModel>(), sp.GetRequiredService<IUiDispatcher>(),
            sp.GetRequiredService<ChatSettings>()));
        // What the user told Raven to remember (#490): the tools keep and forget it, the panel sends it along with every question, and the chat ledger
        // those for everything with each turn its teller words (#498).
        services.AddSingleton<IRavenNotes>(sp => new RavenNotesFile(Path.Combine(paths.RavenDirectory, "notes.json"), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<RavenNotesFile>>()));
        // What Raven follows for the user (#503): the panel saves it as it changes, and follows it again after a restart.
        services.AddSingleton(sp => new FollowUpsFile(Path.Combine(paths.RavenDirectory, "follow-ups.json"), sp.GetRequiredService<ILogger<FollowUpsFile>>()));
        services.AddSingleton(sp => new RemindersFile(Path.Combine(paths.RavenDirectory, "reminders.json"), sp.GetRequiredService<ILogger<RemindersFile>>()));
        services.AddSingleton<IPcLock, PcLock>();
        // Which chats are done, for Raven to offer to close them (#539): all they worked on is merged, by git and GitHub.
        services.AddSingleton(sp => new OffersFile(Path.Combine(paths.RavenDirectory, "offers.json"), sp.GetRequiredService<ILogger<OffersFile>>()));
        services.AddSingleton<IDoneWork>(sp => new DoneWork(id => VsCodeChats.ConversationPathOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id),
            async (workspaceId, ct) =>
            {
                var folders = await sp.GetRequiredService<IUiDispatcher>().InvokeAsync<string[]>(
                    () => [.. sp.GetRequiredService<YardViewModel>().FindTile(workspaceId)?.GitLines.Select(l => l.Path).OfType<string>() ?? []], RavenActions.UiTimeout, ct).ConfigureAwait(false);
                return [.. folders.Select(f => (Path: f, On: sp.GetRequiredService<GitHubActivity>().ForFolder(f))).Where(f => f.On is not null)
                    .Select(f => new RepositoryHere(f.Path, f.On!.Repo, f.On.Account, f.On.DefaultBranch))];
            },
            new MergedBranches(sp.GetRequiredService<GitHubReader>(), sp.GetRequiredService<GitInspector>(), sp.GetRequiredService<GitHubActivity>().FindRepoAsync, System.IO.Directory.Exists,
                async ct => await sp.GetRequiredService<IUiDispatcher>().InvokeAsync<string[]>(
                    () => [.. sp.GetRequiredService<YardViewModel>().Tiles.SelectMany(t => t.GitLines).Where(l => l.IsRepository).Select(l => l.Path).OfType<string>()], RavenActions.UiTimeout, ct)
                    .ConfigureAwait(false)).AreAllMergedAsync,
            sp.GetRequiredService<TimeProvider>()));
        // What was done, sent, answered and decided (#536): it fills itself, a new conversation of Raven's begins with today's, and a tool looks up the days before.
        services.AddSingleton<IDayRecord>(sp => new DayRecord(sp.GetRequiredService<IChatLedger>(), sp.GetRequiredService<ChatAsks>(), sp.GetRequiredService<IDayRecordStore>(),
            sp.GetRequiredService<SessionEngine>().Get,
            async ct => (await sp.GetRequiredService<IWorkspaceStore>().GetAllAsync(ct).ConfigureAwait(false)).ToDictionary(w => w.Id, w => w.Name),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<DayRecord>>()));
        // The tiles show the chat tabs open in VS Code (#164), read from what VS Code restores its windows from.
        services.AddSingleton<IVsCodeOpenTabs>(_ => new VsCodeOpenTabs(VsCodeOpenTabs.DefaultDirectory));
        // The open issues and pull requests on the tiles (#335), read through gh for any signed-in account.
        services.AddSingleton<IGhCli>(_ => new GhCli());
        services.AddSingleton<GitHubReader>();
        // Merges a pull request from the Yard's GitHub panel (#408), as the account that reads the repository.
        services.AddSingleton<GitHubMerger>();
        // What ~/.ssh/config makes of a host name in a remote (git@github-work:owner/repo), kept for a few minutes per name.
        services.AddSingleton(sp => new SshAliases(sp.GetRequiredService<ILogger<SshAliases>>()));
        services.AddSingleton(sp => new BrowserCatalog(new InstalledBrowsers(), logger: sp.GetRequiredService<ILogger<BrowserCatalog>>()));
        services.AddSingleton(sp => new GitHubBrowsers(sp.GetRequiredService<BrowserCatalog>(), sp.GetRequiredService<ISettingsStore>(),
            info => { using var process = Process.Start(info); return process is not null; }, sp.GetRequiredService<ILogger<GitHubBrowsers>>()));
        services.AddSingleton(sp => new GitHubActivity(sp.GetRequiredService<IGhCli>(), sp.GetRequiredService<GitHubReader>(),
            OriginLookup.ReadAsync,
            sp.GetRequiredService<ILogger<GitHubActivity>>(),
            sp.GetRequiredService<SshAliases>().HostOfAsync));
        // Where the versions of a ComfyUI pack stand with the Comfy registry (#481). One client for the app's life, so nothing disposes it.
        services.AddSingleton(sp => new ComfyRegistryActivity(new ComfyRegistryReader(ComfyRegistryReader.CreateClient()).ReadAsync,
            sp.GetRequiredService<ILogger<ComfyRegistryActivity>>()));
        // A chat row's right-click (#386): Compact now, and Keep warm, which pings a marked chat through a small headless
        // Claude Code before its cache runs out. The Yard's directory and actions are asked for when first needed: both
        // are made after the Yard that owns the rows.
        services.AddSingleton<IKeepAliveSender>(sp => new KeepAliveSender(new ClaudeCliChatClient(KeepAliveSender.Options()),
            Path.Combine(sp.GetRequiredService<AppPaths>().Root, "keepwarm"), sp.GetRequiredService<ILogger<KeepAliveSender>>()));
        services.AddSingleton(sp => new KeepWarm(sp.GetRequiredService<SessionEngine>().Get, sp.GetRequiredService<ClaudeLiveSessions>().NameOf,
            sp.GetRequiredService<IKeepAliveSender>(), sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<KeepWarm>>())
#if DEBUG
        {
            // The on-screen check of the ping: nobody waits 55 minutes for each one, so a debug build can ping sooner.
            PingAfter = double.TryParse(Environment.GetEnvironmentVariable("CODESWITCHX_KEEPWARM_PING_AFTER_MINUTES"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes > 0 ? TimeSpan.FromMinutes(minutes) : TimeSpan.FromMinutes(55),
        }
#endif
        );
        services.AddHostedService(sp => sp.GetRequiredService<KeepWarm>());
        services.AddSingleton<IYardDialogs, YardDialogs>();
        services.AddSingleton<IStableBuildLauncher, StableBuildLauncher>();
        services.AddSingleton<IChatRowMenu>(sp => new ChatRowMenu(() => sp.GetRequiredService<IYardDirectory>(), () => sp.GetRequiredService<IYardActions>(),
            sp.GetRequiredService<KeepWarm>(), sp.GetRequiredService<IYardDialogs>(), sp.GetRequiredService<IHostedChats>(),
            sp.GetRequiredService<ILogger<ChatRowMenu>>()));
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<YardViewModel>(sp,
            (Func<string, TabConversation?>)(id => VsCodeChats.ConversationOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id)),
            (Func<IReadOnlyDictionary<string, bool>>)(() =>
            {
                var live = sp.GetRequiredService<ClaudeLiveSessions>();
                return live.RunningNow().Select(c => c.SessionId).Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(id => id, id => live.ShowsPrompt(id) == true, StringComparer.OrdinalIgnoreCase);
            }),
            // When the chats of each window were last used, for the Yard's groups (#276): the engine holds only the last day's.
            (Func<CancellationToken, Task<IReadOnlyDictionary<Guid, DateTimeOffset>>>)(ct =>
                sp.GetRequiredService<ISessionStore>().GetLastUseByWorkspaceAsync(ct)),
            // Where a chat too old for the engine belongs, when the windows of two workspaces have it open (#522).
            (Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyDictionary<string, Guid>>>)((ids, ct) =>
                sp.GetRequiredService<ISessionStore>().GetWorkspacesOfAsync(ids, ct))));
        services.AddSingleton<CabViewModel>();
        // The project view (#516). A chat just opened has no transcript yet: it is looked for until it is there.
        services.AddSingleton<Func<string, ChatViewModel>>(sp => id => new ChatViewModel(id,
            new ConversationFile(() => VsCodeChats.ConversationPathOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id)),
            sp.GetRequiredService<RavenMessages>().FromRaven, sp.GetRequiredService<IUiDispatcher>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<ChatViewModel>>()));
        services.AddSingleton<HostedPrompts>();
        services.AddSingleton(sp => new ChatMove(sp.GetRequiredService<IVsCodeChats>(), sp.GetRequiredService<IHostedChats>(),
            id => VsCodeChats.StartOf(sp.GetRequiredService<ClaudeCodePaths>().ProjectsDirectory, id), sp.GetRequiredService<ClaudeLiveSessions>().RunsOutsideVsCode,
            sp.GetRequiredService<ClaudeLiveSessions>().TabOf, sp.GetRequiredService<ILogger<ChatMove>>()));
        services.AddSingleton(sp => new EarlierChats(sp.GetRequiredService<ISessionStore>(), sp.GetRequiredService<IHostedChats>(), System.IO.File.Exists));
        services.AddSingleton<ProjectViewModel>();
        services.AddSingleton<ISoundFilePicker, SoundFilePicker>(); // "Add sound…" on the Sounds page (#307)
        services.AddSingleton<IFolderPicker, FolderPicker>();
        services.AddSingleton<IStableRootSetting, StableRootSetting>(); // the folder of the stable builds, for every app's scripts (#478)
        services.AddSingleton<StableBuildsFolderViewModel>();
        services.AddSingleton<GitHubPageViewModel>();
        services.AddSingleton(sp => new ChatHostViewModel(sp.GetRequiredService<IHostedChats>(), id => sp.GetRequiredService<SessionEngine>().Get(id)?.Title,
            sp.GetRequiredService<IUiDispatcher>()));
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<VoiceStatusViewModel>();
        // The plan's real limits on the bar (#370), through the shared package.
        services.AddSingleton<IPlanUsageReader>(sp => new PlanUsageReader(new ClaudeCliChatClient(PlanUsageReader.Options()), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<PlanUsageReader>>()));
        services.AddSingleton<PlanLimitsViewModel>();
        services.AddSingleton<PerformanceBarViewModel>();
        services.AddSingleton(sp => new ChatNews(sp.GetRequiredService<IEventBus>(), sp.GetRequiredService<IYardDirectory>(),
            sp.GetRequiredService<TimeProvider>(), path => TranscriptLastReply.ReadTurn(path), sp.GetRequiredService<TurnStops>().StoppedLately,
            sp.GetRequiredService<ChatAsks>().Explains));
        // What every chat's last turn came to (#486), made as the turn ends and kept: the news, the catch-up and the tiles tell it. What a
        // brain of Raven's had a chat do counts as the user's, what another chat did not (#487). The user's notes for everything say how it is
        // to be worded, where one is about that (#498). A chat Raven follows is caught up with after a restart of the app, by the engine's word on it (#503).
        services.AddSingleton<IChatLedger>(sp => new ChatLedger(sp.GetRequiredService<IEventBus>(), sp.GetRequiredKeyedService<IConductorBrain>(ChatLedger.BrainKey),
            sp.GetRequiredService<IChatLedgerStore>(), sp.GetRequiredService<TimeProvider>(), path => TranscriptLastReply.ReadTurn(path),
            sp.GetRequiredService<TurnStops>().StoppedLately, sp.GetRequiredService<ILogger<ChatLedger>>(), sp.GetRequiredService<RavenMessages>().FromRaven,
            sp.GetRequiredService<IRavenNotes>(), sp.GetRequiredService<SessionEngine>().Get));
        services.AddSingleton<ChatSoundCues>();
        services.AddSingleton<SpeakerChoice>();
        services.AddSingleton<IPhone>(_ => new NtfyPhone(NtfyPhone.CreateClient())); // what waits for hours, on the user's phone (#540)
        services.AddSingleton<RavenPanelViewModel>();
        services.AddSingleton<LastVisits>();
        services.AddSingleton<ShellViewModel>();
        services.AddTransient<AddWorkspaceViewModel>();
        services.AddSingleton<Func<AddWorkspaceViewModel>>(sp => () => sp.GetRequiredService<AddWorkspaceViewModel>());
        services.AddSingleton<ChatHotkeys>();
        services.AddSingleton<HotkeyService>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<MainWindow>();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Synchronous on purpose: an async-void OnExit yields to WPF, which tears the dispatcher down and drops the
        // continuation, so endpoint.json would never be deleted and the last persistence batch never flushed.
        if (_host is not null)
        {
            try
            {
                ReleaseHostedWindows();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                Task.Run(async () =>
                {
                    await Task.WhenAll(FlushSettingsSavesAsync(cts.Token), FlushFollowUpsAsync(cts.Token), FlushDayRecordAsync(cts.Token), FlushYardOrderAsync(cts.Token), FlushDraftAsync(cts.Token), FlushVisitAsync(cts.Token));
                    await _host.StopAsync(cts.Token);
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Host shutdown did not complete cleanly");
            }

            _host.Dispose();
            // ProcessExit runs after this on every exit and releases the hosted windows through the host; a disposed one throws.
            _host = null;
        }

        _crashLogging?.Dispose();
        Log.CloseAndFlush();
        // Last: until the host has stopped, this process still holds the pipe and the database.
        _instance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Where the user is comes back when the app is started again soon, after a rebuild say (#530).</summary>
    private async Task FlushVisitAsync(CancellationToken ct)
    {
        try
        {
            if (_host?.Services.GetService<ShellViewModel>() is { } shell)
            {
                await shell.LeaveAsync(ct).WaitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Where the app was closed was not saved before the exit");
        }
    }

    /// <summary>What is written in a chat and not sent is there again at the next start (#530).</summary>
    private async Task FlushDraftAsync(CancellationToken ct)
    {
        try
        {
            if (_host?.Services.GetService<ProjectViewModel>() is { } project)
            {
                await project.FlushAsync().WaitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Saving what is written in a chat before the exit failed");
        }
    }

    /// <summary>A tile that changed groups right before the exit: its new place must reach the database before the host stops.</summary>
    private async Task FlushYardOrderAsync(CancellationToken ct)
    {
        try
        {
            if (_host?.Services.GetService<YardViewModel>() is { } yard)
            {
                await yard.CurrentOrderSave.WaitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Saving the order of the Yard's tiles before the exit failed");
        }
    }

    /// <summary>A setting changed right before the exit is still on the Settings view's save queue; it must reach the database before the host stops.</summary>
    private async Task FlushSettingsSavesAsync(CancellationToken ct)
    {
        try
        {
            if (_host?.Services.GetService<SettingsViewModel>() is { } settings)
            {
                await settings.FlushSavesAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Settings saves did not finish before exit");
        }
    }

    /// <summary>What Raven follows is written in the background (#503): what changed right before the exit must be in its file when the app is started again.</summary>
    private async Task FlushFollowUpsAsync(CancellationToken ct)
    {
        try
        {
            if (_host?.Services.GetService<FollowUpsFile>() is { } followUps)
            {
                await followUps.FlushAsync().WaitAsync(ct);
            }

            if (_host?.Services.GetService<RemindersFile>() is { } reminders)
            {
                await reminders.FlushAsync().WaitAsync(ct);
            }

            if (_host?.Services.GetService<OffersFile>() is { } offers)
            {
                await offers.FlushAsync().WaitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "What Raven follows was not saved before exit");
        }
    }

    /// <summary>The record of the days and the talk are written in the background too (#536): what was done and said last is there when the app is started again.</summary>
    private async Task FlushDayRecordAsync(CancellationToken ct)
    {
        try
        {
            if (_host?.Services.GetService<RavenTalk>() is { } talk)
            {
                await talk.SaveAsync().WaitAsync(ct); // not for a note of it: what is not noted yet is after the next start
            }

            if (_host?.Services.GetService<IDayReports>() is DayReports reports)
            {
                await reports.SavedAsync().WaitAsync(ct);
            }

            if (_host?.Services.GetService<IDayRecord>() is DayRecord day)
            {
                if (_host.Services.GetService<IChatLedger>() is ChatLedger ledger)
                {
                    await ledger.TellOpenAsync().WaitAsync(ct);
                }

                await day.FlushAsync().WaitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "The record of the day was not saved to its end before exit");
        }
    }

    private void ReleaseHostedWindows()
    {
        try
        {
            _host?.Services.GetService<HostManager>()?.ReleaseAll();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Releasing hosted windows failed");
        }
    }
}
