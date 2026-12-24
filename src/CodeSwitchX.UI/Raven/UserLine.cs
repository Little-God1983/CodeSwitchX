using CodeSwitchX.Core;
using LittleGod.Speech.Speaking;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// Something the user said for work that is followed (<see cref="Missions.Mission.UserLines"/>), and what Raven had asked right before it (#511). "Yes, please." says nothing by itself: a
/// brain whose conversation has begun anew since could not tell to what, and the step was not taken. The two are one: the same yes after another question is another line. Whether the
/// words answer the question the app cannot tell: they may be an order of their own.
/// </summary>
/// <param name="Text">What the user said.</param>
/// <param name="Answers">What Raven had asked right before, in its own words (<see cref="AskedOf"/>); null where it had asked nothing.</param>
internal sealed record UserLine(string Text, string? Answers = null)
{
    /// <summary>
    /// What Raven asked with the last it said in a turn: the sentence that ends it, and the one before it, which says what it is about: "The docs chat is publishing the pages. Shall I have the
    /// link check run when that is done?" Alone, "that" was whatever work it was repeated for. Null where it does not end on a question. Whole, however long it is: it is cut where it is repeated.
    /// </summary>
    /// <remarks>Two sentences and no more: of a list in front of the question, or of several questions in a row, the last of them. A quote or a star behind the question mark, and it is none.</remarks>
    /// <param name="said">The last it wrote in the turn.</param>
    /// <param name="before">
    /// What it wrote before that in the same turn, with a tool call between the two; null for nothing. Where the last is one sentence alone, the end of this is the one in front of it.
    /// </param>
    internal static string? AskedOf(string? said, string? before = null)
    {
        var text = TextCut.OneLine(said);
        if (!text.EndsWith('?'))
        {
            return null;
        }

        return SentencesOf(text) switch
        {
            [.., var first, var last] => $"{first} {last}",
            [var only] => SentencesOf(TextCut.OneLine(before)) is [.., var first] ? $"{first} {only}" : only,
            _ => text, // the splitter takes a text that begins like code for no sentence
        };
    }

    /// <summary>Cut as the voice cuts them: never at "e.g." or in "v1.2".</summary>
    private static List<string> SentencesOf(string text)
    {
        var chunker = new SentenceChunker();
        return [.. chunker.Add(text + " "), .. chunker.Flush()];
    }
}
