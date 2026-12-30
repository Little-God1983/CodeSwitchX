using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #487: what a brain is told once the app was closed and started again. The chats come back as they were stored, so what their hooks and their
/// transcripts told of them is known only as far as that goes. The words themselves: <see cref="BriefingTests"/>.
/// </summary>
public sealed class BriefingAfterRestartTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero));
    private readonly Track _track = new() { Name = "Coast" };
    private readonly Workspace _lighthouse;
    private readonly Workspace _harbor;
    private SessionEngine? _engine;
    private YardViewModel _yard = null!;

    public BriefingAfterRestartTests()
    {
        _lighthouse = new Workspace { Name = "Lighthouse", RootPath = @"C:\Repos\Lighthouse", TrackId = _track.Id, Number = 1 };
        _harbor = new Workspace { Name = "Harbor", RootPath = @"C:\Repos\Harbor", TrackId = _track.Id, Number = 2 };
    }

    public void Dispose() => _engine?.Dispose();

    private SessionEngine Engine => _engine.ShouldNotBeNull("the app was not started");

    /// <summary>The app starts, with the chats it had stored: from here the engine looks at them every five seconds, as the time goes by.</summary>
    private async Task StartAsync(params SessionSnapshot[] stored)
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var store = Substitute.For<IWorkspaceStore>();
        store.GetTracksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Track>>([_track]));
        store.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_lighthouse, _harbor]));
        var resolver = new WorkspaceResolver();
        resolver.SetRoots(WorkspaceResolver.RootsOf([_lighthouse, _harbor]));
        var pricing = Substitute.For<IPricingProvider>();
        pricing.Pricing.Returns(PricingTable.Default);

        _engine?.Dispose();
        _engine = new SessionEngine(bus, resolver, _time, NullLogger<SessionEngine>.Instance);
        _engine.Restore(stored);
        _engine.Start();
        _yard = new YardViewModel(store, new WorkspaceRegistry(store, resolver, bus), _engine, pricing, new GitInspector((_, _, _) => Task.FromResult<string?>(null)),
            bus, new ImmediateDispatcher(), _time, NullLogger<YardViewModel>.Instance);
        await _yard.InitializeAsync(CancellationToken.None);
    }

    /// <summary>The app closes and starts again: of a chat only what the store keeps comes back.</summary>
    private Task RestartAsync(TimeSpan closedFor)
    {
        var stored = Engine.Snapshots.Select(SessionRecord.FromSnapshot).ToList();
        _time.Advance(closedFor);
        return StartAsync([.. stored.Select(r => r.ToSnapshot())]);
    }

    private void Hook(Workspace window, string id, string name, SessionSignal signal, string? prompt = null) => Engine.Apply(new HookEvent
    {
        SessionId = id, EventName = name, Signal = signal, At = _time.GetUtcNow(), Cwd = window.RootPath, TranscriptPath = id + ".jsonl", Prompt = prompt,
    });

    /// <summary>The app reads what the chat's transcript has more now; the last request in it was sent then.</summary>
    private void Reads(string id, DateTimeOffset request) => Engine.Apply(new TranscriptUpdate
    {
        SessionId = id, TranscriptPath = id + ".jsonl", ObservedAt = _time.GetUtcNow(), LastActivityAt = request, LastRequestAt = request,
    });

    /// <summary>The user has the chat do something, which takes it two minutes and some steps.</summary>
    private void Turn(Workspace window, string id, string prompt)
    {
        Hook(window, id, "UserPromptSubmit", SessionSignal.PromptSubmit, prompt);
        _time.Advance(TimeSpan.FromMinutes(2));
        Hook(window, id, "PostToolUse", SessionSignal.ToolUse);
        Ends(window, id);
    }

    /// <summary>The app's keep-alive ping (#386), which the chat answers in some seconds.</summary>
    private void Ping(Workspace window, string id)
    {
        Hook(window, id, "UserPromptSubmit", SessionSignal.PromptSubmit,
            $"<cross-session-message from=\"uds:x\" from-name=\"keepwarm-3f\">\n{KeepAlive.Text}\n</cross-session-message>");
        Ends(window, id);
    }

    /// <summary>The turn's last request and its end. Its lines are read after that: the transcripts are looked at every two seconds only.</summary>
    private void Ends(Workspace window, string id)
    {
        _time.Advance(TimeSpan.FromSeconds(1));
        var request = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromSeconds(3));
        Hook(window, id, "Stop", SessionSignal.Stop);
        _time.Advance(TimeSpan.FromSeconds(1));
        Reads(id, request);
    }

    /// <summary>What the ledger has of the turn the chat has just ended.</summary>
    private ChatLedgerEntry Entry(Workspace window, string id, string asked, string outcome, string? ask = null) =>
        new(id, window.Id, LedgerKind.Finished, Engine.Get(id)!.StateSince, asked, outcome, ask);

    /// <summary>The briefing for chat 0 now, of what the Yard shows and the ledger has.</summary>
    private async Task<string> BriefAsync(params ChatLedgerEntry[] entries)
    {
        _yard.Tick(_time.GetUtcNow());
        var chats = await new YardDirectory(_yard, Engine.Get, new ImmediateDispatcher(), _ => null).ChatsAsync(CancellationToken.None);
        Briefing.Window[] windows = [new(1, _lighthouse.Name, _lighthouse.Id, 0), new(2, _harbor.Name, _harbor.Id, 0)];
        return Briefing.ForYard(windows, chats, entries, _time.GetUtcNow());
    }

    /// <summary>The ledger begins empty with the build that has it: of the turns just before that start it knows nothing.</summary>
    [Fact]
    public async Task Chats_used_minutes_before_the_ledger_s_first_start_are_told()
    {
        await StartAsync();
        Turn(_lighthouse, "aaaaaaaa", "Fix the header");
        Turn(_harbor, "bbbbbbbb", "Write the notes");

        await RestartAsync(closedFor: TimeSpan.FromMinutes(1));

        (await BriefAsync()).ShouldBe(BriefingTests.EveryWindow
            + "\nLighthouse (number 1): \"Fix the header\" (id aaaaaaaa) is idle, last used 3 minutes ago; what its last turn came to is not known."
            + "\nHarbor (number 2): \"Write the notes\" (id bbbbbbbb) is idle, last used 1 minute ago; what its last turn came to is not known.]\n");
    }

    /// <summary>The end of it reached nobody, and there is no turn before it either.</summary>
    [Fact]
    public async Task A_chat_whose_first_turn_ended_while_the_app_was_closed_is_told()
    {
        await StartAsync();
        Hook(_lighthouse, "aaaaaaaa", "UserPromptSubmit", SessionSignal.PromptSubmit, "Build the export");
        _time.Advance(TimeSpan.FromMinutes(20));
        Hook(_lighthouse, "aaaaaaaa", "PostToolUse", SessionSignal.ToolUse);
        (await BriefAsync()).ShouldContain("\"Build the export\" (id aaaaaaaa, the user was last on it 20 minutes ago) is working, for 20m.");

        await RestartAsync(closedFor: TimeSpan.FromMinutes(2));

        (await BriefAsync()).ShouldBe(BriefingTests.EveryWindow
            + "\nLighthouse (number 1): \"Build the export\" (id aaaaaaaa) is idle, last used 2 minutes ago; what its last turn came to is not known."
            + "\nNothing going on in Harbor (number 2).]\n");
    }

    /// <summary>
    /// The last request the store has of a chat kept warm (#386) is a ping's, and that it was is not stored. Counted as a use of the chat, it hid
    /// what the chat asks the user from the app's restart until the next ping.
    /// </summary>
    [Fact]
    public async Task What_a_chat_asks_is_told_after_a_restart_too_though_the_chat_was_kept_warm_since()
    {
        await StartAsync();
        Turn(_lighthouse, "aaaaaaaa", "Fix the header");
        var entry = Entry(_lighthouse, "aaaaaaaa", "Fix the header", "the header no longer jumps", "it asks whether to merge it");
        for (var ping = 1; ping <= 3; ping++)
        {
            _time.Advance(TimeSpan.FromMinutes(54));
            Ping(_lighthouse, "aaaaaaaa");
        }

        const string told = BriefingTests.EveryWindow
            + "\nLighthouse (number 1): \"Fix the header\" (id aaaaaaaa) finished 2 hours ago, it was asked: \"Fix the header\": the header no longer jumps; "
            + "it asks whether to merge it.\nNothing going on in Harbor (number 2).]\n";
        (await BriefAsync(entry)).ShouldBe(told, "10:44, right after the last ping");

        _time.Advance(TimeSpan.FromMinutes(10));
        await RestartAsync(closedFor: TimeSpan.FromMinutes(1));

        (await BriefAsync(entry)).ShouldBe(told, "10:55, after the restart");

        _time.Advance(TimeSpan.FromMinutes(43));
        Ping(_lighthouse, "aaaaaaaa");
        (await BriefAsync(entry)).ShouldBe(told.Replace("2 hours", "3 hours"), "11:38, after the next ping");
    }

    /// <summary>The user answered in VS Code while the app was closed: only the chat's transcript tells, which is read at the next start.</summary>
    [Fact]
    public async Task A_turn_taken_while_the_app_was_closed_leaves_what_the_chat_asked_before_it_untold()
    {
        await StartAsync();
        Turn(_lighthouse, "aaaaaaaa", "Fix the header");
        var entry = Entry(_lighthouse, "aaaaaaaa", "Fix the header", "the header no longer jumps", "it asks whether to merge it");

        await RestartAsync(closedFor: TimeSpan.FromMinutes(20));
        Reads("aaaaaaaa", request: _time.GetUtcNow().AddMinutes(-5));

        (await BriefAsync(entry)).ShouldBe(BriefingTests.EveryWindow
            + "\nLighthouse (number 1): \"Fix the header\" (id aaaaaaaa) is idle, last used 5 minutes ago; what its last turn came to is not known."
            + "\nNothing going on in Harbor (number 2).]\n");
    }

    /// <summary>
    /// #499: the transcript's new lines are read once, at the first start after that turn. What they told was forgotten as the app closed again, and from the next
    /// start on the chat was told by the turn before: as asking what the user had answered.
    /// </summary>
    [Fact]
    public async Task A_turn_taken_while_the_app_was_closed_is_still_known_of_after_the_next_restarts()
    {
        await StartAsync();
        Turn(_lighthouse, "aaaaaaaa", "Fix the header");
        var entry = Entry(_lighthouse, "aaaaaaaa", "Fix the header", "the header no longer jumps", "it asks whether to merge it");
        await RestartAsync(closedFor: TimeSpan.FromMinutes(20));
        Reads("aaaaaaaa", request: _time.GetUtcNow().AddMinutes(-5));
        const string told = BriefingTests.EveryWindow
            + "\nLighthouse (number 1): \"Fix the header\" (id aaaaaaaa) is idle, last used 5 minutes ago; what its last turn came to is not known."
            + "\nNothing going on in Harbor (number 2).]\n";

        await RestartAsync(closedFor: TimeSpan.FromMinutes(2));
        (await BriefAsync(entry)).ShouldBe(told.Replace("5 minutes", "7 minutes"));

        await RestartAsync(closedFor: TimeSpan.FromMinutes(2));
        (await BriefAsync(entry)).ShouldBe(told.Replace("5 minutes", "9 minutes"));
    }

    /// <summary>
    /// #499: the other turn no hook tells of: Claude Code starts one itself on a background command's end, and the chat only replies in it. The app runs all the
    /// while and reads its request; the entry is of the turn that began the command.
    /// </summary>
    [Fact]
    public async Task A_turn_a_background_command_s_end_began_is_still_known_of_after_a_restart()
    {
        await StartAsync();
        Turn(_lighthouse, "aaaaaaaa", "Run the tests in the background");
        var entry = Entry(_lighthouse, "aaaaaaaa", "Run the tests in the background", "the tests run", "it asks whether to merge when they pass");
        _time.Advance(TimeSpan.FromMinutes(10));
        Reads("aaaaaaaa", request: _time.GetUtcNow());
        const string told = BriefingTests.EveryWindow
            + "\nLighthouse (number 1): \"Run the tests in the background\" (id aaaaaaaa) is idle, last used just now; what its last turn came to is not known."
            + "\nNothing going on in Harbor (number 2).]\n";
        (await BriefAsync(entry)).ShouldBe(told);

        await RestartAsync(closedFor: TimeSpan.FromMinutes(1));

        (await BriefAsync(entry)).ShouldBe(told.Replace("just now", "1 minute ago"));
    }
}
