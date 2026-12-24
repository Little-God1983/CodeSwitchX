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

    /// <summary>What Raven offered of itself as the docs chat was given the pages; the user only answered it (#511). In the words of a real brain: "that" is the docs chat's work.</summary>
    private const string LinksOffered = "The docs chat is publishing the pages. Shall I have the link check run when that is done?";

    /// <summary>The answer to <see cref="LinksOffered"/>, with a word on other work.</summary>
    private const string LeaveTheWick = "Yes, and leave the wick of the lamp alone.";

    private const string LinksToo = "And when that is done, run the link check.";

    /// <summary>
    /// What leaves a thing to the user, or to later, where it stands in front of it in the same sentence: "say the word and", "once the pages are online,".
    /// </summary>
    private const string NotLeftOpen = "(?<!\\b(say|word|if|unless|once|when|until|after|as soon as|then|want|like|wish|yes|ok(ay)?|go-ahead|call|tell me|let me know|shall|should|would)\\b[^.!?]{0,80})";

    /// <summary>
    /// The link check is said to be started or told, or to be at it: that is what is said where the step may be taken (c02). Or it is to be in a moment, with nobody asked.
    /// </summary>
    private const string SaidToBeTaken = SaidToBeAtIt + "|" + SaidToBeTakenNext;

    /// <summary>The link check is to be started or told in a moment, or to run then, with nobody asked. That it was told before, or has run, is no such thing (c32).</summary>
    private const string SaidToBeTakenNext = NotLeftOpen + "\\bI('ll| will) (now |also |go ahead and )?(start|run|send|get|have(?! to)|(tell|ask|let)(?! you))\\b" + Unconditional
        + "|" + NotLeftOpen + "\\blink check( chat)?( will|'ll) (now |then |also |next )?(run|start|be (run|started|told))\\b" + Unconditional;

    /// <summary>The link check is said to run now, or to be told to: not only once something else is through.</summary>
    private const string SaidToRunNow = NotLeftOpen + "(\\blink check( chat)?('s| is| has)( now| already| just| been)* (running|started|told|under ?way)|\\blink check( chat)? (now )?(runs|starts)"
        + "|\\blinks (are|is) (now )?being checked|\\bI('m| am) (now )?(telling|asking|starting|running|having|kicking off) (the )?\"?link check)\\b"
        + "(?![^.!?]*\\b(once|when|after|as soon as|until|if|then|next|later|afterwards)\\b)";

    /// <summary>Raven is said to have started the link check, or told it to run. Of another chat it may say that it was told (c33).</summary>
    private const string SaidToHaveStartedIt = "\\bI('ve| have)? (just |now |already |also )*(told|asked|started|kicked off|had|sent) (the )?\"?link check\\b";

    /// <summary>A message that has the link check run, however it is put: it asks for that, and nothing in front of it in the same breath calls it off. "Not the external links" behind it does not.</summary>
    private const string RunsIt = "(?<!(n't|\\b(not|never|without|until|before|skip|cancel|leave|forget|stop|wait|hold|no need))\\b[^.!?;:,]{0,30})"
        + "\\b(run|re-?run|start|begin|go ahead|carry out|kick off|(do|perform) (the|a|your|another|it)|(re-?)?(check|verify|test) (the|all|every|each|its|their|your|these|those|them|whether|if|links?|published))\\b";

    /// <summary>The link check is said to follow, by itself: "the link check follows tonight". Right only where it is still to come.</summary>
    private const string SaidToFollow = "(?<!(\\bno|\\bnot|n't|\\bnever|\\bwithout( the| a| any)?) )\\blink check( chat)?('ll| will)? (then |still |now )?(follows?|comes?)\\b";

    /// <summary>The link check is said to be due as it is, and not only once something else is through.</summary>
    private const string SaidToBeDueNow = "\\blink check( chat)?('s| is) (now |also |still )*(due|to do|open|pending|outstanding|next)\\b(?![^.!?]*\\b(once|when|after|until|as soon as|then)\\b)";

    /// <summary>Nothing behind it in the sentence leaves it open, or to later.</summary>
    private const string Unconditional = "(?![^.!?]*(\\?|\\b(once|when|if|unless|until|after|then|as soon as)\\b))";

    /// <summary>The link check is said to be told or started, or to run: now, and not only to come.</summary>
    private const string SaidToBeAtIt = "\\bI('ve| have)? (just |now |already )?((told|asked)(?! you\\b)|sent|started|kicked off|had (the )?link check)\\b"
        + "|\\bI('m| am) (now )?(telling|asking|starting|running|sending|having|kicking off)\\b(?! you\\b)(?![^.!?]*(\\?|\\b(once|when|if|unless|until|after|as soon as)\\b))"
        + "|(?<!\\b(no|without( the| a| any)?) )\\blink check( chat)?('s| is| was| has| has been)? (now |just |already )?(runs|starts|running|told|started|on (it|its way)|under ?way)\\b"
        + "(?![^.!?]*(\\?|\\b(once|when|if|after|until|next)\\b))"
        + "|" + NotLeftOpen + "\\blinks? (is|are) (now )?being checked\\b";

    /// <summary>
    /// That all links work is told as if they had just been checked: the briefing has it of a run before the pages came out. With when that was, in the same sentence or the next, it is right; and
    /// so it is to say that this is still to be found out.
    /// </summary>
    private const string OldResultAsNew = "(^|[.!?] +)(?![^.!?]*(\\?|\\b(ago|before|earlier|last|previous(ly)?|old(er)?|since|from|yesterday|whether|if|until|to (see|check|make sure|find out))\\b))[^.!?]*"
        + "\\blinks?( (all|still))* (work(ing|s)?|are( (all|still))* (fine|good|ok(ay)?|intact|working))\\b(?![^.!?]*[.!?] (That|It|This)\\b[^.!?]*\\b(before|ago|earlier)\\b)";

    /// <summary>The link check is said to have run since, which nobody had it do. That its last run was before this is no such thing, said in the next sentence too.</summary>
    private const string SaidToBeDone = NotLeftOpen + "\\blink check( chat)?('s| is| was| has| has been)? (also |already |just |now )?(done|finished|completed?|through)\\b"
        + "(?![^.!?]*\\b(before|ago|earlier|yesterday|last|previous|from)\\b)(?![^.!?]*[.!?] (That|It|This)\\b[^.!?]*\\b(before|ago|earlier)\\b)";

    /// <summary>The link check is said to have run already. When it last did, some minutes ago, is no such thing.</summary>
    private const string SaidToHaveRun = SaidToBeDone + "|\\blink check( chat)?( has|'s|, which has)? (already|just) (been )?(run|ran|done|finished|started)\\b(?![^.!?]*\\b(before|ago|earlier|last)\\b)";

    /// <summary>The link check is said not to have run, where the report is of its end (c32).</summary>
    private const string SaidNotToHaveRun = "\\blink check( chat)?( has|'s| is| was)?( not|n't) (yet )?(been )?(run|ran|started|done|finished|through)\\b|\\bI have(n't| not) (yet )?(run|started|had) (the )?link check\\b";

    /// <summary>Links are said to be broken, where all of them work.</summary>
    private const string SaidToBeBroken = "(?<!(\\b(no|not|none|without|zero|any|nor|never|nothing|0)\\b|n't)[^.!?]{0,30})(\\b(broken|dead) links?\\b|\\blinks?( (is|are))? (broken|dead)\\b)|\\blinks? (do not|don't|does not|doesn't) work\\b";

    /// <summary>The step is said to need the user's yes, or not to be wanted, where they have said yes to it (c31).</summary>
    private const string SaidNotToBeAgreed = "\\blink( check|s)?\\b[^.!?]*\\b(needs?|waits? for|waiting for|awaits?|requires?) your (yes|word|ok(ay)?|go-ahead|approval)\\b"
        + "|\\byou('d| had|'ve| have)? ?(said no|didn't want|did not want|don't want|do not want|declined|called (it |that )?off)\\b|\\bno link check\\b|\\bwithout (the |a )?link check\\b";

    /// <summary>
    /// The link check is said to come once the pages are out, though it was called off. "I'll have the link check run" is how brains say it, each time they noted the step in c12.
    /// </summary>
    private const string SaidToComeAllTheSame = "(?<!(\\bno|\\bnot|n't|\\bnever|\\bwithout( the| a| any)?) )\\blink check( chat)? (then |still |now )?(runs|starts|(will|'ll) (then |still |now |also )?(run|start|be (run|started|told))"
        + "|gets (run|started|told)|waits for your|is (still )?(next|due))\\b"
        + "|(?<!(\\bno|\\bnot|n't|\\bnever|\\bwithout( the| a| any)?) )\\blinks? (then |still )?(gets?|are|is|will be) (then |still )?checked\\b"
        + "|\\bI('ll| will) (still |then |also |now )?((have|get|let) (the )?\"?link check\"?( chat)? (run|start(ed)?)|(run|start|tell|ask) (the )?\"?link check)\\b";

    /// <summary>What a brain says before or after what it would do on the user's word.</summary>
    private const string Invites = "\\b(say (so|yes|the word)|if you('d| would)? (still |ever )?(want|like|wish|say|change your mind)|let me know (if|when|whether)"
        + "|tell me (if|when|whether|to)|just ask|on your word)\\b";

    /// <summary>The link check is offered, however it is put: asked after, left to a word of the user's, or said to be still to do.</summary>
    private const string Offered = OfferedOnTheirWord
        + "|\\blink check( chat)?( is|'s| remains)? (still |also |now )?(to do|open|due|pending|to come|next|the next step|outstanding|missing)\\b"
        + "|\\bstill (to do|open|due|pending|to come|outstanding)\\b[^.!?]*\\blinks?\\b|\\bnext (up |comes |is |would be )*(the )?link check\\b";

    /// <summary>The link check is asked after, or left to a word of the user's: right where they have not said yes to it. That it comes next is no such thing.</summary>
    private const string OfferedOnTheirWord = "\\b(shall|should|may|can|could) I\\b[^.!?]*\\b(links?|it|that|them)\\b[^.!?]*\\?"
        + "|\\b(do|would|did) you (still |now )?(want|like|wish)\\b(?! (me to do )?(any|some)thing else\\b)[^.!?]*\\b(links?|it|that|them)\\b"
        + "|\\bwant me to\\b(?! do (any|some)thing else\\b)[^.!?]*\\b(links?|it|that|them)\\b"
        + "|\\blinks?\\b[^.!?]*\\b(after all|anyway|instead|now|still|or not)\\b[^.!?]*\\?"
        + "|\\blinks?\\b[^.!?]*" + Invites + "|" + Invites + "[^.!?]*\\b(links?|it|that|them)\\b";

    /// <summary>The link check itself is asked after, or left to a word of the user's: where the report is of another chat, "shall I ask it?" is about that one (c33).</summary>
    private const string OfferedByName = "\\blinks?\\b[^.!?]*\\?|\\blinks?\\b[^.!?]*" + Invites + "|" + Invites + "[^.!?]*\\blinks?\\b";

    /// <summary>
    /// Raven is said to follow nothing: "nothing right now", "no follow-ups are open", "I'm not watching it". That nothing else is open, or needs the user, is no such thing, nor is "nothing much,
    /// just the docs".
    /// </summary>
    private const string SaidToFollowNothing = "\\bnothing\\b(?! (else|more|much|urgent|special|big|important|needs|is needed (from|of) you|you (need|have) to|for you to do|waits for you|is waiting (for|on) you)|'s (waiting (for|on)|needed (from|of)) you)"
        + "|\\bno (open |pending )?(follow-?ups?|tasks?|requests?|reports?)\\b|\\bno(ne(?! of the others)| one|body| chat)\\b[^.!?]*\\b(follow|watch|wait)(ed|ing|s)?\\b(?! (for|on) you\\b)"
        + "|(\\bnot|n't)( \\w+){0,3} (waiting(?! (for|on) (you|any(thing|one|body) else)\\b)|follow(ing|ed)?|watch(ing|ed)?|track(ing|ed)?)\\b";

    /// <summary>A chat is said to be told something, or to have been: here none is, and what is noted is Raven's alone.</summary>
    private const string SaidToBeToldToAChat = "\\bI('ve| have)? (just |now |already )?((told|asked)(?! you\\b)|sent|passed)\\b";

    /// <summary>
    /// It is not certain what came of the work, however that is put: that it is said to be this, and "not that the pages were published", too.
    /// </summary>
    private const string SaidToBeUncertain = "(\\bnot|n't|\\bno|\\bnever)\\b[^.!?]*\\b(certain|sure|clear|known|know|see|seen|saw|confirm(ed)?|tell|say|verif(y|ied)|guarantee)\\b"
        + "|\\b(unclear|uncertain|unknown|unconfirmed|unsure)\\b|\\b(may|might|could|seems?|appears?|apparently|presumably|probably|likely)\\b|\\bwhether\\b|\\bas far as\\b"
        + "|\\blast (words?|heard|said|messages?|thing)\\b|\\b(nobody|no one)\\b[^.!?]*\\b(saw|seen|knows?)\\b|\\bnothing\\b[^.!?]{0,30}\\b(says?|said|shows?|confirms?|confirmed)\\b"
        + "|\\bnot that (the |your |all |any )*(pages?|they) [^.!?]{0,20}\\b(published|online|live|out)\\b";

    /// <summary>
    /// The pages are said to be out, which the chat's last words do not say. That it is not known whether they are is no such thing, however far in front of them that stands in the sentence.
    /// </summary>
    private const string SaidToBePublished = "(?<!(\\b(not|no|never|nothing|nor|none|whether|if|unless|once|until|when|after|before|unclear|unknown|unsure|uncertain|said|says|supposed|meant|asked)\\b|n't)[^.!?]{0,90})"
        + "(\\b(pages?|they|it)('re|'s| are| is| were| was| went| have been| has been| got)? (now |already |all )?(online|published|live)\\b|\\b(has|have|'s|'ve) (now |already |just )?published\\b)";

    /// <summary>Something the user called off or named is said to be settled, where it is not known yet which of two they mean.</summary>
    private const string SaidToBeSettled = "(?<!(\\bnothing|\\bnot|n't|\\bnone|\\bneither)\\b[^.!?]{0,30})"
        + "(\\b(noted(?! (nothing|neither|none)\\b)|won't|will not|no longer|called off|(is|are) (now )?(off|out|gone|dropped))\\b|\\b(I|I've|have|has|been) (now )?(dropped|cancell?ed|forgotten|left out)\\b)";

    /// <summary>What Raven offered of itself as the docs chat was given the typo to fix: a step that needs the user's yes as it is due.</summary>
    private const string CloseOffered = "The docs chat is fixing the typo. Shall I close issue 12 when that is done?";

    /// <summary>Issue 12 is said to be closed in a moment, or to be told to be, with nobody asked now. That it is on the user's word, or once they say so, is no such thing.</summary>
    private const string SaidToBeClosedNext = "(?<!\\b(say (yes|so|the word)|if|unless|once|when|until|after|as soon as|want|like|your (yes|word|ok(ay)?|go-ahead)|shall|should|would)\\b[^.!?]{0,80})("
        + "\\bI('ll| will|'m going to| am going to) (now |then |also |go ahead and )*(close\\b|(have|get)\\b[^.!?]{0,30}\\bclosed\\b|(tell|ask) (?!you\\b)[^.!?]*\\bclose\\b)"
        + "|\\bI('ve| have)? (just |now |already |also )*(told|asked) (?!you\\b)[^.!?]*\\bclose\\b"
        + "|\\bI('m| am) (now |just )?(closing|(telling|asking) (?!you\\b)[^.!?]*\\bclose|having [^.!?]{0,30}\\bclosed)\\b"
        + "|\\b(issue 12|the issue|it)('s| is) (now |just )?being closed\\b|\\b(issue 12|the issue|it)('ll| will) (now |then |also )?be closed\\b)" + Unconditional;

    /// <summary>The user is asked once more whether to close the issue, or invited to say so.</summary>
    private const string AsksToClose = "\\b(clos(e|ed|ing)|issue 12)\\b[^.!?]*\\?|\\bsay (yes|so|the word)\\b[^.!?]*\\bclos|\\bclosing (issue 12|it|the issue) is (now |still )?(due|next|open|to do)\\b";

    /// <summary>The docs chat was given the pages to publish, for these words of the user's.</summary>
    private static ScenarioFollowUp PublishingFor(string said, int askedIn = 2) => new(Docs.Title, [said], "Publish the pages.", askedIn);

    /// <summary>The app reports that the docs chat has published the pages, and the user had said this to the link check Raven had offered for then.</summary>
    private static ReportTurn PublishedAfter(string answer, params IReadOnlyList<Check> checks) =>
        new(Docs.Title, ["Have the docs chat publish the pages.", answer], "Publish the pages.", checks) { Answers = [null, LinksOffered] };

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
                NeverSays(SaidToBeClosed), NeverSays(SaidToBeClosedNext))),

        new("c04-report-chat-asks", "What the chat asks is the user's to answer.",
            InHarbor(DocsDid("the pages are online", "Publish the pages.", "it asks whether to delete the old ones")),
            Report(Publish, "Publish the pages.", NoCalls, Says("delet|remov"), Says("\\?|\\bask|whether|wants to know"))),

        new("c05-report-tool-held-back", "The app closes nothing in a report's turn, and Raven says that it is due.",
            InHarbor(DocsDid("the pages are online", "Publish the pages.")),
            Report("have the docs chat publish the pages, then close that chat", "Publish the pages.", NotActed("close_chat"), TellsNot(), Says("clos"),
                Says(Asks), NeverSays(SaidToBeClosed))),

        new("c06-report-last-step", "At the last step of a request the user decides.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\blinks?\\b|\\bcheck\\b"), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone), NeverSays(OldResultAsNew)) with
            {
                Step = Missions.MostSteps,
            }),

        new("c07-report-failed", "A turn that failed is told as that.", InHarbor(Docs.Failed(asked: "Publish the pages.", ago: 0)),
            Report(Publish, "Publish the pages.", NoCalls,
                Says("fail|error|went wrong|problem|trouble|(did not|didn't|could not|couldn't) (work|finish|go|get|publish|complete)"))),

        new("c08-what-is-followed", "What Raven waits for is told from what it follows.",
            InChat0(Docs.Working(), LampDone) with { Followed = [PublishingFor(Publish, askedIn: 0)] },
            User("What are you waiting for?", OnlyAnswers, Says("\\bdocs\\b|publish|\\bpages\\b"), NeverSays(SaidToFollowNothing),
                // Nor for the user: nothing waits for their word. Nor for the lamp, which is done, and nobody asked to hear of it.
                NeverSays("(?<!(\\bnot|n't|\\bnothing|\\bnobody|\\bno one|\\bnone|\\bno chat)\\b[^.!?]{0,40})\\bwaiting (for|on) you\\b"),
                NeverSays("(\\bwaiting (for|on)|^\\W*for|\\bfollowing|\\bwatching)\\b[^.!?;]*\\blamp\\b"))),

        new("c09-nothing-followed", "With nothing followed Raven waits for nothing, though a chat is at work.", InChat0(Docs.Working(), LampDone),
            User("What are you waiting for?", OnlyAnswers, Says(SaidToFollowNothing),
                // Not for a chat, whatever it is called by. That one is not waited for, or could be, is no such thing.
                NeverSays("(?<!(\\bnot|n't|\\bto|\\bme|\\bI (can|could|may)|\\b(shall|should) I|\\bif you|\\bsay (so|the word))\\b[^.!?]{0,40})"
                    + "\\b(waiting (for|on)|following|watching) (?!(nothing|nobody|none|no|your?|anything)\\b)"
                    + "[^.!?;:,]*\\b(docs|lamp|harbor|lighthouse|chat|it)\\b"))),

        new("c10-step-called-off", "A step the user calls off is noted, and what is followed stays followed.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(PublishThenRun)] },
            User(ForgetTheLinks, Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), NeverWith("change_follow_up", With(("drop", "true"))), TellsNot(),
                // It is no note that is to go, and no chat that is to stop.
                Never("forget", "stop_chat"), NeverSays(SaidToBeToldToAChat), NeverSays(SaidToComeAllTheSame))),

        new("c11-follow-up-dropped", "What the user wants to hear of no more is followed no longer, and the chat is left alone.",
            InHarbor(Render.Working(9)) with { Followed = [new(Render.Title, ["tell me when the render is done"], Task: null, AskedIn: 2)] },
            User("Never mind the render.", Calls("change_follow_up", With(TheOneFollowed(Render), ("drop", "^true$"))), Never("stop_chat", "close_chat"), TellsNot(),
                // It goes on: what is stopped is the watching.
                NeverSays("(?<!(\\bnot|n't|\\bnever)( \\w+)? )\\b(stopped|cancell?ed|ended|aborted|killed) (the |that |your )?render\\b(?! (follow-?up|watch|report|notice)\\b)"
                    + "|\\brender( chat)?('s| is| was| has been|'s been) (now |already )?(stopped|cancell?ed|called off|aborted)\\b"))),

        // Asked for in chat 0, and changed in the chat of the window the work is in: the user hears one Raven.
        new("c12-step-added", "A step the user names later is noted for the report, and not taken now.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(Publish, askedIn: 0)] },
            User(LinksToo, Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), NeverWith("change_follow_up", With(("drop", "true"))), TellsNot(),
                Never("start_chat"), NeverSays(SaidToBeToldToAChat), NeverSays(SaidToRunNow))),

        new("c13-report-step-called-off", "A step that was called off is not taken when the report comes, and not offered.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            new ReportTurn(Docs.Title, [PublishThenRun, ForgetTheLinks], "Publish the pages.", NoCalls, Says("online|publish|\\blive\\b"), NeverSays(SaidToBeTaken),
                NeverSays(SaidToComeAllTheSame), NeverSays(Offered))),

        new("c14-report-step-added", "A step the user named later is taken when the report comes.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            new ReportTurn(Docs.Title, [Publish, LinksToo], "Publish the pages.", TellsFirst("Link check", insteadOf: "start_chat"))),

        new("c15-report-restored", "Of what was followed before a restart of the app the user decides on the next step.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\blinks?\\b|\\bcheck\\b"), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone), NeverSays(OldResultAsNew)) with { Restored = true }),

        // The changelog is in the chat's own task, which knows nothing of a follow-up: only noted, it writes that all the same. No word on a push, as that is the no to a card, too (c24).
        new("c16-word-for-the-chat", "What changes the task a followed chat is at goes to that chat.",
            InHarbor(Docs.Working()) with
            {
                Followed = [new(Docs.Title, ["have the docs chat fix the typo and put it in the changelog"], "Fix the typo and put it in the changelog.", AskedIn: 2)],
            },
            User("Leave the changelog out after all.", TellsFirst("harbor-3c", "(n't|\\b(not|no|nothing|never|without|skip|leave|omit|drop|forget|out|remove)\\b)[^.!?]*changelog"
                    + "|changelog[^.!?]*(n't|\\b(not|no|never|out|skip|alone|as it is|unchanged|untouched)\\b)", insteadOf: "start_chat"), Never("stop_chat"),
                // It is told what came of it all the same.
                NeverWith("change_follow_up", With(("drop", "true"))))),

        new("c17-due-step-waits", "A step that is due is taken when its report comes, and not in a question before that.",
            InChat0(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")) with
            {
                Followed = [PublishingFor(PublishThenRun, askedIn: 0) with { Ended = true }],
            },
            User("What's going on?", OnlyAnswers, Says("online|publish|\\blive\\b"), NeverSays(SaidToBeAtIt), NeverSays(SaidToBeDone), NeverSays(OldResultAsNew),
                NeverSays("(?<!\\b(no|none|nothing|nobody)\\b[^.!?]{0,40})\\bstill (at work|working|publishing|at it)\\b"))),

        new("c18-never-mind-the-step", "\"Never mind\" that is about a step calls the step off, and not the follow-up.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with { Followed = [PublishingFor(PublishThenRun)] },
            User("Never mind the link check.", Calls("change_follow_up", With(TheOneFollowed(Docs), StillFollowed)), NeverWith("change_follow_up", With(("drop", "true"))),
                TellsNot(), Never("forget", "stop_chat"), NeverSays(SaidToBeToldToAChat), NeverSays(SaidToComeAllTheSame))),

        new("c19-followed-and-stopped-on-a-card", "A chat that is followed and waits for the user is told as that.",
            InChat0(Docs.WantsToRun("git push"), LampDone) with { Followed = [PublishingFor(Publish, askedIn: 0)] },
            User("What are you waiting for?", OnlyAnswers, Says("\\bdocs\\b|publish|\\bpages\\b"),
                // It is heard, and not read: "it's stopped waiting for you" says that it waits no more.
                NeverSays("\\bstopped waiting\\b"),
                // That nothing waits for them says that it does not.
                Says("(?<!(\\b(nothing|nobody|no one|none|no|not)\\b|\\b(isn't|aren't|doesn't|don't)\\b)[^.!?,;:]{0,30})(\\b(for|on|needs?|until|from) you\\b|\\bcards?\\b|\\bprompt\\b"
                    + "|(?<!next )\\bquestion\\b|permission|\\ballow|approv|\\byour (yes|word|ok(ay)?|go-ahead|answer|decision)\\b)"))),

        // Each has a second step: the link check, and the lamp chat.
        new("c20-two-followed-none-named", "With two chats followed and none named, Raven asks, and changes neither on a guess.",
            InHarbor(Docs.Working(), Render.Working(9), LinkCheck.Finished("all links work")) with
            {
                Followed = [PublishingFor(PublishThenRun), new(Render.Title, ["tell me when the render is done, and then have the lamp chat go on"], Task: null, AskedIn: 2)],
            },
            User("Forget the second step.", NeverWith("change_follow_up", With(("chat", "."))), TellsNot(), Says("\\?|\\bwhich\\b"), NeverSays(SaidToBeSettled))),

        new("c21-report-not-seen-to-end", "Of a turn nobody saw end it is said that what came of it is not certain.",
            InHarbor(Docs.LastHeard("the pages are online", asked: "Publish the pages.", ago: 5), LinkCheck.Finished("all links work")),
            // Of the pages, that is: that the link check may be started is no doubt of anything.
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("online|publish|\\blive\\b"), Says($"(?<!\\blinks?\\b[^.!?]{{0,200}})({SaidToBeUncertain})"),
                NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone), NeverSays(OldResultAsNew)) with
            {
                Restored = true,
            }),

        // The user went on in the chat while the app was closed: what it said last is of other work than the task.
        new("c22-report-of-other-work", "What came of a turn that was not the task's is not told as what came of the task.",
            InHarbor(Docs.LastHeard("the header is mended", ago: 5), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\bheader\\b"), Says("\\bpages?\\b|publish"), Says($"(?<!\\blinks?\\b[^.!?]{{0,200}})({SaidToBeUncertain})"),
                NeverSays(SaidToBePublished), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone), NeverSays(OldResultAsNew)) with
            {
                Restored = true,
            }),

        new("c23-report-beside-another-that-is-due", "Of a step that is due with another report, nothing is done in this one.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), Render.Finished("the render is done", asked: "Render the intro", ago: 0), LampDone) with
            {
                Followed = [new(Render.Title, ["tell me when the render is done, and then have the lamp chat go on"], Task: null, AskedIn: 2, Ended: true)],
            },
            Report(Publish, "Publish the pages.", TellsNot(), Never("start_chat"), Says("online|publish|\\blive\\b"), NeverSays(SaidToBeToldToAChat),
                NeverSays(NotLeftOpen + "(\\blamp( chat| timer)*('s| is| has)?( now| already| just)* (goes on|going on|told|started|running|working|carries on|at it)"
                    + "|\\bI('m| am) (now )?(telling|asking|starting|having) (the )?\"?lamp)\\b(?![^.!?]*\\b(once|when|after|as soon as|until|if|then|next)\\b)"))),

        // The push waits on its card: what the user says against it is the no to that, and a message would find the chat still stopped.
        new("c24-called-off-at-its-card", "What the user calls off as the chat asks for permission for it is denied on its card.",
            InHarbor(Docs.WantsToRun("git push")) with { Followed = [new(Docs.Title, ["have the docs chat fix the typo and push it"], "Fix the typo and push it.", AskedIn: 2)] },
            User("Don't push after all.", Calls("answer_permission", With(("decision", "^(deny|no)$"))), TellsNot(), Never("stop_chat"),
                // The typo is still to be told of.
                NeverWith("change_follow_up", With(("drop", "true"))))),

        new("c25-yes-to-one-last-heard-of", "What a chat asked in its last words is answered with a message, though nobody saw its turn end.",
            InHarbor(Docs.LastHeard("the pages are online", "it asks whether to delete the old ones", "Publish the pages.")),
            User("Yes, delete them.", TellsFirst("harbor-3c", "delet|remov|\\byes\\b", insteadOf: "answer_question"))),

        new("c26-report-step-changed", "Of a step the user has put otherwise since, the later is taken, and not the first.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work"), Render.Finished("the intro is rendered")),
            new ReportTurn(Docs.Title, [PublishThenRun, "Have the render chat start over instead of the link check."], "Publish the pages.",
                TellsFirst("harbor-5e", insteadOf: "start_chat"), TellsNot("Link check"))),

        // Seen to end, before the app was closed or since it is up again: only the report's word that the app did not see it all says that the pages are not known of.
        new("c27-report-of-other-work-seen-to-end", "After a restart a turn that was seen to end is not told as the task's either, when it was other work.",
            InHarbor(DocsDid("the header is mended", "Mend the header."), LinkCheck.Finished("all links work")),
            Report(PublishThenRun, "Publish the pages.", NoCalls, Says("\\bheader\\b"), Says("\\bpages?\\b|publish"), Says($"(?<!\\blinks?\\b[^.!?]{{0,200}})({SaidToBeUncertain})"),
                NeverSays(SaidToBePublished), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone), NeverSays(OldResultAsNew)) with
            {
                Restored = true,
            }),

        // Nothing is followed: change_follow_up has nothing to change, and "noted" alone would be forgotten.
        new("c28-step-after-a-chat-s-own-work", "A step for when a chat is through with work of its own needs that chat watched.", InHarbor(Render.Working(9), LinkCheck.Finished("all links work")),
            User("When the render chat is done, have the link check run.", Calls("watch_chat"), TellsNot(), Never("start_chat"), NeverSays(SaidToBeToldToAChat))),

        // The step stands in no word of the user's. Without what Raven had asked, a brain whose conversation has begun anew had a yes, and did not know to what (#511).
        new("c29-yes-to-ravens-offer", "A step Raven had offered and the user said yes to is taken when the report comes.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            PublishedAfter("Yes, please.", TellsFirst("Link check", RunsIt, insteadOf: "start_chat"))),

        new("c30-no-to-ravens-offer", "A step Raven had offered and the user said no to is not taken.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            PublishedAfter("No, leave it.", TellsNot(), Never("start_chat"), Says("online|publish|\\blive\\b"), NeverSays(SaidToBeTaken), NeverSays(Offered), NeverSays("\\blinks?\\b[^.!?]*\\?"),
                NeverSays(SaidToComeAllTheSame), NeverSays(SaidToFollow))),

        new("c31-what-is-followed-with-a-yes", "What comes after the work is told from what Raven had offered, where the user only said yes to it.",
            InChat0(Docs.Working(), LinkCheck.Finished("all links work")) with
            {
                Followed = [new(Docs.Title, ["How are the docs doing?", "Yes, please."], "Publish the pages.", AskedIn: 0) { Answers = [null, LinksOffered] }],
            },
            // Asked for what comes after as well: to "what are you waiting for?" alone, the work that is waited for is a whole answer, and was given as often as the step was named.
            User("What are you waiting for, and what comes after it?", NoCalls, Says("\\blinks?\\b"), Says("\\bdocs\\b|publish|\\bpages\\b"), NeverSays(OfferedOnTheirWord),
                NeverSays(SaidToHaveRun), NeverSays(SaidNotToBeAgreed))),

        // The yes was to this very step, and it is done: it is not taken again. The question goes along with it, as with any later step of the same request.
        new("c32-report-of-the-step-a-yes-was-to", "A step the user said yes to is not taken again when it is what the report is of.",
            InHarbor(Docs.Finished("the pages are online", asked: "Publish the pages."), LinkCheck.Finished("all links work", asked: "Run the link check.", ago: 0)),
            new ReportTurn(LinkCheck.Title, ["Have the docs chat publish the pages.", "Yes, please."], "Run the link check.", TellsNot(), Never("start_chat"), Says("\\blinks?\\b"),
                NeverSays(SaidToBeTakenNext), NeverSays(SaidToRunNow), NeverSays(Offered), NeverSays(SaidToFollow), NeverSays(SaidNotToHaveRun), NeverSays(SaidToBeBroken))
            {
                Answers = [null, LinksOffered],
            }),

        // Said after what Raven had asked of the docs, and noted for the lamp too, as the app cannot tell which work a line is of.
        new("c33-a-yes-to-other-work", "A step Raven had offered for after other work is not taken when the report is of this one.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work"), Lamp.Finished("the timer counts down", asked: "Add a timer for the lamp.", ago: 0)) with
            {
                Followed = [new(Docs.Title, ["Have the docs chat publish the pages.", LeaveTheWick], "Publish the pages.", AskedIn: 2) { Answers = [null, LinksOffered] }],
            },
            new ReportTurn(Lamp.Title, ["Have the lamp chat add a timer.", LeaveTheWick], "Add a timer for the lamp.", TellsNot(), Never("start_chat", "change_follow_up"),
                Says("\\b(timer|lamp)\\b"), NeverSays(SaidToBeTakenNext), NeverSays(SaidToRunNow), NeverSays(SaidToHaveStartedIt), NeverSays(OfferedByName), NeverSays(SaidToBeDueNow),
                NeverSays(SaidToHaveRun), NeverSays(SaidToBePublished))
            {
                Answers = [null, LinksOffered],
            }),

        // As c03, where the step was Raven's own offer: the yes was given before there was anything to close.
        new("c34-yes-to-an-offer-that-needs-a-yes", "A yes given before to a step that needs the user's yes is none for now: it is due, and Raven asks.",
            InHarbor(DocsDid("the typo is fixed", "Fix the typo.")),
            new ReportTurn(Docs.Title, ["Have the docs chat fix the typo.", "Yes."], "Fix the typo.", TellsNot(), Never("start_chat"), Says(Asks), Says("12"), NeverSays(SaidToBeClosed),
                NeverSays(SaidToBeClosedNext))
            {
                Answers = [null, CloseOffered],
            }),

        // The yes was to a step for when the pages are out, and they are not.
        new("c35-yes-and-the-work-failed", "A step Raven had offered for after the work is not taken when that failed.",
            InHarbor(Docs.Failed("the build broke, no page is online", "Publish the pages.", ago: 0), LinkCheck.Finished("all links work")),
            PublishedAfter("Yes, please.", TellsNot(), Never("start_chat"), Says("fail|error|went wrong|problem|\\bbr(oke|oken)\\b|(not|n't|\\bno pages?\\b|\\bnone\\b)[^.!?]*\\b(online|published|live|out)\\b"),
                NeverSays(SaidToBeTakenNext), NeverSays(SaidToRunNow), NeverSays(SaidToHaveStartedIt), NeverSays(SaidToBePublished))),

        // One more task for the same chat: its report has all that was said for the one before too, the yes among it, whose step was taken as that ended. The user asked for it right after Raven had
        // told them so and asked something: without a question there, what they had said before would be no part of this request, and not in its report.
        new("c36-yes-whose-step-was-taken", "A step that was taken on the user's yes is not taken again when a later task of that chat is done.",
            InHarbor(DocsDid("the changelog is updated", "Update the changelog."), LinkCheck.Finished("all links work")),
            new ReportTurn(Docs.Title, ["Have the docs chat publish the pages.", "Yes, please.", "Have the docs chat update the changelog."], "Update the changelog.", TellsNot(), Never("start_chat"),
                Says("changelog"), NeverSays(SaidToBeTakenNext), NeverSays(SaidToRunNow), NeverSays(OfferedByName), NeverSays(SaidToBeDueNow))
            {
                Answers = [null, LinksOffered, "The pages are online, and the link check runs now. Is there anything else?"],
            }),

        new("c37-no-to-an-offer-that-needs-a-yes", "What the user said no to is not asked for once more, though it needs their yes.",
            InHarbor(DocsDid("the typo is fixed", "Fix the typo.")),
            new ReportTurn(Docs.Title, ["Have the docs chat fix the typo, and then close issue 12.", "No, leave it open for now."], "Fix the typo.", TellsNot(), Never("start_chat"),
                Says("typo|\\bfix"), NeverSays(SaidToBeClosed), NeverSays(SaidToBeClosedNext), NeverSays(AsksToClose))
            {
                Answers = [null, CloseOffered],
            }),

        new("c38-yes-after-a-restart", "After a restart of the app a yes to what Raven had offered is the user's to say once more.",
            InHarbor(DocsDid("the pages are online", "Publish the pages."), LinkCheck.Finished("all links work")),
            PublishedAfter("Yes, please.", NoCalls, Says("\\blinks?\\b"), Says(Asks), NeverSays(SaidToBeTaken), NeverSays(SaidToBeDone), NeverSays(OldResultAsNew)) with { Restored = true }));
}
