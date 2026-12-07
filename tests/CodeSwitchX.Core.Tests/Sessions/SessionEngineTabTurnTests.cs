using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.Core.Tests.Sessions;

/// <summary>
/// A chat whose hooks speak: Claude Code's own record of its tab says whether a turn or a background agent runs (#458). It is
/// busy while either does, and idle while only a background command (a server) runs.
/// </summary>
public sealed class SessionEngineTabTurnTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 7, 13, 49, 40, TimeSpan.Zero));
    private readonly FakeTabs _tabs = new();
    private readonly List<SessionChanged> _changes = [];
    private readonly SessionEngine _engine;

    public SessionEngineTabTurnTests()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        _engine = new SessionEngine(bus, new WorkspaceResolver(), _time, NullLogger<SessionEngine>.Instance, tabs: _tabs);
        bus.Subscribe<SessionChanged>(_changes.Add);
    }

    public void Dispose() => _engine.Dispose();

    [Fact]
    public void A_turn_that_leaves_a_server_running_is_idle_once_the_tab_is()
    {
        // As seen: a brainstorming server started in the background kept the tile working for an hour while the chat waited.
        TurnWithJob("server");
        State.ShouldBe(SessionState.Working, "until the tab tells, the job holds the chat");

        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Idle);
        _engine.Get("s1")!.OpenJobs.ShouldBeEmpty();
        _engine.Get("s1")!.TurnOverAt.ShouldBeNull();
    }

    [Fact]
    public void A_chat_the_tab_ended_stays_idle_through_the_hooks_that_follow_its_stop()
    {
        TurnWithJob("server");
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        Sweep(TimeSpan.FromSeconds(5));

        Hook("Notification", SessionSignal.IdlePrompt, notificationType: "idle_prompt", after: TimeSpan.FromSeconds(60));
        Hook("SubagentStop", null, after: TimeSpan.FromSeconds(1), informational: true);
        _engine.Apply(Lines() with { JobsEnded = [new BackgroundJobEvent("server", _time.GetUtcNow())] });
        Sweep(TimeSpan.FromMinutes(3));

        State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void A_tab_whose_word_is_older_than_the_stop_waits_for_the_quiet()
    {
        // The record says idle from before the turn, as it may until Claude Code writes it again.
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMinutes(-30));
        TurnWithJob("server");

        Sweep(TimeSpan.FromSeconds(2));
        State.ShouldBe(SessionState.Working, "the hooks spoke last");

        Sweep(TimeSpan.FromSeconds(10));
        State.ShouldBe(SessionState.Idle, "the hooks have been quiet, and no turn runs");
    }

    [Fact]
    public void A_background_agent_keeps_the_chat_working_after_its_turn()
    {
        TurnWithJob("agent1");
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow().AddMinutes(-1));

        Sweep(TimeSpan.FromMinutes(10));

        State.ShouldBe(SessionState.Working);
        _engine.Get("s1")!.OpenJobs.ShouldBe(["agent1"]);
    }

    [Fact]
    public void A_busy_tab_keeps_a_chat_working_whose_last_job_ended_long_ago()
    {
        // The agent reported back, and the main agent works on: its sub-agent's steps keep the hooks from going quiet.
        TurnWithJob("agent1");
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow().AddMinutes(-1));
        _time.Advance(TimeSpan.FromSeconds(30));
        _engine.Apply(Lines() with { JobsEnded = [new BackgroundJobEvent("agent1", _time.GetUtcNow())] });
        _engine.Get("s1")!.JobsEndedAt.ShouldNotBeNull();

        for (var i = 0; i < 40; i++)
        {
            Hook("PreToolUse", SessionSignal.ToolUse, agentId: "a2", toolUseId: $"t{i}", after: TimeSpan.FromSeconds(4));
            _engine.SweepStale();
        }

        State.ShouldBe(SessionState.Working);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Idle);
    }

    [Fact]
    public void An_agent_s_end_read_with_the_reacting_turn_s_lines_does_not_finish_a_busy_chat()
    {
        // The agent ended a moment before the turn's Stop; its end is read late, with lines of the turn that reacts to it.
        TurnWithJob("agent1");
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow().AddMinutes(-1));
        var ended = _time.GetUtcNow().AddSeconds(-1);
        _time.Advance(TimeSpan.FromSeconds(3));
        _engine.Apply(Lines() with { LastActivityAt = _time.GetUtcNow(), JobsEnded = [new BackgroundJobEvent("agent1", ended)] });

        for (var i = 0; i < 12; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(3));
            _engine.Apply(Lines() with { LastActivityAt = _time.GetUtcNow() });
            Sweep(TimeSpan.FromSeconds(2));
        }

        State.ShouldBe(SessionState.Working);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Idle);

        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddSeconds(1));
        Sweep(TimeSpan.FromSeconds(5));
        State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void A_job_stopped_after_the_turn_does_not_finish_a_busy_chat()
    {
        TurnWithJob("job1");
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow().AddMinutes(-1));

        _engine.Apply(new HookEvent
        {
            SessionId = "s1", EventName = "PostToolUse", Signal = SessionSignal.ToolUse, At = _time.GetUtcNow().AddSeconds(20), ToolName = "TaskStop",
            AgentId = "a1", EndedJob = "job1",
        });
        Sweep(TimeSpan.FromMinutes(3));

        State.ShouldBe(SessionState.Working);
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow());
        Sweep(TimeSpan.FromSeconds(5));
        State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void A_job_stopped_after_the_turn_finishes_an_idle_tab_s_chat_at_once()
    {
        TurnWithJob("job1");
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMinutes(-1));

        Hook("PostToolUse", SessionSignal.ToolUse, toolName: "TaskStop", agentId: "a1", after: TimeSpan.FromSeconds(2));
        _engine.Apply(new HookEvent
        {
            SessionId = "s1", EventName = "PostToolUse", Signal = SessionSignal.ToolUse, At = _time.GetUtcNow(), ToolName = "TaskStop", EndedJob = "job1",
        });

        State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void A_busy_tab_wakes_no_chat_that_went_stale()
    {
        // Claude Code compacts an idle chat before its cache runs out (idleCompaction): busy, with no turn of the user's.
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(30));
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow());
        Sweep(TimeSpan.FromMinutes(54));
        State.ShouldBe(SessionState.Stale);
        _changes.Clear();

        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow());
        Sweep(TimeSpan.FromSeconds(5));
        Sweep(TimeSpan.FromSeconds(60));
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow());
        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Stale);
        _changes.ShouldBeEmpty();
    }

    [Fact]
    public void A_stop_is_not_undone_by_a_busy_word_written_before_it()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow());
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(30));

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void A_prompt_is_not_undone_by_an_idle_word_written_before_it()
    {
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow());
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit, after: TimeSpan.FromSeconds(1));

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void A_stale_chat_stays_stale_while_its_tab_idles()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(30));
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow());

        Sweep(TimeSpan.FromMinutes(31));
        State.ShouldBe(SessionState.Stale);
        Sweep(TimeSpan.FromMinutes(5));

        State.ShouldBe(SessionState.Stale);
    }

    [Fact]
    public void A_wait_a_hook_told_of_is_left_to_the_hooks_whatever_the_tab_says()
    {
        // Raven may hold the chat's question in a hook: its tab shows no question then, and Claude Code says busy or idle.
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("PermissionRequest", SessionSignal.Notification, toolName: "AskUserQuestion", after: TimeSpan.FromSeconds(3));
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddSeconds(1));

        Sweep(TimeSpan.FromMinutes(1));

        State.ShouldBe(SessionState.Waiting);
    }

    [Fact]
    public void A_job_start_told_after_the_tab_ended_the_turn_opens_nothing()
    {
        // The relay of the step that started the server lands after the turn's Stop (#397), and after a sweep took the tab's word.
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("PreToolUse", SessionSignal.ToolUse, toolName: "Bash", toolUseId: "start", after: TimeSpan.FromSeconds(4));
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(10));
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        Sweep(TimeSpan.FromMilliseconds(500));

        Hook("PostToolUse", SessionSignal.ToolUse, toolName: "Bash", toolUseId: "start", backgroundJob: "server", after: TimeSpan.FromMilliseconds(400));
        Sweep(TimeSpan.FromSeconds(5));
        Sweep(TimeSpan.FromSeconds(10));

        State.ShouldBe(SessionState.Idle);
        _changes.Count(c => c.Previous?.State == SessionState.Working && c.Current.State == SessionState.Idle).ShouldBe(1, "Raven tells the end once");
    }

    [Fact]
    public void A_job_start_read_from_the_lines_after_the_tab_ended_the_turn_opens_nothing()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(10));
        var started = _time.GetUtcNow().AddSeconds(-2);
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        Sweep(TimeSpan.FromSeconds(1));

        _engine.Apply(Lines() with { JobsStarted = [new BackgroundJobEvent("server", started)] });
        Sweep(TimeSpan.FromSeconds(15));

        State.ShouldBe(SessionState.Idle);
        _engine.Get("s1")!.OpenJobs.ShouldBeEmpty();
    }

    [Fact]
    public void A_job_started_by_a_later_turn_holds_the_chat_again()
    {
        TurnWithJob("server");
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        Sweep(TimeSpan.FromSeconds(5));

        _time.Advance(TimeSpan.FromMinutes(1));
        TurnWithJob("agent1");

        State.ShouldBe(SessionState.Working);
        _engine.Get("s1")!.OpenJobs.ShouldBe(["agent1"]);
    }

    [Fact]
    public void A_stop_is_not_undone_by_a_busy_word_while_other_stop_hooks_still_run()
    {
        // Claude Code writes idle only once all its Stop hooks are done, and another one may take a while.
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow());
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(30));

        Sweep(TimeSpan.FromSeconds(15));
        Sweep(TimeSpan.FromMinutes(3));

        State.ShouldBe(SessionState.Idle);
        _changes.Count(c => c.Current.State == SessionState.Idle).ShouldBe(1, "Raven tells the end once");
    }

    [Fact]
    public void A_turn_the_tab_ends_after_a_long_quiet_is_idle_not_stale()
    {
        // A tool call ran for 35 minutes without a hook, and the user pressed Esc: the interrupt's line cannot move a Stale chat.
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("PreToolUse", SessionSignal.ToolUse, toolName: "mcp__slow", toolUseId: "slow", after: TimeSpan.FromSeconds(3));
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow());
        Sweep(TimeSpan.FromMinutes(35));
        State.ShouldBe(SessionState.Working);

        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow());
        Sweep(TimeSpan.FromSeconds(3));

        State.ShouldBe(SessionState.Idle);
        _engine.Get("s1")!.StateSince.ShouldBe(_time.GetUtcNow());
        Sweep(TimeSpan.FromSeconds(5));
        Sweep(TimeSpan.FromMinutes(20));
        State.ShouldBe(SessionState.Idle, "quiet since the tab said idle, not since the last hook");
    }

    [Fact]
    public void A_chat_held_by_a_background_command_comes_back_idle_after_a_restart()
    {
        // Else the first sweep ends it, and Raven tells every such chat finished just after the start.
        var idleSince = _time.GetUtcNow().AddMinutes(-11);
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, idleSince);
        var at = _time.GetUtcNow().AddMinutes(-12);
        _engine.Restore([new SessionSnapshot
        {
            SessionId = "s1", State = SessionState.Working, StartedAt = at, LastEventAt = at, StateSince = at, ClaudePid = 7, OpenJobs = ["server"], TurnOverAt = at,
        }]);

        State.ShouldBe(SessionState.Idle);
        _engine.Get("s1")!.StateSince.ShouldBe(idleSince);
        _engine.Get("s1")!.OpenJobs.ShouldBeEmpty();
        _engine.Get("s1")!.TurnOverAt.ShouldBeNull();

        _changes.Clear();
        Sweep(TimeSpan.FromSeconds(5));
        _changes.ShouldNotContain(c => c.Previous != null && c.Previous.State != c.Current.State, "nothing to tell");
    }

    [Fact]
    public void A_job_start_told_late_before_any_sweep_opens_nothing()
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("PreToolUse", SessionSignal.ToolUse, toolName: "Bash", toolUseId: "start", after: TimeSpan.FromSeconds(4));
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(10));
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        _changes.Clear();

        Hook("PostToolUse", SessionSignal.ToolUse, toolName: "Bash", toolUseId: "start", backgroundJob: "server", after: TimeSpan.FromMilliseconds(900));
        Sweep(TimeSpan.FromSeconds(5));
        Sweep(TimeSpan.FromSeconds(10));

        State.ShouldBe(SessionState.Idle);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Working);
    }

    [Fact]
    public void A_command_started_while_the_app_was_down_does_not_finish_a_chat_again_after_a_restart()
    {
        var started = _time.GetUtcNow().AddMinutes(-8);
        var idleSince = _time.GetUtcNow().AddMinutes(-7);
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, idleSince);
        var at = _time.GetUtcNow().AddMinutes(-20);
        _engine.Restore([new SessionSnapshot { SessionId = "s1", State = SessionState.Idle, StartedAt = at, LastEventAt = at, StateSince = at, ClaudePid = 7 }]);
        _changes.Clear();

        _engine.Apply(Lines() with { LastActivityAt = idleSince, JobsStarted = [new BackgroundJobEvent("server", started)] });
        Sweep(TimeSpan.FromSeconds(5));
        Sweep(TimeSpan.FromSeconds(15));

        State.ShouldBe(SessionState.Idle);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Working);
    }

    [Fact]
    public void A_reply_to_the_end_of_a_command_the_tab_ended_is_work_that_finishes()
    {
        // The tests ran in the background after the turn; when they end, Claude Code replies in a turn with no prompt hook, in words only.
        TurnWithJob("tests");
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        Sweep(TimeSpan.FromSeconds(5));
        State.ShouldBe(SessionState.Idle);
        _changes.Clear();

        _time.Advance(TimeSpan.FromMinutes(3));
        var ended = _time.GetUtcNow();
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, ended.AddMilliseconds(50));
        _engine.Apply(Lines() with { LastActivityAt = ended.AddSeconds(1), LastRequestAt = ended.AddSeconds(1), JobsEnded = [new BackgroundJobEvent("tests", ended)] });
        State.ShouldBe(SessionState.Working);

        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(6));
        State.ShouldBe(SessionState.Idle);
        _changes.Count(c => c.Previous?.State == SessionState.Working && c.Current.State == SessionState.Idle).ShouldBe(1);
    }

    [Fact]
    public void Lines_without_a_reacting_request_wake_no_chat_the_tab_ended()
    {
        // Claude Code compacts an idle chat: busy, and lines are written, but no request reacts to the job's end.
        TurnWithJob("server");
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(80));
        Sweep(TimeSpan.FromSeconds(5));
        _changes.Clear();

        _time.Advance(TimeSpan.FromMinutes(3));
        var before = _engine.Get("s1")!.StateSince.AddSeconds(-1);
        _engine.Apply(Lines() with { LastActivityAt = _time.GetUtcNow(), LastRequestAt = before, JobsEnded = [new BackgroundJobEvent("server", _time.GetUtcNow())] });

        State.ShouldBe(SessionState.Idle);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Working);
    }

    [Fact]
    public void A_moment_s_idle_between_an_agent_s_end_and_the_reacting_turn_ends_nothing()
    {
        TurnWithJob("agent1");
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow().AddMinutes(-1));
        Sweep(TimeSpan.FromMinutes(1));

        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, _time.GetUtcNow().AddMilliseconds(-300));
        Sweep(TimeSpan.Zero);
        _tabs.Tab = new ChatTab(ChatTabStatus.Busy, _time.GetUtcNow());
        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Working);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Idle);
    }

    [Fact]
    public void A_chat_restored_with_only_a_command_open_is_quiet_from_its_tab_s_idle_word()
    {
        var idleSince = _time.GetUtcNow().AddMinutes(-2);
        _tabs.Tab = new ChatTab(ChatTabStatus.Idle, idleSince);
        var at = _time.GetUtcNow().AddMinutes(-40);
        _engine.Restore([new SessionSnapshot { SessionId = "s1", State = SessionState.Working, StartedAt = at, LastEventAt = at, StateSince = at, ClaudePid = 7, OpenJobs = ["server"] }]);

        State.ShouldBe(SessionState.Idle, "idle two minutes, not stale");
        _engine.Get("s1")!.LastEventAt.ShouldBe(idleSince);
    }

    [Fact]
    public void Without_a_record_a_job_holds_the_chat_as_before()
    {
        TurnWithJob("server");

        Sweep(TimeSpan.FromMinutes(10));

        State.ShouldBe(SessionState.Working);
    }

    private SessionState State => _engine.Get("s1").ShouldNotBeNull().State;

    /// <summary>A turn that starts a background job and stops while it runs.</summary>
    private void TurnWithJob(string job)
    {
        Hook("UserPromptSubmit", SessionSignal.PromptSubmit);
        Hook("PreToolUse", SessionSignal.ToolUse, toolName: "Bash", toolUseId: "start", after: TimeSpan.FromSeconds(4));
        Hook("PostToolUse", SessionSignal.ToolUse, toolName: "Bash", toolUseId: "start", backgroundJob: job, after: TimeSpan.FromSeconds(1));
        Hook("Stop", SessionSignal.Stop, after: TimeSpan.FromSeconds(10));
    }

    private void Hook(string name, SessionSignal? signal, TimeSpan? after = null, string? toolName = null, string? toolUseId = null,
        string? backgroundJob = null, string? agentId = null, string? notificationType = null, bool informational = false)
    {
        _time.Advance(after ?? TimeSpan.Zero);
        _engine.Apply(new HookEvent
        {
            SessionId = "s1", EventName = name, Signal = signal, At = _time.GetUtcNow(), ToolName = toolName, ToolUseId = toolUseId,
            BackgroundJob = backgroundJob, AgentId = agentId, NotificationType = notificationType, Informational = informational,
        });
    }

    private TranscriptUpdate Lines() => new() { SessionId = "s1", TranscriptPath = "p", ObservedAt = _time.GetUtcNow() };

    private void Sweep(TimeSpan after)
    {
        _time.Advance(after);
        _engine.SweepStale();
    }

    private sealed class FakeTabs : IChatTabs
    {
        public ChatTab? Tab { get; set; }

        public ChatTab? TabOf(string sessionId) => Tab;
    }
}
