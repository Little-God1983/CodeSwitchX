using System.IO;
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

/// <summary>#537: what was deleted stays deleted, and one day does not keep the others from their reports.</summary>
public sealed class DayReportsKeptTests : IDisposable
{
    private static readonly Guid Harbor = Guid.NewGuid();
    private static readonly DateOnly Wednesday = new(2026, 12, 30);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 30, 15, 0, 0, TimeSpan.Zero));
    private readonly IChatLedger _ledger = Substitute.For<IChatLedger>();
    private readonly ChatAsks _asks;
    private readonly FakeDayStore _days = new();
    private readonly FakeReportStore _store = new();
    private readonly FakeBrain _writer = new();
    private readonly List<IDisposable> _all = [];

    public DayReportsKeptTests()
    {
        _asks = new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), _time) { Takes = _ => true };
        _writer.Answer = asked => [new BrainText(asked.Contains("secret", StringComparison.Ordinal) ? "Harbor | The secret. | | " : "Harbor | The pages. | | ")];
    }

    public void Dispose()
    {
        _all.ForEach(r => r.Dispose());
        _asks.Dispose();
    }

    private DayRecord Record()
    {
        var record = new DayRecord(_ledger, _asks, _days, _ => null, _ => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string> { [Harbor] = "Harbor" }), _time,
            NullLogger<DayRecord>.Instance);
        _all.Add(record);
        return record;
    }

    private DayReports Reports(IDayRecord record, IDayReportStore? store = null)
    {
        var reports = new DayReports(store ?? _store, record, _writer, talk: null, _time, NullLogger<DayReports>.Instance);
        _all.Add(reports);
        return reports;
    }

    private async Task PassAsync(DayReports reports, TimeSpan time)
    {
        await Patience.Shared.WithinAsync(reports.FlushAsync());
        _time.Advance(time);
        await Patience.Shared.WithinAsync(reports.FlushAsync());
    }

    private ChatLedgerEntry Entry(DateTimeOffset at, string outcome = "the secret") => new("docs", Harbor, LedgerKind.Finished, at, "publish them", outcome, null);

    private static DayLine Line(DateTimeOffset at, string text) => new(at, DayLineKind.Turn, Harbor, "Harbor", "docs" + at.Ticks, text);

    /// <summary>A chat's last turn was at three in the afternoon of a day that the user deleted, and the app is started thirty days later in the morning.</summary>
    [Fact]
    public async Task A_deleted_day_does_not_come_back_as_its_mark_grows_old()
    {
        var entry = Entry(_time.GetUtcNow());
        _ledger.Entries.Returns([entry]);
        _time.Advance(TimeSpan.FromHours(18)); // Thursday, nine in the morning
        var record = Record();
        await record.FlushAsync();
        var reports = Reports(record);
        await PassAsync(reports, DayReports.FirstRound);
        reports.All.ShouldHaveSingleItem().First.ShouldBe(Wednesday);
        (await reports.DeleteAsync(ReportSpan.Day, Wednesday)).ShouldBeTrue();
        record.Dispose();
        reports.Dispose();

        _time.SetUtcNow(new DateTimeOffset(2027, 1, 29, 9, 0, 0, TimeSpan.Zero));
        var next = Record();
        await next.FlushAsync();
        var after = Reports(next);
        await PassAsync(after, DayReports.FirstRound);

        _store.Stored.ShouldBeEmpty();
        next.Lines.ShouldBeEmpty();
    }

    /// <summary>The day before the deleted one is not to go with it, nor the deleted one to come back, when the PC's clock is on another zone.</summary>
    [Fact]
    public async Task In_another_time_zone_the_same_day_is_deleted_and_no_other()
    {
        _days.Stored.Add(Line(new DateTimeOffset(2026, 12, 29, 18, 0, 0, TimeSpan.Zero), "the day before"));
        var entry = Entry(_time.GetUtcNow());
        var record = Record();
        _ledger.Changed += Raise.Event<Action<ChatLedgerEntry>>(entry);
        await record.FlushAsync();
        (await record.DeleteDayAsync(Wednesday)).ShouldBeTrue();
        record.Dispose();

        _time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("New York", TimeSpan.FromHours(-5), "New York", "New York"));
        var next = Record();
        _ledger.Changed += Raise.Event<Action<ChatLedgerEntry>>(entry);
        await next.FlushAsync();

        next.Lines.Select(l => l.Text).ShouldBe(["the day before"]);
    }

    /// <summary>The record could not be read at this start, so its marks are not known either: what the ledger tells of a deleted day is no report.</summary>
    [Fact]
    public async Task While_the_record_is_unread_no_report_brings_a_deleted_day_back()
    {
        var entry = Entry(_time.GetUtcNow().AddDays(-1));
        _days.Stored.Add(new DayLine(new DateTimeOffset(2026, 12, 29, 4, 0, 0, TimeSpan.Zero), DayLineKind.Deleted, null, "", null, ""));
        _ledger.Entries.Returns([entry]);
        _days.LoadFailure = new IOException("locked");
        var record = Record();
        await record.FlushAsync();
        var reports = Reports(record);

        await PassAsync(reports, DayReports.FirstRound);

        _store.Stored.ShouldBeEmpty();
    }

    /// <summary>Of yesterday there is only a turn with nothing to tell: the model leaves every place empty, as it is told to, each time it is asked.</summary>
    [Fact]
    public async Task One_day_nothing_is_told_of_does_not_keep_the_others_from_their_reports()
    {
        var record = new FakeDayRecord();
        record.Add(Line(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero), "said hello"));
        for (var day = 21; day <= 27; day++)
        {
            record.Add(Line(new DateTimeOffset(2026, 12, day, 12, 0, 0, TimeSpan.Zero), "the pages are online"));
        }

        _writer.Answer = asked => [new BrainText(asked.Contains("said hello", StringComparison.Ordinal) ? "Harbor | | | " : "Harbor | The pages. | | ")];
        var reports = Reports(record);

        await PassAsync(reports, DayReports.FirstRound);
        for (var i = 0; i < 12 * 6; i++)
        {
            await PassAsync(reports, DayReports.Period);
        }

        reports.All.Count.ShouldBe(8);
    }

    /// <summary>The app's own row with old days could not be dropped: what there is can be read all the same (as DayRecord has it).</summary>
    [Fact]
    public async Task Reports_are_there_though_the_old_ones_could_not_be_dropped()
    {
        var store = Substitute.For<IDayReportStore>();
        store.PruneDaysAsync(default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(Task.FromException(new IOException("the disk is full")));
        store.LoadAsync(TestContext.Current.CancellationToken).ReturnsForAnyArgs([new DayReport(ReportSpan.Day, Wednesday.AddDays(-1), [new("Harbor", "The pages.", "", "")], 1, default)]);
        var reports = Reports(new FakeDayRecord(), store);
        await Patience.Shared.WithinAsync(reports.FlushAsync());

        reports.All.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("**Harbor** | The pages are online. | | ", "Harbor", "The pages are online.", "")]
    [InlineData("1. Harbor | The pages are online. | | ", "Harbor", "The pages are online.", "")]
    public async Task What_the_model_writes_a_little_otherwise(string answer, string project, string done, string decided)
    {
        var record = new FakeDayRecord();
        record.Add(Line(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero), "the list is made by `type a | sort`"));
        _writer.Answer = _ => [new BrainText(answer)];
        var reports = Reports(record);

        await PassAsync(reports, DayReports.FirstRound);

        var part = reports.All.ShouldHaveSingleItem().Parts.ShouldHaveSingleItem();
        (part.Project, part.Done, part.Decided).ShouldBe((project, done, decided));
    }

    /// <summary>What the writer is given has a bar in a chat's words, which is the sign between the places it is to answer with.</summary>
    [Fact]
    public async Task The_writer_is_given_no_bar_of_a_chats()
    {
        var record = new FakeDayRecord();
        record.Add(Line(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero), "the list is made by `type a | sort`"));
        await PassAsync(Reports(record), DayReports.FirstRound);
        _writer.Asked.ShouldHaveSingleItem().ShouldNotContain("|");
    }

    /// <summary>A round looks for what is missing just as the day is deleted: between the report's going and the record's.</summary>
    [Fact]
    public async Task A_round_that_begins_as_a_day_is_deleted_does_not_write_it_again()
    {
        var record = new SlowRecord();
        record.Inner.Add(Line(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero), "the secret"));
        var reports = Reports(record);
        await PassAsync(reports, DayReports.FirstRound);
        reports.All.Count.ShouldBe(1);
        record.Meanwhile = () =>
        {
            _time.Advance(DayReports.Period);
            _ = Task.Run(() => reports.FlushAsync()).Wait(TimeSpan.FromMilliseconds(500));
        };

        await reports.DeleteAsync(ReportSpan.Day, Wednesday.AddDays(-1));
        await Patience.Shared.WithinAsync(reports.FlushAsync());

        reports.All.ShouldBeEmpty();
        _store.Stored.ShouldBeEmpty();
    }

    /// <summary>SQLite gives up on a busy database after thirty seconds: the user, or a chat's question, has closed the page by then.</summary>
    [Fact]
    public async Task What_could_not_be_deleted_is_told_when_the_page_is_opened_next()
    {
        var reports = Substitute.For<IDayReports>();
        reports.All.Returns([new DayReport(ReportSpan.Day, Wednesday, [new("Harbor", "The pages.", "", "")], 1, default)]);
        var deleting = new TaskCompletionSource<bool>();
        reports.DeleteAsync(default, default).ReturnsForAnyArgs(deleting.Task);
        var page = new ReportsViewModel(reports, new ImmediateDispatcher());
        page.ToggleCommand.Execute(null);
        var click = page.Items[0].DeleteCommand.ExecuteAsync(null);
        page.IsOpen = false;

        deleting.SetResult(false);
        await click;
        page.ToggleCommand.Execute(null);

        page.Notice.ShouldNotBeNull();
    }

    [Fact]
    public async Task Reports_that_could_not_be_read_are_not_called_none()
    {
        _store.Failure = new IOException("locked");
        var reports = Reports(new FakeDayRecord());
        await Patience.Shared.WithinAsync(reports.FlushAsync());

        reports.IsUnread.ShouldBeTrue();
        new ReportsViewModel(reports, new ImmediateDispatcher()).Empty.ShouldContain("could not be read");
    }

    /// <summary>More than there is room for: the earliest are left out, and the writer is told so.</summary>
    [Fact]
    public async Task The_writer_is_told_how_much_of_a_long_day_it_is_not_given()
    {
        var record = new FakeDayRecord();
        var words = string.Concat(Enumerable.Repeat("the pages are online ", 60));
        for (var i = 0; i < 400; i++)
        {
            record.Add(Line(new DateTimeOffset(2026, 12, 29, 8, 0, 0, TimeSpan.Zero).AddMinutes(i), $"{i} {words}"));
        }

        await PassAsync(Reports(record), DayReports.FirstRound);

        _writer.Asked.ShouldHaveSingleItem().ShouldContain("earlier lines have no room here");
    }

    [Fact]
    public async Task The_exit_waits_for_a_deletion_that_is_under_way()
    {
        var store = Substitute.For<IDayReportStore>();
        var deleting = new TaskCompletionSource();
        store.LoadAsync(TestContext.Current.CancellationToken).ReturnsForAnyArgs([new DayReport(ReportSpan.Day, Wednesday.AddDays(-1), [new("Harbor", "The pages.", "", "")], 1, default)]);
        store.DeleteAsync(default, default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(deleting.Task);
        var reports = Reports(new FakeDayRecord(), store);
        await Patience.Shared.WithinAsync(reports.FlushAsync());

        var click = reports.DeleteAsync(ReportSpan.Day, Wednesday.AddDays(-1));
        var saved = reports.SavedAsync();
        saved.IsCompleted.ShouldBeFalse();
        deleting.SetResult();

        await Patience.Shared.WithinAsync(saved);
        (await click).ShouldBeTrue();
    }

    private sealed class SlowRecord : IDayRecord
    {
        public FakeDayRecord Inner { get; } = new();

        public Action? Meanwhile { get; set; }

        public IReadOnlyList<DayLine> Lines => Inner.Lines;

        public bool IsUnread => false;

        public void Add(DayLine line) => Inner.Add(line);

        public Task<bool> DeleteDayAsync(DateOnly day)
        {
            Meanwhile?.Invoke();
            return Inner.DeleteDayAsync(day);
        }

        public Task FlushAsync() => Task.CompletedTask;
    }
}
