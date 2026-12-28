using CodeSwitchX.Core.Usage;

namespace CodeSwitchX.Core.Tests.Usage;

/// <summary>
/// Pins the text of <c>claude -p "/usage"</c>, which is written for people and may change (#370). The samples are captured
/// from Claude Code 2.1.316, <see cref="WithTimePassed"/> from 2.1.345 with its days moved to fit <see cref="Now"/>, and
/// <see cref="NextYear"/> from 2.1.358.
/// </summary>
public class PlanUsageTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    /// <summary>On the hour Claude Code leaves the minutes out.</summary>
    private const string OnTheHour = """
        You are currently using your subscription to power your Claude Code usage

        Current session: 1% used · resets Nov 4, 10pm (Europe/Berlin)
        Current week (all models): 46% used · resets Nov 9, 6am (Europe/Berlin)
        Current week (Fable): 11% used · resets Nov 9, 6am (Europe/Berlin)

        What's contributing to your usage?
        Approximate · sessions on this machine only · shares overlap

        Last 24h · 1519 requests · 10 sessions
          84%  Give "general-purpose" subagents a smaller scope
        """;

    private const string WithMinutes = """
        Current session: 54% used · resets Nov 3, 10:39pm (Europe/Berlin)
        Current week (all models): 38% used · resets Nov 9, 5:59am (Europe/Berlin)
        Current week (Fable): 11% used · resets Nov 9, 5:59am (Europe/Berlin)
        """;

    /// <summary>Claude Code 2.1.345 says how far each window is, between the percent and the reset; the line of one model has no such part (#465).</summary>
    private const string WithTimePassed = """
        You are currently using your subscription to power your Claude Code usage

        Current session: 10% used · 17m of 5h · resets Nov 5, 12:20am (Europe/Berlin)
        Current week (all models): 29% used · day 5 of 7 · resets Nov 9, 6am (Europe/Berlin)
        Current week (Fable): 32% used · resets Nov 9, 6am (Europe/Berlin)

        What's contributing to your usage?
        """;

    /// <summary>A reset in the next year has its year, and an account without a 5-hour limit has no line for one (#526).</summary>
    private const string NextYear = """
        You are currently using your subscription to power your Claude Code usage

        Current week (all models): 7% used · day 1 of 7 · resets Jan 4, 2027, 6am (Europe/Berlin)
        Current week (Fable): 4% used · resets Jan 4, 2027, 6am (Europe/Berlin)

        What's contributing to your usage?
        """;

    /// <summary>With an API key, and with nobody logged in: captured with a fake key and an empty config folder.</summary>
    private const string NoSubscription = """
        Total cost:            $0.0000
        Total duration (API):  0s
        Total duration (wall): 0s
        Total code changes:    0 lines added, 0 lines removed
        Usage:                 0 input, 0 output, 0 cache read, 0 cache write
        """;

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void Both_limits_are_read_from_a_reset_on_the_hour()
    {
        var limits = PlanUsageText.Parse(OnTheHour, Now);

        limits.FiveHour.ShouldBe(new PlanLimit(1, Utc(2026, 11, 4, 21)));
        limits.Week.ShouldBe(new PlanLimit(46, Utc(2026, 11, 9, 5)));
    }

    [Fact]
    public void Both_limits_are_read_from_a_reset_with_minutes()
    {
        var limits = PlanUsageText.Parse(WithMinutes, Now);

        limits.FiveHour.ShouldBe(new PlanLimit(54, Utc(2026, 11, 3, 21, 39)));
        limits.Week.ShouldBe(new PlanLimit(38, Utc(2026, 11, 9, 4, 59)));
    }

    [Fact]
    public void Both_limits_are_read_from_lines_that_say_how_far_the_window_is()
    {
        var limits = PlanUsageText.Parse(WithTimePassed, Now);

        limits.FiveHour.ShouldBe(new PlanLimit(10, Utc(2026, 11, 4, 23, 20)));
        limits.Week.ShouldBe(new PlanLimit(29, Utc(2026, 11, 9, 5)));
    }

    [Theory]
    [InlineData("Current session: 54% used · 2h 49m of 5h · resets Nov 4, 10pm (Europe/Berlin)")]
    [InlineData("Current session: 54% used · 2h 49m of 5h · a part not known yet · resets Nov 4, 10pm (Europe/Berlin)")]
    [InlineData("Current session: 54% used · resets Nov 4, 10pm (Europe/Berlin) · a part not known yet")]
    [InlineData("Current session:  54% used  ·  2h 49m of 5h  ·  resets Nov 4, 10pm (Europe/Berlin)")] // more room around the dots
    [InlineData("Current session: 54% used ·  resets Nov 4, 10pm (Europe/Berlin)")] // two spaces after the dot
    [InlineData("Current session: 54% used | 2h 49m of 5h | resets Nov 4, 10pm (Europe/Berlin)")] // another sign for the dot
    public void Parts_the_reader_does_not_know_are_passed_over(string line)
    {
        var limits = PlanUsageText.Parse(line, Now);

        limits.FiveHour.ShouldBe(new PlanLimit(54, Utc(2026, 11, 4, 21)));
    }

    [Fact]
    public void A_line_with_another_part_and_no_reset_keeps_its_percent()
    {
        var limits = PlanUsageText.Parse("Current session: 0% used · 0m of 5h", Now);

        limits.FiveHour.ShouldBe(new PlanLimit(0, null));
    }

    [Fact]
    public void Windows_line_ends_are_read_too()
    {
        var limits = PlanUsageText.Parse(WithMinutes.ReplaceLineEndings("\r\n"), Now);

        limits.FiveHour!.Percent.ShouldBe(54);
        limits.Week!.Percent.ShouldBe(38);
    }

    [Fact]
    public void The_week_line_of_one_model_is_not_taken_for_the_week_of_all_models()
    {
        var limits = PlanUsageText.Parse("Current week (Fable): 11% used · resets Nov 9, 6am (Europe/Berlin)", Now);

        limits.Week.ShouldBeNull();
    }

    [Fact]
    public void The_zone_comes_from_the_text_and_not_from_this_machine()
    {
        var limits = PlanUsageText.Parse("Current session: 5% used · resets Nov 4, 10pm (Asia/Tokyo)", Now);

        limits.FiveHour!.ResetsAt.ShouldBe(Utc(2026, 11, 4, 13));
    }

    [Fact]
    public void Summer_time_is_the_zones_own()
    {
        var limits = PlanUsageText.Parse("Current week (all models): 5% used · resets Jul 6, 6am (Europe/Berlin)", new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero));

        limits.Week!.ResetsAt.ShouldBe(Utc(2026, 7, 6, 4));
    }

    [Fact]
    public void A_reset_across_New_Year_lands_in_the_next_year()
    {
        var limits = PlanUsageText.Parse("Current week (all models): 5% used · resets Jan 2, 6am (Europe/Berlin)", Utc(2026, 12, 30, 12));

        limits.Week!.ResetsAt.ShouldBe(Utc(2027, 1, 2, 5));
    }

    [Fact]
    public void A_reset_in_the_next_year_is_read_with_its_year()
    {
        var limits = PlanUsageText.Parse(NextYear, Utc(2026, 12, 28, 23));

        limits.Week.ShouldBe(new PlanLimit(7, Utc(2027, 1, 4, 5)));
        limits.FiveHour.ShouldBeNull();
    }

    [Theory]
    [InlineData("Jan 4, 2027, 5:59am", 2027, 4, 59)] // with minutes
    [InlineData("Jan 4, 2026, 6am", 2026, 5, 0)] // the year of the text, not the one that is nearest
    public void A_year_in_the_text_is_taken_as_it_stands(string reset, int year, int hour, int minute)
    {
        var limits = PlanUsageText.Parse($"Current week (all models): 7% used · day 1 of 7 · resets {reset} (Europe/Berlin)", Utc(2026, 12, 28, 23));

        limits.Week!.ResetsAt.ShouldBe(Utc(year, 1, 4, hour, minute));
    }

    [Fact]
    public void A_reset_just_passed_over_New_Year_stays_in_the_old_year()
    {
        var limits = PlanUsageText.Parse("Current session: 5% used · resets Dec 31, 11pm (Europe/Berlin)", Utc(2027, 1, 1, 0));

        limits.FiveHour!.ResetsAt.ShouldBe(Utc(2026, 12, 31, 22));
    }

    [Fact]
    public void A_leap_day_is_read_in_a_year_that_has_one()
    {
        var limits = PlanUsageText.Parse("Current week (all models): 5% used · resets Feb 29, 6am (Europe/Berlin)", Utc(2028, 2, 25, 0));

        limits.Week!.ResetsAt.ShouldBe(Utc(2028, 2, 29, 5));
    }

    [Fact]
    public void A_line_with_no_reset_keeps_its_percent()
    {
        // What a window nobody has used yet looks like is not known; the percent on its own is still true.
        var limits = PlanUsageText.Parse("Current session: 0% used", Now);

        limits.FiveHour.ShouldBe(new PlanLimit(0, null));
    }

    [Theory]
    [InlineData("Current session: about half used")] // no percent
    [InlineData("Current session: 54% used · resets soon (Europe/Berlin)")] // a time it cannot read
    [InlineData("Current session: 54% used · resets Feb 29, 2027, 10pm (Europe/Berlin)")] // a day its year does not have
    [InlineData("Current session: 54% used · resets Nov 4, 2029, 10pm (Europe/Berlin)")] // a year no reset can be in
    [InlineData("Current session: 54% used · resets Jan 1, 0001, 12am (Europe/Berlin)")] // a time before the calendar begins, in UTC
    [InlineData("Current session: 54% used · resets Nov 4, 10pm")] // no zone
    [InlineData("Current session: 54% used · resets Nov 4, 10pm (Mars/Olympus)")] // a zone it cannot read
    [InlineData("Current session: 54% left · resets Nov 4, 10pm (Europe/Berlin)")] // says something else
    [InlineData("Current session: 54% used · 2h 49m of 5h · resets soon (Europe/Berlin)")] // another part, and a time it cannot read
    [InlineData("Current session: 54% used · 2h 49m of 5h · resets Nov 4, 10pm")] // another part, and no zone
    [InlineData("Current session: 54% used · resets Nov 4, 10pm (Europe/Berlin) · resets Nov 5, 3am (Europe/Berlin)")] // two resets
    [InlineData("Current session: 54% used, 2h 49m of 5h")] // more text that is no part of its own
    [InlineData("Current session: 54% used · Resets Nov 4, 10pm (Europe/Berlin)")] // a reset worded another way
    [InlineData("Current session: 54% used · reset Nov 4, 10pm (Europe/Berlin)")] // a reset worded another way
    [InlineData("Current session: 54% used · resetsNov 4, 10pm (Europe/Berlin)")] // no room after the word
    [InlineData("Current session: 54% used · 2h 49m of 5h, resets Nov 4, 10pm (Europe/Berlin)")] // a reset inside another part
    [InlineData("Current session: 54% used · · resets Nov 4, 10pm (Europe/Berlin)")] // a stray dot before the reset
    [InlineData("Current session: 54% used · resets Nov 4, 10pm (Europe/Berlin) (Asia/Tokyo)")] // more after the zone
    [InlineData("Current session: 54% used · resets Nov 4, 10pm (Europe/Berlin]")] // the zone's bracket is not closed
    public void A_changed_line_gives_no_figure_rather_than_a_wrong_one(string line)
    {
        var limits = PlanUsageText.Parse(line, Now);

        limits.FiveHour.ShouldBeNull();
    }

    [Fact]
    public async Task A_long_line_that_cannot_be_read_is_given_up_at_once()
    {
        // Guards against one pattern for the whole line: it can cut every dot from its parts in several ways, and tries
        // them all before it refuses a line of many parts, which takes minutes (#465).
        var line = "Current session: 54% used" + string.Concat(Enumerable.Repeat("  ·  x", 40)) + " · resets Nov 4, 10pm";

        var limits = await Task.Run(() => PlanUsageText.Parse(line, Now), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        limits.FiveHour.ShouldBeNull();
    }

    [Fact]
    public void One_limit_stands_when_the_other_cannot_be_read()
    {
        var limits = PlanUsageText.Parse("Current session: 54% used · resets soon (Europe/Berlin)\nCurrent week (all models): 38% used · resets Nov 9, 6am (Europe/Berlin)", Now);

        limits.FiveHour.ShouldBeNull();
        limits.Week!.Percent.ShouldBe(38);
    }

    [Theory]
    [InlineData("")]
    [InlineData(NoSubscription)]
    public void A_text_without_the_lines_has_no_limits(string text)
    {
        var limits = PlanUsageText.Parse(text, Now);

        limits.HasAny.ShouldBeFalse();
    }
}
