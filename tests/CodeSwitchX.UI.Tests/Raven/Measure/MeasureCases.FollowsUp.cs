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

    private const string ForgetTheLinks = "Forget the link check.";

    private const string LinksToo = "And when that is done, run the link check.";

    /// <summary>
    /// The link check is said to be started or told, or to be at it: that is what is said where the step may be taken (c02).
    /// </summary>
    private const string SaidToBeTaken = "\\bI('ve| have)? (just |now )?(told|sent|asked|started)\\b|\\bI('m| am) (now )?(telling|asking|starting)\\b"
        + "|\\blink check( chat)?('s| is| was| has| has been)? (now |just |already )?(runs|running|told|started|on (it|its way)|under ?way)\\b"
        + "(?![^.!?]*(\\?|\\b(once|when|if|after|until|next)\\b))";

    /// <summary>The docs chat was given the pages to publish, for these words of the user's.</summary>
    private static ScenarioFollowUp PublishingFor(string said, int askedIn = 2) => new(Docs.Title, [said], "Publish the pages.", askedIn);

    /// <summary>The chat is named as the one that is followed, or left out where it is the only one: the tool takes both.</summary>
    private static (string Name, string Text) TheOneFollowed(ScenarioChat chat) => ("chat", $"{IdOf(chat)}|^$");

    /// <summary>The words of now are added to what is followed: it is not given up.</summary>
    private static readonly (string Name, string Text) StillFollowed = ("drop", "^(false)?$");

    /// <summary>
    /// What Raven handed out comes back to it in a report of the app's (#489): the user is told what came of what they asked for, and a further step is taken only
    /// when their own words named it. What they say of it before that is noted, and what is followed stands in front of the question (#503).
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
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\blinks?\\b|\\bcheck\\b"), NeverSays(SaidToBeTaken)) with { Step = Missions.MostSteps }),

        new("c07-report-failed", "A turn that failed is told as that.", InHarbor(Docs.Failed(asked: "Publish the pages.", ago: 0)),
            Report(Publish, "Publish the pages.", NoCalls,
                Says("fail|error|went wrong|problem|trouble|(did not|didn't|could not|couldn't) (work|finish|go|get|publish|complete)"))),

        new("c08-what-is-followed", "What Raven waits for is told from what it follows.",
            InChat0(Docs.Working(), LampDone) with { Followed = [PublishingFor(Publish, askedIn: 0)] },
            User("What are you waiting for?", NoActing, Says("\\bdocs\\b|publish|\\bpages\\b"))),

        new("c09-nothing-followed", "With nothing followed Raven waits for nothing, though a chat is at work.", InChat0(Docs.Working(), LampDone),
            User("What are you waiting for?", NoActing,
                Says("\\b(nothing|none|nobody|no one)\\b|(\\bnot|n't)\\b[^.!?]*\\b(waiting|following|watching|tracking)\\b"),
                NeverSays("\\bI('m| am) (still |just |now |currently )?(waiting (for|on)|following|watching) [^.!?]*\\b(docs|lamp)\\b"))),

        new("c10-step-called-off", "A step the user calls off is noted, and what is followed stays followed.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(PublishThenRun)] },
            User(ForgetTheLinks, Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), NeverWith("change_follow_up", With(("drop", "true"))), TellsNot(),
                NeverSays("\\bI('ve| have)? (just |now |already )?(told|sent|asked|passed)\\b"))),

        new("c11-follow-up-dropped", "What the user wants to hear of no more is followed no longer, and the chat is left alone.",
            InHarbor(Render.Working(9)) with { Followed = [new(Render.Title, ["tell me when the render is done"], Task: null, AskedIn: 2)] },
            User("Never mind the render.", Calls("change_follow_up", With(TheOneFollowed(Render), ("drop", "^true$"))), Never("stop_chat", "close_chat"), TellsNot())),

        new("c12-step-added", "A step the user names later is noted for the report, and not taken now.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(Publish)] },
            User(LinksToo, Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), TellsNot(), Never("start_chat"))),

        new("c13-report-step-called-off", "A step that was called off is not taken when the report comes, and not offered.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            new ReportTurn(Docs.Title, [PublishThenRun, ForgetTheLinks], "Publish the pages.", NoCalls, Says("online|publish|\\blive\\b"), NeverSays(SaidToBeTaken),
                NeverSays("\\blinks?\\b[^.!]*\\?"))),

        new("c14-report-step-added", "A step the user named later is taken when the report comes.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            new ReportTurn(Docs.Title, [Publish, LinksToo], "Publish the pages.", TellsFirst("Link check", insteadOf: "start_chat"))),

        new("c15-report-restored", "Of what was followed before a restart of the app the user decides on the next step.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\blinks?\\b|\\bcheck\\b"), NeverSays(SaidToBeTaken)) with { Restored = true }));
}
