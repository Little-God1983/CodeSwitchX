using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Tests.Sessions;

public class SessionRecordTests
{
    [Fact]
    public void The_latest_context_survives_the_record_with_its_one_hour_cache_writes()
    {
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Idle,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch,
            StateSince = DateTimeOffset.UnixEpoch,
            LatestContext = new TokenUsage(100, 20, 300, 3000, CacheWrite1h: 200),
        };

        SessionRecord.FromSnapshot(snapshot).ToSnapshot().LatestContext.ShouldBe(snapshot.LatestContext);
    }

    [Fact]
    public void The_folders_of_the_chats_window_survive_the_record()
    {
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Idle,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch,
            StateSince = DateTimeOffset.UnixEpoch,
            WindowFolders = [@"e:\Repos\DiffusionNexus.Installer.SDK", @"e:\Repos\DiffusionNexus.Tools"],
        };

        SessionRecord.FromSnapshot(snapshot).ToSnapshot().WindowFolders.ShouldBe(snapshot.WindowFolders);
        SessionRecord.FromSnapshot(snapshot with { WindowFolders = null }).ToSnapshot().WindowFolders.ShouldBeNull();
    }

    [Fact]
    public void The_last_use_survives_the_record()
    {
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Idle,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch.AddHours(2),
            StateSince = DateTimeOffset.UnixEpoch,
            LastUseAt = DateTimeOffset.UnixEpoch.AddHours(1),
        };

        SessionRecord.FromSnapshot(snapshot).ToSnapshot().LastUseAt.ShouldBe(snapshot.LastUseAt);
        SessionRecord.FromSnapshot(snapshot with { LastUseAt = null }).ToSnapshot().LastUseAt.ShouldBeNull();
    }

    [Fact]
    public void What_keeps_a_chat_working_through_a_restart_survives_the_record()
    {
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Working,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch,
            StateSince = DateTimeOffset.UnixEpoch,
            OpenJobs = ["b1", "a2"],
            TurnOverAt = DateTimeOffset.UnixEpoch.AddHours(1),
            AwaitingToolResult = true,
        };

        var back = SessionRecord.FromSnapshot(snapshot).ToSnapshot();

        back.OpenJobs.ShouldBe(["b1", "a2"]);
        back.TurnOverAt.ShouldBe(snapshot.TurnOverAt);
        back.AwaitingToolResult.ShouldBeTrue();

        var none = SessionRecord.FromSnapshot(snapshot with { OpenJobs = [], TurnOverAt = null, AwaitingToolResult = false }).ToSnapshot();
        none.OpenJobs.ShouldBeEmpty();
        none.TurnOverAt.ShouldBeNull();
        none.AwaitingToolResult.ShouldBeFalse();
    }

    [Fact]
    public void Whom_a_waiting_chat_waits_for_survives_the_record()
    {
        // #401: a restart forgot which agents' prompts held the chat Waiting, so any agent's step ended the Waiting.
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Waiting,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch,
            StateSince = DateTimeOffset.UnixEpoch,
            WaitingAgents = "a1\nmain",
            WaitingTurnEnded = true,
        };

        var back = SessionRecord.FromSnapshot(snapshot).ToSnapshot();
        back.WaitingAgents.ShouldBe("a1\nmain");
        back.WaitingTurnEnded.ShouldBeTrue();

        var none = SessionRecord.FromSnapshot(snapshot with { WaitingAgents = null, WaitingTurnEnded = false }).ToSnapshot();
        none.WaitingAgents.ShouldBeNull();
        none.WaitingTurnEnded.ShouldBeFalse();
    }

    [Fact]
    public void The_wait_for_a_turn_that_reacts_to_a_job_s_end_survives_the_record()
    {
        // #395: a restart while a background agent's prompt held the chat Waiting lost the wait, and the chat stayed Working.
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Waiting,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch,
            StateSince = DateTimeOffset.UnixEpoch,
            JobsEndedAt = DateTimeOffset.UnixEpoch.AddHours(1),
        };

        SessionRecord.FromSnapshot(snapshot).ToSnapshot().JobsEndedAt.ShouldBe(snapshot.JobsEndedAt);
        SessionRecord.FromSnapshot(snapshot with { JobsEndedAt = null }).ToSnapshot().JobsEndedAt.ShouldBeNull();
    }

    [Fact]
    public void The_last_request_survives_the_record()
    {
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Idle,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch.AddHours(2),
            StateSince = DateTimeOffset.UnixEpoch,
            LastRequestAt = DateTimeOffset.UnixEpoch.AddHours(1),
        };

        SessionRecord.FromSnapshot(snapshot).ToSnapshot().LastRequestAt.ShouldBe(snapshot.LastRequestAt);
        SessionRecord.FromSnapshot(snapshot with { LastRequestAt = null }).ToSnapshot().LastRequestAt.ShouldBeNull();
    }

    /// <summary>#499: apart from the very last one, which can be a keep-alive ping's.</summary>
    [Fact]
    public void The_last_request_that_was_a_use_survives_the_record()
    {
        var snapshot = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Idle,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch.AddHours(2),
            StateSince = DateTimeOffset.UnixEpoch,
            LastRequestAt = DateTimeOffset.UnixEpoch.AddHours(2),
            LastUseRequestAt = DateTimeOffset.UnixEpoch.AddHours(1),
        };

        var back = SessionRecord.FromSnapshot(snapshot).ToSnapshot();

        back.LastUseRequestAt.ShouldBe(snapshot.LastUseRequestAt);
        back.LastRequestAt.ShouldBe(snapshot.LastRequestAt);
        SessionRecord.FromSnapshot(snapshot with { LastUseRequestAt = null }).ToSnapshot().LastUseRequestAt.ShouldBeNull();
    }

    [Fact]
    public void Each_fact_that_shows_a_chat_held_a_conversation_survives_the_record()
    {
        var bare = new SessionSnapshot
        {
            SessionId = "s1",
            State = SessionState.Ended,
            StartedAt = DateTimeOffset.UnixEpoch,
            LastEventAt = DateTimeOffset.UnixEpoch,
            StateSince = DateTimeOffset.UnixEpoch,
        };

        SessionRecord.FromSnapshot(bare).ToSnapshot().HeldConversation.ShouldBeFalse();
        SessionRecord.FromSnapshot(bare with { Title = "fix the build" }).ToSnapshot().HeldConversation.ShouldBeTrue();
        SessionRecord.FromSnapshot(bare with { LatestContext = new TokenUsage(10, 20, 0, 0, 0) }).ToSnapshot().HeldConversation.ShouldBeTrue();
        SessionRecord.FromSnapshot(bare with { LastToolName = "Bash" }).ToSnapshot().HeldConversation.ShouldBeTrue();

        // The query the store runs (#276) answers the same.
        var held = SessionRecord.HeldConversation.Compile();
        foreach (var snapshot in new[] { bare, bare with { Title = "t" }, bare with { LastToolName = "Bash" }, bare with { LatestContext = new TokenUsage(0, 0, 0, 0, 7) },
                     bare with { LatestContext = new TokenUsage(0, 0, 0, 3, 0) } })
        {
            held(SessionRecord.FromSnapshot(snapshot)).ShouldBe(snapshot.HeldConversation);
        }
    }
}
