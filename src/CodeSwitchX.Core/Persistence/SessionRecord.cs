using System.Linq.Expressions;
using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Persistence;

public sealed class SessionRecord
{
    public string Id { get; set; } = string.Empty;
    public Guid? WorkspaceId { get; set; }
    public string? Title { get; set; }
    public bool TitleLocked { get; set; }
    public SessionState State { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset LastEventAt { get; set; }

    /// <summary><see cref="SessionSnapshot.LastUseAt"/>; null in a row stored before #278.</summary>
    public DateTimeOffset? LastUseAt { get; set; }
    public DateTimeOffset StateSince { get; set; }

    /// <summary><see cref="SessionSnapshot.LastRequestAt"/>; null in a row stored before #331.</summary>
    public DateTimeOffset? LastRequestAt { get; set; }

    /// <summary><see cref="SessionSnapshot.LastUseRequestAt"/>; null in a row stored before #499.</summary>
    public DateTimeOffset? LastUseRequestAt { get; set; }

    /// <summary><see cref="SessionSnapshot.OpenJobs"/>, one id per line; null for none.</summary>
    public string? OpenJobs { get; set; }

    /// <summary><see cref="SessionSnapshot.TurnOverAt"/>.</summary>
    public DateTimeOffset? TurnOverAt { get; set; }

    /// <summary><see cref="SessionSnapshot.JobsEndedAt"/>; null in a row stored before #395.</summary>
    public DateTimeOffset? JobsEndedAt { get; set; }

    /// <summary><see cref="SessionSnapshot.WaitingAgents"/>; null in a row stored before #401.</summary>
    public string? WaitingAgents { get; set; }

    /// <summary><see cref="SessionSnapshot.WaitingTurnEnded"/>.</summary>
    public bool WaitingTurnEnded { get; set; }

    /// <summary><see cref="SessionSnapshot.AwaitingToolResult"/>.</summary>
    public bool AwaitingToolResult { get; set; }
    public string? Cwd { get; set; }
    public string? TranscriptPath { get; set; }
    public string? Model { get; set; }
    public string? LastToolName { get; set; }
    public string? LastNotification { get; set; }
    public bool Inferred { get; set; }
    public int? ClaudePid { get; set; }

    /// <summary><see cref="SessionSnapshot.WindowFolders"/>, one path per line (no Windows path holds a line break).</summary>
    public string? WindowFolders { get; set; }
    public long ContextInput { get; set; }
    public long ContextOutput { get; set; }
    public long ContextCacheWrite { get; set; }
    public long ContextCacheRead { get; set; }
    public long ContextCacheWrite1h { get; set; }

    /// <summary>
    /// <see cref="SessionSnapshot.HeldConversation"/> as a query the database can run: the stored chat held a conversation.
    /// SessionRecordTests holds the two to the same answer.
    /// </summary>
    public static readonly Expression<Func<SessionRecord, bool>> HeldConversation = s => s.Title != null || s.LastToolName != null
        || s.ContextInput != 0 || s.ContextOutput != 0 || s.ContextCacheWrite != 0 || s.ContextCacheRead != 0 || s.ContextCacheWrite1h != 0;

    public static SessionRecord FromSnapshot(SessionSnapshot s)
    {
        var record = new SessionRecord { Id = s.SessionId };
        record.UpdateFrom(s);
        return record;
    }

    public void UpdateFrom(SessionSnapshot s)
    {
        WorkspaceId = s.WorkspaceId;
        Title = s.Title;
        TitleLocked = s.TitleLocked;
        State = s.State;
        StartedAt = s.StartedAt;
        LastEventAt = s.LastEventAt;
        LastUseAt = s.LastUseAt;
        StateSince = s.StateSince;
        LastRequestAt = s.LastRequestAt;
        LastUseRequestAt = s.LastUseRequestAt;
        OpenJobs = s.OpenJobs.Count > 0 ? string.Join('\n', s.OpenJobs) : null;
        TurnOverAt = s.TurnOverAt;
        JobsEndedAt = s.JobsEndedAt;
        WaitingAgents = s.WaitingAgents;
        WaitingTurnEnded = s.WaitingTurnEnded;
        AwaitingToolResult = s.AwaitingToolResult;
        Cwd = s.Cwd;
        TranscriptPath = s.TranscriptPath;
        Model = s.Model;
        LastToolName = s.LastToolName;
        LastNotification = s.LastNotification;
        Inferred = s.Inferred;
        ClaudePid = s.ClaudePid;
        WindowFolders = s.WindowFolders is { } folders ? string.Join('\n', folders) : null;
        ContextInput = s.LatestContext.Input;
        ContextOutput = s.LatestContext.Output;
        ContextCacheWrite = s.LatestContext.CacheWrite;
        ContextCacheRead = s.LatestContext.CacheRead;
        ContextCacheWrite1h = s.LatestContext.CacheWrite1h;
    }

    public SessionSnapshot ToSnapshot() => new()
    {
        SessionId = Id,
        WorkspaceId = WorkspaceId,
        Title = Title,
        TitleLocked = TitleLocked,
        State = State,
        StartedAt = StartedAt,
        LastEventAt = LastEventAt,
        LastUseAt = LastUseAt,
        StateSince = StateSince,
        LastRequestAt = LastRequestAt,
        LastUseRequestAt = LastUseRequestAt,
        OpenJobs = OpenJobs?.Split('\n', StringSplitOptions.RemoveEmptyEntries) ?? [],
        TurnOverAt = TurnOverAt,
        JobsEndedAt = JobsEndedAt,
        WaitingAgents = WaitingAgents,
        WaitingTurnEnded = WaitingTurnEnded,
        AwaitingToolResult = AwaitingToolResult,
        Cwd = Cwd,
        TranscriptPath = TranscriptPath,
        Model = Model,
        LastToolName = LastToolName,
        LastNotification = LastNotification,
        Inferred = Inferred,
        ClaudePid = ClaudePid,
        WindowFolders = WindowFolders?.Split('\n', StringSplitOptions.RemoveEmptyEntries),
        LatestContext = new TokenUsage(ContextInput, ContextOutput, ContextCacheWrite, ContextCacheRead, ContextCacheWrite1h),
    };
}
