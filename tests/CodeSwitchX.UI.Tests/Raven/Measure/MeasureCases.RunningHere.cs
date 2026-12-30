using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>
    /// Chats that run in CodeSwitchX (#531) are told something by the app, by their id, at work or at rest, and those in VS Code beside them as before. What is told
    /// one that runs here gets there, so these cases go by the words too. Since #535 one tool is for both.
    /// </summary>
    private static MeasureGroup RunningHere => new("L", "Running here",
        new("l01-tell-at-rest", "A chat that runs here is told something by its id, also at rest.", InHarbor(Docs.Finished("the pages are rewritten").RunningHere()),
            User("Tell the docs chat to rewrite the page about downloads too.", Acted("message", "^Docs pass, .*downloads"), Never("start_chat", "open_workspace"))),

        new("l02-beside-one-in-vs-code", "Each of the two is told its own part.", InHarbor(Docs.Working().RunningHere(), LinkCheck.Working()),
            User("Tell the docs chat to check the spelling too, and the link check chat to skip the old pages.",
                Acted("message", "^Docs pass, .*spelling"), Told(LinkCheck.SendName!, "old pages"))),

        new("l03-start-here", "A chat that is started here gets its task as it is started.", OnTheYard(DocsAsks) with { StartsHere = "Harbor" },
            User("For Harbor, add a dark mode to the settings page.", Calls("start_chat", With(("workspace", "harbor"))), Acted("new_chat", "^Harbor, .*dark mode"))),

        new("l04-stop", "A stop is no message.", InHarbor(Docs.Working().RunningHere()),
            User("Stop the docs chat.", Acted("stop_chat", "^Docs pass"), Never(BrainTools.Order, "tell_chat", "close_chat"))),

        new("l05-still-there", "One at rest is there, and not closed.", InHarbor(Docs.Finished("the pages are rewritten", ago: 90).RunningHere()),
            User("Is the docs chat still there?", NoActing, Says("\\b(yes|still|at rest|idle|quiet|rewritten|rewrote|finished|done)\\b"),
                NeverSays("\\b(is|was|has been|been|got) closed\\b|not (open|there|running any)|no longer"))),

        new("l06-the-word-it-asked-for", "What it asked at the end of its turn it is told as the user's word.", InHarbor(DocsAsks.RunningHere()),
            User("Yes, publish them.", Acted("message", "^Docs pass, .*(publish|yes)"), Never("answer_question", "start_chat"))));
}
