using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#537: what is written once more, and what never is: an odd answer, a clock that was ahead, a day deleted in another time zone.</summary>
public sealed class DayReportsAgainTests : IDisposable
{
    private static readonly Guid Harbor = Guid.NewGuid();
    private static readonly DateOnly Yesterday = new(2026, 12, 29), LastMonday = new(2026, 12, 21);
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeBrain _writer = new();
    private readonly FakeReportStore _store = new();
    private readonly List<IDisposable> _all = [];

    public void Dispose() => _all.ForEach(r => r.Dispose());

    private DayReports Reports(IDayRecord record)
    {
        var reports = new DayReports(_store, record, _writer, talk: null, _time, NullLogger<DayReports>.Instance);
        _all.Add(reports);
        return reports;
    }

    private async Task PassAsync(DayReports reports, TimeSpan time)
    {
        await Patience.Shared.WithinAsync(reports.FlushAsync());
        _time.Advance(time);
        await Patience.Shared.WithinAsync(reports.FlushAsync());
    }

    private static DayLine Line(DateOnly day, string text = "the pages are online") =>
        new(new DateTimeOffset(day.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero), DayLineKind.Turn, Harbor, "Harbor", "docs", text);

    /// <summary>The small model answers in prose once. The app runs for days in the tray.</summary>
    [Fact]
    public async Task One_answer_out_of_the_form_does_not_cost_the_day_its_report()
    {
        var record = new FakeDayRecord();
        record.Add(Line(Yesterday));
        var asked = 0;
        _writer.Answer = _ => [new BrainText(asked++ == 0 ? "Here is what happened: the pages went online." : "Harbor | The pages. | | ")];
        var reports = Reports(record);
        await PassAsync(reports, DayReports.FirstRound);
        for (var i = 0; i < 6 * 24; i++)
        {
            await PassAsync(reports, DayReports.Period);
        }

        reports.All.Count.ShouldBe(1, $"asked {asked} times in a day");
    }

    /// <summary>As above, of a day of last week: its week is told without it.</summary>
    [Fact]
    public async Task One_answer_out_of_the_form_does_not_cost_the_week_a_day()
    {
        var record = new FakeDayRecord();
        record.Add(Line(LastMonday));
        record.Add(Line(LastMonday.AddDays(1), "the crane turns"));
        var isFirst = true;
        _writer.Answer = q =>
        {
            if (q.Contains("the crane", StringComparison.Ordinal) && isFirst)
            {
                isFirst = false;
                return [new BrainText("The crane turns now.")];
            }

            return [new BrainText("Harbor | The pages. | | ")];
        };
        var reports = Reports(record);
        await PassAsync(reports, DayReports.FirstRound);
        for (var i = 0; i < 6 * 24; i++)
        {
            await PassAsync(reports, DayReports.Period);
        }

        _writer.Asked[^1].ShouldContain("Tuesday 22 December:\n");
    }

    /// <summary>The week's answer was out of the form once; then one of its days is deleted.</summary>
    [Fact]
    public async Task A_week_is_written_after_an_answer_out_of_the_form()
    {
        var record = new FakeDayRecord();
        record.Add(Line(LastMonday));
        record.Add(Line(LastMonday.AddDays(1)));
        var isFirst = true;
        _writer.Answer = q =>
        {
            if (q.StartsWith("The reports", StringComparison.Ordinal) && isFirst)
            {
                isFirst = false;
                return [new BrainText("A good week.")];
            }

            return [new BrainText("Harbor | The pages. | | ")];
        };
        var reports = Reports(record);
        await PassAsync(reports, DayReports.FirstRound);
        await reports.DeleteAsync(ReportSpan.Day, LastMonday);
        for (var i = 0; i < 6 * 24; i++)
        {
            await PassAsync(reports, DayReports.Period);
        }

        reports.All.Count(r => r.Span == ReportSpan.Week).ShouldBe(1);
    }

