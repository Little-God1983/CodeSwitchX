using System.IO;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#537: the reports of the days and weeks, written by themselves. It is Wednesday, 30 December, nine in the morning.</summary>
public sealed class DayReportsTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 12, 30);
    private static readonly DateOnly Yesterday = new(2026, 12, 29);
    private static readonly DateOnly LastMonday = new(2026, 12, 21);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeBrain _writer = new();
    private readonly FakeDayRecord _record = new();
    private readonly FakeReportStore _store = new();
    private readonly ListLogger<DayReports> _log = new();
    private readonly List<DayReports> _all = [];

    public DayReportsTests() => Writes("Harbor | The pages are online. | The banner stays green. | Which lamp to buy.");

    public void Dispose() => _all.ForEach(r => r.Dispose());

    private void Writes(params string[] lines) => _writer.Answer = _ => [new BrainText(string.Join('\n', lines))];

    private void Was(DateOnly day, string text = "the pages are online", int hour = 12) =>
        _record.Add(new DayLine(new DateTimeOffset(day.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.Zero), DayLineKind.Turn, null, "Harbor", "docs", text) { Asked = "publish them" });

    private async Task<DayReports> ReportsAsync(TimeSpan? wait = null)
    {
        var reports = new DayReports(_store, _record, _writer, talk: null, _time, _log);
        _all.Add(reports);
        await Patience.Shared.WithinAsync(reports.FlushAsync());
        await PassAsync(reports, wait ?? DayReports.FirstRound);
        return reports;
    }

    private async Task PassAsync(DayReports reports, TimeSpan time)
    {
        _time.Advance(time);
        await Patience.Shared.WithinAsync(reports.FlushAsync());
    }

    [Fact]
    public async Task A_day_that_is_over_has_a_report_and_today_none()
    {
        Was(Yesterday);
        Was(Today, "the lamp is lit", hour: 8);

        var reports = await ReportsAsync();

        var report = reports.All.ShouldHaveSingleItem();
        (report.Span, report.First, report.Lines, report.WrittenAt).ShouldBe((ReportSpan.Day, Yesterday, 1, _time.GetUtcNow()));
        report.Parts.ShouldBe([new ReportPart("Harbor", "The pages are online.", "The banner stays green.", "Which lamp to buy.")]);
        _store.Saved.ShouldBe([report]);
        _writer.Asked.ShouldHaveSingleItem().ShouldBe("The record of Tuesday 29 December, oldest first:\n12:00 In Harbor: asked \"publish them\"; the pages are online.\n");
    }

    [Fact]
    public async Task Past_midnight_it_is_still_that_day_until_four()
    {
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 31, 3, 40, 0, TimeSpan.Zero));
        Was(Today);
        var reports = await ReportsAsync();
        reports.All.ShouldBeEmpty();

        await PassAsync(reports, TimeSpan.FromMinutes(20));

        reports.All.ShouldHaveSingleItem().First.ShouldBe(Today);
    }

    [Fact]
    public async Task Without_work_there_is_none_and_nothing_is_asked()
    {
        var reports = await ReportsAsync();

        reports.All.ShouldBeEmpty();
        _writer.Asked.ShouldBeEmpty();
    }

    /// <summary>The app was closed for two weeks, or has the reports for the first time.</summary>
    [Fact]
    public async Task All_that_are_missing_are_written_the_last_day_first_and_a_week_after_its_days()
    {
        Was(LastMonday);
        Was(LastMonday.AddDays(6));
        Was(Yesterday);

        var reports = await ReportsAsync();

        _store.Saved.Select(r => (r.Span, r.First)).ShouldBe(
            [(ReportSpan.Day, Yesterday), (ReportSpan.Day, LastMonday.AddDays(6)), (ReportSpan.Day, LastMonday), (ReportSpan.Week, LastMonday)]);
        _writer.Asked[^1].ShouldBe("""
            The reports of the days of the week from Monday 21 December to Sunday 27 December:
            Monday 21 December:
            Harbor | The pages are online. | The banner stays green. | Which lamp to buy.
            Sunday 27 December:
            Harbor | The pages are online. | The banner stays green. | Which lamp to buy.

            """.ReplaceLineEndings("\n"));
        reports.All.Select(r => (r.Span, r.First)).ShouldBe(
            [(ReportSpan.Week, LastMonday), (ReportSpan.Day, LastMonday), (ReportSpan.Day, LastMonday.AddDays(6)), (ReportSpan.Day, Yesterday)]);
    }

    [Fact]
    public async Task What_is_written_is_not_written_again_after_a_restart_either()
    {
        Was(LastMonday);
        var reports = await ReportsAsync();
        await PassAsync(reports, DayReports.Period);
        reports.Dispose();

        var next = await ReportsAsync();

        _writer.Asked.Count.ShouldBe(2);
        next.All.Count.ShouldBe(2);
    }

    /// <summary>As what was decided in a talk just before four, which is noted twenty minutes later.</summary>
    [Fact]
    public async Task Has_the_record_more_of_a_day_later_it_is_written_anew_and_its_week_too()
    {
        Was(LastMonday);
        var reports = await ReportsAsync();
        Was(LastMonday, "the banner is hung", hour: 20);
        Writes("Harbor | The banner hangs. | | ");

        await PassAsync(reports, DayReports.Period);

        reports.All.Select(r => r.Parts.ShouldHaveSingleItem().Done).ShouldBe(["The banner hangs.", "The banner hangs."]);
        reports.All[1].Lines.ShouldBe(2);
    }

    /// <summary>The record keeps thirty days: a day that falls out of it line by line keeps the report it has.</summary>
    [Fact]
    public async Task Has_the_record_less_of_it_the_report_stays()
    {
        _store.Stored.Add(new DayReport(ReportSpan.Day, Yesterday, [new("Harbor", "All of it.", "", "")], 5, _time.GetUtcNow()));
        Was(Yesterday);

        (await ReportsAsync()).All.ShouldHaveSingleItem().Parts[0].Done.ShouldBe("All of it.");
        _writer.Asked.ShouldBeEmpty();
    }

    /// <summary>The plan's limit is reached, for one.</summary>
    [Fact]
    public async Task One_that_fails_is_tried_again_after_an_hour_and_not_before()
    {
        Was(Yesterday);
        Was(LastMonday);
        _writer.Answer = _ => [new BrainFailed("The limit is reached.")];
        var reports = await ReportsAsync();
        await PassAsync(reports, DayReports.AfterFailure - DayReports.Period);
        _writer.Asked.Count.ShouldBe(1);
        reports.All.ShouldBeEmpty();

        Writes("Harbor | The pages are online. | | ");
        await PassAsync(reports, DayReports.Period);

        reports.All.Count.ShouldBe(3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("There is nothing to report.")]
    [InlineData("Harbor | | nothing | -")]
    public async Task An_answer_with_no_report_in_it_is_a_failure(string answer)
    {
        Was(Yesterday);
        Writes(answer);

        (await ReportsAsync()).All.ShouldBeEmpty();

        _log.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task Of_an_answer_with_more_around_it_the_lines_are_taken()
    {
        Was(Yesterday);
        Writes("Here is the report:", "| project | what got done | what the user decided | what stayed open |", "|---|---|---|---|", "| Harbor | The pages are online. | None | Which lamp. |", "- Other | A lamp was bought.");

        (await ReportsAsync()).All.ShouldHaveSingleItem().Parts.ShouldBe([new("Harbor", "The pages are online.", "", "Which lamp."), new("Other", "A lamp was bought.", "", "")]);
    }

    [Fact]
    public async Task A_day_that_is_deleted_goes_with_its_record_and_its_week_is_written_of_the_others()
    {
        Was(LastMonday, "the secret");
        Was(LastMonday.AddDays(1));
        var reports = await ReportsAsync();
        var changes = 0;
        reports.Changed += () => changes++;

        (await reports.DeleteAsync(ReportSpan.Day, LastMonday)).ShouldBeTrue();

        reports.All.ShouldHaveSingleItem().First.ShouldBe(LastMonday.AddDays(1));
        _store.Stored.ShouldHaveSingleItem().First.ShouldBe(LastMonday.AddDays(1));
        _record.Deleted.ShouldBe([LastMonday]);
        changes.ShouldBe(1);

        _writer.Asked.Clear();
        await PassAsync(reports, DayReports.FirstRound);
        _writer.Asked.ShouldHaveSingleItem().ShouldNotContain("Monday 21 December:\n");
        reports.All.Select(r => (r.Span, r.First)).ShouldBe([(ReportSpan.Week, LastMonday), (ReportSpan.Day, LastMonday.AddDays(1))]);
    }

    [Fact]
    public async Task One_that_is_deleted_while_its_week_is_written_is_in_no_week()
    {
        Was(LastMonday, "the secret");
        Was(LastMonday.AddDays(1));
        DayReports? reports = null;
        var isDeleted = false;
        _writer.Answer = asked =>
        {
            if (asked.StartsWith("The reports", StringComparison.Ordinal) && !isDeleted)
            {
                isDeleted = true;
                _ = reports!.DeleteAsync(ReportSpan.Day, LastMonday);
                return [new BrainText("Harbor | The secret. | | ")];
            }

            return [new BrainText("Harbor | The pages. | | ")];
        };
        reports = await ReportsAsync(wait: TimeSpan.Zero);

        await PassAsync(reports, DayReports.FirstRound);
        await PassAsync(reports, DayReports.FirstRound);

        isDeleted.ShouldBeTrue();
        reports.All.Select(r => r.Parts[0].Done).ShouldBe(["The pages.", "The pages."]);
        _store.Stored.ShouldBe(reports.All, ignoreOrder: true);
    }

    [Fact]
    public async Task A_week_that_is_deleted_is_not_written_again()
    {
        Was(LastMonday);
        var reports = await ReportsAsync();

        (await reports.DeleteAsync(ReportSpan.Week, LastMonday)).ShouldBeTrue();
        await PassAsync(reports, DayReports.Period);
        reports.Dispose();
        var next = await ReportsAsync();

        next.All.ShouldHaveSingleItem().Span.ShouldBe(ReportSpan.Day);
    }

    [Fact]
    public async Task One_that_the_database_does_not_delete_says_so()
    {
        Was(Yesterday);
        var reports = await ReportsAsync();
        _record.Deletes = false;
        (await reports.DeleteAsync(ReportSpan.Day, Yesterday)).ShouldBeFalse();
    }

    [Fact]
    public async Task A_day_is_kept_for_a_year()
    {
        await ReportsAsync();

        _store.PrunedBefore.ShouldBe(new DateOnly(2025, 12, 30));
    }

    /// <summary>What there is would be written over by what is written of the little the record still has.</summary>
    [Fact]
    public async Task While_the_reports_cannot_be_read_none_is_written()
    {
        Was(Yesterday);
        _store.Failure = new IOException("locked");

        (await ReportsAsync()).All.ShouldBeEmpty();

        _writer.Asked.ShouldBeEmpty();
        _log.Entries.ShouldContain(e => e.Level == LogLevel.Warning);
    }
}

/// <summary>A store of reports in memory.</summary>
internal sealed class FakeReportStore : IDayReportStore
{
    public List<DayReport> Stored { get; } = [];

    public List<DayReport> Saved { get; } = [];

    public DateOnly? PrunedBefore { get; private set; }

    public Exception? Failure { get; set; }

    public Task<IReadOnlyList<DayReport>> LoadAsync(CancellationToken ct = default) =>
        Failure is { } ex ? Task.FromException<IReadOnlyList<DayReport>>(ex) : Task.FromResult<IReadOnlyList<DayReport>>([.. Stored]);

    public Task SaveAsync(DayReport report, CancellationToken ct = default)
    {
        Stored.RemoveAll(r => r.Span == report.Span && r.First == report.First);
        Stored.Add(report);
        Saved.Add(report);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(ReportSpan span, DateOnly first, CancellationToken ct = default)
    {
        Stored.RemoveAll(r => r.Span == span && r.First == first);
        return Task.CompletedTask;
    }

    public Task PruneDaysAsync(DateOnly before, CancellationToken ct = default)
    {
        PrunedBefore = before;
        return Task.CompletedTask;
    }
}
