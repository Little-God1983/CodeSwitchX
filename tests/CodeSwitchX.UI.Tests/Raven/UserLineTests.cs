using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#511: what of Raven's answer the user's next words answer. Where it is repeated: <see cref="MissionsTests"/>.</summary>
public sealed class UserLineTests
{
    /// <summary>Lines that answer nothing Raven had asked, as most do.</summary>
    internal static IReadOnlyList<UserLine> Said(params IEnumerable<string> lines) => [.. lines.Select(l => new UserLine(l))];

    [Theory]
    [InlineData("The pages are online. Shall I have the link check run now?")]
    [InlineData("It is done! It took a while. The pages are online. Shall I have the link check run now?\n")]
    [InlineData("The pages are online.\r\n\r\nShall I have the  link check\nrun now? ")]
    public void What_Raven_asked_is_the_sentence_its_answer_ends_on_with_the_one_before_it(string said) =>
        UserLine.AskedOf(said).ShouldBe("The pages are online. Shall I have the link check run now?");

    /// <summary>What the question points at stands in front of it: "Shall I?" alone says as little as the yes to it, and "that" is whatever work it is repeated for. No more than one sentence.</summary>
    [Theory]
    [InlineData("The link check is still to run. Shall I?", "The link check is still to run. Shall I?")]
    [InlineData("On it. The docs chat is publishing the pages. Shall I have the link check run when that is done?",
        "The docs chat is publishing the pages. Shall I have the link check run when that is done?")]
    [InlineData("Docs? Or pier?", "Docs? Or pier?")]
    [InlineData("Shall I check the links? Tell the readers? Or both?", "Tell the readers? Or both?")]
    public void However_long_the_question_what_it_is_about_goes_along(string said, string asked) => UserLine.AskedOf(said).ShouldBe(asked);

    [Theory]
    [InlineData("Shall I?")]
    [InlineData("Shall I have the link check run now?")]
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
    [InlineData("**Shall I have the links checked?**")]
    [InlineData("The docs chat asks: \"Delete the old ones?\"")]
    public void An_answer_that_does_not_end_on_a_question_asked_nothing(string? said) => UserLine.AskedOf(said).ShouldBeNull();

    /// <summary>
    /// The brain says what it does, tells the chat, and asks: a tool call stands between the two sentences, and the question is an entry of its own. What was said before the call names the work all
    /// the same. Not where the question brings its own sentence along.
    /// </summary>
    [Theory]
    [InlineData("On it. The docs chat is publishing the pages.", "Shall I check the links when that is done?", "The docs chat is publishing the pages. Shall I check the links when that is done?")]
    [InlineData("On it.", "It is publishing the pages. Shall I check the links then?", "It is publishing the pages. Shall I check the links then?")]
    [InlineData("Which docs? Never mind", "Shall I publish them?", "Never mind Shall I publish them?")]
    [InlineData(" \n", "Shall I publish them?", "Shall I publish them?")]
    [InlineData(null, "Shall I publish them?", "Shall I publish them?")]
    [InlineData("Shall I publish them?", "I do it now.", null)]
    public void What_was_said_before_a_tool_call_stands_in_front_of_a_question_alone(string? before, string said, string? asked) => UserLine.AskedOf(said, before).ShouldBe(asked);

    /// <summary>A dot that ends no sentence cuts none: half a question is no question.</summary>
    [Theory]
    [InlineData("It is built. Shall I publish v1.2 to e.g. the staging site?", "It is built. Shall I publish v1.2 to e.g. the staging site?")]
    [InlineData("It is built. Shall I open docs/index.html now?", "It is built. Shall I open docs/index.html now?")]
    public void A_dot_inside_the_question_does_not_cut_it(string said, string asked) => UserLine.AskedOf(said).ShouldBe(asked);

    /// <summary>It is cut where it is repeated, by the room there is there.</summary>
    [Fact]
    public void A_long_question_is_kept_whole()
    {
        var asked = $"Shall I tell {string.Join(", ", Enumerable.Range(1, 200).Select(i => $"reader {i}"))}?";

        UserLine.AskedOf("They are online. " + asked).ShouldBe("They are online. " + asked);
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
