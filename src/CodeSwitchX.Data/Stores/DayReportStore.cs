using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchX.Data.Stores;

public sealed class DayReportStore : IDayReportStore
{
    private readonly IDbContextFactory<CodeSwitchXDbContext> _factory;

    public DayReportStore(IDbContextFactory<CodeSwitchXDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<IReadOnlyList<DayReport>> LoadAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var rows = await db.DayReports.AsNoTracking().OrderBy(r => r.First).ToListAsync(ct);
        return [.. rows.Select(r => r.ToReport())];
    }

    public async Task SaveAsync(DayReport report, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var row = DayReportRecord.FromReport(report);
        if (await db.DayReports.AsNoTracking().AnyAsync(r => r.Span == row.Span && r.First == row.First, ct))
        {
            db.DayReports.Update(row);
        }
        else
        {
            db.DayReports.Add(row);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(ReportSpan span, DateOnly first, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.DayReports.Where(r => r.Span == span && r.First == first).ExecuteDeleteAsync(ct);
    }

    public async Task PruneDaysAsync(DateOnly before, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.DayReports.Where(r => r.Span == ReportSpan.Day && r.First < before).ExecuteDeleteAsync(ct);
    }
}
