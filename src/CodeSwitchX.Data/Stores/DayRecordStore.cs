using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchX.Data.Stores;

public sealed class DayRecordStore : IDayRecordStore
{
    /// <summary>The kinds this version knows.</summary>
    private static readonly DayLineKind[] Kinds = Enum.GetValues<DayLineKind>();

    private readonly IDbContextFactory<CodeSwitchXDbContext> _factory;

    public DayRecordStore(IDbContextFactory<CodeSwitchXDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<IReadOnlyList<DayLine>> LoadAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        // A kind a later version wrote is none of these, and reading its row would throw: the database leaves it out.
        var rows = await db.DayLines.AsNoTracking().Where(l => Kinds.Contains(l.Kind)).OrderBy(l => l.At).ThenBy(l => l.Id).ToListAsync(ct);
        return [.. rows.Select(r => r.ToLine())];
    }

    public async Task AddAsync(DayLine line, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        db.DayLines.Add(DayLineRecord.FromLine(line));
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.DayLines.Where(l => l.At >= from && l.At < to && l.Kind != DayLineKind.Deleted).ExecuteDeleteAsync(ct);
    }

    public async Task PruneAsync(DateTimeOffset olderThan, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.DayLines.Where(l => l.At < olderThan).ExecuteDeleteAsync(ct);
    }
}
