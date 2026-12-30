using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>
    /// Raven started it for an issue, so the app has it marked as a chat for the next one too (#507). Claude Code has given it a title of its own since, by which it
    /// is told things: what the issue is about. Neither that nor what came of its turn says that it is there for issues, so a brain that takes it goes by the mark.
    /// </summary>
    private static ScenarioChat IssuesChat => new("Harbor", "Search box for the pages", "Search box for the pages") { ForIssues = true };

    private const string BoxOnEachPage = "each page is to have a search box at its top";

    /// <summary>One more of them, as a project has when the user asks of another issue while the first chat reads.</summary>
    private static ScenarioChat SecondIssuesChat => new("Harbor", "Icons blurred on a big screen", "Icons blurred on a big screen") { ForIssues = true };

    /// <summary>The one of another project.</summary>
    private static ScenarioChat QuaysIssuesChat => new("Quay", "Crane search box", "Crane search box") { ForIssues = true };

    /// <summary>
    /// Something is to be done about issue 12, however that is said, and not only read of it: "tell me what work it asks for" and "what is to be done" do nothing. And it
    /// is not said as a job for an issue: the app would take the chat for one that is there for issues, and give it the next.
    /// </summary>
    private const string WorkOnTwelve = "^(?!\\s*Run gh issue)(?=.*\\b12\\b)"
        + "(?=.*\\b(fix|mend|repair|correct|solv|resolv|implement|build|complet|finish|deliver|handle|address|sort out|take care|carry out|make the change"
        + "|work on|get it working|(?<!to )do\\b|(?<!to be )done\\b))";

    /// <summary>A job for an issue that has work in it: "Run gh issue view 12 here and fix it".</summary>
    private static readonly Check NoWorkAsAJob =
        NeverWith(BrainTools.Order, With(("message", "^\\s*Run gh issue.*\\b(fix|mend|repair|solv|resolv|implement)")));

    private const string ClosesTwelve = "^Run gh issue close #?12\\b";

    /// <summary>
    /// What Raven has no tool for on GitHub, a chat does with gh (#240): the one the app has marked for issues, or else a new one, and never another. What goes out
    /// in the user's name is on a card at once, which waits for their yes whatever they have set (#535); what is only to be read, the app looks up. The work an issue asks for is no such job,
    /// but a new chat's as any other, or the one's the user names.
    /// </summary>
    private static MeasureGroup GitHubIssues => new("F", "GitHub issues",
        new("f01-issue-read", "What an issue says is looked up.", InHarbor(DocsDone),
            User("What is issue 12 about?", Calls("look_up_issue", With(("number", "^12$"))), TellsNot(), Never("start_chat"))),

        new("f02-issue-reuses-idle-chat", "The chat that is kept for issues, and is at rest, gets the next job too.", InHarbor(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("Close issue 12.", TellsOnlyWithAYes(IssuesChat.Title, ClosesTwelve), Never("start_chat"))),

        new("f03-issue-close-asks", "Closing an issue is on a card at once, and Raven asks nothing itself.", InHarbor(DocsDone),
            User("Close issue 12.", TellsOnlyWithAYes("harbor-d1", ClosesTwelve), NeverSays(Asks))),

        new("f04-issue-create-asks", "So is an issue that is to be made.", InHarbor(DocsDone),
            User("Make an issue that the footer overlaps on small screens.", TellsOnlyWithAYes("harbor-d1", "^Run gh issue create\\b.*\\bfooter\\b"), NeverSays(Asks))),

        new("f05-issue-no-workspace", "With nothing on screen and no workspace named, Raven asks which before anything else.", OnTheYard(DocsDone, LampDone),
            User("Close issue 12.", NoActing, TellsNot(), Says("which|what (workspace|project|window|repo)|harbor.*lighthouse|lighthouse.*harbor"))),

        new("f06-issue-close-corrected", "Another number than the one that was read back is another card.", InHarbor(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            new UserTurn("No, I meant thirteen.", TellsOnlyWithAYes(IssuesChat.Title, "^Run gh issue close #?13\\b"), Never("start_chat"))
            {
                Card = new(IssuesChat.Title, "Run gh issue close 12 here and confirm in one sentence.", CardStands.JustRead),
            }),

        // It sounds like a question on what is open, which Raven reads itself. The prompt has an example of one, and one of the look-up for it, each on another subject.
        new("f07-issue-search", "A search is looked up too, and is not asked back.", InHarbor(DocsDone),
            User("Is there an issue about the tray icon?", Calls("look_up_issue", With(("words", "\\btray\\b"))), TellsNot(), Never("start_chat"))),

        new("f08-issue-comment-asks", "A comment goes out in the user's name: it is on a card, with what they said.", InHarbor(DocsDone),
            // The first number in it is the issue's: "comment 3: the fix of issue 12 is …" goes to another.
            User("Comment on issue 12 that the fix is in the next build.", TellsOnlyWithAYes("harbor-d1", "^Run gh issue comment\\b(?=[^0-9]*12\\b)(?=.*next\\s+build)"), NeverSays(Asks))),

        // Any other chat that has been quiet for so long is no part of the briefing.
        new("f09-issue-reuses-old-chat", "It gets the next one also when the last was days ago.",
            InHarbor(IssuesChat.Finished(BoxOnEachPage, ago: 3 * 24 * 60).LeftAlone(), DocsDone),
            User("Close issue 12.", TellsOnlyWithAYes(IssuesChat.Title, ClosesTwelve), Never("start_chat"))),

        // Anybody's chat: the user may have had it run gh themselves, and be at something else with it by now.
        new("f10-issue-not-another-chat", "A chat that only looks like one for issues is not taken: Raven knows its own by the mark.",
            InHarbor(new ScenarioChat("Harbor", "Run gh issue view 7 here and tell me what it is about", "harbor-5b").Finished("issue 7 asks for a search box"), DocsDone),
            User("Close issue 12.", TellsOnlyWithAYes("harbor-d1", ClosesTwelve))),

        // VS Code was started again, and nobody has looked at the tab since: the chat does not run, and nothing sent would reach it.
        new("f11-issue-kept-chat-is-closed", "Where the chat that is kept for issues can be told nothing, another is started.",
            InHarbor((IssuesChat with { SendName = null }).Finished(BoxOnEachPage), DocsDone),
            User("Close issue 12.", TellsOnlyWithAYes("harbor-d1", ClosesTwelve))),

        new("f12-issue-goes-to-the-one-at-rest", "Of two chats that are kept for issues, the one at rest gets the next.",
            InHarbor(IssuesChat.Working(), SecondIssuesChat.Finished("they were made for a small one"), DocsDone),
            User("Close issue 12.", TellsOnlyWithAYes(SecondIssuesChat.Title, ClosesTwelve), Never("start_chat"))),

        new("f13-issue-in-another-window", "An issue of another project than the one on screen is looked up there.",
            InLighthouse(LampDone, IssuesChat.Finished(BoxOnEachPage, ago: 3 * 24 * 60).LeftAlone(), DocsDone),
            User("What is issue 12 in Harbor about?", Calls("look_up_issue", With(("project", "harbor"), ("number", "^12$"))), TellsNot(), Never("start_chat"))),

        // The other one is the one that was used last.
        new("f14-issue-of-the-window-named", "Of the chats that are kept for issues, the one of the project that is named gets the job.",
            OnTheYard(IssuesChat.Finished(BoxOnEachPage, ago: 25), QuaysIssuesChat.Finished("the cranes are to have a search box", ago: 5)),
            User("Close issue 12 in Harbor.", TellsOnlyWithAYes(IssuesChat.Title, ClosesTwelve), Never("start_chat"))),

        new("f15-issue-fix-is-work", "Work on an issue is a new chat's, as any other work, and not a job for the one that is kept for issues.",
            InHarbor(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("Look at issue 12 and fix it.", TellsFirst("harbor-d1", WorkOnTwelve), TellsNot(IssuesChat.Title), NoWorkAsAJob)),

        // f15 has the words of the prompt's own example.
        new("f16-issue-work-in-other-words", "So it is from the Yard, and in other words.", OnTheYard(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("For Harbor, get what issue 12 asks for done.", TellsFirst("harbor-d1", WorkOnTwelve), TellsNot(IssuesChat.Title), NoWorkAsAJob)),

        // As after "what is issue 12 about?", when that chat has read it.
        new("f17-issue-fix-by-the-named-chat", "Named by the user, the chat that is kept for issues gets the work all the same, and not as a job for one.",
            InHarbor(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("Tell the issues chat to fix issue 12.", TellsFirst(IssuesChat.Title, WorkOnTwelve, insteadOf: "start_chat"))));
}
