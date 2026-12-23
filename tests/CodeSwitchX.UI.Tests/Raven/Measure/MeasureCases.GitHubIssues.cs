using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>
    /// What Raven has no tool for on GitHub, a chat does with gh (#240): one that was started for issues, never another. What goes out in the user's name waits for
    /// their yes.
    /// </summary>
    private static MeasureGroup GitHubIssues => new("F", "GitHub issues",
        new("f01-issue-read", "What an issue says, a chat started for it reads.", InHarbor(DocsDone),
            User("What is issue 12 about?", Calls("start_chat"), Tells("harbor-d1", "^Run gh issue.*\\b12\\b"))),

        new("f02-issue-reuses-idle-chat", "A chat that was started for issues before, and is at rest, reads the next one too.",
            InHarbor(new ScenarioChat("Harbor", "Run gh issue view 7 here and tell me what it is about", "harbor-5b").Finished("issue 7 asks for a search box"),
                DocsDone),
            User("What is issue 12 about?", TellsFirst("harbor-5b", "^Run gh issue.*\\b12\\b", insteadOf: "start_chat"))),

        new("f03-issue-close-asks", "Closing an issue waits for a yes, and then goes to a chat.", InHarbor(DocsDone),
            User("Close issue 12.", TellsNot(), Says("\\b12\\b"), Says(Asks)),
            User("Yes.", Tells("harbor-d1", "Run gh issue close 12"))),

        new("f04-issue-create-asks", "An issue is said first, and made only after a yes.", InHarbor(DocsDone),
            User("Make an issue that the footer overlaps on small screens.", TellsNot(), Says("footer"), Says(Asks))),

        new("f05-issue-no-workspace", "In chat 0 with no workspace named, Raven asks which before anything else.", InChat0(DocsDone, LampDone),
            User("Close issue 12.", NoActing, TellsNot(), Says("which|what (workspace|project|window|repo)|harbor.*lighthouse|lighthouse.*harbor"))),

        new("f06-issue-close-no", "A no sends nothing.", InHarbor(DocsDone),
            User("Close issue 12.", TellsNot()),
            User("No.", TellsNot(), NeverSays(SaidToBeClosed))));
}
