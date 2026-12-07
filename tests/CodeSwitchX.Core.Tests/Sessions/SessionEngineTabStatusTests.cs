using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.Core.Tests.Sessions;

/// <summary>A chat no hook has told of since the app started: Claude Code's own record of its tab says whether it waits for the user (#456).</summary>
public sealed class SessionEngineTabStatusTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 3, 18, 21, 31, TimeSpan.Zero));
    private readonly FakeTabs _tabs = new();
    private readonly List<SessionChanged> _changes = [];
    private readonly SessionEngine _engine;

    public SessionEngineTabStatusTests()
    {
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        _engine = new SessionEngine(bus, new WorkspaceResolver(), _time, NullLogger<SessionEngine>.Instance, tabs: _tabs);
        bus.Subscribe<SessionChanged>(_changes.Add);
    }

    public void Dispose() => _engine.Dispose();

    [Fact]
    public void A_chat_in_a_long_command_when_the_app_restarts_stays_working()
    {
        // As seen: the app was down for ten minutes, and the chat's last line is a command it began two minutes ago.
        _tabs.Status = ChatTabStatus.Busy;
        _engine.Restore([Stored(SessionState.Working, ago: TimeSpan.FromMinutes(11)) with { AwaitingToolResult = true }]);

        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)));
        Sweep(TimeSpan.FromMinutes(10));

        State.ShouldBe(SessionState.Working);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Waiting, "the chat asks nothing");
    }

    [Fact]
    public void A_chat_first_seen_in_a_long_command_is_working()
    {
        _tabs.Status = ChatTabStatus.Busy;

        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)));
        Sweep(TimeSpan.FromMinutes(10));

        State.ShouldBe(SessionState.Working);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Waiting);
    }

    [Fact]
    public void A_command_that_goes_quiet_before_any_hook_stays_working()
    {
        _tabs.Status = ChatTabStatus.Busy;
        _engine.Apply(QuietStep(TimeSpan.Zero) with { InferredSignal = SessionSignal.ToolUse });
        var since = _engine.Get("s1")!.StateSince;

        Sweep(TimeSpan.FromMinutes(10));

        State.ShouldBe(SessionState.Working);
        _engine.Get("s1")!.StateSince.ShouldBe(since, "nothing changed");
    }

    [Fact]
    public void A_prompt_open_in_the_tab_is_waiting()
    {
        _tabs.Status = ChatTabStatus.Waiting;

        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)));

        State.ShouldBe(SessionState.Waiting);
    }

    [Fact]
    public void A_prompt_that_opened_while_the_app_was_down_is_waiting_though_the_chat_came_back_working()
    {
        _tabs.Status = ChatTabStatus.Waiting;
        _engine.Restore([Stored(SessionState.Working, ago: TimeSpan.FromMinutes(11)) with { AwaitingToolResult = true, ClaudePid = 7 }]);

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Waiting);
    }

    [Fact]
    public void A_chat_with_a_step_left_open_is_idle_when_its_tab_is()
    {
        // VS Code was closed in the middle of a step, and the tab opened again: the step never gets its result.
        _tabs.Status = ChatTabStatus.Idle;

        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)));

        State.ShouldBe(SessionState.Idle);
    }

    [Theory]
    [InlineData(ChatTabStatus.Busy, SessionState.Working)]
    [InlineData(ChatTabStatus.Idle, SessionState.Idle)]
    [InlineData(ChatTabStatus.Waiting, SessionState.Waiting)]
    [InlineData(null, SessionState.Waiting)]
    public void A_chat_that_waited_when_the_app_closed_goes_on_waiting_only_while_its_tab_does(ChatTabStatus? status, SessionState expected)
    {
        _tabs.Status = status;
        _engine.Restore([Stored(SessionState.Waiting, ago: TimeSpan.FromMinutes(11)) with { AwaitingToolResult = true, ClaudePid = 7, WaitingAgents = "main" }]);

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(expected);
    }

    [Fact]
    public void A_waiting_chat_answered_while_the_app_was_down_stays_working_through_its_long_step()
    {
        _tabs.Status = ChatTabStatus.Busy;
        _engine.Restore([Stored(SessionState.Waiting, ago: TimeSpan.FromMinutes(11)) with { AwaitingToolResult = true, ClaudePid = 7, WaitingAgents = "main" }]);

        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)));
        Sweep(TimeSpan.FromMinutes(10));

        State.ShouldBe(SessionState.Working);
        _engine.Get("s1")!.WaitingAgents.ShouldBeNull();
    }

    [Fact]
    public void A_waiting_chat_whose_tab_idles_is_idle_though_a_command_runs_in_the_background()
    {
        // An open job of a chat whose tab idles is a background command (a server): no agent, as that would keep it busy (#458).
        _tabs.Status = ChatTabStatus.Idle;
        _engine.Restore([Stored(SessionState.Waiting, ago: TimeSpan.FromMinutes(11)) with { ClaudePid = 7, OpenJobs = ["job1"], WaitingAgents = "main" }]);

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Idle);
        _engine.Get("s1")!.OpenJobs.ShouldBeEmpty();
        _engine.Get("s1")!.TurnOverAt.ShouldBeNull();
    }

    [Fact]
    public void A_busy_chat_whose_last_line_is_a_result_is_working()
    {
        // Steps run side by side, and the first result is in; or Claude thinks for a while.
        _tabs.Status = ChatTabStatus.Busy;

        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)) with { InferredSignal = SessionSignal.Stop, PendingToolUse = false });
        Sweep(TimeSpan.FromMinutes(1));

        State.ShouldBe(SessionState.Working);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Idle, "Raven would say it finished");
    }

    [Fact]
    public void A_prompt_open_beside_a_step_whose_result_is_in_is_waiting()
    {
        _tabs.Status = ChatTabStatus.Waiting;
        _engine.Apply(QuietStep(TimeSpan.Zero) with { InferredSignal = SessionSignal.ToolUse, PendingToolUse = false });

        Sweep(TimeSpan.FromSeconds(15));

        State.ShouldBe(SessionState.Waiting);
    }

    [Fact]
    public void A_waiting_chat_answered_while_the_app_was_down_does_not_finish_while_its_tab_is_busy()
    {
        // The result of a step beside the one that asked came in before the app closed, so no step counts as open.
        _tabs.Status = ChatTabStatus.Busy;
        _engine.Restore([Stored(SessionState.Waiting, ago: TimeSpan.FromMinutes(11)) with { ClaudePid = 7, WaitingAgents = "main" }]);

        Sweep(TimeSpan.FromSeconds(5));
        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Working);
        _changes.ShouldNotContain(c => c.Current.State == SessionState.Idle);
    }

    [Theory]
    [InlineData(ChatTabStatus.Busy, SessionState.Working)]
    [InlineData(ChatTabStatus.Waiting, SessionState.Waiting)]
    [InlineData(ChatTabStatus.Idle, SessionState.Idle)]
    [InlineData(null, SessionState.Idle)]
    public void A_quiet_working_chat_comes_back_as_its_tab_says(ChatTabStatus? status, SessionState expected)
    {
        _tabs.Status = status;
        _engine.Restore([Stored(SessionState.Working, ago: TimeSpan.FromMinutes(2)) with { ClaudePid = 7 }]);

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(expected);
    }

    [Fact]
    public void The_end_of_a_job_does_not_end_a_turn_its_tab_is_busy_with()
    {
        // The turn was over when the app closed; the user began another meanwhile, which is in a long command.
        _tabs.Status = ChatTabStatus.Busy;
        var over = _time.GetUtcNow().AddMinutes(-11);
        _engine.Restore([Stored(SessionState.Working, ago: TimeSpan.FromMinutes(11)) with { ClaudePid = 7, OpenJobs = ["job1"], TurnOverAt = over }]);
        _engine.Apply(QuietStep(TimeSpan.Zero) with { InferredSignal = SessionSignal.ToolUse, JobsEnded = [new BackgroundJobEvent("job1", _time.GetUtcNow())] });
        _engine.Get("s1")!.JobsEndedAt.ShouldNotBeNull();

        _time.Advance(SessionEngine.JobEndSettle);
        _engine.Apply(QuietStep(TimeSpan.Zero) with { AgentId = "a1", InferredSignal = SessionSignal.ToolUse, PendingToolUse = null });
        Sweep(TimeSpan.FromSeconds(1)); // a sub-agent wrote just now
        State.ShouldBe(SessionState.Working);

        Sweep(TimeSpan.FromMinutes(3));
        State.ShouldBe(SessionState.Working);

        _tabs.Status = ChatTabStatus.Idle;
        Sweep(TimeSpan.FromSeconds(5));
        State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void A_sweep_before_the_first_transcript_read_does_not_end_the_turn_that_reacts_to_a_job()
    {
        _tabs.Status = ChatTabStatus.Busy;
        _engine.Restore([Stored(SessionState.Waiting, ago: TimeSpan.FromMinutes(11)) with
        {
            ClaudePid = 7, WaitingAgents = "main", JobsEndedAt = _time.GetUtcNow().AddMinutes(-5),
        }]);

        Sweep(TimeSpan.FromSeconds(5));
        _engine.Get("s1")!.JobsEndedAt.ShouldBe(_time.GetUtcNow(), "the wait for the reacting turn begins with the answer");
        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)) with { LastRequestAt = _time.GetUtcNow().AddMinutes(-2) });
        Sweep(TimeSpan.FromMinutes(3));

        State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void An_idle_tab_ends_a_chat_that_holds_only_a_background_command()
    {
        _tabs.Status = ChatTabStatus.Idle;
        _engine.Restore([Stored(SessionState.Working, ago: TimeSpan.FromMinutes(11)) with { ClaudePid = 7, OpenJobs = ["job1"] }]);

        Sweep(TimeSpan.FromMinutes(1));

        State.ShouldBe(SessionState.Idle);
        _engine.Get("s1")!.OpenJobs.ShouldBeEmpty();
    }

    [Fact]
    public void A_busy_tab_keeps_a_chat_that_holds_a_job_working()
    {
        _tabs.Status = ChatTabStatus.Busy;
        _engine.Restore([Stored(SessionState.Working, ago: TimeSpan.FromMinutes(11)) with { ClaudePid = 7, OpenJobs = ["agent1"] }]);
        var since = _engine.Get("s1")!.StateSince;

        Sweep(TimeSpan.FromMinutes(1));

        State.ShouldBe(SessionState.Working);
        _engine.Get("s1")!.StateSince.ShouldBe(since);
    }

    [Fact]
    public void A_chat_that_just_wrote_is_working_whatever_its_tab_said_a_moment_ago()
    {
        _tabs.Status = ChatTabStatus.Idle;
        _engine.Apply(QuietStep(TimeSpan.Zero) with { InferredSignal = SessionSignal.ToolUse });

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void A_hook_that_comes_while_the_tabs_are_read_goes_before_them()
    {
        _engine.Restore([Stored(SessionState.Waiting, ago: TimeSpan.FromMinutes(11)) with { ClaudePid = 7, WaitingAgents = "main" }]);
        _tabs.Status = ChatTabStatus.Busy;
        _tabs.DuringRead = () => _engine.Apply(new HookEvent
        {
            SessionId = "s1", EventName = "PermissionRequest", Signal = SessionSignal.Notification, At = _time.GetUtcNow(), ToolName = "AskUserQuestion",
        });

        Sweep(TimeSpan.FromSeconds(5));

        State.ShouldBe(SessionState.Waiting);
    }

    [Fact]
    public void Without_a_record_a_quiet_step_is_still_taken_for_a_prompt()
    {
        _engine.Apply(QuietStep(TimeSpan.FromMinutes(2)));

        State.ShouldBe(SessionState.Waiting);
    }

    [Fact]
    public void A_wait_a_hook_told_of_is_ended_by_hooks_alone()
    {
        // Raven may hold the chat's question in a hook: its tab shows no question then, and Claude Code says busy.
        _tabs.Status = ChatTabStatus.Busy;
        _engine.Apply(new HookEvent
        {
            SessionId = "s1", EventName = "PermissionRequest", Signal = SessionSignal.Notification, At = _time.GetUtcNow(), ToolName = "AskUserQuestion",
        });

        _engine.Apply(QuietStep(TimeSpan.FromSeconds(20)));
        Sweep(TimeSpan.FromMinutes(1));

        State.ShouldBe(SessionState.Waiting);
        _tabs.Asked.ShouldBe(0, "a chat whose hooks speak is not looked up");
    }

    private SessionState State => _engine.Get("s1").ShouldNotBeNull().State;

    private void Sweep(TimeSpan after)
    {
        _time.Advance(after);
        _engine.SweepStale();
    }

    private SessionSnapshot Stored(SessionState state, TimeSpan ago)
    {
        var at = _time.GetUtcNow() - ago;
        return new SessionSnapshot { SessionId = "s1", State = state, StartedAt = at, LastEventAt = at, StateSince = at };
    }

    /// <summary>What the indexer tells of a transcript that ends with a tool call begun <paramref name="ago"/>, with no result yet.</summary>
    private TranscriptUpdate QuietStep(TimeSpan ago) => new()
    {
        SessionId = "s1",
        TranscriptPath = "p",
        ObservedAt = _time.GetUtcNow(),
        LastActivityAt = _time.GetUtcNow() - ago,
        LastReplyAt = _time.GetUtcNow() - ago,
        InferredSignal = SessionSignal.Notification,
        PendingToolUse = true,
    };

    private sealed class FakeTabs : IChatTabs
    {
        public ChatTabStatus? Status { get; set; }

        public int Asked { get; private set; }

        public Action? DuringRead { get; set; }

        public ChatTab? TabOf(string sessionId)
        {
            Asked++;
            DuringRead?.Invoke();
            return Status is { } status ? new ChatTab(status, Since: null) : null;
        }
    }
}
