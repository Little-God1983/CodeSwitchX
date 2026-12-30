using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Persistence;

/// <summary>Where the reports of the days and weeks are kept (#537).</summary>
public interface IDayReportStore
{
    Task<IReadOnlyList<DayReport>> LoadAsync(CancellationToken ct = default);

    /// <summary>In the place of the one of the same day or week, if there is one.</summary>
    Task SaveAsync(DayReport report, CancellationToken ct = default);

    Task DeleteAsync(ReportSpan span, DateOnly first, CancellationToken ct = default);

    /// <summary>Drops the days of before <paramref name="before"/>. The weeks stay.</summary>
    Task PruneDaysAsync(DateOnly before, CancellationToken ct = default);
}
