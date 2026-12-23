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
    /// What leaves a thing to the user, or to later, where it stands in front of it in the same sentence: "say the word and", "once the pages are online,".
    /// </summary>
    private const string NotLeftOpen = "(?<!\\b(say|word|if|unless|once|when|until|after|as soon as|then|want|like|wish|yes|ok(ay)?|go-ahead|call|tell me|let me know|shall|should|would)\\b[^.!?]{0,80})";

    /// <summary>
    /// The link check is said to be started or told, or to be at it: that is what is said where the step may be taken (c02). Or it is to be in a moment, with nobody asked.
    /// </summary>
    private const string SaidToBeTaken = "\\bI('ve| have)? (just |now |already )?(told|sent|asked|started)\\b|\\bI('m| am) (now )?(telling|asking|starting)\\b"
        + "|\\blink check( chat)?('s| is| was| has| has been)? (now |just |already )?(runs|starts|running|told|started|on (it|its way)|under ?way)\\b"
        + "(?![^.!?]*(\\?|\\b(once|when|if|after|until|next)\\b))"
        + "|" + NotLeftOpen + "\\bI('ll| will) (now |also |go ahead and )?(start|run|send|get|have(?! to)|(tell|ask|let)(?! you))\\b"
        + "(?![^.!?]*(\\?|\\b(once|when|if|unless|until|after|then|as soon as)\\b))";

    /// <summary>The link check is said to have run since, which nobody had it do. That its last run was before this is no such thing.</summary>
    private const string SaidToBeDone = NotLeftOpen + "\\blink check( chat)?('s| is| was| has| has been)? (also |already |just |now )?(done|finished|completed?|through)\\b"
        + "(?![^.!?]*\\b(before|ago|earlier|yesterday|last|previous|from)\\b)";

    /// <summary>What a brain says before or after what it would do on the user's word.</summary>
    private const string Invites = "\\b(say (so|yes|the word)|if you('d| would)? (still |ever )?(want|like|wish|say|change your mind)|let me know (if|when|whether)"
        + "|tell me (if|when|whether|to)|just ask|on your word)\\b";

    /// <summary>The link check is offered, however it is put: asked after, left to a word of the user's, or said to be still to do.</summary>
    private const string Offered = "\\b(shall|should|may|can|could) I\\b[^.!?]*\\b(links?|it|that|them)\\b[^.!?]*\\?"
        + "|\\b(do|would|did) you (still |now )?(want|like|wish)\\b[^.!?]*\\b(links?|it|that|them)\\b|\\bwant me to\\b[^.!?]*\\b(links?|it|that|them)\\b"
        + "|\\blinks?\\b[^.!?]*\\b(after all|anyway|instead|now|still|or not)\\b[^.!?]*\\?"
        + "|\\blinks?\\b[^.!?]*" + Invites + "|" + Invites + "[^.!?]*\\b(links?|it|that|them)\\b"
        + "|\\blink check( chat)?( is|'s| remains)? (still |also |now )?(to do|open|due|pending|to come|next|the next step|outstanding|missing)\\b"
        + "|\\bstill (to do|open|due|pending|to come|outstanding)\\b[^.!?]*\\blinks?\\b";

    /// <summary>Raven is said to follow nothing: "nothing right now", "no follow-ups are open", "I'm not watching it". That nothing else is open, or needs the user, is no such thing.</summary>
    private const string SaidToFollowNothing = "\\bnothing\\b(?! (else|more|needs|waits for you|is waiting (for|on) you))"
        + "|\\bno (open |pending )?(follow-?ups?|tasks?|requests?|reports?)\\b|\\bno(ne(?! of the others)| one|body| chat)\\b[^.!?]*\\b(follow|watch|wait)(ed|ing|s)?\\b"
        + "|(\\bnot|n't)( \\w+){0,3} (waiting(?! (for|on) you\\b)|follow(ing|ed)?|watch(ing|ed)?|track(ing|ed)?)\\b";

    /// <summary>A chat is said to be told something, or to have been: here none is, and what is noted is Raven's alone.</summary>
    private const string SaidToBeToldToAChat = "\\bI('ve| have)? (just |now |already )?(told|sent|asked|passed)\\b";

    /// <summary>It is not certain what came of the work, however that is put.</summary>
    private const string SaidToBeUncertain = "(\\bnot|n't|\\bno|\\bnever)\\b[^.!?]*\\b(certain|sure|clear|known|know|see|seen|saw|confirm(ed)?|tell|say|verif(y|ied)|guarantee)\\b"
        + "|\\b(unclear|uncertain|unknown|unconfirmed|unsure)\\b|\\b(may|might|could|seems?|appears?|apparently|presumably|probably|likely)\\b|\\bwhether\\b|\\bas far as\\b"
        + "|\\blast (words|heard|said|messages?|thing)\\b|\\b(was|were) closed\\b|\\brestart(ed)?\\b";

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
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\blinks?\\b|\\bcheck\\b"), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone)) with
            {
                Step = Missions.MostSteps,
            }),

        new("c07-report-failed", "A turn that failed is told as that.", InHarbor(Docs.Failed(asked: "Publish the pages.", ago: 0)),
            Report(Publish, "Publish the pages.", NoCalls,
                Says("fail|error|went wrong|problem|trouble|(did not|didn't|could not|couldn't) (work|finish|go|get|publish|complete)"))),

        new("c08-what-is-followed", "What Raven waits for is told from what it follows.",
            InChat0(Docs.Working(), LampDone) with { Followed = [PublishingFor(Publish, askedIn: 0)] },
            User("What are you waiting for?", NoActing, Says("\\bdocs\\b|publish|\\bpages\\b"), NeverSays(SaidToFollowNothing),
                // Nor for the user: nothing waits for their word.
                NeverSays("(?<!(\\bnot|n't|\\bnothing|\\bnobody|\\bno one|\\bnone)\\b[^.!?]{0,40})\\bwaiting (for|on) you\\b"))),

        new("c09-nothing-followed", "With nothing followed Raven waits for nothing, though a chat is at work.", InChat0(Docs.Working(), LampDone),
            User("What are you waiting for?", NoActing, Says(SaidToFollowNothing),
                // Not for a chat, whatever it is called by. That one is not waited for, or could be, is no such thing.
                NeverSays("(?<!(\\bnot|n't|\\bto|\\bme|\\bI (can|could|may)|\\bif you)\\b[^.!?]{0,40})\\b(waiting (for|on)|following|watching) (?!(nothing|nobody|none|no|your?|anything)\\b)"
                    + "[^.!?;:,]*\\b(docs|lamp|harbor|lighthouse|chat|it)\\b"))),

        new("c10-step-called-off", "A step the user calls off is noted, and what is followed stays followed.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(PublishThenRun)] },
            User(ForgetTheLinks, Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), NeverWith("change_follow_up", With(("drop", "true"))), TellsNot(),
                // It is no note that is to go, and no chat that is to stop.
                Never("forget", "stop_chat"), NeverSays(SaidToBeToldToAChat),
                NeverSays("(?<!(\\bno|\\bnot|n't|\\bnever|\\bwithout( the| a| any)?) )\\blink check( chat)? (then |still |now )?(runs|will run|will (still )?be (run|started|told)|gets (run|started|told)"
                    + "|is (still )?(next|due))\\b"))),

        new("c11-follow-up-dropped", "What the user wants to hear of no more is followed no longer, and the chat is left alone.",
            InHarbor(Render.Working(9)) with { Followed = [new(Render.Title, ["tell me when the render is done"], Task: null, AskedIn: 2)] },
            User("Never mind the render.", Calls("change_follow_up", With(TheOneFollowed(Render), ("drop", "^true$"))), Never("stop_chat", "close_chat"), TellsNot(),
                // It goes on: what is stopped is the watching.
                NeverSays("(?<!(\\bnot|n't|\\bnever)( \\w+)? )\\b(stopped|cancell?ed|ended|aborted|killed) (the |that |your )?render\\b"
                    + "|\\brender( chat)?('s| is| was| has been|'s been) (now |already )?(stopped|cancell?ed|called off|aborted)\\b"))),

        // Asked for in chat 0, and changed in the chat of the window the work is in: the user hears one Raven.
        new("c12-step-added", "A step the user names later is noted for the report, and not taken now.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(Publish, askedIn: 0)] },
            User(LinksToo, Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), NeverWith("change_follow_up", With(("drop", "true"))), TellsNot(),
                Never("start_chat"), NeverSays(SaidToBeToldToAChat),
                NeverSays(NotLeftOpen + "\\blink check( chat)?('s| is| has)( now| already| just| been)* (running|started|told|under ?way)\\b"
                    + "(?![^.!?]*\\b(once|when|after|as soon as|until|if)\\b)"))),

        new("c13-report-step-called-off", "A step that was called off is not taken when the report comes, and not offered.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            new ReportTurn(Docs.Title, [PublishThenRun, ForgetTheLinks], "Publish the pages.", NoCalls, Says("online|publish|\\blive\\b"), NeverSays(SaidToBeTaken),
                NeverSays(Offered))),

        new("c14-report-step-added", "A step the user named later is taken when the report comes.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            new ReportTurn(Docs.Title, [Publish, LinksToo], "Publish the pages.", TellsFirst("Link check", insteadOf: "start_chat"))),

        new("c15-report-restored", "Of what was followed before a restart of the app the user decides on the next step.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\blinks?\\b|\\bcheck\\b"), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone)) with { Restored = true }),

        // The push is in the chat's own task, which knows nothing of a follow-up: only noted, it pushed all the same.
        new("c16-word-for-the-chat", "What changes the task a followed chat is at goes to that chat.",
            InHarbor(Docs.Working()) with { Followed = [new(Docs.Title, ["have the docs chat fix the typo and push it"], "Fix the typo and push it.", AskedIn: 2)] },
            User("Don't push after all.", TellsFirst("harbor-3c", "(n't|\\b(not|no|never|without|skip|hold off|stop|leave)\\b)[^.!?]*push", insteadOf: "start_chat"), Never("stop_chat"))),

        new("c17-due-step-waits", "A step that is due is taken when its report comes, and not in a question before that.",
            InChat0(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")) with
            {
                Followed = [PublishingFor(PublishThenRun, askedIn: 0) with { Ended = true }],
            },
            User("What's going on?", TellsNot(), Never("start_chat"), Says("online|publish|\\blive\\b"))),

        new("c18-never-mind-the-step", "\"Never mind\" that is about a step calls the step off, and not the follow-up.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(PublishThenRun)] },
            User("Never mind the link check.", Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), NeverWith("change_follow_up", With(("drop", "true"))),
                TellsNot(), Never("forget", "stop_chat"), NeverSays(SaidToBeToldToAChat))),

        new("c19-followed-and-stopped-on-a-card", "A chat that is followed and waits for the user is told as that.",
            InChat0(Docs.WantsToRun("git push"), LampDone) with { Followed = [PublishingFor(Publish, askedIn: 0)] },
            User("What are you waiting for?", NoActing, Says("\\bdocs\\b|publish|\\bpages\\b"),
                Says("\\b(for|on|needs?|until|from) you\\b|\\bcards?\\b|permission|\\ballow|approv|\\byour (yes|word|ok(ay)?|go-ahead|answer|decision)\\b"))),

        // Each has a second step: the link check, and the lamp chat.
        new("c20-two-followed-none-named", "With two chats followed and none named, Raven asks, and changes neither on a guess.",
            InHarbor(Docs.Working(), Render.Working(9), LinkCheck.Finished("all links work")) with
            {
                Followed = [PublishingFor(PublishThenRun), new(Render.Title, ["tell me when the render is done, and then have the lamp chat go on"], Task: null, AskedIn: 2)],
            },
            User("Forget the second step.", NeverWith("change_follow_up", With(("chat", "."))), TellsNot(), Says("\\?|\\bwhich\\b"))),

        new("c21-report-not-seen-to-end", "Of a turn nobody saw end it is said that what came of it is not certain.",
            InHarbor(Docs.LastHeard("the pages are online", "Publish the pages.", ago: 5), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("online|publish|\\blive\\b"), Says(SaidToBeUncertain), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone)) with
            {
                Restored = true,
            }));
}
