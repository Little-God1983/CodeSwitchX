using System.Globalization;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Tests.Yard;

/// <summary>The day of the user's work (#536): it ends at four in the morning.</summary>
public sealed class WorkDayTests
{
    [Theory]
    [InlineData("2026-12-29", "2026-12-29T03:00:00Z")]
    [InlineData("2026-03-29", "2026-03-29T02:00:00Z")] // the clock is put forward that night
    [InlineData("2026-10-25", "2026-10-25T03:00:00Z")] // and back
    public void A_day_begins_at_four_by_the_clock_on_the_wall(string day, string at)
    {
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var start = WorkDay.Start(DateOnly.Parse(day, CultureInfo.InvariantCulture), berlin);

        start.ToUniversalTime().ShouldBe(DateTimeOffset.Parse(at, CultureInfo.InvariantCulture));
        WorkDay.Of(start, berlin).ShouldBe(DateOnly.Parse(day, CultureInfo.InvariantCulture));
        WorkDay.Of(start.AddTicks(-1), berlin).ShouldBe(DateOnly.Parse(day, CultureInfo.InvariantCulture).AddDays(-1));
    }

    [Theory]
    [InlineData("2026-12-28", "2026-12-28")]
    [InlineData("2027-01-03", "2026-12-28")]
    [InlineData("2027-01-04", "2027-01-04")]
    public void A_week_goes_from_Monday_to_Sunday_over_the_new_year_too(string day, string monday) =>
        WorkDay.WeekOf(DateOnly.Parse(day, CultureInfo.InvariantCulture)).ShouldBe(DateOnly.Parse(monday, CultureInfo.InvariantCulture));

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");

    private static DateTimeOffset At(int day, int hour, int minute = 0, int month = 12) =>
        new(new DateTime(2026, month, day, hour, minute, 0), Zone.GetUtcOffset(new DateTime(2026, month, day, hour, minute, 0)));

    [Theory]
    [InlineData(30, 3, 59, 29)]
    [InlineData(30, 4, 0, 30)]
    [InlineData(30, 23, 59, 30)]
    public void Work_past_midnight_counts_to_the_evening_before(int day, int hour, int minute, int expected) =>
        WorkDay.Of(At(day, hour, minute).ToUniversalTime(), Zone).ShouldBe(new DateOnly(2026, 12, expected));

    /// <summary>The clocks go back on 25 October at three: four in the morning is by the clock on the wall.</summary>
    [Fact]
    public void The_day_ends_by_the_clock_on_the_wall_when_the_clocks_change()
    {
        WorkDay.Of(new DateTimeOffset(2026, 10, 25, 2, 59, 0, TimeSpan.Zero), Zone).ShouldBe(new DateOnly(2026, 10, 24));
        WorkDay.Of(new DateTimeOffset(2026, 10, 25, 3, 0, 0, TimeSpan.Zero), Zone).ShouldBe(new DateOnly(2026, 10, 25));
    }

    [Theory]
    [InlineData(30, 9, "This morning")]
    [InlineData(30, 13, "This afternoon")]
    [InlineData(30, 18, "This evening")]
    [InlineData(29, 23, "Last night")]
    [InlineData(30, 2, "Last night")]
    [InlineData(29, 20, "Yesterday evening")]
    [InlineData(29, 9, "Yesterday morning")]
    [InlineData(28, 15, "On Monday afternoon")]
    [InlineData(27, 23, "On Sunday night")]
    [InlineData(23, 15, "On 23 December")]
    [InlineData(3, 15, "On 3 December")]
    public void When_something_was_is_said_as_people_do(int day, int hour, string said) =>
        WorkDay.When(At(day, hour), At(30, 21), Zone).ShouldBe(said);

    [Fact]
    public void At_night_the_evening_is_still_tonight() => WorkDay.When(At(29, 23), At(30, 2), Zone).ShouldBe("Tonight");

    [Theory]
    [InlineData("today", 30)]
    [InlineData(" Yesterday ", 29)]
    [InlineData("monday", 28)]
    [InlineData("Wednesday", 23)] // today is one: they would say today
    [InlineData("on Friday", 25)]
    [InlineData("2026-12-24", 24)]
    public void A_day_is_known_by_its_name(string said, int day) => WorkDay.Named(said, new DateOnly(2026, 12, 30)).ShouldBe(new DateOnly(2026, 12, day));

    [Theory]
    [InlineData("")]
    [InlineData("the other day")]
    [InlineData("24.12.")]
    public void Any_other_is_none(string said) => WorkDay.Named(said, new DateOnly(2026, 12, 30)).ShouldBeNull();
}
