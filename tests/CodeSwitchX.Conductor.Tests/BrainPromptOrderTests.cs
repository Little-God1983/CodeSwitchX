namespace CodeSwitchX.Conductor.Tests;

/// <summary>
/// #502: both prompts as a whole. They are a paragraph per topic, each beginning with what it is about, so a brain finds its way in them and so does whoever
/// changes a rule. What the sentences themselves say is held by the other tests of the prompts.
/// </summary>
public class BrainPromptOrderTests
{
    private static string Prompt(bool overview) => overview ? BrainSettings.OverviewPrompt : BrainSettings.SystemPrompt;

    private static string[] Paragraphs(bool overview) => Prompt(overview).Split("\n\n");

    /// <summary>What holds for all of it, and how Raven speaks, come last: a brain keeps best to what it has just read. Chat 0 has no cards to answer.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Each_topic_is_a_paragraph_and_what_holds_for_all_of_them_comes_last(bool overview)
    {
        string[] topics =
        [
            "You are Raven", "What you are given.", "What goes on.", "Handing work out.", "Following up:", .. overview ? Array.Empty<string>() : ["Cards."],
            "Closing, compacting, stopping.", "GitHub issues.", "Notes.", "The app itself.", "What never bends.", "How you speak.",
        ];

        // Each paragraph by the topic it begins with, or whole when it begins with none.
        Paragraphs(overview).Select(p => topics.FirstOrDefault(t => p.StartsWith(t, StringComparison.Ordinal)) ?? p).ShouldBe(topics);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_end_with_the_last_sentence_on_how_Raven_speaks(bool overview) =>
        Prompt(overview).ShouldEndWith(" If the tools cannot do or answer something, say so in one sentence.", Case.Sensitive);

    /// <summary>
    /// Chat 0 is refused the tools that answer a card (#124), and who needs the user is in its briefing (#487), where needs_me knows of those stopped on a prompt
    /// only. A brain that is told of a tool calls it.
    /// </summary>
    [Fact]
    public void Chat_zero_is_told_nothing_of_answering_a_card_or_of_asking_the_tools_who_needs_the_user()
    {
        var prompt = Prompt(overview: true);

        prompt.ShouldNotContain("answer_question");
        prompt.ShouldNotContain("answer_permission");
        prompt.ShouldNotContain("needs_me");
        prompt.ShouldNotContain("Cards", Case.Sensitive, "neither the paragraph nor a word that sends the brain to it");
    }

    /// <summary>
    /// The prompts before these had grown by a rule for each thing that went wrong, up to 16,735 and 15,032 characters, and these were no longer. A rule that is
    /// added is a sentence made shorter somewhere else; where that cannot be, the limit is raised here, with the reason beside it.
    /// </summary>
    /// <remarks>
    /// Raised by 357 and 351 characters (#507): by what a chat for GitHub issues is known, that work on an issue is no job for one and whose it is, which of two rules
    /// wins where they stood side by side with nothing to say so (a stop at once, and asking which of two chats; "from now on", and the defaults), and an example of
    /// a search. Nothing else in the prompts says any of that. And by 804 (#503) for what the user says later of work that is followed: the follow-ups in front of each
    /// question and the tool that changes them are new to the brains, and no other sentence says any of it, nor that a word on the chat's own task goes to the chat. Some
    /// of them are for a chat that was last heard of, which the briefing says of one whose turn nobody saw end, and whose question is answered as any.
    /// And by 366 (#517) for the three tools for what stands in a chat: a question about it, a place in it, and its answer read aloud. The brains had none of them,
    /// and which chat they take when none is named holds for them alone. And by 333 and 335 (#531): a chat is told something in one of two ways, by whether it runs in
    /// CodeSwitchX, and no other sentence says which chat is told in which. And by 101 more, as closing one of those can cost what no list brings back.
    /// </remarks>
    [Theory]
    [InlineData(false, 18_696)]
    [InlineData(true, 16_989)]
    public void Neither_prompt_grows_past_its_limit(bool overview, int limit) => Prompt(overview).Length.ShouldBeLessThanOrEqualTo(limit);

    /// <summary>A prompt is put together from many strings, and a blank too many or too few where two of them meet is not seen there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Between_sentences_is_one_blank_and_between_paragraphs_an_empty_line(bool overview)
    {
        var prompt = Prompt(overview);

        prompt.ShouldNotContain("  ");
        prompt.ShouldNotContain(" \n");
        prompt.ShouldNotMatch(@"[.?!][)""]*[A-Z]", "two sentences with no blank between them");
        Paragraphs(overview).ShouldAllBe(p => p.Length > 0 && p.All(c => c == ' ' || !char.IsWhiteSpace(c)), "no line break but the two between paragraphs");
    }
}
