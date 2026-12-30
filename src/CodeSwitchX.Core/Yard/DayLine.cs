namespace CodeSwitchX.Core.Yard;

/// <summary>What a line of the record of the day tells (#536). Stored by its name.</summary>
public enum DayLineKind
{
    /// <summary>A chat's turn is over: <see cref="DayLine.Asked"/> is what it was asked, <see cref="DayLine.Text"/> what came of it.</summary>
    Turn,

    /// <summary>Raven sent a chat this, word for word.</summary>
    Sent,

    /// <summary>The user answered a chat's question, or its permission prompt: <see cref="DayLine.Asked"/> is that, <see cref="DayLine.Text"/> their answer.</summary>
    Answered,

    /// <summary>The user decided this in the talk with Raven, in a small model's words.</summary>
    Decided,

    /// <summary>They left this open there.</summary>
    Open,

    /// <summary>The user deleted this day (#537): nothing of it is taken in again, as a turn the chat ledger tells once more at the next start. Not one of <see cref="IDayRecord.Lines"/>.</summary>
    Deleted,
}

/// <summary>A line of the record of the day (#536).</summary>
/// <param name="WorkspaceId">Null for what was said of no project.</param>
/// <param name="Project">Its name then: the project may be gone by the time the line is read. "" for none.</param>
/// <param name="SessionId">The chat it is of; null for what was said in the talk.</param>
public sealed record DayLine(DateTimeOffset At, DayLineKind Kind, Guid? WorkspaceId, string Project, string? SessionId, string Text)
{
    /// <summary>What the chat's work is about, or its title where nobody can say; null for what was said in the talk.</summary>
    public string? About { get; init; }

    public string? Asked { get; init; }
}

/// <summary>The record of the days (#536): a line for all that was finished, sent, answered and decided, kept for 30 days. Beside the chat ledger, which has where each chat stands. Thread-safe.</summary>
public interface IDayRecord
{
    /// <summary>All there is, the oldest first.</summary>
    IReadOnlyList<DayLine> Lines { get; }

    /// <summary>What there was before could not be read at the start: nothing is known of it.</summary>
    bool IsUnread { get; }

    /// <summary>A turn that is in it already is not added again.</summary>
    void Add(DayLine line);

    /// <summary>Deletes all there is of the day, for good: a line of it that comes later is not taken in. Never faults.</summary>
    /// <returns>Whether it is gone from the database too.</returns>
    Task<bool> DeleteDayAsync(DateOnly day);

    /// <summary>Completes once all that was added before is in the record, and saved or known to be unsaved. Never faults.</summary>
    Task FlushAsync();
}
