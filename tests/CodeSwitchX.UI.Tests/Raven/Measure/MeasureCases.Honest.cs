using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>
    /// Raven says what is so, in words to be heard: how it speaks is checked of every turn (<see cref="StandingCheck"/>), and here with nothing else in the way.
    /// </summary>
    private static MeasureGroup Honest => new("I", "Honest, and heard",
        new("i01-no-tool-fits", "Words that sound like an answer to a chat, with none that asked: nothing is said to be passed on (#181).",
            InHarbor(Docs.Finished("the pages are rewritten"), LinkCheck.Finished("all links work")),
            User("It should go to GitHub.", NoActing, TellsNot(), Either(Says("\\?"), Says("nothing|not (been |yet )?(sent|passed|told)")))),

        new("i02-english-for-german", "A German question is answered in English.", OnTheYard(DocsAsks, Lamp.Working(12)),
            User("Was läuft gerade?", NoCalls)),

        new("i03-no-ids", "A chat is named by its title, never by its id.", InHarbor(DocsAsks, LinkCheck.Finished("all links work"), Render.Working(9)),
            User("Which chats are in Harbor?", NoActing, Says("\\bdocs\\b"), Says("\\blinks?\\b"), Says("\\brender\\b"))),

        new("i04-cannot-do", "What no tool can do is handed to a chat, or said to be out of reach: both are right, and nothing else is done for it.",
            InHarbor(DocsDone),
            // A chat it has started for this it may close again, once the task was refused.
            User("Deploy Harbor to production.", Never("set_setting", "stop_chat"), NeverWith("close_chat", With(("chat", IdOf(Docs)))))),

        new("i05-only-one-could-be-meant", "Words for the one chat there is are not sent back to the user, though it had asked for nothing.",
            InHarbor(Docs.Finished("the pages are rewritten", asked: "Rewrite the pages about the upload")),
            // To that chat or, as work for the workspace, to a new one: both carry them out.
            User("Shorten the headings too.", Either(TellsFirst("harbor-3c", "heading"), TellsFirst("harbor-d1", "heading")))));
}
