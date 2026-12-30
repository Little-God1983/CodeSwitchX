using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Data.Tests;

/// <summary>#537: the reports of the days and weeks in the database.</summary>
public sealed class DayReportStoreTests : IAsyncLifetime
{
    private static readonly DateOnly Monday = new(2026, 12, 21);
    private static readonly DateTimeOffset At = new(2026, 12, 30, 5, 0, 0, TimeSpan.Zero);

    private readonly SqliteFixture _db = new();
    private IDayReportStore _store = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _db.InitializeAsync();
        _store = _db.Get<IDayReportStore>();
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private static DayReport Report(ReportSpan span, DateOnly first, string done) => new(span, first, [new("Atlas", done, "the timer goes", ""), new("", "\"Pläne\" | more", "", "which")], 7, At);

    [Fact]
    public async Task A_report_comes_back_whole_and_a_day_and_its_week_stand_beside_each_other()
    {
        await _store.SaveAsync(Report(ReportSpan.Week, Monday, "the week"), Ct);
        await _store.SaveAsync(Report(ReportSpan.Day, Monday, "the day"), Ct);

        var loaded = await _store.LoadAsync(Ct);

        loaded.Count.ShouldBe(2);
        var day = loaded.Single(r => r.Span == ReportSpan.Day);
        day.Parts.ShouldBe(Report(ReportSpan.Day, Monday, "the day").Parts);
        (day.First, day.Lines, day.WrittenAt).ShouldBe((Monday, 7, At));
    }

    [Fact]
    public async Task One_that_is_written_anew_takes_the_place_of_the_old()
    {
        await _store.SaveAsync(Report(ReportSpan.Day, Monday, "first"), Ct);
        await _store.SaveAsync(Report(ReportSpan.Day, Monday, "second"), Ct);

        (await _store.LoadAsync(Ct)).ShouldHaveSingleItem().Parts[0].Done.ShouldBe("second");
    }

    [Fact]
    public async Task Old_days_go_and_weeks_stay_until_they_are_deleted()
    {
        await _store.SaveAsync(Report(ReportSpan.Week, Monday.AddDays(-700), "an old week"), Ct);
        await _store.SaveAsync(Report(ReportSpan.Day, Monday.AddDays(-1), "an old day"), Ct);
        await _store.SaveAsync(Report(ReportSpan.Day, Monday, "a day"), Ct);

        await _store.PruneDaysAsync(Monday, Ct);
        (await _store.LoadAsync(Ct)).Select(r => r.Parts[0].Done).ShouldBe(["an old week", "a day"]);

        await _store.DeleteAsync(ReportSpan.Week, Monday.AddDays(-700), Ct);
        (await _store.LoadAsync(Ct)).Select(r => r.Parts[0].Done).ShouldBe(["a day"]);
    }
}
