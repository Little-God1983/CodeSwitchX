using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#511: what of Raven's answer the user's next words answer. Where it is repeated: <see cref="MissionsTests"/>.</summary>
public sealed class UserLineTests
{
    /// <summary>Lines that answer nothing Raven had asked, as most do.</summary>
    internal static IReadOnlyList<UserLine> Said(params IEnumerable<string> lines) => [.. lines.Select(l => new UserLine(l))];

    [Theory]
    [InlineData("Shall I have the link check run now?")]
    [InlineData("The pages are online. Shall I have the link check run now?")]
    [InlineData("The docs chat is on it! It takes a while. Shall I have the link check run now?\n")]
    [InlineData("The pages are online.\r\n\r\nShall I have the  link check\nrun now? ")]
    public void What_Raven_asked_is_the_sentence_its_answer_ends_on(string said) => UserLine.AskedOf(said).ShouldBe("Shall I have the link check run now?");

    /// <summary>"Shall I?" says as little as the yes to it: what it is about stands in front of it. No more than one sentence of that.</summary>
    [Theory]
    [InlineData("The link check is still to run. Shall I?", "The link check is still to run. Shall I?")]
    [InlineData("The pages are online. The link check is still to run. Shall I now?", "The link check is still to run. Shall I now?")]
    [InlineData("The link check is still to run. Shall I start it?", "Shall I start it?")]
    [InlineData("Docs? Or pier?", "Docs? Or pier?")]
    public void A_very_short_question_takes_the_sentence_before_it_along(string said, string asked) => UserLine.AskedOf(said).ShouldBe(asked);

    [Theory]
    [InlineData("Shall I?")]
    [InlineData("?")]
    [InlineData("``` which one?")]
    public void A_question_with_nothing_in_front_of_it_is_all_there_is(string said) => UserLine.AskedOf(said).ShouldBe(said);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \n")]
    [InlineData("The pages are online.")]
    [InlineData("Shall I have the links checked? Say so when you like.")]
    [InlineData("Shall I have the links checked? (interrupted)")]
    public void An_answer_that_does_not_end_on_a_question_asked_nothing(string? said) => UserLine.AskedOf(said).ShouldBeNull();

    /// <summary>A dot that ends no sentence cuts none: half a question is no question.</summary>
    [Theory]
    [InlineData("It is built. Shall I publish v1.2 to e.g. the staging site?", "Shall I publish v1.2 to e.g. the staging site?")]
    [InlineData("It is built. Shall I open docs/index.html now?", "Shall I open docs/index.html now?")]
    public void A_dot_inside_the_question_does_not_cut_it(string said, string asked) => UserLine.AskedOf(said).ShouldBe(asked);

    /// <summary>It is cut where it is repeated, by the room there is there.</summary>
    [Fact]
    public void A_long_question_is_kept_whole()
    {
        var asked = $"Shall I tell {string.Join(", ", Enumerable.Range(1, 200).Select(i => $"reader {i}"))}?";

        UserLine.AskedOf("They are online. " + asked).ShouldBe(asked);
    }

    /// <summary>So one said again is told from the same yes to another question.</summary>
    [Fact]
    public void The_same_words_to_another_question_are_another_line()
    {
        new UserLine("Yes.", "Shall I close it?").ShouldBe(new UserLine("Yes.", "Shall I close it?"));
        new UserLine("Yes.", "Shall I close it?").ShouldNotBe(new UserLine("Yes.", "Shall I push it?"));
        new UserLine("Yes.", "Shall I close it?").ShouldNotBe(new UserLine("Yes."));
    }
}
