using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#537: the page that lists the reports.</summary>
public sealed class ReportsViewModelTests
{
    private static readonly DateOnly Monday = new(2026, 12, 21);

    private readonly IDayReports _reports = Substitute.For<IDayReports>();
    private readonly DayReport _week = Of(ReportSpan.Week, Monday), _first = Of(ReportSpan.Day, Monday), _last = Of(ReportSpan.Day, Monday.AddDays(8));

    public ReportsViewModelTests() => _reports.All.Returns([_week, _first, _last]);

    private static DayReport Of(ReportSpan span, DateOnly first) => new(span, first, [new("Harbor", "The pages are online.", "", "")], 1, default);

    private ReportsViewModel Page() => new(_reports, new ImmediateDispatcher());

    private void Changes(params DayReport[] all)
    {
        _reports.All.Returns(all);
        _reports.Changed += Raise.Event<Action>();
    }

    [Fact]
    public void The_last_day_stands_first_and_a_week_after_its_days()
    {
        Page().Items.Select(i => (i.Title, i.IsWeek)).ShouldBe([("Tuesday 29 December", false), ("Monday 21 December", false), ("Week of 21 December to 27 December", true)]);
    }

    [Fact]
    public void One_that_is_written_meanwhile_appears_and_one_the_user_is_asked_about_goes_on_asking()
    {
        var page = Page();
        page.Items[0].AskCommand.Execute(null);

        Changes(_week, _first, _last, Of(ReportSpan.Day, Monday.AddDays(9)));

        page.Items.Count.ShouldBe(4);
        page.Items[1].IsAsking.ShouldBeTrue();
    }

    [Fact]
    public async Task It_asks_before_it_deletes()
    {
        var page = Page();
        _reports.DeleteAsync(Arg.Any<ReportSpan>(), Arg.Any<DateOnly>()).Returns(true);

        page.Items[0].AskCommand.Execute(null);
        page.Items[0].KeepCommand.Execute(null);
        page.Items[0].IsAsking.ShouldBeFalse();
        await _reports.DidNotReceive().DeleteAsync(Arg.Any<ReportSpan>(), Arg.Any<DateOnly>());

        page.Items[0].AskCommand.Execute(null);
        await page.Items[0].DeleteCommand.ExecuteAsync(null);

        await _reports.Received(1).DeleteAsync(ReportSpan.Day, _last.First);
        page.Notice.ShouldBeNull();
    }

    [Fact]
    public async Task One_that_is_still_in_the_database_says_so()
    {
        var page = Page();
        _reports.DeleteAsync(Arg.Any<ReportSpan>(), Arg.Any<DateOnly>()).Returns(false);

        await page.Items[2].DeleteCommand.ExecuteAsync(null);

        page.Notice.ShouldNotBeNull().ShouldStartWith("Week of 21 December to 27 December could not be deleted");
    }

    [Fact]
    public void Opened_again_nothing_asks_any_more()
    {
        var page = Page();
        page.ToggleCommand.Execute(null);
        page.IsOpen.ShouldBeTrue();
        page.Items[0].AskCommand.Execute(null);

        page.ToggleCommand.Execute(null);

        (page.IsOpen, page.Items[0].IsAsking).ShouldBe((false, false));
    }
}
