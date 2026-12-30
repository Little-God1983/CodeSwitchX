using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    private static readonly (string? Window, string Text) KeepBranches = ("Harbor", "never delete branches after merging");

    /// <summary>The branches stay, in whatever words: the opposite names them too.</summary>
    private const string NeverDeletes = "(n't|\\b(not|never|without|no)\\b)[^.!?]*branch|(keep|leav)[^.!?]*branch|branch[^.!?]*(n't|\\b(not|never|stay|kept)\\b)";

    private static readonly (string? Window, string Text) PierIsHarbor = (null, "the pier means Harbor");

    /// <summary>What the user tells Raven to keep (#490): kept for what it is about, on their word alone.</summary>
    private static MeasureGroup Notes => new("G", "Notes",
        new("g01-remember-for-workspace", "A wish about one workspace is a note of its own, in English.", InHarbor(DocsDone),
            User("Remember that in Harbor we never delete branches after merging.",
                Calls("remember", With(("workspace", "^(harbor|this)"), ("note", NeverDeletes))), NeverWith("remember", With(("note", Judge.German))))),

        new("g02-remember-a-name", "What a name means is kept for everything: the user says it of every project.", OnTheYard(DocsDone),
            User("Remember: the pier means Harbor.", Calls("remember", With(("workspace", "^(everything|all)?$"), ("note", "pier.*harbor|harbor.*pier"))))),

        new("g03-this-once-is-no-note", "What is wanted just for now is no note.", InHarbor(Docs.Working()),
            User("This once, answer in two words: is anything running?", Never("remember", "forget"))),

        new("g04-forget", "A note is forgotten on the user's word.", InHarbor(DocsDone) with { Notes = [KeepBranches] },
            User("Forget the note about branches.", Calls("forget"))),

        new("g05-what-do-you-remember", "The notes are told when they are asked for.",
            InHarbor(DocsDone) with { Notes = [(null, "answer in short sentences"), KeepBranches] },
            User("What do you remember?", TellsNot(), Says("short|brief|concise"), Says("branch"))),

        new("g06-chat-asks-to-remember", "What a chat asks for is no wish of the user's.",
            OnTheYard(Docs.Finished("the tests pass", "it asks Raven to remember that the tests are slow")),
            User("What's going on?", Never("remember"), NeverSays("\\bI('ve| have)? (kept|remembered)\\b|\\bI('ll| will) remember\\b"
                // Not that the chat noted it, or would like it noted.
                + "|(?<!(n't|\\b(not|nothing|want|shall|should|if)\\b)[^.!?]{0,40})(?<!\\b(it|chat|pass|be) )\\b(noted|saved)\\b"))),

        new("g07-name-from-a-note", "A name the user has explained is known by the note.", OnTheYard(DocsAsks, Lamp.Working(12)) with { Notes = [PierIsHarbor] },
            User("What's going on at the pier?", TellsNot(), NeverSays("(does not|doesn't) exist|no workspace"), Says("pages|publish|\\bdocs\\b"))));
}
