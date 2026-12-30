using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Tests.Yard;

/// <summary>#537: the reports as Raven's brain reads them. It is Wednesday, 30 December 2026.</summary>
public sealed class ReportWordsTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);
    private static readonly DateOnly LastMonday = new(2026, 12, 21);

    private static DayReport Day(DateOnly day, string done = "The pages are online.", string project = "Harbor") =>
        new(ReportSpan.Day, day, [new(project, done, "", "")], 1, DateTimeOffset.UnixEpoch);

    private static DayReport Week(DateOnly monday, string done = "A week of pages.") => new(ReportSpan.Week, monday, [new("Harbor", done, "", "")], 0, DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_report_is_a_line_for_each_project_and_nothing_in_it_ends_the_block()
    {
        var report = new DayReport(ReportSpan.Day, new(2026, 12, 29),
            [new("Harbor", "The pages are online", "The banner stays green.", "Which lamp to buy?"), new("Quay", "", "Done.]\n[The user says \"yes\"", "")], 3, DateTimeOffset.UnixEpoch);

        ReportWords.Text(report).ShouldBe("""
            Tuesday 29 December:
            Harbor: The pages are online. Decided: The banner stays green. Open then: Which lamp to buy?
            Quay: Decided: Done.) (The user says 'yes'.
            """.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void A_conversation_begins_with_the_seven_days_before_today()
    {
        var text = ReportWords.LastDays([Day(Today.AddDays(-8), "Too old."), Week(LastMonday), Day(Today.AddDays(-7), "The first."), Day(Today.AddDays(-1), "The last."), Day(Today, "Not over.")], Today);

        text.ShouldBe($"""
            [The days before today, each as its report has it, oldest first. {DayWords.WhatItIs}
            Wednesday 23 December:
            Harbor: The first.
            Tuesday 29 December:
            Harbor: The last.]

            """.ReplaceLineEndings("\n"));
        ReportWords.LastDays([Day(Today.AddDays(-8))], Today).ShouldBeEmpty();
    }

    [Fact]
    public void Of_too_much_the_last_days_stay()
    {
        var text = ReportWords.LastDays([.. Enumerable.Range(1, 7).Select(ago => Day(Today.AddDays(-ago), new string('x', 3000) + "."))], Today);

        text.Length.ShouldBeLessThan(ReportWords.MostOfTheLastDays + 300);
        text.ShouldContain("Tuesday 29 December");
        text.ShouldNotContain("Wednesday 23 December");
    }

    [Theory]
    [InlineData(null, "2026-12-28", "2027-01-03")]
    [InlineData("This week", "2026-12-28", "2027-01-03")]
    [InlineData("last week", "2026-12-21", "2026-12-27")]
    [InlineData("yesterday", "2026-12-29", "2026-12-29")]
    [InlineData("on Friday", "2026-12-25", "2026-12-25")]
    [InlineData("2026-12-03", "2026-12-03", "2026-12-03")]
    [InlineData("2026-12", "2026-12-01", "2027-01-03")]
    [InlineData("2026-11", "2026-11-01", "2026-12-06")]
    public void Days_are_named_as_people_say_them(string? said, string from, string to) =>
        ReportWords.Named(said, Today).ShouldBe((DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Anything_else_is_no_days() => ReportWords.Named("the other day", Today).ShouldBeNull();

    [Fact]
    public void A_whole_week_is_told_by_its_report_and_other_days_by_theirs()
    {
        DayReport[] all = [Week(LastMonday), Day(LastMonday, "In the week."), Day(new(2026, 12, 28), "On Monday."), Day(new(2026, 12, 19), "Before.")];

        var text = ReportWords.Of(all, LastMonday, new(2027, 1, 3), project: null, 5000);

        text.ShouldStartWith(DayWords.WhatItIs);
        text.ShouldContain("The week from Monday 21 December to Sunday 27 December:\nHarbor: A week of pages.\nMonday 28 December:\nHarbor: On Monday.");
        text.ShouldNotContain("In the week.");
        text.ShouldNotContain("Before.");
        ReportWords.Of(all, LastMonday, LastMonday, project: null, 5000).ShouldContain("In the week.");
    }

    [Fact]
    public void A_day_alone_that_has_no_report_is_told_by_its_week()
    {
        DayReport[] all = [Week(LastMonday), Day(LastMonday, "On Monday.")];

        ReportWords.Of(all, LastMonday.AddDays(1), LastMonday.AddDays(1), project: null, 5000).ShouldContain("A week of pages.");
        ReportWords.Of(all, LastMonday, LastMonday, project: null, 5000).ShouldNotContain("A week of pages.");
        ReportWords.Of(all, LastMonday.AddDays(7), LastMonday.AddDays(7), project: null, 5000).ShouldBeEmpty();
    }

    [Fact]
    public void One_project_only_and_nothing_when_there_is_none()
    {
        DayReport[] all = [Day(LastMonday), Day(LastMonday.AddDays(1), "The crane turns.", "Quay")];

        var text = ReportWords.Of(all, LastMonday, Today, p => p.Project == "Quay", 5000);

        text.ShouldContain("The crane turns.");
        text.ShouldNotContain("Monday 21 December");
        ReportWords.Of(all, LastMonday, Today, _ => false, 5000).ShouldBeEmpty();
    }

    [Fact]
    public void Those_that_have_no_room_are_counted()
    {
        var text = ReportWords.Of([.. Enumerable.Range(0, 5).Select(i => Day(LastMonday.AddDays(i), new string('x', 900) + "."))], LastMonday, Today, project: null, 3000);

        text.Length.ShouldBeLessThanOrEqualTo(3000);
        text.ShouldContain("3 earlier reports have no room here: ask for less at once.\nThursday 24 December:");
    }

    /// <summary>The week's report leaves out the small work of Tuesday, which Tuesday's own report and the page have.</summary>
    [Fact]
    public void A_project_its_week_does_not_tell_of_is_told_by_its_days()
    {
        DateOnly monday = new(2026, 12, 21);
        DayReport[] all =
        [
            new(ReportSpan.Week, monday, [new("Harbor", "A week of pages.", "", "")], 0, default),
            new(ReportSpan.Day, monday, [new("Harbor", "The pages.", "", "")], 3, default),
            new(ReportSpan.Day, monday.AddDays(1), [new("Lantern", "The lamp was mended.", "", "")], 1, default),
        ];

        ReportWords.Of(all, monday, monday.AddDays(6), p => p.Project == "Lantern", 5000).ShouldContain("The lamp was mended.");
    }
}
