using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.Core.Tests.Sessions;

/// <summary>A chat that runs in CodeSwitchX is on its list, not in a process: its Claude Code ends when it rests, and the chat goes on (#530).</summary>
public sealed class SessionEngineKeptChatTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 29, 10, 0, 0, TimeSpan.Zero));
    private readonly KeptChats _tabs = new();
    private readonly List<SessionChanged> _changes = [];
    private readonly SessionEngine _engine;

    public SessionEngineKeptChatTests()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        _engine = new SessionEngine(bus, new WorkspaceResolver(), _time, NullLogger<SessionEngine>.Instance, probe: new NoProcess(), tabs: _tabs);
        bus.Subscribe<SessionChanged>(_changes.Add);
    }

    public void Dispose() => _engine.Dispose();

    [Fact]
    public void The_end_of_a_kept_chats_process_is_no_end_of_the_chat()
    {
        Turn();
        var said = Chat.LastEventAt;
        var idleSince = Chat.StateSince;
        _time.Advance(TimeSpan.FromMinutes(60));

        Hook("SessionEnd", SessionSignal.SessionEnd);

        Chat.State.ShouldBe(SessionState.Idle);
        Chat.ClaudePid.ShouldBeNull();
        (Chat.LastEventAt, Chat.StateSince).ShouldBe((said, idleSince), "a rest is no use of the chat: its age and its cache go on from its last turn");
    }

    [Fact]
    public void A_stale_one_stays_stale()
    {
        Turn();
        _time.Advance(TimeSpan.FromMinutes(45));
        _engine.SweepStale();
        Chat.State.ShouldBe(SessionState.Stale);

        Hook("SessionEnd", SessionSignal.SessionEnd);

        Chat.State.ShouldBe(SessionState.Stale);
    }

    [Fact]
    public void One_ended_in_the_middle_of_its_turn_is_idle()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        _time.Advance(TimeSpan.FromSeconds(5));

        Hook("SessionEnd", SessionSignal.SessionEnd);

        Chat.State.ShouldBe(SessionState.Idle);
        Chat.StateSince.ShouldBe(_time.GetUtcNow());
    }

    [Fact]
    public void Another_chat_ends_as_before()
    {
        Turn();
        _tabs.Kept = false;

        Hook("SessionEnd", SessionSignal.SessionEnd);

        Chat.State.ShouldBe(SessionState.Ended);
    }

    [Fact]
    public void A_kept_chats_process_that_is_gone_is_no_error()
    {
        // Killed after its five seconds it runs no SessionEnd hook; whether it was cut off, the list of the app's chats says.
        Turn();

        _engine.MarkProcessGone("s1", 42, Chat.LastEventAt).ShouldBeTrue();

        (Chat.State, Chat.ClaudePid).ShouldBe((SessionState.Idle, null));
    }

    [Fact]
    public void One_that_was_cut_off_is_an_error_with_its_reason()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);

        _engine.CutOff("s1", "The chat was cut off. Your next message continues it.");

        (Chat.State, Chat.LastNotification, Chat.ClaudePid).ShouldBe((SessionState.Errored, "The chat was cut off. Your next message continues it.", null));

        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Chat.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void A_chat_that_ended_elsewhere_and_is_kept_from_now_on_is_idle()
    {
        _tabs.Kept = false;
        Turn();
        Hook("SessionEnd", SessionSignal.SessionEnd);
        _tabs.Kept = true;

        _engine.Rest("s1");

        Chat.State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void Closed_at_rest_it_ends()
    {
        Turn();
        Hook("SessionEnd", SessionSignal.SessionEnd);

        _engine.End("s1");

        Chat.State.ShouldBe(SessionState.Ended);
        var version = Chat.Version;
        _time.Advance(TimeSpan.FromSeconds(1));
        _engine.End("s1");
        Chat.Version.ShouldBe(version, "its hook had said so already");
    }

    [Fact]
    public void None_of_it_makes_a_chat_nobody_heard_of()
    {
        _engine.Rest("nobody");
        _engine.End("nobody");
        _engine.CutOff("nobody", "why");

        _engine.Get("nobody").ShouldBeNull();
    }

    [Fact]
    public void After_a_restart_a_kept_chat_at_work_is_Working()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        var saved = Chat;
        _time.Advance(TimeSpan.FromMinutes(20));
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow().AddMinutes(-20));
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        using var next = new SessionEngine(bus, new WorkspaceResolver(), _time, NullLogger<SessionEngine>.Instance, tabs: _tabs);

        next.Restore([saved]);
        next.SweepStale();

        next.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    private SessionSnapshot Chat => _engine.Get("s1")!;

    private void Turn()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        _time.Advance(TimeSpan.FromSeconds(30));
        Hook("Stop", SessionSignal.Stop);
    }

    private void Hook(string name, SessionSignal signal) => _engine.Apply(new HookEvent
    {
        EventName = name, SessionId = "s1", Signal = signal, At = _time.GetUtcNow(), Cwd = @"c:\lamp", ParentChain = [new ProcessRef(42, "claude")],
    });

    private sealed class KeptChats : IChatTabs
    {
        public bool Kept { get; set; } = true;

        public ChatTab? Tab { get; set; }

        public ChatTab? TabOf(string sessionId) => Tab;

        public bool Keeps(string sessionId) => Kept;
    }

    private sealed class NoProcess : IProcessProbe
    {
        public bool IsAlive(int pid, DateTimeOffset seenAt) => false;
    }
}
