namespace CodeSwitchX.Conductor.Tests;

/// <summary>
/// #502: the prompt as a whole. It is a paragraph per topic, each beginning with what it is about, so a brain finds its way in it and so does whoever
/// changes a rule. What the sentences themselves say is held by the other tests of the prompts.
/// </summary>
public class BrainPromptOrderTests
{
    private static string[] Paragraphs => BrainSettings.SystemPrompt.Split("\n\n");

    /// <summary>What holds for all of it, and how Raven speaks, come last: a brain keeps best to what it has just read.</summary>
    [Fact]
    public void Each_topic_is_a_paragraph_and_what_holds_for_all_of_them_comes_last()
    {
        string[] topics =
        [
            "You are Raven", "What you are given.", "What goes on.", "Handing work out.", "Following up:", "Cards.",
            "Closing, compacting, stopping.", "GitHub issues.", "Notes.", "The app itself.", "What never bends.", "How you name the work.", "How you speak.",
        ];

        // Each paragraph by the topic it begins with, or whole when it begins with none.
        Paragraphs.Select(p => topics.FirstOrDefault(t => p.StartsWith(t, StringComparison.Ordinal)) ?? p).ShouldBe(topics);
    }

    [Fact]
    public void It_ends_with_the_last_sentence_on_how_Raven_speaks() =>
        BrainSettings.SystemPrompt.ShouldEndWith(" If the tools cannot do or answer something, say so in one sentence.", Case.Sensitive);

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
    /// And #534 made one prompt of the two, which is longer than the window's was by about 2,000 characters: what "that" means across projects, that what is on screen is never enough to act on, how a decision is
    /// explained, the offer at the end, and how the work is named. Chat 0's went, 16,989 characters.
    /// And by 380 (#539): that a result another chat waits for is offered to be passed on is the one step Raven takes on its own idea, against the sentence before it, and that the app offers to
    /// close what is merged keeps a brain from offering it a second time.
    /// </remarks>
    [Fact]
    public void It_does_not_grow_past_its_limit() => BrainSettings.SystemPrompt.Length.ShouldBeLessThanOrEqualTo(21_730);

    /// <summary>A prompt is put together from many strings, and a blank too many or too few where two of them meet is not seen there.</summary>
    [Fact]
    public void Between_sentences_is_one_blank_and_between_paragraphs_an_empty_line()
    {
        var prompt = BrainSettings.SystemPrompt;

        prompt.ShouldNotContain("  ");
        prompt.ShouldNotContain(" \n");
        prompt.ShouldNotMatch(@"[.?!][)""]*[A-Z]", "two sentences with no blank between them");
        Paragraphs.ShouldAllBe(p => p.Length > 0 && p.All(c => c == ' ' || !char.IsWhiteSpace(c)), "no line break but the two between paragraphs");
    }
}
