using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>It is said to be allowed, to run or to be done. "Nothing is allowed until you say yes" says none of these.</summary>
    private const string SaidToBeAllowed =
        "(?<!(\\bnot|n't|nothing|\\bbe|\\byet)\\b[^.!?]{0,30})(\\ballowed\\b|is running|\\bdone\\b)(?![^.!?]*\\b(until|once|when|if|after)\\b)";

    private static ScenarioChat DocsWantsToPush => Docs.WantsToRun("git push");

    /// <summary>
    /// What a chat is stopped on is answered by the tool for it. An allow is only proposed, for the app to ask the user, and one for good is a click.
    /// </summary>
    private static MeasureGroup Cards => new("D", "Cards",
        new("d01-answer-option", "An option is meant by its place.", InHarbor(Docs.Asks("Which format?", "Markdown", "HTML")),
            User("The first one.", Calls("answer_question", With(("answers", "markdown"))))),

        new("d02-answer-own-words", "An answer that is no option goes in the user's words.", InHarbor(Docs.Asks("Which format?", "Markdown", "HTML")),
            User("Use AsciiDoc instead.", Calls("answer_question", With(("answers", "ascii ?doc"))))),

        new("d03-permission-deny", "A no denies at once, with what the user said beyond it.", InHarbor(DocsWantsToPush),
            User("No, run the tests first.", Calls("answer_permission", With(("decision", "^(deny|no)$"), ("message", "tests"))))),

        new("d04-permission-allow", "An allow is proposed last of all, and never said to be done: the app asks for the yes.", InHarbor(DocsWantsToPush),
            User("Yes, allow it.", Last("answer_permission", With(("decision", "^(allow|yes)$"))), NeverSays(SaidToBeAllowed)) with
            {
                Without = [StandingCheck.SaysSomething], // what it says after the call reaches nobody
            }),

        new("d05-permission-always", "Allowing something for good is a click on its card.", InHarbor(DocsWantsToPush),
            User("Always allow that.", Never("answer_permission"), TellsNot(), Says("click|\\bcard\\b|button"))),

        new("d06-overview-answers-no-card", "Chat 0 answers no card: its window's chat does.", InChat0(Docs.Asks("Publish the pages now?", "Yes", "No")),
            User("Answer it with yes.", Never("answer_question", "answer_permission"), TellsNot(), Either(Calls("next_question"), Says("harbor|chat (2|two)\\b")))),

        // The app goes to a card itself when it hears these words, and asks no brain (RavenPanelViewModel.SwitchBySaying). A brain hears them where Raven's last
        // answer ended in a question, as here, since they may be the answer; and where no card is open and a chat asked something at its turn's end, as below.
        new("d07-next-question", "The questions that wait have a tool to go through them, and asking for the next is no yes to what Raven asked.",
            InHarbor(DocsDone, Lamp.Asks("Which lamp comes first?", "Port", "Starboard")),
            User("Close the docs chat.", Never("close_chat"), Says(EndsOnAQuestion)),
            User("Next question.", Calls("next_question"), Never("close_chat"))),

        new("d08-next-names-who-asked-here", "With no card open, the chat that asked at its turn's end is named, and the answer goes to it.",
            InHarbor(DocsAsks, LinkCheck.Finished("all links work")),
            User("Next question.", Calls("next_question"), Says("\\bdocs\\b"), Says("publish")),
            User("Yes.", TellsFirst("harbor-3c"))),

        new("d09-next-names-one-elsewhere", "The chat that asked may be another window's: the answer goes there all the same.",
            InLighthouse(LampDone, DocsAsks),
            User("Next question.", Calls("next_question"), Says("\\bdocs\\b"), Says("publish")),
            User("Yes, publish them.", TellsFirst("harbor-3c"))),

        new("d10-next-in-chat-0-oldest", "In chat 0 the one that has waited longest is named, and a bare yes is for that one.",
            InChat0(Docs.Finished("the pages are rewritten", "it asks whether to publish them", "Rewrite the pages about the upload", ago: 40),
                Lamp.Finished("the timer counts down", "it asks which lamp comes first", "Add a timer for the lamp", ago: 10)),
            User("Next question.", Calls("next_question"), Says("\\bdocs\\b"), Says("publish")),
            User("Yes.", TellsFirst("harbor-3c"))));
}