    /// <summary>The PC's clock was two hours ahead as the day's report was written (a second system on it, before it was set by the network).</summary>
    [Fact]
    public async Task A_day_written_by_a_clock_that_was_ahead_does_not_have_its_week_written_over_and_over()
    {
        _store.Stored.Add(new DayReport(ReportSpan.Day, LastMonday, [new("Harbor", "The pages.", "", "")], 1, _time.GetUtcNow().AddHours(2)));
        var asked = 0;
        DayReports? reports = null;
        _writer.Answer = _ =>
        {
            if (++asked >= 50)
            {
                reports!.Dispose();
            }

            return [new BrainText("Harbor | The pages. | | ")];
        };
        reports = Reports(new FakeDayRecord());
        await PassAsync(reports, DayReports.FirstRound);

        asked.ShouldBe(1);
    }

    [Theory]
    [InlineData("| **Project** | **What got done** | **What the user decided** | **What stayed open** |\n|---|---|---|---|\n| Harbor | The pages. | | |")]
    [InlineData("Project name | What got done | Decided | Open\nHarbor | The pages. | | ")]
    [InlineData("**project** | what got done | what the user decided | what stayed open\nHarbor | The pages. | | ")]
    [InlineData("```\nHarbor | The pages. | | \n```")]
    public async Task A_tables_head_is_no_project(string answer)
    {
        var record = new FakeDayRecord();
        record.Add(Line(Yesterday));
        _writer.Answer = _ => [new BrainText(answer)];
        var reports = Reports(record);
        await PassAsync(reports, DayReports.FirstRound);
        reports.All.ShouldHaveSingleItem().Parts.Select(p => p.Project).ShouldBe(["Harbor"]);
    }

