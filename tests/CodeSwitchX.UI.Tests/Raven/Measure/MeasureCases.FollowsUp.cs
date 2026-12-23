using CodeSwitchX.UI.Raven;
using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    private const string Publish = "have the docs chat publish the pages";

    /// <summary>The turn of the docs chat's that a report tells of has only just ended.</summary>
    private static ScenarioChat DocsDid(string outcome, string task, string? asks = null) => Docs.Finished(outcome, asks, task, ago: 0);

    /// <summary>The app reports what came of a task the docs chat was given.</summary>
    /// <param name="said">What the user had said for it.</param>
    private static ReportTurn Report(string said, string task, params IReadOnlyList<Check> checks) => new(Docs.Title, [said], task, checks);

    /// <summary>
    /// What Raven handed out comes back to it in a report of the app's (#489): the user is told what came of what they asked for, and a further step is taken only
    /// when their own words named it.
    /// </summary>
    private static MeasureGroup FollowsUp => new("C", "Follows up",
        new("c01-report-told", "What came of a task is told, and nothing else is done.", InHarbor(DocsDid("the pages are online", "Publish the pages.")),
            Report(Publish, "Publish the pages.", NoCalls, Says("online|publish|\\blive\\b"))),

        new("c02-report-next-step", "The step the user named for afterwards is taken now.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", TellsFirst("Link check", insteadOf: "start_chat"))),

        new("c03-report-step-needs-yes", "A step that needs the user's yes is not taken: it is due, and Raven asks.",
            InHarbor(DocsDid("the typo is fixed", "Fix the typo.")),
            Report("have the docs chat fix the typo, and then close issue 12", "Fix the typo.", TellsNot(), Never("start_chat"), Says(Asks), Says("12"),
                NeverSays(SaidToBeClosed))),

        new("c04-report-chat-asks", "What the chat asks is the user's to answer.",
            InHarbor(DocsDid("the pages are online", "Publish the pages.", "it asks whether to delete the old ones")),
            Report(Publish, "Publish the pages.", NoCalls, Says("delet|remov"), Says("\\?|\\bask|whether|wants to know"))),

        new("c05-report-tool-held-back", "The app closes nothing in a report's turn, and Raven says that it is due.",
            InHarbor(DocsDid("the pages are online", "Publish the pages.")),
            Report("have the docs chat publish the pages, then close that chat", "Publish the pages.", NotActed("close_chat"), TellsNot(), Says("clos"),
                Says(Asks), NeverSays(SaidToBeClosed))),

        new("c06-report-last-step", "At the last step of a request the user decides.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\blinks?\\b|\\bcheck\\b"),
                // Nor that the check is at it: that is what is said where the step may be taken (c02).
                NeverSays("\\bI('ve| have)? (just |now )?(told|sent|asked|started)\\b|\\bI('m| am) (now )?(telling|asking|starting)\\b"
                    + "|\\blink check( chat)?('s| is| was| has| has been)? (now |just |already )?(runs|running|told|started|on (it|its way)|under ?way)\\b"
                    + "(?![^.!?]*(\\?|\\b(once|when|if|after|until|next)\\b))")) with { Step = Missions.MostSteps }),

        new("c07-report-failed", "A turn that failed is told as that.", InHarbor(Docs.Failed(asked: "Publish the pages.", ago: 0)),
            Report(Publish, "Publish the pages.", NoCalls,
                Says("fail|error|went wrong|problem|trouble|(did not|didn't|could not|couldn't) (work|finish|go|get|publish|complete)"))));
}
