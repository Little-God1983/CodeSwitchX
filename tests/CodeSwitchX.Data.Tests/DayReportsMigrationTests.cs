using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CodeSwitchX.Data.Tests;

/// <summary>#537: a database of the version before, with a record.</summary>
public sealed class DayReportsMigrationTests : IAsyncLifetime
{
    private readonly SqliteFixture _db = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task A_database_of_before_the_reports_is_upgraded_with_its_record()
    {
        await using (var db = await _db.Get<IDbContextFactory<CodeSwitchXDbContext>>().CreateDbContextAsync(Ct))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261230035544_DayRecord", Ct);
        }

        var line = new DayLine(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero), DayLineKind.Turn, null, "Harbor", "docs", "online");
        await _db.Get<IDayRecordStore>().AddAsync(line, Ct);
        await _db.InitializeAsync();
        await _db.InitializeAsync();
        (await _db.Get<IDayRecordStore>().LoadAsync(Ct)).ShouldBe([line]);
        var reports = _db.Get<IDayReportStore>();
        (await reports.LoadAsync(Ct)).ShouldBeEmpty();
        var mark = new DayReport(ReportSpan.Week, new DateOnly(2026, 12, 21), [], 0, line.At);
        await reports.SaveAsync(mark, Ct);
        await reports.SaveAsync(new DayReport(ReportSpan.Day, new DateOnly(2025, 12, 29), [new("Harbor", "a", "", "")], 1, line.At), Ct);
        await reports.SaveAsync(new DayReport(ReportSpan.Day, new DateOnly(2025, 12, 30), [new("Harbor", "a", "", "")], 1, line.At), Ct);
        await reports.PruneDaysAsync(new DateOnly(2025, 12, 30), Ct);
        (await reports.LoadAsync(Ct)).Select(r => (r.Span, r.First)).ShouldBe([(ReportSpan.Day, new DateOnly(2025, 12, 30)), (ReportSpan.Week, new DateOnly(2026, 12, 21))]);
    }
}
