using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Persistence;

/// <summary>Where the record of the days is kept (#536).</summary>
public interface IDayRecordStore
{
    /// <summary>All lines, the oldest first.</summary>
    Task<IReadOnlyList<DayLine>> LoadAsync(CancellationToken ct = default);

    Task AddAsync(DayLine line, CancellationToken ct = default);

    /// <summary>Drops the lines from <paramref name="from"/> on and before <paramref name="to"/>, but not the mark of a deleted day (<see cref="DayLineKind.Deleted"/>).</summary>
    Task DeleteAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default);

    /// <summary>Drops the lines of before <paramref name="olderThan"/>.</summary>
    Task PruneAsync(DateTimeOffset olderThan, CancellationToken ct = default);
}
