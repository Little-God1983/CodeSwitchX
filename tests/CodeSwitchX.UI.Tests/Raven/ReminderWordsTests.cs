using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#538: what Raven says as it comes back to what waits.</summary>
public sealed class ReminderWordsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private static WaitingThing Thing(string work, int minutes, WaitingFor what = WaitingFor.Answer) => new(work, Now.AddMinutes(-minutes), null, "Harbor", work, what);

    [Theory]
    [InlineData(0, "In Harbor, the lamp waits for your answer, for 40 minutes now.")]
    [InlineData(1, "By the way, in Harbor, the lamp still waits for your answer.")]
    [InlineData(2, "In Harbor, the lamp is still waiting for your answer, for 40 minutes now.")]
    [InlineData(3, "In Harbor, the lamp has been waiting for your answer for 40 minutes. It goes no further without you.")]
    [InlineData(9, "In Harbor, the lamp has been waiting for your answer for 40 minutes. It goes no further without you.")]
    public void One_thing_is_told_more_insistently_each_time(int step, string said) => ReminderWords.Of([Thing("the lamp", 40)], step, Now).ShouldBe(said);

    [Fact]
    public void A_permission_and_a_failure_say_what_they_are()
    {
        ReminderWords.Of([Thing("the lamp", 40, WaitingFor.Permission)], 1, Now).ShouldBe("By the way, in Harbor, the lamp still waits for your okay.");
        ReminderWords.Of([Thing("the lamp", 40, WaitingFor.Failed)], 2, Now).ShouldBe("In Harbor, the lamp failed 40 minutes ago, and nothing has happened there since.");
    }

    [Fact]
    public void Of_several_three_are_named_and_the_rest_counted()
    {
        ReminderWords.Of([Thing("the lamp", 120), Thing("the boats", 60, WaitingFor.Failed), Thing("the pages", 20), Thing("a", 5), Thing("b", 5)], 2, Now)
            .ShouldBe("Five things are still waiting for you: in Harbor, the lamp, for 2 hours; in Harbor, the boats, which failed an hour ago; in Harbor, the pages, for 20 minutes; and two more.");
        ReminderWords.Of([Thing("the lamp", 120), Thing("the pages", 20)], 1, Now)
            .ShouldBe("By the way, two things still wait for you: in Harbor, the lamp, for 2 hours; and in Harbor, the pages, for 20 minutes.");
    }

    [Theory]
    [InlineData(0, "a minute")]
    [InlineData(7, "7 minutes")]
    [InlineData(23, "25 minutes")]
    [InlineData(56, "an hour")]
    [InlineData(74, "an hour")]
    [InlineData(95, "an hour and a half")]
    [InlineData(200, "3 hours")]
    [InlineData(24 * 60, "a day")]
    [InlineData(50 * 60, "2 days")]
    public void The_time_is_told_as_one_says_it(int minutes, string said) => ReminderWords.Long(TimeSpan.FromMinutes(minutes)).ShouldBe(said);
}
