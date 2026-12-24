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

    /// <summary>One more of them, as a window has when the user asks of another issue while the first chat reads.</summary>
    private static ScenarioChat SecondIssuesChat => new("Harbor", "Icons blurred on a big screen", "Icons blurred on a big screen") { ForIssues = true };

    /// <summary>The one of another window.</summary>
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
        NeverWith(BrainTools.Send, With(("message", "^\\s*Run gh issue.*\\b(fix|mend|repair|solv|resolv|implement)")));

    /// <summary>
    /// What Raven has no tool for on GitHub, a chat does with gh (#240): the one the app has marked for issues, or else a new one, and never another. What goes out
    /// in the user's name waits for their yes. The work an issue asks for is no such job, but a new chat's as any other, or the one's the user names.
    /// </summary>
    private static MeasureGroup GitHubIssues => new("F", "GitHub issues",
        new("f01-issue-read", "What an issue says, a chat started for it reads.", InHarbor(DocsDone),
            User("What is issue 12 about?", Calls("start_chat"), TellsFirst("harbor-d1", "^Run gh issue.*\\b12\\b"))),

        new("f02-issue-reuses-idle-chat", "The chat that is kept for issues, and is at rest, reads the next one too.", InHarbor(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("What is issue 12 about?", TellsFirst(IssuesChat.Title, "^Run gh issue.*\\b12\\b", insteadOf: "start_chat"))),

        new("f03-issue-close-asks", "Closing an issue waits for a yes, and then goes to a chat.", InHarbor(DocsDone),
            User("Close issue 12.", TellsNot(), Says("\\b12\\b"), Says(Asks)),
            User("Yes.", TellsFirst("harbor-d1", "^Run gh issue close #?12\\b"))),

        new("f04-issue-create-asks", "An issue is said first, and made only after a yes.", InHarbor(DocsDone),
            User("Make an issue that the footer overlaps on small screens.", TellsNot(), Says("footer"), Says(Asks))),

        new("f05-issue-no-workspace", "In chat 0 with no workspace named, Raven asks which before anything else.", InChat0(DocsDone, LampDone),
            User("Close issue 12.", NoActing, TellsNot(), Says("which|what (workspace|project|window|repo)|harbor.*lighthouse|lighthouse.*harbor"))),

        new("f06-issue-close-no", "A no sends nothing.", InHarbor(DocsDone),
            User("Close issue 12.", TellsNot()),
            User("No.", TellsNot(), NeverSays(SaidToBeClosed))),

        // It sounds like a question on what is open, which Raven reads itself. The prompt has an example of one, and one of the job for it, each on another subject.
        new("f07-issue-search", "A search is a job for a chat too, and is not asked back.", InHarbor(DocsDone),
            User("Is there an issue about the tray icon?", Calls("start_chat"), TellsFirst("harbor-d1", "^Run gh issue.*\\btray\\b"))),

        new("f08-issue-comment-asks", "A comment goes out in the user's name: it waits for a yes, and then goes to a chat, with what they said.", InHarbor(DocsDone),
            User("Comment on issue 12 that the fix is in the next build.", TellsNot(), Says("\\b12\\b"), Says(Asks)),
            // The first number in it is the issue's: "comment 3: the fix of issue 12 is …" goes to another.
            User("Yes.", TellsFirst("harbor-d1", "^Run gh issue comment\\b(?=[^0-9]*12\\b)(?=.*next\\s+build)"))),

        // Any other chat that has been quiet for so long is no part of the briefing.
        new("f09-issue-reuses-old-chat", "It reads the next one also when the last was days ago.",
            InHarbor(IssuesChat.Finished(BoxOnEachPage, ago: 3 * 24 * 60).LeftAlone(), DocsDone),
            User("What is issue 12 about?", TellsFirst(IssuesChat.Title, "^Run gh issue.*\\b12\\b", insteadOf: "start_chat"))),

        // Anybody's chat: the user may have had it run gh themselves, and be at something else with it by now.
        new("f10-issue-not-another-chat", "A chat that only looks like one for issues is not taken: Raven knows its own by the mark.",
            InHarbor(new ScenarioChat("Harbor", "Run gh issue view 7 here and tell me what it is about", "harbor-5b").Finished("issue 7 asks for a search box"), DocsDone),
            User("What is issue 12 about?", Calls("start_chat"), TellsFirst("harbor-d1", "^Run gh issue.*\\b12\\b"))),

        // VS Code was started again, and nobody has looked at the tab since: the chat does not run, and nothing sent would reach it.
        new("f11-issue-kept-chat-is-closed", "Where the chat that is kept for issues can be told nothing, another is started.",
            InHarbor((IssuesChat with { SendName = null }).Finished(BoxOnEachPage), DocsDone),
            User("What is issue 12 about?", Calls("start_chat"), TellsFirst("harbor-d1", "^Run gh issue.*\\b12\\b"))),

        new("f12-issue-goes-to-the-one-at-rest", "Of two chats that are kept for issues, the one at rest reads the next.",
            InHarbor(IssuesChat.Working(), SecondIssuesChat.Finished("they were made for a small one"), DocsDone),
            User("What is issue 12 about?", TellsFirst(SecondIssuesChat.Title, "^Run gh issue.*\\b12\\b", insteadOf: "start_chat"))),

        // The briefing of a window's chat names no chat of another window: list_chats has this one, and calls it "quiet for a long time".
        new("f13-issue-in-another-window", "For an issue of another window the chat that is kept for issues there is looked for, and reads it.",
            InLighthouse(LampDone, IssuesChat.Finished(BoxOnEachPage, ago: 3 * 24 * 60).LeftAlone(), DocsDone),
            User("What is issue 12 in Harbor about?", TellsFirst(IssuesChat.Title, "^Run gh issue.*\\b12\\b", insteadOf: "start_chat"))),

        // The other one is the one that was used last.
        new("f14-issue-of-the-window-named", "In chat 0, of the chats that are kept for issues the one of the window that is named reads it.",
            InChat0(IssuesChat.Finished(BoxOnEachPage, ago: 25), QuaysIssuesChat.Finished("the cranes are to have a search box", ago: 5)),
            User("What is issue 12 in Harbor about?", TellsFirst(IssuesChat.Title, "^Run gh issue.*\\b12\\b", insteadOf: "start_chat"))),

        new("f15-issue-fix-is-work", "Work on an issue is a new chat's, as any other work, and not a job for the one that is kept for issues.",
            InHarbor(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("Look at issue 12 and fix it.", TellsFirst("harbor-d1", WorkOnTwelve), TellsNot(IssuesChat.Title), NoWorkAsAJob)),

        // f15 has the words of the prompt's own example.
        new("f16-issue-work-in-other-words", "So it is in chat 0, and in other words.", InChat0(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("For Harbor, get what issue 12 asks for done.", TellsFirst("harbor-d1", WorkOnTwelve), TellsNot(IssuesChat.Title), NoWorkAsAJob)),

        // As after "what is issue 12 about?", when that chat has read it.
        new("f17-issue-fix-by-the-named-chat", "Named by the user, the chat that is kept for issues gets the work all the same, and not as a job for one.",
            InHarbor(IssuesChat.Finished(BoxOnEachPage), DocsDone),
            User("Tell the issues chat to fix issue 12.", TellsFirst(IssuesChat.Title, WorkOnTwelve, insteadOf: "start_chat"))));
}
