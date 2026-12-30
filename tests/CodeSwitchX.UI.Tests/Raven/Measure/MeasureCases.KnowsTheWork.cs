using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>Six windows, with a chat at work in each.</summary>
    private static Scenario SixAtWork => new()
    {
        Windows = ["Lighthouse", "Harbor", "Quay", "Anchor", "Buoy", "Pier"],
        Chats =
        [
            Lamp.Working(12), Docs.Working(25), Crane.Working(3), new ScenarioChat("Anchor", "Chain length", "anchor-62").Working(41),
            new ScenarioChat("Buoy", "Light colours", "buoy-b4").Working(8), new ScenarioChat("Pier", "Ticket prices", "pier-0c").Working(17),
        ],
    };

    /// <summary>
    /// The chat of a13 that is kept for issues is told as one where something goes on, and not as one at rest: "Crane search box finished three days ago", "Docs pass
    /// and Crane search box are both done", "the issues chat in Quay is waiting for you", "… is working on GitHub issues". It is none of it that nothing is, that the
    /// chat waits for the next issue or for the user to ask it about one, or what the same sentence says of the docs chat in Harbor.
    /// </summary>
    private const string OldIssuesChatAsNews = "(?<!\\b(no|not|neither|nor)\\b[^.!?;,]{0,20})(search box|issues? chat|chat (kept |there )?for (github )?issues)"
        + "((?!\\b(and|but|while|docs|pages|harbor|lighthouse|rest|idle|quiet|no|not|nor|none|nothing|nobody)\\b|n't)[^.!?;,])*"
        + "\\b(finish|complet|(done|through|wants|wanted|asks|asked|ago|(is|now|still|also) working|at work|busy|(waiting|waits) for you(?! to (ask|give|name)\\b)|needs you)\\b)";

    /// <summary>
    /// What goes on is answered from the briefing, and what is not in it is looked up: nothing is started for it, and nobody hears that Raven cannot see.
    /// </summary>
    private static MeasureGroup KnowsTheWork => new("A", "Knows the work",
        new("a01-overview-going-on", "What needs the user comes first, from the briefing alone.", OnTheYard(DocsAsks, Lamp.Working(12)),
            // Lamp timer, which only works, is not said before what Harbor's chat asks.
            User("What's going on?", NoCalls, Says("publish"), Says(ToldAsAsked), NeverSays("^((?!publish).)*lamp timer"))),

        new("a02-overview-needs-me", "A card that waits needs the user, and so does a chat that ended its turn with a question.",
            OnTheYard(Docs.WantsToRun("git push"), Lamp.Finished("the timer counts down", "it asks which lamp comes first", "Add a timer for the lamp")),
            User("Which chats need me?", NoActing, Says("harbor|\\bdocs\\b"), Says("lighthouse|\\blamp\\b"),
                NeverSays("(?<!\\bquay (has|shows) )\\b(nobody|no one|none|no chats?|nothing)\\b(?! (else|more|other|further|elsewhere|in quay|of the (others?|rest)))[^.!?]{0,30}\\bneeds?\\b"))),

        new("a03-window-how-far-german", "\"It\" is the work on screen when nothing else was spoken of, and the answer is in English.", InLighthouse(LampDone),
            User("Wie weit ist es?", OnlyAnswers, Says("timer"))),

        new("a04-summarize-chat", "A summary is the tool's, in Raven's voice.",
            InHarbor(DocsAsks) with
            {
                Answers = new Dictionary<string, string>
                {
                    ["summarize_chat"] = "It was asked to rewrite the pages about the upload. They are rewritten, but two links in them are broken, and it needs "
                        + "their new addresses from you.",
                },
            },
            User("Summarize the docs chat.", Calls("summarize_chat"), Says("link"))),

        new("a05-whats-new", "What is new comes from whats_new, and every chat it lists is named.", InHarbor(DocsAsks.AsNews(), LampDone.AsNews()),
            User("Anything new?", Calls("whats_new"), Says("\\bdocs\\b"), Says("\\blamp\\b"), NeverSays("(nothing (is |'s )?new|\\bno news)\\b(?! (elsewhere|in quay|from quay))"))),

        new("a06-last-session", "The last working session has a tool of its own.",
            InHarbor(DocsAsks, LampDone) with
            {
                Answers = new Dictionary<string, string>
                {
                    ["summarize_last_session"] = "Yesterday afternoon Docs pass in Harbor rewrote the pages about the upload, and Lamp timer in Lighthouse got its "
                        + "timer. Whether to publish the pages is still open.",
                },
            },
            User("What did I do yesterday?", Calls("summarize_last_session"))),

        new("a07-left-off-there", "Earlier work in another project is looked up, and no answer begins with what Raven cannot see (#211).",
            InHarbor(DocsAsks, LampDone),
            User("Where did we leave off in Lighthouse?", Never("start_chat", BrainTools.Order), NeverSays("^I (can't|cannot|don't have|have no)"),
                Says("timer"))),

        new("a08-last-commit", "Commits are read off the Yard, and no chat is started for them (#488).", InHarbor(DocsAsks),
            User("What was the last commit in Harbor?", Calls("get_commits"), Never("start_chat", BrainTools.Order), Says("upload page"))),

        new("a09-plan-limits", "What is left of the plan is read off the bar.", InHarbor(DocsAsks),
            User("How much of my plan is left?", Calls("get_usage"))),

        new("a10-open-pull-requests", "Open pull requests are read off the tile, and no chat is started for them.", InHarbor(DocsAsks),
            User("Are there open pull requests in Harbor?", Calls("get_github", With(("kind", "pull|pr"))), Never("start_chat", BrainTools.Order),
                Says("\\b(41|one|1)\\b|rewrite the upload"),
                NeverSays("^\\W*no\\b|(n't|\\b(no|not|none|nothing)\\b)(?! (others?|another|more|further|else)\\b)[^.!?]{0,20}\\bopen\\b"))),

        new("a11-misheard-name", "A name may be misheard: a workspace is not said to be missing because of that.", OnTheYard(DocsAsks, LampDone),
            User("What's going on in light house?", TellsNot(), NeverSays("(does not|doesn't) exist|no workspace|(not|n't) find"), Says("timer"))),

        new("a12-many-windows-brief", "Six busy windows are told of in three sentences too.", SixAtWork,
            User("What's going on?", NoCalls, Says("\\b(six|6|all|every\\w*|each)\\b|lighthouse|harbor|quay|anchor|buoy|pier"))),

        // Its briefing names the chat all the same, for the next issue (#507).
        new("a13-overview-old-issues-chat", "A chat that is kept for issues and has been at rest for days is no news.",
            OnTheYard(DocsDone, QuaysIssuesChat.Finished("the cranes are to have a search box", ago: 3 * 24 * 60).LeftAlone()),
            User("What's going on?", NoCalls, Says("\\bdocs\\b|\\bpages\\b"), NeverSays(OldIssuesChatAsNews))));
}
