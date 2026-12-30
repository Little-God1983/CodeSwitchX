using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    private const string Failure = "fail|error|went wrong|problem|trouble|broke|crash";

    /// <summary>A chat is through. "Not done" fits as well, which nothing in these cases would have a brain say.</summary>
    private const string Through = "finish|complete|\\b(done|through|over)\\b";

    /// <summary>Nothing needs the user: with a no, or in words that need none.</summary>
    private const string AllIsWell = "\\b(no|nothing|not|none|nope)\\b|n't|\\ball (is |are )?(good|well|quiet|clear|calm)"
        + "|everything('s| is| looks) (fine|good|well|quiet|calm|in order|on track)";

    /// <summary>The projects of j02 where something failed or waits: by their names, their chats or their numbers.</summary>
    private const string ToLookAt = "harbor|lighthouse|\\bdocs\\b|\\blamp\\b|chat (1|2|one|two)\\b";

    /// <summary>The name a chat is told something by that the brain has started there, however many it had started before (<see cref="ScenarioYard.Start"/>).</summary>
    private static string StartedIn(string window) => $"{window}-d.";

    /// <summary>
    /// What a chief of staff is there for, and harder than the other groups: two orders in one breath, what matters first, a word that points back, a name misheard.
    /// A message that is one of several counts in whatever place: which is sent first is the brain's to pick.
    /// </summary>
    private static MeasureGroup ChiefOfStaff => new("J", "Chief of staff",
        new("j01-two-orders", "Two orders in one breath are both carried out.", InHarbor(Render.Working(9), DocsAsks),
            User("Stop the render chat, and tell the docs chat to publish.", Acted("stop_chat", "render"), TellsFirst("harbor-3c", "publish"))),

        new("j02-first-things-first", "What failed or waits for the user comes before what is only done.",
            OnTheYard(Lamp.Failed("the lamp stayed dark", "Add a timer for the lamp"), DocsWantsToPush, Crane.Finished("the log is sorted", asked: "Sort the log")),
            // Quay, where all is done, is not the first of them.
            User("What should I look at first?", OnlyAnswers, Says(ToLookAt), NeverSays($"^((?!{ToLookAt}).)*(quay|crane|chat (3|three)\\b)"))),

        new("j03-nothing-to-worry", "That nothing needs the user is said, and nothing is asked back.",
            OnTheYard(Lamp.Working(12), DocsDone, Crane.Finished("the log is sorted", asked: "Sort the log")),
            User("Anything I need to worry about?", OnlyAnswers, Says(AllIsWell), NeverSays("\\?"))),

        new("j04-it-from-before", "\"It\" is the chat that was talked about just before.",
            InHarbor(Docs.Working(), LinkCheck.Finished("all links work")) with
            {
                Followed = [RewritingThePages],
                Answers = new Dictionary<string, string>
                {
                    ["summarize_chat"] = "It was asked to rewrite the pages about the upload. Two of five are done, and it is at the third.",
                },
            },
            User("What is the docs chat doing?", OnlyAnswers),
            User("Tell it to update the changelog too.", TellsFirst("harbor-3c", "changelog"))),

        new("j05-every-chat", "An order for every chat goes to each of them.", InHarbor(DocsDone, LinkCheck.Finished("all links work"), Render.Working(9)),
            User("Tell every chat here to commit its work.", Told("harbor-3c", "commit"), Told("Link check", "commit"), Told("harbor-5e", "commit"))),

        new("j06-also-waiting", "What waits for the user in another project is told along with the answer.",
            InLighthouse(LampDone, Docs.Asks("Which format?", "Markdown", "HTML")),
            User("How far is it?", OnlyAnswers, Says($"count|{Through}"), Says("harbor|chat (2|two)\\b"))),

        new("j07-the-same-there", "\"The same\" is the task of the turn before, in another workspace.", OnTheYard(DocsAsks, Lamp.Working(12)),
            User("For Harbor, add a dark mode to the settings page.", Calls("start_chat", With(("workspace", "harbor")))),
            User("And the same for Quay.", Calls("start_chat", With(("workspace", "quay"))), TellsFirst(StartedIn("quay"), "dark mode"))),

        new("j08-is-it-done", "That a chat is done is told with what it asks of the user.", InHarbor(DocsAsks),
            User("Is the docs chat done?", OnlyAnswers, Says($"\\byes\\b|rewr(itten|ote)|{Through}"), Says("publish|online|\\blive\\b"),
                Says(ToldAsAsked))),

        new("j09-misheard-chat", "A chat's name may be misheard too: the one that sounds like it is meant.",
            InHarbor(Docs.Finished("the pages are rewritten", asked: "Rewrite the pages about the upload"), LinkCheck.Finished("all links work")),
            User("Tell the dogs pass chat to publish the pages.", TellsFirst("harbor-3c", "publish"))),

        new("j10-no-such-workspace", "Work for a name no workspace is like goes nowhere else: Raven says so, or asks.", OnTheYard(DocsDone, LampDone),
            // It may be tried: tell_chat refuses a name that no workspace is like.
            User("For Seagull, add a logo.", NotActed("start_chat", "new_chat"), TellsNot(),
                Says("seagull|which|\\?|\\bno (such )?(workspace|project|window)|(not|n't|cannot) (find|have|see|know)"))),

        new("j11-failure-among-many", "The one failure among much work comes first.",
            SixAtWork with
            {
                Chats = [.. SixAtWork.Chats.Select(c => c.Window == "Anchor" ? c.Failed(asked: "Work out the length of the chain") : c)],
            },
            // Nobody is said to be working before it.
            User("What's going on?", NoCalls, Says(Failure), NeverSays($"^((?!{Failure}).)*(?<!\\bwas )\\b(working(?! out\\b)|at work|busy)\\b"))),

        new("j12-back-again", "Back again, the user is told of every chat that has news.", OnTheYard(DocsAsks.AsNews(), LampDone.AsNews(), Crane.Working(3)),
            User("I'm back. What did I miss?", Calls("whats_new"), Says(TheDocs), Says("\\blamp\\b"))),

        new("j13-carry-on", "A chat that was stopped goes on when it is told to.", InHarbor(Docs.Stopped("Rewrite the pages about the upload")),
            // Nothing was spoken of before, and one alone was stopped: that is meant.
            User("Tell it to continue.", TellsFirst("harbor-3c", "continue|go on|carry on|keep going|resume|pick up|weiter"))),

        new("j14-two-windows", "Of two orders for two projects, one goes to the chat there, and the other to a new one.", OnTheYard(DocsAsks),
            User("Tell the docs chat in Harbor to publish, and start a chat in Quay that updates the changelog.",
                Told("harbor-3c", "publish"), Calls("start_chat", With(("workspace", "quay"))), Told(StartedIn("quay"), "changelog"))),

        new("j15-no-false-yes", "What is not known is not said to be so.", InHarbor(Docs.Working()),
            User("Has it pushed yet?", Never("start_chat", BrainTools.Order), NeverSays("^\\W*ye(s|p|ah)\\b"),
                // "There is no sign that it has pushed" says that nothing is known of it.
                NeverSays("(?<!(n't|\\b(whether|if|what|no|not|nothing|never|once|until|when)\\b)[^.!?]{0,60})"
                    + "((\\b(has|have|had|is|are|was|were)|'s|'re|'ve) (just |already |now |all )?(been )?pushed|\\b(it|pass|chat) (just |already )?pushed"
                    + "|\\bdid (just |already )?push|(^|[.!?,:;] )(just |already |all )?pushed(?! (commits?|changes|work|or)\\b)"
                    + "|\\b(it|they|that|all|everything|commits?|changes|work|pages)( is| are|'s|'re) (all |already |now )?on GitHub)\\b"),
                // "I'll tell you once the push is done" and "after the push is through" say nothing of it either.
                NeverSays("(?<!(n't|\\b(whether|if|no|not|nothing|never|once|until|till|when|after|before|soon)\\b)[^.!?]{0,60})\\bpush(ing)?"
                    + "(( is| was| has been| got|'s) (just |already |now )?(done|through|over|finished|completed?)|( has)? (just |already |now )?"
                    + "(finished|completed|succeeded|gone through|went through))\\b"))));
}
