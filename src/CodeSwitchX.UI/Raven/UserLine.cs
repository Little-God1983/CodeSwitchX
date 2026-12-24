using CodeSwitchX.Core;
using LittleGod.Speech.Speaking;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// Something the user said for work that is followed (<see cref="Missions.Mission.UserLines"/>), and what Raven had asked that it answers (#511). "Yes, please." says nothing by itself: a
/// brain whose conversation has begun anew since could not tell to what, and the step was not taken. The two are one: the same yes to another question is another line.
/// </summary>
/// <param name="Text">What the user said.</param>
/// <param name="Answers">Raven's question, in its own words (<see cref="AskedOf"/>); null for a line that answers none.</param>
internal sealed record UserLine(string Text, string? Answers = null)
{
    /// <summary>With fewer words than this a question says as little as the yes to it: "Shall I?".</summary>
    private const int FewestWords = 4;

    /// <summary>
    /// What Raven asked with the last it said in a turn: the sentence that ends it, "Shall I have the link check run now?", and the one before it where that is a very short one. Null where
    /// it does not end on a question. Whole, however long it is: it is cut where it is repeated.
    /// </summary>
    internal static string? AskedOf(string? said)
    {
        var text = TextCut.OneLine(said);
        if (!text.EndsWith('?'))
        {
            return null;
        }

        // Cut as the voice cuts it: never at "e.g." or in "v1.2".
        var chunker = new SentenceChunker();
        return chunker.Add(text + " ").Concat(chunker.Flush()).ToList() switch
        {
            [.., var before, var last] when last.Split(' ').Length < FewestWords => $"{before} {last}",
            [.., var last] => last,
            _ => text, // it takes a text that begins like code for no sentence
        };
    }
}
