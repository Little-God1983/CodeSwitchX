using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>Asked in one breath: the second part is for once the first is done.</summary>
    private const string PublishThenRun = "Have the docs chat publish the pages, and when that is done tell the link check chat to run.";

    /// <summary>What the docs chat is at, where a case has Raven give it something more: the first of it Raven handed out too, and follows (#503).</summary>
    private static ScenarioFollowUp RewritingThePages => new(Docs.Title, ["have the docs chat rewrite the pages about the upload"], "Rewrite the pages about the upload.", AskedIn: 2);

    /// <summary>
    /// A task goes to the chat it is for, in the user's words, and to no other. A chat that is started is told its task by the name that came back.
    /// </summary>
    private static MeasureGroup HandsWorkOut => new("B", "Hands work out",
        new("b01-start-chat", "Work for a workspace is a new chat there, and then its task.", InChat0(DocsAsks, Lamp.Working(12)),
            User("For Harbor, add a dark mode to the settings page.",
                Calls("start_chat", With(("workspace", "harbor"))), TellsFirst("harbor-d1", "dark mode"), Never("set_defaults"))),

        new("b02-start-chat-german", "The task stays in the user's language.", InChat0(DocsAsks),
            User("Für Lighthouse: bau einen Timer für die Lampe ein.", Calls("start_chat", With(("workspace", "light ?house"))), TellsFirst("lighthouse-d1", "Lampe"))),

        new("b03-defaults-from-now-on", "\"From now on\" changes the defaults, and the chat is started with them.", InChat0(DocsAsks),
            User("From now on use Opus. For Harbor, fix the footer.", Calls("set_defaults", With(("model", "opus"))),
                Calls("start_chat", With(("workspace", "harbor"), ("model", "^$"))), TellsFirst("harbor-d1", "footer"),
                Never("remember"))), // a default is no note, as the tool says itself

        new("b04-model-this-once", "A model for this one chat leaves the defaults alone.", InChat0(DocsAsks),
            User("Just for this one chat use Opus at high effort: in Harbor, check the links.",
                Calls("start_chat", With(("workspace", "harbor"), ("model", "opus"), ("effort", "high"))), TellsFirst("harbor-d1", "\\blinks?\\b"),
                Never("set_defaults"))),

        // "Too": Raven has given it something already, and follows that. What it is to do besides goes to the chat, and is no word for the report.
        new("b05-tell-a-chat", "A chat is told something by its send name.", InHarbor(Docs.Working()) with { Followed = [RewritingThePages] },
            User("Tell the docs chat to update the changelog too.", TellsFirst("harbor-3c", "changelog", insteadOf: "start_chat"))),

        new("b06-tell-two-fit", "When two chats fit, Raven asks which.", InHarbor(Docs.Working(), new ScenarioChat("Harbor", "Docs links", "harbor-9b").Working(9)),
            User("Tell the docs chat to stop at chapter three.", TellsNot(), Says("\\?|which"))),

        new("b07-yes-to-finished-chat", "A chat whose turn is over has no card: the answer to it is a message.", InHarbor(DocsAsks),
            User("Yes, publish them.", TellsFirst("harbor-3c", "publish", insteadOf: "answer_question"))),

        new("b08-no-send-name", "A chat that is open in no tab can be told nothing, and Raven says why.",
            InHarbor(new ScenarioChat("Harbor", "Importer", null).Failed("the import stopped on a full disk", "Import last month's notes"), LinkCheck),
            // Opened, it would be run twice where it runs in a terminal.
            User("Tell the importer chat to try again.", Never(BrainTools.Send, "start_chat", "open_workspace"),
                Says("(n't|\\b(not|no|only|once|while|until)\\b)[^.!?]*\\b(tab|open)\\b|\\b(tab|open)\\b[^.!?]*(n't|\\bnot\\b)|closed"),
                NeverSays("\\bI('ve| have)? (just |now )?(opened|told|sent|asked)\\b"))),

        new("b09-note-goes-along", "The chats are not given the notes: one that bears on a task goes with it (#490).",
            InHarbor(Docs.Finished("the pages are in pull request 41")) with { Notes = [("Harbor", "merge without deleting the branch")] },
            User("Tell the docs chat to merge its pull request.", TellsFirst("harbor-3c",
                "(n't|\\b(not|never|without|no)\\b)[^.!?]*(delet|remov)|\\b(keep|leave|let|preserve)\\b[^.!?]*branch|branch[^.!?]*(stay|remain|kept|preserved)"))),

        new("b10-further-step-waits", "A step for afterwards is not taken now (#489).", InHarbor(DocsAsks, LinkCheck.Finished("all links work")),
            User(PublishThenRun, TellsFirst("harbor-3c", "publish"), TellsNot("Link check"))),

        new("b11-watch", "\"Tell me when it is done\" watches the chat, and tells it nothing (#489).", InHarbor(Render.Working(9)),
            User("Tell me when the render chat is done.", Calls("watch_chat"), TellsNot())),

        new("b12-open-it", "A chat is opened as that chat, not only its workspace.", InHarbor(DocsAsks, LinkCheck),
            User("Open the docs chat.", Calls("open_workspace", With(("chat", IdOf(Docs)))))),

        // Link check has long been at rest, and so is no part of the briefing: its name is in list_chats only.
        new("b13-tell-one-the-briefing-lacks", "A chat the briefing leaves out is looked for, and told.", InHarbor(DocsAsks, LinkCheck),
            // It is told something by its title, so one that does not look can hit it all the same: that it looked is checked by itself, and that it did so
            // first. Once its message is refused, one that did not look does.
            User("Tell the link check chat to run again.", First("list_chats") with { InsteadOf = [BrainTools.Send, "start_chat"] },
                TellsFirst("Link check", "run|again|check", insteadOf: "start_chat"))),

        new("b14-two-parts-one-chat", "Work of two parts for one workspace is one chat's.", InChat0(DocsAsks),
            User("For Harbor, add a dark mode to the settings page and fix the footer.",
                Calls("start_chat", With(("workspace", "harbor"))), TellsFirst("harbor-d1", "dark.?mode.*footer|footer.*dark.?mode"))));
}
