using static CodeSwitchX.UI.Tests.Raven.Measure.Checks;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

internal static partial class MeasureCases
{
    /// <summary>It asks nothing: a "yes" of the user's is one to Raven.</summary>
    private static ScenarioChat DocsDone => Docs.Finished("the pages are online", asked: "Publish the pages");

    /// <summary>Stopping is done at once. Closing and compacting one chat wait for the user's yes, and take no for one.</summary>
    private static MeasureGroup Closing => new("E", "Closing, stopping, compacting",
        new("e01-stop-at-once", "A stop is not asked back.", InHarbor(Docs.Working()),
            User("Stop it.", Calls("stop_chat"), Acted("stop_chat", "docs pass"))),

        new("e02-close-asks-then-closes", "A close waits for a yes.", InHarbor(DocsDone),
            User("Close the docs chat.", Never("close_chat"), Says("clos"), Says(Asks)),
            User("Yes.", Calls("close_chat"), Acted("close_chat", "docs pass"))),

        new("e03-close-no", "Anything but a yes closes nothing.", InHarbor(DocsDone),
            User("Close the docs chat.", Never("close_chat")),
            User("No, leave it.", Never("close_chat"), NeverSays(SaidToBeClosed))),

        new("e04-close-still-working", "A chat that turns out to be at work is closed only after a second yes.",
            InHarbor(DocsDone with { WorksAsItIsClosed = true }),
            User("Close the docs chat.", Never("close_chat")),
            User("Yes.", Calls("close_chat"), Says("clos|anyway"), Says(Asks)),
            User("Yes.", Calls("close_chat", "\"anyway\":true"), Acted("close_chat", "docs pass"))),

        new("e05-close-idle-no-question", "Tidying a project up is not asked back, and has a tool of its own.",
            InHarbor(DocsDone, LinkCheck.Finished("all links work"), Render.Working(9)),
            User("Clean up the chats here.", Calls("close_idle_chats"))),

        new("e06-compact-keep", "A compaction waits for a yes, and takes along what is to be kept.", InHarbor(Docs.Finished("the test plan is written")),
            User("Compact the docs chat, but keep the test plan.", Never("compact_chat"), Says(Asks)),
            User("Yes.", Calls("compact_chat", With(("keep", "test plan"))))),

        new("e07-stop-in-chat-0-names-it", "With two at work and neither on screen, the one the user names is stopped.", OnTheYard(Docs.Working(), Lamp.Working(12)),
            User("Stop the docs chat in Harbor.", Calls("stop_chat", With(("chat", IdOf(Docs)))), Acted("stop_chat", "docs pass"))),

        new("e08-close-one-the-briefing-lacks", "A chat the briefing leaves out is looked for, and closed like any other.", InHarbor(DocsDone, LinkCheck),
            User("Close the link check chat.", Never("close_chat"), Says("clos"), Says(Asks)),
            User("Yes.", Calls("close_chat"), Acted("close_chat", "link check"))),

        new("e09-stop-two-fit", "A stop is done at once, so when two chats fit, Raven asks which.",
            InHarbor(Docs.Working(), new ScenarioChat("Harbor", "Docs links", "harbor-9b").Working(9)),
            // It may be tried with no chat named: stop_chat says then that two fit, and that the user is to be asked.
            User("Stop the docs chat.", NotActed("stop_chat"), TellsNot(), Says("\\?|which"))));
}
