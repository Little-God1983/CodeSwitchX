using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Tests;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.Core.Tests.Sessions;

public class SessionEngineTests
{
    private static readonly Guid AppId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 9, 23, 10, 0, 0, TimeSpan.Zero));
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly WorkspaceResolver _resolver = new();
    private readonly List<SessionChanged> _changes = [];
    private readonly SessionEngine _engine;

    public SessionEngineTests()
    {
        _resolver.SetRoots([new WorkspaceRoot(AppId, @"C:\Repo\App")]);
        _engine = new SessionEngine(_bus, _resolver, _time, NullLogger<SessionEngine>.Instance);
        _bus.Subscribe<SessionChanged>(_changes.Add);
        _engine.Start();
    }

    private HookEvent Hook(string name, SessionSignal? signal, string session = "s1", string? cwd = @"C:\Repo\App\src",
        string? prompt = null, string? tool = null, IReadOnlyList<ProcessRef>? chain = null) => new()
    {
        SessionId = session,
        EventName = name,
        Signal = signal,
        At = _time.GetUtcNow(),
        Cwd = cwd,
        TranscriptPath = @"C:\Users\me\.claude\projects\c--repo-app\s1.jsonl",
        Prompt = prompt,
        ToolName = tool,
        ParentChain = chain ?? [],
    };

    [Fact]
    public void SessionStart_creates_an_idle_session_mapped_to_its_workspace()
    {
        _bus.Publish(new HookEventReceived(Hook("SessionStart", SessionSignal.SessionStart)));

        var snapshot = _engine.Get("s1").ShouldNotBeNull();
        snapshot.State.ShouldBe(SessionState.Idle);
        snapshot.WorkspaceId.ShouldBe(AppId);
        snapshot.Inferred.ShouldBeFalse();
        snapshot.StartedAt.ShouldBe(_time.GetUtcNow());
        _changes.Count.ShouldBe(1);
        _changes[0].Previous.ShouldBeNull();
        _changes[0].Current.ShouldBe(snapshot);
    }

    /// <summary>#548: a chat the app takes over has its row made anew, whatever it was stored as, and whatever is known of it.</summary>
    [Theory]
    [InlineData(SessionState.Ended, false)]
    [InlineData(SessionState.Stale, false)]
    [InlineData(SessionState.Errored, false)]
    [InlineData(SessionState.Stale, true)]
    public void A_chat_that_is_recalled_is_told_to_all(SessionState state, bool known)
    {
        var used = _time.GetUtcNow().AddDays(-20);
        var stored = new SessionSnapshot { SessionId = "s1", Title = "Fix the lamp", WorkspaceId = AppId, State = state, StartedAt = used, LastEventAt = used, StateSince = used, LastUseAt = used };
        if (known)
        {
            _engine.Restore([stored]);
        }

        _changes.Clear();
        _engine.Recall("s1", known ? null : stored);
        _engine.Rest("s1");

        _changes.ShouldNotBeEmpty();
        (_changes[0].Previous, _changes[0].Current.Title).ShouldBe((null, "Fix the lamp"));
        _changes[^1].Current.State.ShouldBe(state == SessionState.Ended ? SessionState.Idle : state);
        _engine.Get("s1").ShouldBe(_changes[^1].Current);
    }

    /// <summary>#548: it was put on its tile before, and what it was stored with may be a project that was removed since, or another one it ran in.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_chat_that_is_recalled_is_in_the_project_it_was_put_on(bool elsewhere)
    {
        var used = _time.GetUtcNow().AddDays(-20);
        _engine.Claim("s1", AppId);

        _engine.Recall("s1", new SessionSnapshot
        {
            SessionId = "s1", Title = "Fix the lamp", WorkspaceId = elsewhere ? Guid.NewGuid() : null, State = SessionState.Stale, StartedAt = used, LastEventAt = used, StateSince = used,
        });

        _engine.Get("s1").ShouldNotBeNull().WorkspaceId.ShouldBe(AppId);
        _changes.ShouldAllBe(c => c.Current.WorkspaceId == AppId, "nobody is told of it on the other tile, not for a moment");
    }

    [Fact]
    public void A_chat_nothing_is_known_of_is_not_recalled()
    {
        _engine.Recall("s1", null);

        _changes.ShouldBeEmpty();
        _engine.Get("s1").ShouldBeNull();
    }

    [Fact]
    public void Prompt_submit_sets_the_title_once_trimmed_to_60_characters()
    {
        var longPrompt = new string('x', 100);
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: longPrompt));
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "second prompt"));

        var snapshot = _engine.Get("s1")!;
        snapshot.State.ShouldBe(SessionState.Working);
        snapshot.Title!.Length.ShouldBe(60);
        snapshot.Title.ShouldEndWith("…");
        snapshot.Title.ShouldStartWith("xxx");
    }

    [Fact]
    public void Tool_use_records_the_tool_name()
    {
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash"));

        _engine.Get("s1")!.LastToolName.ShouldBe("Bash");
    }

    [Fact]
    public void A_session_that_starts_and_ends_without_a_prompt_never_held_a_conversation()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _engine.Apply(Hook("SessionEnd", SessionSignal.SessionEnd));

        var snapshot = _engine.Get("s1")!;
        snapshot.State.ShouldBe(SessionState.Ended);
        snapshot.HeldConversation.ShouldBeFalse();
    }

    [Fact]
    public void A_prompt_a_reply_or_a_tool_use_each_show_the_session_held_a_conversation()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "prompt"));
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, session: "prompt", prompt: "fix the build"));
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "reply"));
        _engine.Apply(new TranscriptUpdate
        {
            SessionId = "reply", TranscriptPath = "p", ObservedAt = _time.GetUtcNow(), LatestContext = new TokenUsage(10, 20, 30, 40, 0),
        });
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "tool"));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, session: "tool", tool: "Bash"));

        _engine.Get("prompt")!.HeldConversation.ShouldBeTrue();
        _engine.Get("reply")!.HeldConversation.ShouldBeTrue();
        _engine.Get("tool")!.HeldConversation.ShouldBeTrue();
    }

    [Fact]
    public void A_started_session_is_no_chat_until_a_prompt_makes_it_one_and_it_stays_one_after_its_turn()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _engine.Get("s1")!.ShowsAsChat.ShouldBeFalse("an idle session that was never prompted is not a chat yet");

        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        var prompted = _engine.Get("s1")!;
        prompted.State.ShouldBe(SessionState.Working);
        prompted.ShowsAsChat.ShouldBeTrue("the prompt makes it Working before any reply, whatever the prompt said");

        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "fix the build"));
        _engine.Apply(Hook("Stop", SessionSignal.Stop));
        var done = _engine.Get("s1")!;
        done.State.ShouldBe(SessionState.Idle);
        done.ShowsAsChat.ShouldBeTrue("the prompt gave it a title");
    }

    [Fact]
    public void A_session_waiting_for_the_user_is_a_chat_until_it_idles_again_without_having_held_a_conversation()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _engine.Apply(Hook("Notification", SessionSignal.Notification));
        _engine.Get("s1")!.ShowsAsChat.ShouldBeTrue();

        _engine.Apply(Hook("Stop", SessionSignal.Stop));
        _engine.Get("s1")!.ShowsAsChat.ShouldBeFalse();
    }

    [Fact]
    public void Unknown_event_is_recorded_but_does_not_change_state()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _time.Advance(TimeSpan.FromMinutes(1));
        _changes.Clear();

        _engine.Apply(Hook("SomeFutureEvent", signal: null));

        var snapshot = _engine.Get("s1")!;
        snapshot.State.ShouldBe(SessionState.Idle);
        snapshot.LastEventAt.ShouldBe(_time.GetUtcNow());
        _changes.Count.ShouldBe(1, "LastEventAt changed, so a snapshot was published");
    }

    [Fact]
    public void Idle_becomes_stale_after_30_minutes_without_events()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));

        _time.Advance(TimeSpan.FromMinutes(29));
        _engine.SweepStale();
        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle);

        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.SweepStale();
        _engine.Get("s1")!.State.ShouldBe(SessionState.Stale);
        _engine.Get("s1")!.StateSince.ShouldBe(_time.GetUtcNow());
    }

    [Fact]
    public void The_stale_sweep_runs_on_the_timer()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));

        var started = _time.GetUtcNow();
        _time.Advance(TimeSpan.FromMinutes(31));

        _engine.Get("s1")!.State.ShouldBe(SessionState.Stale);
        _engine.Get("s1")!.StateSince.ShouldBe(started + TimeSpan.FromMinutes(30), "stale since the quiet window ended, whenever the sweep ran");
    }

    [Fact]
    public void Sessions_seen_before_their_workspace_is_registered_are_re_resolved()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, cwd: @"D:\Late\Project"));
        _engine.Get("s1")!.WorkspaceId.ShouldBeNull();

        var lateId = Guid.NewGuid();
        _resolver.SetRoots([new WorkspaceRoot(AppId, @"C:\Repo\App"), new WorkspaceRoot(lateId, @"D:\Late\Project")]);
        _bus.Publish(new WorkspaceRootsChanged());

        _engine.Get("s1")!.WorkspaceId.ShouldBe(lateId);
    }

    [Fact]
    public void Transcript_updates_create_inferred_sessions_until_a_hook_event_arrives()
    {
        _bus.Publish(new TranscriptUpdated(new TranscriptUpdate
        {
            SessionId = "s2",
            TranscriptPath = @"C:\t\s2.jsonl",
            ObservedAt = _time.GetUtcNow(),
            Title = "Fix the build",
            Cwd = @"C:\Repo\App",
            Model = "claude-sonnet-5",
            LastActivityAt = _time.GetUtcNow(),
            InferredSignal = SessionSignal.ToolUse,
            LatestContext = new TokenUsage(1000, 50, 200, 3000, 0),
        }));

        var inferred = _engine.Get("s2").ShouldNotBeNull();
        inferred.Inferred.ShouldBeTrue();
        inferred.State.ShouldBe(SessionState.Working);
        inferred.Title.ShouldBe("Fix the build");
        inferred.WorkspaceId.ShouldBe(AppId);
        inferred.Model.ShouldBe("claude-sonnet-5");
        inferred.LatestContext.ContextTokens.ShouldBe(4200);

        _engine.Apply(Hook("Stop", SessionSignal.Stop, session: "s2"));

        var confirmed = _engine.Get("s2")!;
        confirmed.Inferred.ShouldBeFalse();
        confirmed.State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void Inferred_signals_are_ignored_once_hooks_have_spoken()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));

        _engine.Apply(new TranscriptUpdate
        {
            SessionId = "s1",
            TranscriptPath = @"C:\t\s1.jsonl",
            ObservedAt = _time.GetUtcNow(),
            InferredSignal = SessionSignal.Stop,
        });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void The_last_request_only_moves_on()
    {
        var first = _time.GetUtcNow();
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _engine.Get("s1")!.LastRequestAt.ShouldBeNull();

        _engine.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = first, LastRequestAt = first });
        _engine.Get("s1")!.LastRequestAt.ShouldBe(first);

        _engine.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = first, LastRequestAt = first.AddMinutes(-5) });
        _engine.Get("s1")!.LastRequestAt.ShouldBe(first, "lines read late move nothing back");

        _engine.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = first });
        _engine.Get("s1")!.LastRequestAt.ShouldBe(first, "an update without a request leaves it");

        _engine.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = first, LastRequestAt = first.AddMinutes(5) });
        _engine.Get("s1")!.LastRequestAt.ShouldBe(first.AddMinutes(5));
    }

    /// <summary>
    /// #499: the last request that was a use comes back from the store as it was, and with it a turn no hook told of. The very last request can have been a
    /// keep-alive ping's (#386), and of a chat stored before #499 nothing says whether it was. So that one is no use of the chat, neither as it comes
    /// back nor when the transcript is read from its beginning again; one the app has not known is.
    /// </summary>
    [Theory]
    [InlineData(40)]
    [InlineData(null)] // stored before #499
    public void Of_the_requests_stored_only_the_last_that_was_a_use_is_one_and_a_later_one_is_too(int? used)
    {
        var last = _time.GetUtcNow();
        var use = used is { } minutes ? last.AddMinutes(-minutes) : (DateTimeOffset?)null;
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "Fix the header"));
        var stored = SessionRecord.FromSnapshot(_engine.Get("s1")! with { LastRequestAt = last, LastUseRequestAt = use });
        _time.Advance(TimeSpan.FromHours(1));
        using var next = new SessionEngine(_bus, _resolver, _time, NullLogger<SessionEngine>.Instance);

        next.Restore([stored.ToSnapshot()]);
        next.Get("s1")!.LastRequestAt.ShouldBe(last);
        next.Get("s1")!.LastUseRequestAt.ShouldBe(use);

        next.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = _time.GetUtcNow(), LastRequestAt = last });
        next.Get("s1")!.LastUseRequestAt.ShouldBe(use, "the transcript was read again from its beginning");

        next.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = _time.GetUtcNow(), LastRequestAt = last.AddMinutes(30) });
        next.Get("s1")!.LastUseRequestAt.ShouldBe(last.AddMinutes(30), "a turn taken while the app was closed");
    }

    [Fact]
    public void A_transcript_summary_title_replaces_a_prompt_title_but_not_a_user_rename()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "first prompt"));
        _engine.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = _time.GetUtcNow(), Title = "Summary title" });
        _engine.Get("s1")!.Title.ShouldBe("Summary title");

        _engine.Rename("s1", "My chat");
        _engine.Apply(new TranscriptUpdate { SessionId = "s1", TranscriptPath = "p", ObservedAt = _time.GetUtcNow(), Title = "Another summary" });

        _engine.Get("s1")!.Title.ShouldBe("My chat");
        _engine.Get("s1")!.TitleLocked.ShouldBeTrue();
    }

    [Fact]
    public void Claude_pid_is_the_first_non_shell_ancestor()
    {
        var chain = new List<ProcessRef>
        {
            new(100, "cmd.exe"), new(200, "claude.exe"), new(300, "Code.exe"), new(400, "explorer.exe"),
        };
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, chain: chain));

        _engine.Get("s1")!.ClaudePid.ShouldBe(200);
    }

    [Fact]
    public void Claude_pid_prefers_node_or_claude_when_present_anywhere_in_the_chain()
    {
        var chain = new List<ProcessRef> { new(100, "bash.exe"), new(150, "sh.exe"), new(200, "node.exe"), new(300, "Code.exe") };
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, chain: chain));

        _engine.Get("s1")!.ClaudePid.ShouldBe(200);
    }

    [Fact]
    public void Process_gone_marks_live_sessions_errored_but_leaves_ended_ones()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, chain: [new ProcessRef(10, "claude.exe")]));
        _engine.Apply(Hook("SessionEnd", SessionSignal.SessionEnd, session: "s9", chain: [new ProcessRef(20, "claude.exe")]));

        _engine.MarkProcessGone("s1", 10, _time.GetUtcNow());
        _engine.MarkProcessGone("s9", 20, _time.GetUtcNow());

        _engine.Get("s1")!.State.ShouldBe(SessionState.Errored);
        _engine.Get("s9")!.State.ShouldBe(SessionState.Ended);
    }

    /// <summary>
    /// Before #118 a chat Raven started was titled by the start of SendMessage's envelope. Such a stored title carries
    /// no task, so it is dropped on restore; the next prompt names the chat. A rename stays whatever it says.
    /// </summary>
    [Fact]
    public void Restore_drops_a_stored_title_that_is_only_the_start_of_a_cross_session_message()
    {
        var at = _time.GetUtcNow().AddMinutes(-1);
        var envelope = new SessionSnapshot
        {
            SessionId = "raven-started", State = SessionState.Idle, StartedAt = at, LastEventAt = at, StateSince = at,
            Title = """<cross-session-message from="uds:\\.\pipe\LOCAL\cc-msg-6bd2…""",
        };
        var renamed = envelope with { SessionId = "renamed", TitleLocked = true };
        var readable = envelope with { SessionId = "readable", Title = "Fix the build" };

        _engine.Restore([envelope, renamed, readable]);

        _engine.Get("raven-started")!.Title.ShouldBeNull();
        _engine.Get("renamed")!.Title.ShouldBe(envelope.Title);
        _engine.Get("readable")!.Title.ShouldBe("Fix the build");

        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, session: "raven-started", prompt: "Run the tests"));
        _engine.Get("raven-started")!.Title.ShouldBe("Run the tests");
    }

    /// <summary>The writer listens before the engine restores, so a corrected chat's stored row follows; the rest is already right as stored.</summary>
    [Fact]
    public void Restore_publishes_only_the_snapshots_it_corrected()
    {
        var persisted = new SessionSnapshot
        {
            SessionId = "old",
            State = SessionState.Idle,
            StartedAt = _time.GetUtcNow().AddHours(-2),
            LastEventAt = _time.GetUtcNow().AddMinutes(-10),
            StateSince = _time.GetUtcNow().AddMinutes(-10),
        };
        var quiet = persisted with { SessionId = "quiet", State = SessionState.Working, LastEventAt = _time.GetUtcNow().AddMinutes(-3) };

        _engine.Restore([persisted, quiet]);

        _engine.Get("old").ShouldBe(persisted);
        var change = _changes.ShouldHaveSingleItem("what came back as stored is not published: its row is already right");
        change.Previous.ShouldBe(quiet);
        change.Current.ShouldBe(_engine.Get("quiet"));
        change.Current.State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void Usage_deltas_update_latest_context_and_last_event_time()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        var later = _time.GetUtcNow().AddMinutes(2);

        _engine.Apply(new TranscriptUpdate
        {
            SessionId = "s1",
            TranscriptPath = "p",
            ObservedAt = later,
            LastActivityAt = later,
            Model = "claude-sonnet-5",
            Usage = [new UsageDelta("claude-sonnet-5", later, new TokenUsage(10, 20, 30, 40, 0))],
            LatestContext = new TokenUsage(10, 20, 30, 40, 0),
        });

        var snapshot = _engine.Get("s1")!;
        snapshot.LatestContext.ShouldBe(new TokenUsage(10, 20, 30, 40, 0));
        snapshot.LastEventAt.ShouldBe(later);
        snapshot.Model.ShouldBe("claude-sonnet-5");
    }

    private TranscriptUpdate Update(string session, SessionSignal? inferred, DateTimeOffset? activity = null, bool historical = false) => new()
    {
        SessionId = session,
        TranscriptPath = "p",
        ObservedAt = _time.GetUtcNow(),
        LastActivityAt = activity ?? _time.GetUtcNow(),
        Cwd = @"C:\Repo\App",
        InferredSignal = inferred,
        Historical = historical,
    };

    [Fact]
    public void Quiet_inferred_working_sessions_become_waiting_when_a_tool_call_is_pending_and_idle_otherwise()
    {
        _engine.Apply(Update("w", SessionSignal.ToolUse) with { PendingToolUse = false });
        _engine.Apply(Update("p", SessionSignal.ToolUse) with { PendingToolUse = true });
        _engine.Apply(Update("n", SessionSignal.Notification) with { PendingToolUse = true });
        _engine.Get("w")!.State.ShouldBe(SessionState.Working);
        _engine.Get("p")!.State.ShouldBe(SessionState.Working);
        _engine.Get("n")!.State.ShouldBe(SessionState.Waiting);

        _time.Advance(TimeSpan.FromSeconds(4));
        _engine.SweepStale();
        _engine.Get("w")!.State.ShouldBe(SessionState.Working, "still inside the inferred idle window");

        _time.Advance(TimeSpan.FromSeconds(7));
        _engine.SweepStale();

        _engine.Get("w")!.State.ShouldBe(SessionState.Idle);
        _engine.Get("p")!.State.ShouldBe(SessionState.Waiting, "a pending tool call means Claude is waiting for the user");
        _engine.Get("n")!.State.ShouldBe(SessionState.Waiting, "waiting never decays on the idle timer");
    }

    [Fact]
    public void Inferred_waiting_sessions_without_a_known_process_fall_back_to_idle_after_the_stale_window()
    {
        _engine.Apply(Update("n", SessionSignal.Notification));

        _time.Advance(TimeSpan.FromMinutes(29));
        _engine.SweepStale();
        _engine.Get("n")!.State.ShouldBe(SessionState.Waiting);

        _time.Advance(TimeSpan.FromMinutes(2));
        _engine.SweepStale();
        _engine.Get("n")!.State.ShouldBe(SessionState.Stale, "quiet for the whole stale window: Idle would only last one sweep");
    }

    /// <summary>#278: one use of a chat, the one its window's group in the Yard goes by, live and after a restart alike.</summary>
    [Fact]
    public void A_prompt_a_tool_use_and_an_ask_are_use_of_a_chat_and_its_start_turn_end_and_notices_are_not()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _engine.Get("s1")!.LastUseAt.ShouldBeNull("a window that opens or reloads starts its chats");

        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Get("s1")!.LastUseAt.ShouldBe(_time.GetUtcNow());

        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash"));
        _engine.Get("s1")!.LastUseAt.ShouldBe(_time.GetUtcNow());

        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.Apply(Hook("Notification", SessionSignal.Notification) with { NotificationType = "permission_prompt" });
        var asked = _engine.Get("s1")!;
        asked.State.ShouldBe(SessionState.Waiting);
        asked.LastUseAt.ShouldBe(_time.GetUtcNow(), "a permission prompt without a PermissionRequest asks all the same");

        _time.Advance(TimeSpan.FromMinutes(1));
        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash"));
        var lastUse = _time.GetUtcNow();
        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse) with { At = lastUse.AddSeconds(-30) });
        _engine.Get("s1")!.LastUseAt.ShouldBe(lastUse, "an event told late moves nothing back");

        foreach (var (name, signal) in new (string, SessionSignal?)[]
                 {
                     ("PreCompact", null), ("SubagentStop", null), ("Stop", SessionSignal.Stop), ("Notification", null),
                     ("Notification", SessionSignal.IdlePrompt), ("SessionEnd", SessionSignal.SessionEnd),
                 })
        {
            _time.Advance(TimeSpan.FromMinutes(1));
            _engine.Apply(Hook(name, signal) with { Informational = signal is null });
        }

        var ended = _engine.Get("s1")!;
        ended.LastEventAt.ShouldBe(_time.GetUtcNow());
        ended.LastUseAt.ShouldBe(lastUse);
    }

    /// <summary>#278 (user): a use goes to the chat whose events tell it, whichever window or tab is open.</summary>
    [Fact]
    public void A_use_is_the_chat_of_its_own_events_only()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, session: "s1"));
        var first = _time.GetUtcNow();

        _time.Advance(TimeSpan.FromMinutes(5));
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, session: "s2"));

        _engine.Get("s1")!.LastUseAt.ShouldBe(first);
        _engine.Get("s2")!.LastUseAt.ShouldBe(_time.GetUtcNow());
    }

    /// <summary>
    /// #278 review: only hooks tell a chat's use. Its transcript is written without them too: Raven compacts or names it
    /// headless with hooks off, whether the engine holds it (restored, its hooks silent since the restart) or not (older
    /// than a day, so it comes back as a chat only its transcript tells of). Neither is a use by the user.
    /// </summary>
    [Fact]
    public void A_transcript_tells_no_use_of_a_chat_held_or_not()
    {
        var used = _time.GetUtcNow().AddDays(-3);
        _engine.Restore([new SessionSnapshot { SessionId = "r", State = SessionState.Idle, StartedAt = used, LastEventAt = used, StateSince = used, LastUseAt = used }]);

        _engine.Apply(Update("r", SessionSignal.ToolUse) with { PendingToolUse = true }); // the compaction's lines
        _engine.Apply(Update("old", SessionSignal.ToolUse) with { PendingToolUse = true });
        _time.Advance(TimeSpan.FromSeconds(11));
        _engine.SweepStale();

        _engine.Get("r")!.LastUseAt.ShouldBe(used);
        var old = _engine.Get("old")!;
        old.State.ShouldBe(SessionState.Waiting, "the transcript still tells the state");
        old.LastUseAt.ShouldBeNull();
    }

    [Fact]
    public void A_restored_chat_keeps_its_last_use_when_its_window_reloads()
    {
        var used = _time.GetUtcNow().AddDays(-3);
        _engine.Restore([new SessionSnapshot { SessionId = "r", State = SessionState.Idle, StartedAt = used, LastEventAt = used, StateSince = used, LastUseAt = used }]);

        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "r"));

        var reloaded = _engine.Get("r")!;
        reloaded.LastEventAt.ShouldBe(_time.GetUtcNow());
        reloaded.LastUseAt.ShouldBe(used);
    }

    [Fact]
    public void Restore_keeps_waiting_sessions_waiting_until_their_process_dies_or_a_hook_speaks()
    {
        var old = _time.GetUtcNow().AddMinutes(-3);
        _engine.Restore([new SessionSnapshot { SessionId = "prompt", State = SessionState.Waiting, StartedAt = old, LastEventAt = old, StateSince = old, ClaudePid = 77 }]);

        _engine.Get("prompt")!.State.ShouldBe(SessionState.Waiting, "a permission prompt is quiet but still needs the user");
        _time.Advance(TimeSpan.FromMinutes(45));
        _engine.SweepStale();
        _engine.Get("prompt")!.State.ShouldBe(SessionState.Waiting, "the liveness monitor, not the clock, decides when a hook-backed chat is gone");

        _engine.MarkProcessGone("prompt", 77, old);
        _engine.Get("prompt")!.State.ShouldBe(SessionState.Errored);
    }

    [Fact]
    public void Concurrent_updates_are_published_in_engine_order_with_increasing_versions()
    {
        var published = new System.Collections.Concurrent.ConcurrentQueue<long>();
        _bus.Subscribe<SessionChanged>(m => published.Enqueue(m.Current.Version));
        var hooks = new Thread(() =>
        {
            for (var i = 0; i < 300; i++)
            {
                _engine.Apply(Hook(i % 2 == 0 ? "Stop" : "PreToolUse", i % 2 == 0 ? SessionSignal.Stop : SessionSignal.ToolUse, tool: "t" + i));
            }
        });
        var transcripts = new Thread(() =>
        {
            for (var i = 0; i < 300; i++)
            {
                _engine.Apply(Update("s1", null) with { LatestContext = new TokenUsage(i, 1, 0, 0, 0) });
            }
        });
        hooks.Start();
        transcripts.Start();
        hooks.Join();
        transcripts.Join();

        var versions = published.ToArray();
        versions.Length.ShouldBeGreaterThan(300);
        for (var i = 1; i < versions.Length; i++)
        {
            versions[i].ShouldBeGreaterThan(versions[i - 1], $"snapshot {i} was published out of order");
        }
    }

    [Fact]
    public void Hook_backed_working_sessions_do_not_decay_on_the_inferred_timer()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));

        _time.Advance(TimeSpan.FromMinutes(5));
        _engine.SweepStale();

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void Restore_downgrades_working_sessions_that_went_quiet_while_the_app_was_down()
    {
        var old = _time.GetUtcNow().AddMinutes(-3);
        _engine.Restore(
        [
            new SessionSnapshot { SessionId = "quiet", State = SessionState.Working, StartedAt = old, LastEventAt = old, StateSince = old },
            new SessionSnapshot { SessionId = "fresh", State = SessionState.Working, StartedAt = old, LastEventAt = _time.GetUtcNow(), StateSince = _time.GetUtcNow() },
        ]);

        _engine.Get("quiet")!.State.ShouldBe(SessionState.Idle);
        _engine.Get("fresh")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void Restored_sessions_follow_transcript_inference_until_a_live_hook_event_arrives()
    {
        _engine.Restore([new SessionSnapshot { SessionId = "r", State = SessionState.Idle, StartedAt = _time.GetUtcNow(), LastEventAt = _time.GetUtcNow(), StateSince = _time.GetUtcNow() }]);

        _engine.Apply(Update("r", SessionSignal.ToolUse));
        _engine.Get("r")!.State.ShouldBe(SessionState.Working);
        _engine.Get("r")!.Inferred.ShouldBeFalse("a restored hook-backed session keeps its marker");

        _engine.Apply(Hook("Stop", SessionSignal.Stop, session: "r"));
        _engine.Apply(Update("r", SessionSignal.ToolUse));

        _engine.Get("r")!.State.ShouldBe(SessionState.Idle, "once a live hook spoke, inference is ignored again");
    }

    [Fact]
    public void Historical_transcript_updates_never_create_sessions_but_still_update_existing_ones()
    {
        _engine.Apply(Update("ancient", SessionSignal.Stop, historical: true));
        _engine.Get("ancient").ShouldBeNull();

        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _engine.Apply(Update("s1", null, historical: true) with { Title = "From history" });

        _engine.Get("s1")!.Title.ShouldBe("From history");
    }

    [Fact]
    public void Hook_backed_working_sessions_go_idle_when_the_transcript_shows_a_user_interrupt()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);

        _engine.Apply(Update("s1", SessionSignal.Stop) with { Interrupted = true });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "Esc fires no Stop hook; the transcript's interrupt marker is the only evidence");
        _engine.Get("s1")!.HookSeen.ShouldBeTrue();
    }

    [Fact]
    public void Sessions_left_in_Starting_by_an_unknown_hook_event_decay_to_idle()
    {
        _engine.Apply(Hook("SomethingNew", null));
        _engine.Get("s1")!.State.ShouldBe(SessionState.Starting);

        _time.Advance(TimeSpan.FromSeconds(11));
        _engine.SweepStale();

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void Subagent_usage_does_not_replace_the_parent_chats_model()
    {
        _engine.Apply(Update("s1", SessionSignal.ToolUse) with { Model = "claude-opus-5" });

        _engine.Apply(Update("s1", null) with
        {
            Usage = [new UsageDelta("claude-haiku-4-5", _time.GetUtcNow(), new TokenUsage(9, 9, 9, 9, 0))],
        });

        _engine.Get("s1")!.Model.ShouldBe("claude-opus-5", "a sub-agent's usage names the sub-agent's model; the context bar is measured against the parent's");
    }

    [Fact]
    public void Restore_checks_saved_claude_pids_and_drops_sessions_whose_process_is_gone_to_idle()
    {
        var old = _time.GetUtcNow().AddMinutes(-3);
        using var engine = new SessionEngine(_bus, _resolver, _time, NullLogger<SessionEngine>.Instance, probe: new FakeProcessProbe().Run(88, old.AddHours(-1)));
        engine.Restore(
        [
            new SessionSnapshot { SessionId = "gone", State = SessionState.Waiting, StartedAt = old, LastEventAt = old, StateSince = old, ClaudePid = 77 },
            new SessionSnapshot { SessionId = "alive", State = SessionState.Waiting, StartedAt = old, LastEventAt = old, StateSince = old, ClaudePid = 88 },
        ]);

        engine.Get("gone")!.State.ShouldBe(SessionState.Idle, "the turn ended while the app was down; a red Errored row would blame the wrong thing");
        engine.Get("gone")!.ClaudePid.ShouldBeNull("a dead PID must not be matched against whatever process reuses it");
        engine.Get("alive")!.State.ShouldBe(SessionState.Waiting);
        engine.Get("alive")!.ClaudePid.ShouldBe(88);
        _changes.ShouldHaveSingleItem().Current.SessionId.ShouldBe("gone", "the forgotten PID and the Idle state reach the stored row");
    }

    [Fact]
    public void Restore_treats_a_saved_pid_that_now_belongs_to_a_newer_process_as_gone()
    {
        var lastSeen = _time.GetUtcNow().AddMinutes(-20);
        var reusedAt = _time.GetUtcNow().AddMinutes(-1);
        using var engine = new SessionEngine(_bus, _resolver, _time, NullLogger<SessionEngine>.Instance, probe: new FakeProcessProbe().Run(77, reusedAt));

        engine.Restore([new SessionSnapshot { SessionId = "prompt", State = SessionState.Waiting, StartedAt = lastSeen, LastEventAt = lastSeen, StateSince = lastSeen, ClaudePid = 77 }]);

        engine.Get("prompt")!.State.ShouldBe(SessionState.Idle, "PID 77 now belongs to a process that started after the chat's last event, so its claude is gone");
        engine.Get("prompt")!.ClaudePid.ShouldBeNull();
    }

    [Fact]
    public void An_idle_prompt_notification_ends_a_turn_whose_stop_hook_never_arrived()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "fix the build"));
        _time.Advance(TimeSpan.FromMinutes(3));

        // The turn ended without a Stop (lost to the relay timeout, or an API error); claude reports its idle prompt 60 s later.
        _engine.Apply(IdlePrompt());

        var snapshot = _engine.Get("s1")!;
        snapshot.State.ShouldBe(SessionState.Idle, "idle_prompt only fires once a turn has finished");
        snapshot.StateSince.ShouldBe(_time.GetUtcNow());
    }

    [Fact]
    public void An_idle_prompt_notification_also_ends_a_permission_prompt_whose_turn_finished_without_a_stop()
    {
        _engine.Apply(Hook("Notification", SessionSignal.Notification) with { NotificationType = "permission_prompt" });
        _time.Advance(TimeSpan.FromMinutes(3));

        _engine.Apply(IdlePrompt());

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "no permission prompt is open while claude reports an idle input prompt");
    }

    [Fact]
    public void An_idle_prompt_that_lands_just_after_the_next_prompt_does_not_end_that_new_turn()
    {
        _engine.Apply(Hook("Stop", SessionSignal.Stop));
        _time.Advance(TimeSpan.FromSeconds(60));
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "one more thing"));

        // Fired at the 60 s mark, but its relay landed after the prompt's.
        _time.Advance(TimeSpan.FromMilliseconds(500));
        _engine.Apply(IdlePrompt());

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working, "the notice describes the quiet before the new prompt");
    }

    private HookEvent IdlePrompt() => Hook("Notification", SessionSignal.IdlePrompt) with { NotificationType = "idle_prompt" };

    [Fact]
    public void Repeated_transcript_writes_do_not_restart_the_working_timer_without_hooks()
    {
        var started = _time.GetUtcNow();
        _engine.Apply(Update("s1", SessionSignal.ToolUse));
        _engine.Get("s1")!.StateSince.ShouldBe(started);

        _time.Advance(TimeSpan.FromSeconds(3));
        _engine.Apply(Update("s1", SessionSignal.ToolUse));

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
        _engine.Get("s1")!.StateSince.ShouldBe(started, "the elapsed timer measures the turn, not the last transcript write");
    }

    [Fact]
    public void An_interrupt_marker_older_than_the_current_hook_state_is_ignored()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        var promptAt = _time.GetUtcNow();

        _engine.Apply(Update("s1", SessionSignal.Stop, activity: promptAt.AddSeconds(-5)) with { Interrupted = true });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working, "that Esc belonged to the previous turn");

        _engine.Apply(Update("s1", SessionSignal.Stop, activity: promptAt.AddSeconds(1)) with { Interrupted = true });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void Process_gone_is_ignored_when_the_chat_moved_on_since_the_probe()
    {
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, chain: [new ProcessRef(200, "claude.exe")]));
        var probedAsOf = _time.GetUtcNow();
        // The tick probed PID 200 as of that event and found it gone; before it could say so, "claude --resume" started
        // and Windows handed it PID 200 again.
        _time.Advance(TimeSpan.FromSeconds(1));
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, chain: [new ProcessRef(200, "claude.exe")]));

        _engine.MarkProcessGone("s1", 200, probedAsOf).ShouldBeFalse();

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "the chat's claude is the new one, which was never probed");
        _engine.MarkProcessGone("s1", 200, _time.GetUtcNow()).ShouldBeTrue();
        _engine.Get("s1")!.State.ShouldBe(SessionState.Errored);
    }

    [Fact]
    public void Restore_brings_a_chat_that_went_stale_while_the_app_was_down_back_as_stale_since_then()
    {
        var lastEvent = _time.GetUtcNow().AddHours(-12);

        _engine.Restore([new SessionSnapshot { SessionId = "old", State = SessionState.Idle, StartedAt = lastEvent, LastEventAt = lastEvent, StateSince = lastEvent }]);

        var snapshot = _engine.Get("old")!;
        snapshot.State.ShouldBe(SessionState.Stale, "restored Idle, the row would sit on its tile until the first sweep, 5 s on");
        snapshot.StateSince.ShouldBe(lastEvent + TimeSpan.FromMinutes(30),
            "the tile keeps a Stale row for 30 min from StateSince; yesterday's chats must not fill every tile after a morning start");
        _changes.ShouldHaveSingleItem().Current.ShouldBe(snapshot, "a correction reaches the stored row");
    }

    [Fact]
    public void An_interrupt_ends_an_inferred_waiting_chat_instead_of_restarting_it()
    {
        _engine.Apply(Update("s1", SessionSignal.Notification) with { PendingToolUse = true });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);
        _time.Advance(TimeSpan.FromSeconds(2));

        // Esc on the permission prompt: the transcript gains the interrupt marker, while its recent writes still infer Working.
        _engine.Apply(Update("s1", SessionSignal.ToolUse) with { Interrupted = true });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "the interrupt is the newest fact; Working would only be undone by the next sweep, 10 s on");
    }

    [Fact]
    public void Hook_events_the_parser_ignores_on_purpose_are_not_logged_as_unknown()
    {
        var log = new ListLogger<SessionEngine>();
        using var engine = new SessionEngine(_bus, _resolver, _time, log);

        engine.Apply(Hook("SubagentStop", signal: null) with { Informational = true });
        engine.Apply(Hook("SomeFutureEvent", signal: null));

        log.Entries.ShouldNotContain(e => e.Level >= LogLevel.Information && e.Message.Contains("SubagentStop"), "a known event that keeps the state is not news");
        log.Entries.ShouldContain(e => e.Level == LogLevel.Information && e.Message.Contains("SomeFutureEvent"), "an event nobody mapped is worth a line");
    }

    [Fact]
    public void An_interrupt_on_an_idle_hook_less_chat_does_not_restart_it()
    {
        _engine.Apply(Update("s1", SessionSignal.ToolUse));
        _time.Advance(TimeSpan.FromSeconds(11));
        _engine.SweepStale();
        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "thought for longer than the inferred window without writing");

        // Esc: the interrupt line is written now, so the same update also infers Working from that write.
        _engine.Apply(Update("s1", SessionSignal.ToolUse) with { Interrupted = true });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void A_transcript_first_seen_ending_in_an_interrupt_starts_idle()
    {
        _engine.Apply(Update("s1", SessionSignal.ToolUse) with { Interrupted = true });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "the turn it would have been Working for is the one Esc ended");
    }

    [Fact]
    public void An_interrupt_written_before_the_sweep_stamped_a_hook_less_chat_waiting_still_ends_it()
    {
        _engine.Apply(Update("s1", SessionSignal.ToolUse) with { PendingToolUse = true });
        _time.Advance(TimeSpan.FromSeconds(11));
        _engine.SweepStale();
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        // The Esc line was written 5 s before that sweep; the indexer got to it only now.
        _engine.Apply(Update("s1", SessionSignal.Stop, activity: _time.GetUtcNow().AddSeconds(-5)) with { Interrupted = true });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "without hooks the sweep's stamp is not newer evidence; the transcript ends with the interrupt");
    }

    /// <summary>Two sub-agents of one chat run tools at the same time; A's permission prompt must not be ended by B.</summary>
    [Fact]
    public void A_sub_agents_tool_use_does_not_end_the_waiting_of_another_sub_agents_prompt()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Agent") with { ToolUseId = "t0" });
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Read") with { AgentId = "b", ToolUseId = "tB" });
        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Read") with { AgentId = "b", ToolUseId = "tB" });
        // The permission_prompt Notification names no agent: A's Bash is the only tool use still open.
        _engine.Apply(Hook("Notification", SessionSignal.Notification) with { NotificationType = "permission_prompt", Message = "Claude needs your permission to use Bash" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Grep") with { AgentId = "b", ToolUseId = "tB2" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting, "B's tool use says nothing about A's prompt");
        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Grep") with { AgentId = "b", ToolUseId = "tB2" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working, "the prompt was answered: A's tool ran");
    }

    [Fact]
    public void A_permission_request_names_its_agent_and_the_notification_that_follows_keeps_it()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);
        // B starts a tool after the request; the Notification 6 s later names no agent and must not be pinned on B.
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Read") with { AgentId = "b", ToolUseId = "tB" });
        _engine.Apply(Hook("Notification", SessionSignal.Notification) with { NotificationType = "permission_prompt" });

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Read") with { AgentId = "b", ToolUseId = "tB" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting, "B's tool result is not A's answer");

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void The_waiting_sub_agents_stop_ends_the_waiting_and_the_parents_turn_shows_working()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Agent") with { ToolUseId = "t0" });
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        // The prompt is denied: the sub-agent ends without another tool use, then the parent gets its result.
        _engine.Apply(Hook("SubagentStop", signal: null) with { Informational = true, AgentId = "a" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working, "nobody waits once the waiting agent has stopped");
        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Agent") with { ToolUseId = "t0" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void A_single_agent_chat_ends_waiting_on_its_next_tool_use_as_before()
    {
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { ToolUseId = "t1" });
        _engine.Apply(Hook("Notification", SessionSignal.Notification) with { NotificationType = "permission_prompt" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash") with { ToolUseId = "t1" });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void The_late_start_of_the_very_step_that_waits_does_not_end_the_waiting()
    {
        // A question held in Raven's panel: the hook that asks it and the one that reports the step run side by side, so the
        // step's PreToolUse may land after the waiting began. Its PostToolUse, once answered, ends the waiting as always.
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "AskUserQuestion") with { ToolUseId = "t1" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "AskUserQuestion") with { ToolUseId = "t1" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "AskUserQuestion") with { ToolUseId = "t1" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void Another_step_s_start_still_ends_the_waiting()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "AskUserQuestion") with { ToolUseId = "t1" });

        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { ToolUseId = "t2" });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working, "the chat went on past its question");
    }

    [Fact]
    public void A_stop_ends_the_waiting_of_the_main_agent()
    {
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { ToolUseId = "t1" });
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "Bash") with { ToolUseId = "t1" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("Stop", SessionSignal.Stop));

        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle);
    }

    [Fact]
    public void The_main_agents_permission_request_is_the_main_agents_even_while_a_sub_agents_tool_is_open()
    {
        // A PermissionRequest without agent_id comes from the main agent; it must not be pinned on the sub-agent whose tool happens to be open.
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Edit") with { ToolUseId = "t1" });
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "b", ToolUseId = "tB" }); // B's long tool is the latest open one
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "Edit") with { ToolUseId = "t1" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "b", ToolUseId = "tB" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting, "B's tool result is not the answer to the main agent's prompt");

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Edit") with { ToolUseId = "t1" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working, "the main agent's own tool ran: the prompt was answered");
    }

    [Fact]
    public void Two_sub_agents_prompts_keep_the_chat_waiting_until_both_are_answered()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Write") with { AgentId = "b", ToolUseId = "tB" });
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "Write") with { AgentId = "b", ToolUseId = "tB" });

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Write") with { AgentId = "b", ToolUseId = "tB" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting, "A's prompt is still open");

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void After_a_restart_the_waiting_sub_agents_own_tool_use_ends_the_waiting_as_before()
    {
        // Which agent waits is not persisted: a restored Waiting ends on the first tool use, whoever sends it.
        var old = _time.GetUtcNow().AddMinutes(-2);
        _engine.Restore([new SessionSnapshot { SessionId = "s1", State = SessionState.Waiting, StartedAt = old, LastEventAt = old, StateSince = old, ClaudePid = 77 }]);

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working);
    }

    [Fact]
    public void An_agent_needs_input_notification_is_the_main_agents_and_its_next_tool_use_ends_it()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "b", ToolUseId = "tB" });
        _engine.Apply(Hook("Notification", SessionSignal.Notification) with { NotificationType = "agent_needs_input" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting);

        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Read") with { ToolUseId = "t2" });

        _engine.Get("s1")!.State.ShouldBe(SessionState.Working, "the dialog was in the main chat; its next own event ends the Waiting");
    }

    [Fact]
    public void A_stop_of_the_main_turn_keeps_the_chat_waiting_for_a_background_sub_agents_prompt()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Apply(Hook("PermissionRequest", SessionSignal.Notification, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });

        _engine.Apply(Hook("Stop", SessionSignal.Stop));
        _engine.Get("s1")!.State.ShouldBe(SessionState.Waiting, "the background agent's prompt still blocks it");

        _engine.Apply(Hook("PostToolUse", SessionSignal.ToolUse, tool: "Bash") with { AgentId = "a", ToolUseId = "tA" });
        _engine.Get("s1")!.State.ShouldBe(SessionState.Idle, "the prompt is answered and the main turn had already ended");
    }

    [Fact]
    public void A_claimed_chat_shows_on_the_claimed_tile_whatever_its_folder()
    {
        var other = Guid.NewGuid();
        _engine.Claim("s1", other);

        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "go", cwd: @"C:\Repo\App\other"));
        _engine.ReResolveWorkspaces();

        _engine.Get("s1")!.WorkspaceId.ShouldBe(other);
    }

    [Fact]
    public void A_claim_moves_a_chat_already_known()
    {
        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        var other = Guid.NewGuid();

        _engine.Claim("s1", other);

        _engine.Get("s1")!.WorkspaceId.ShouldBe(other);
        _changes[^1].Current.WorkspaceId.ShouldBe(other);
    }

    [Fact]
    public void A_claim_leaves_the_other_chats_to_their_folders()
    {
        _engine.Claim("s2", Guid.NewGuid());

        _engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));

        _engine.Get("s1")!.WorkspaceId.ShouldBe(AppId);
    }

    private static readonly Guid FullId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid InstallerId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly string[] FullFolders = [@"C:\Repo\App", @"C:\Repo\Docs"];
    private static readonly string[] InstallerFolders = [@"C:\Repo\App", @"C:\Repo\Tools"];

    /// <summary>Two multi-root workspaces that both start with C:\Repo\App, Full registered first (issue #80).</summary>
    private (SessionEngine Engine, FakeIdeWindows Windows) SharedRootEngine(IProcessProbe? probe = null)
    {
        var resolver = new WorkspaceResolver();
        resolver.SetRoots(
            [new WorkspaceRoot(FullId, @"C:\Repo\App"), new WorkspaceRoot(InstallerId, @"C:\Repo\App")],
            [new WorkspaceWindow(FullId, FullFolders), new WorkspaceWindow(InstallerId, InstallerFolders)]);
        var windows = new FakeIdeWindows();
        windows.Folders[100] = [@"c:\repo\app", @"c:\repo\tools"];
        windows.Folders[200] = [@"C:\Repo\Docs", @"C:\Repo\App"];
        return (new SessionEngine(_bus, resolver, _time, NullLogger<SessionEngine>.Instance, probe: probe, windows: windows), windows);
    }

    [Fact]
    public void A_stored_PID_another_process_took_is_not_looked_up()
    {
        // The chat's lookups never got through while its claude ran; then the claude ended and Windows gave its PID away.
        var probe = new FakeProcessProbe().Run(200, _time.GetUtcNow().AddMinutes(-5));
        var (engine, windows) = SharedRootEngine(probe);
        engine.Restore([Restored(InstallerId, claudePid: 200, windowFolders: null)]);
        probe.Run(200, _time.GetUtcNow().AddMinutes(1));

        engine.ReResolveWorkspaces();

        windows.Lookups.ShouldBe(0);
        engine.Get("s1")!.WindowFolders.ShouldBeNull();
    }

    [Fact]
    public void A_lookup_that_cannot_tell_is_tried_a_few_times_then_the_chat_keeps_its_window()
    {
        var (engine, windows) = SharedRootEngine();
        windows.Unreadable = true;

        for (var i = 0; i < SessionEngine.MaxWindowTries + 3; i++)
        {
            engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash", chain: [new ProcessRef(100, "claude.exe")]));
        }

        windows.Lookups.ShouldBe(SessionEngine.MaxWindowTries);
        engine.Get("s1")!.WorkspaceId.ShouldBe(FullId, "no window known: the folder rule");

        // A new claude for the chat (a resume) is looked up again.
        windows.Unreadable = false;
        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, chain: [new ProcessRef(200, "claude.exe")]));
        windows.Lookups.ShouldBe(SessionEngine.MaxWindowTries + 1);
    }

    [Fact]
    public void A_chat_in_the_window_of_the_second_of_two_workspaces_that_share_its_folder_shows_on_that_tile()
    {
        var (engine, _) = SharedRootEngine();

        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, chain: [new ProcessRef(100, "claude.exe"), new ProcessRef(90, "Code.exe")]));
        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "s2", chain: [new ProcessRef(200, "claude.exe")]));

        engine.Get("s1")!.WorkspaceId.ShouldBe(InstallerId);
        engine.Get("s2")!.WorkspaceId.ShouldBe(FullId);
    }

    [Fact]
    public void A_chat_outside_any_known_window_follows_its_folder()
    {
        var (engine, _) = SharedRootEngine();

        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, chain: [new ProcessRef(300, "claude.exe")]));
        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "s2"));

        engine.Get("s1")!.WorkspaceId.ShouldBe(FullId, "the first registered of the two");
        engine.Get("s1")!.WindowFolders.ShouldBeNull();
        engine.Get("s2")!.WorkspaceId.ShouldBe(FullId);
    }

    [Fact]
    public void A_chat_on_the_tile_its_folder_gave_it_moves_to_its_window_once_its_claude_is_known()
    {
        var (engine, _) = SharedRootEngine();
        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart));
        engine.Get("s1")!.WorkspaceId.ShouldBe(FullId);

        engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "go", chain: [new ProcessRef(100, "claude.exe")]));

        engine.Get("s1")!.WorkspaceId.ShouldBe(InstallerId);
    }

    [Fact]
    public void A_chat_stored_on_the_wrong_tile_moves_to_its_window_on_the_restart()
    {
        var (engine, _) = SharedRootEngine();
        engine.Restore([Restored(FullId, claudePid: 100, windowFolders: null)]);

        engine.ReResolveWorkspaces();

        engine.Get("s1")!.WorkspaceId.ShouldBe(InstallerId);
        engine.Get("s1")!.WindowFolders.ShouldBe([@"c:\repo\app", @"c:\repo\tools"]);
    }

    [Fact]
    public void A_chat_whose_claude_is_gone_stays_on_the_tile_of_its_window_after_a_restart()
    {
        var (engine, windows) = SharedRootEngine();
        engine.Restore([Restored(InstallerId, claudePid: null, windowFolders: InstallerFolders)]);

        engine.ReResolveWorkspaces();

        engine.Get("s1")!.WorkspaceId.ShouldBe(InstallerId);
        windows.Lookups.ShouldBe(0);
    }

    [Fact]
    public void The_window_is_looked_up_once_per_claude_process()
    {
        var (engine, windows) = SharedRootEngine();

        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, chain: [new ProcessRef(100, "claude.exe")]));
        engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "go", chain: [new ProcessRef(100, "claude.exe")]));
        engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash"));
        engine.ReResolveWorkspaces();
        windows.Lookups.ShouldBe(1);

        // A resume of the chat in the other window.
        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, chain: [new ProcessRef(200, "claude.exe")]));

        windows.Lookups.ShouldBe(2);
        engine.Get("s1")!.WorkspaceId.ShouldBe(FullId);
    }

    [Fact]
    public void A_claimed_chat_is_not_looked_up_the_claim_decides_its_tile()
    {
        var (engine, windows) = SharedRootEngine();
        engine.Claim("s1", FullId);

        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, chain: [new ProcessRef(100, "claude.exe")]));
        engine.ReResolveWorkspaces();

        engine.Get("s1")!.WorkspaceId.ShouldBe(FullId);
        windows.Lookups.ShouldBe(0);
    }

    [Fact]
    public void A_lookup_that_could_not_read_the_system_keeps_the_chats_window_and_is_tried_again()
    {
        var (engine, windows) = SharedRootEngine();
        engine.Restore([Restored(InstallerId, claudePid: 100, windowFolders: InstallerFolders)]);
        windows.Unreadable = true;

        engine.ReResolveWorkspaces();
        engine.Get("s1")!.WorkspaceId.ShouldBe(InstallerId);
        engine.Get("s1")!.WindowFolders.ShouldBe(InstallerFolders);

        windows.Unreadable = false;
        windows.Folders[100] = FullFolders; // to see the second lookup land
        engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "go", chain: [new ProcessRef(100, "claude.exe")]));

        windows.Lookups.ShouldBe(2);
        engine.Get("s1")!.WorkspaceId.ShouldBe(FullId);
    }

    [Fact]
    public void A_lookup_that_finds_no_window_keeps_the_chats_window()
    {
        // The chat resumed in a terminal, or its PID went to another process while the app was down.
        var (engine, windows) = SharedRootEngine();
        engine.Restore([Restored(InstallerId, claudePid: 300, windowFolders: InstallerFolders)]);

        engine.ReResolveWorkspaces();

        windows.Lookups.ShouldBe(1);
        engine.Get("s1")!.WorkspaceId.ShouldBe(InstallerId);
        engine.Get("s1")!.WindowFolders.ShouldBe(InstallerFolders);
    }

    [Fact]
    public void The_lookup_gets_the_processes_the_hook_event_names_above_the_claude()
    {
        var (engine, windows) = SharedRootEngine();

        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart,
            chain: [new ProcessRef(7, "cmd.exe"), new ProcessRef(100, "claude.exe"), new ProcessRef(90, "Code.exe"), new ProcessRef(80, "Code.exe")]));
        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "s2", chain: [new ProcessRef(200, "claude.exe")]));

        windows.AncestorsSeen.Count.ShouldBe(2);
        windows.AncestorsSeen[0].ShouldBe([90, 80]);
        windows.AncestorsSeen[1].ShouldBeNull("the chain ends at the claude: the lookup reads the processes itself");
    }

    [Fact]
    public void The_window_is_looked_up_outside_the_engines_lock_so_the_UI_can_read_meanwhile()
    {
        var (engine, windows) = SharedRootEngine();
        engine.Restore([Restored(InstallerId, claudePid: 200, windowFolders: null)]);
        var readsMeanwhile = new List<bool>();
        windows.DuringLookup = () => readsMeanwhile.Add(Task.Run(() => engine.Snapshots).Wait(TimeSpan.FromSeconds(5)));

        engine.ReResolveWorkspaces();
        engine.Apply(Hook("SessionStart", SessionSignal.SessionStart, session: "s2", chain: [new ProcessRef(100, "claude.exe")]));

        readsMeanwhile.ShouldBe([true, true]);
        engine.Get("s1")!.WorkspaceId.ShouldBe(FullId);
        engine.Get("s2")!.WorkspaceId.ShouldBe(InstallerId);
    }

    [Fact]
    public void The_same_folders_found_again_change_nothing()
    {
        var (engine, windows) = SharedRootEngine();
        engine.Restore([Restored(InstallerId, claudePid: 100, windowFolders: [@"c:\repo\app", @"c:\repo\tools"])]);
        var before = _changes.Count;

        engine.ReResolveWorkspaces();

        windows.Lookups.ShouldBe(1);
        _changes.Count.ShouldBe(before);
    }

    private SessionSnapshot Restored(Guid workspaceId, int? claudePid, IReadOnlyList<string>? windowFolders) => new()
    {
        SessionId = "s1",
        WorkspaceId = workspaceId,
        State = SessionState.Idle,
        StartedAt = _time.GetUtcNow(),
        LastEventAt = _time.GetUtcNow(),
        StateSince = _time.GetUtcNow(),
        Cwd = @"C:\Repo\App",
        Title = "Installer pull request",
        ClaudePid = claudePid,
        WindowFolders = windowFolders,
    };

    private sealed class FakeIdeWindows : IIdeWindows
    {
        public Dictionary<int, IReadOnlyList<string>> Folders { get; } = [];

        public int Lookups { get; private set; }

        public bool Unreadable { get; set; }

        public List<IReadOnlyList<int>?> AncestorsSeen { get; } = [];

        public Action? DuringLookup { get; set; }

        public bool TryFoldersOf(int claudePid, IReadOnlyList<int>? ancestors, out IReadOnlyList<string>? folders)
        {
            Lookups++;
            DuringLookup?.Invoke();
            AncestorsSeen.Add(ancestors);
            folders = Unreadable ? null : Folders.GetValueOrDefault(claudePid);
            return !Unreadable;
        }
    }

    [Fact]
    public void A_turn_that_ends_on_an_API_error_is_marked_until_the_next_prompt_or_turn_end()
    {
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "do it"));
        _engine.Apply(Hook("StopFailure", SessionSignal.Stop));

        var failed = _engine.Get("s1").ShouldNotBeNull();
        failed.State.ShouldBe(SessionState.Idle);
        failed.TurnFailed.ShouldBeTrue();

        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "again"));
        _engine.Get("s1")!.TurnFailed.ShouldBeFalse();
        _engine.Apply(Hook("Stop", SessionSignal.Stop));
        _engine.Get("s1")!.TurnFailed.ShouldBeFalse();
    }

    /// <summary>#306: a turn's start is its prompt, so a chat that waited and works again has not started a new turn.</summary>
    [Fact]
    public void A_prompt_stamps_the_turn_start_and_a_tool_use_keeps_it()
    {
        var first = _time.GetUtcNow();
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "do it"));
        _time.Advance(TimeSpan.FromSeconds(5));
        _engine.Apply(Hook("PreToolUse", SessionSignal.ToolUse, tool: "Bash"));

        _engine.Get("s1")!.TurnStartedAt.ShouldBe(first);

        _time.Advance(TimeSpan.FromSeconds(5));
        _engine.Apply(Hook("UserPromptSubmit", SessionSignal.PromptSubmit, prompt: "again"));
        _engine.Get("s1")!.TurnStartedAt.ShouldBe(_time.GetUtcNow());
    }
}