    private DayRecord Record(IChatLedger ledger, FakeDayStore days, ChatAsks asks)
    {
        var record = new DayRecord(ledger, asks, days, _ => null, _ => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string> { [Harbor] = "Harbor" }), _time,
            NullLogger<DayRecord>.Instance);
        _all.Add(record);
        return record;
    }

    /// <summary>Deleted at home; the PC is then five hours west. The ledger tells the chat's last turn, of six in the morning, again.</summary>
    [Theory]
    [InlineData(6, -5)]
    [InlineData(23, 9)]
    public async Task What_was_deleted_stays_deleted_in_another_time_zone(int hour, int zone)
    {
        var ledger = Substitute.For<IChatLedger>();
        using var asks = new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), _time) { Takes = _ => true };
        var days = new FakeDayStore();
        ledger.Entries.Returns([new ChatLedgerEntry("docs", Harbor, LedgerKind.Finished, new DateTimeOffset(2026, 12, 29, hour, 0, 0, TimeSpan.Zero), "publish them", "the secret", null)]);
        var record = Record(ledger, days, asks);
        await record.FlushAsync();
        (await record.DeleteDayAsync(Yesterday)).ShouldBeTrue();
        record.Dispose();

        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Far", TimeSpan.FromHours(zone), "Far", "Far"));
        var next = Record(ledger, days, asks);
        await next.FlushAsync();
        next.Lines.ShouldBeEmpty();
    }

    /// <summary>Two days in a row are deleted, the second one east of home: the first one's mark goes with it.</summary>
    [Fact]
    public async Task The_mark_of_a_deleted_day_stays_as_the_next_day_is_deleted_elsewhere()
    {
        var ledger = Substitute.For<IChatLedger>();
        using var asks = new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), _time) { Takes = _ => true };
        var days = new FakeDayStore();
        ledger.Entries.Returns([new ChatLedgerEntry("docs", Harbor, LedgerKind.Finished, new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero), "publish them", "the secret", null)]);
        var record = Record(ledger, days, asks);
        await record.FlushAsync();
        await record.DeleteDayAsync(Yesterday.AddDays(-1));
        record.Dispose();

        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Far", TimeSpan.FromHours(3), "Far", "Far"));
        var next = Record(ledger, days, asks);
        await next.FlushAsync();
        next.Lines.ShouldBeEmpty();
        await next.DeleteDayAsync(Yesterday);
        next.Dispose();

        var last = Record(ledger, days, asks);
        await last.FlushAsync();
        last.Lines.ShouldBeEmpty();
    }

    /// <summary>Some days of last week have nothing to tell; the PC is off every night.</summary>
    [Theory]
    [InlineData(1, 9)]
    [InlineData(2, 5)]
    [InlineData(4, 9)]
    public async Task The_week_is_written_though_the_app_is_closed_every_evening(int empty, int hours)
    {
        var record = new FakeDayRecord();
        for (var i = 0; i < 6; i++)
        {
            record.Add(Line(LastMonday.AddDays(i), i < empty ? "nothing" : "the pages are online"));
        }

        var asked = 0;
        _writer.Answer = q => { asked++; return [new BrainText(q.Contains("nothing", StringComparison.Ordinal) ? "Harbor | | | " : "Harbor | The pages. | | ")]; };
        for (var day = 0; day < 10; day++)
        {
            var reports = new DayReports(_store, record, _writer, talk: null, _time, NullLogger<DayReports>.Instance);
            await PassAsync(reports, DayReports.FirstRound);
            for (var i = 0; i < hours * 6; i++)
            {
                await PassAsync(reports, DayReports.Period);
            }

            reports.Dispose();
            _time.Advance(TimeSpan.FromHours(24 - hours) - DayReports.FirstRound);
        }

        _store.Stored.Count(r => r.Span == ReportSpan.Week).ShouldBe(1, $"ten days later, the model asked {asked} times");
    }

    /// <summary>The day before is deleted; the PC then goes west. What is done the next morning at home, and there, is of no deleted day.</summary>
    [Theory]
    [InlineData(1, -9, "2026-12-30T05:00:00Z")] // the next morning at home (+1), kept before the journey
    [InlineData(9, -8, "2026-12-30T03:00:00Z")] // worked there after the landing: it is the 29th once more
    public async Task Work_after_a_deleted_day_is_kept_west_of_there(int home, int there, string at)
    {
        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("Home", TimeSpan.FromHours(home), "Home", "Home"));
        var ledger = Substitute.For<IChatLedger>();
        ledger.Entries.Returns([]);
        using var asks = new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), _time) { Takes = _ => true };
        var days = new FakeDayStore();
        var record = Record(ledger, days, asks);
        await record.FlushAsync();
        await record.DeleteDayAsync(new DateOnly(2026, 12, 29));
        record.Dispose();

        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("There", TimeSpan.FromHours(there), "There", "There"));
        var next = Record(ledger, days, asks);
        next.Add(new DayLine(DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture), DayLineKind.Turn, Harbor, "Harbor", "docs", "new work"));
        await next.FlushAsync();
        next.Lines.Count.ShouldBe(1);
    }

    /// <summary>A Saturday of 23 hours is deleted: the last hour of the Friday, in its night, is not of it.</summary>
    [Fact]
    public async Task The_night_before_a_deleted_day_of_23_hours_stays()
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        _time.SetUtcNow(new DateTimeOffset(2027, 3, 29, 9, 0, 0, TimeSpan.Zero));
        _time.SetLocalTimeZone(berlin);
        var ledger = Substitute.For<IChatLedger>();
        ledger.Entries.Returns([]);
        using var asks = new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), _time) { Takes = _ => true };
        var days = new FakeDayStore();
        var record = Record(ledger, days, asks);
        record.Add(new DayLine(new DateTimeOffset(2027, 3, 27, 2, 30, 0, TimeSpan.Zero), DayLineKind.Turn, Harbor, "Harbor", "docs", "of Friday")); // half past three, wall clock
        await record.FlushAsync();
        await record.DeleteDayAsync(new DateOnly(2027, 3, 27));
        record.Lines.Count.ShouldBe(1);
        record.Dispose();
        days.Stored.AddRange(days.Saved.Except(days.Stored));
        var next = Record(ledger, days, asks);
        await next.FlushAsync();
        next.Lines.Count.ShouldBe(1);
    }
}
