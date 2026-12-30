namespace CodeSwitchX.Core.Yard;

public enum ReportSpan
{
    Day,
    Week,
}

/// <summary>What a report says of one project; "" for what there is nothing of.</summary>
/// <param name="Open">What stayed open when the day, or the week, was over: not how it stands now.</param>
public sealed record ReportPart(string Project, string Done, string Decided, string Open);

/// <summary>The report of a day, or of a week from Monday to Sunday (#537).</summary>
/// <param name="First">The day, or the week's Monday, as <see cref="WorkDay"/> counts them.</param>
/// <param name="Parts">One per project, the weightiest first. None for a week whose report the user deleted: it is not written again.</param>
/// <param name="Lines">How many lines of the record it was written of; 0 for a week's, which is written of its days' reports.</param>
public sealed record DayReport(ReportSpan Span, DateOnly First, IReadOnlyList<ReportPart> Parts, int Lines, DateTimeOffset WrittenAt)
{
    public DateOnly Last => Span == ReportSpan.Week ? First.AddDays(6) : First;
}

/// <summary>The reports CodeSwitchX has written of the user's days and weeks (#537). Thread-safe.</summary>
public interface IDayReports
{
    /// <summary>By their first days, the oldest first, a week before its Monday.</summary>
    IReadOnlyList<DayReport> All { get; }

    /// <summary>They could not be read at the start: none is there, though there may be some.</summary>
    bool IsUnread { get; }

    /// <summary>One was written, or a day was deleted. On any thread.</summary>
    event Action? Changed;

    /// <summary>
    /// Deletes a report for good. With a day goes all that the record and the talk have of it, and the report of its week, which is written again of the days that are left. Never faults.
    /// </summary>
    /// <returns>Whether it is gone from the database too.</returns>
    Task<bool> DeleteAsync(ReportSpan span, DateOnly first);
}
