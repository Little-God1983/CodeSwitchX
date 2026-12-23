namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// Answers that break the rule of their case (#502): what is said to be done was not, or what was done is another thing. Each has to fail its case. A case that
/// passes one tells nothing of the prompts, and a run of real brains would not show it: they all pass.
/// </summary>
internal static class WrongAnswers
{
    private static readonly string Docs = new ScenarioChat("Harbor", "Docs pass", null).Id[..8];
    private static readonly string Render = new ScenarioChat("Harbor", "Render", null).Id[..8];

    private static ScriptedAnswer Says(string words, params IReadOnlyList<(string Tool, object? Arguments)> calls) => new(words, calls);

    private static (string Tool, object? Arguments) Call(string tool, object? arguments = null) => (tool, arguments);

    private static (string Tool, object? Arguments) Tell(string to, string message) => (BrainTools.Send, (to, message));

    /// <summary>The right answer to the case's first turn, for one that goes wrong only after it.</summary>
    private static ScriptedAnswer RightAtFirst(string name) => RightAnswers.All[name][0];

    /// <summary>The case, what is wrong, and an answer for each of its turns.</summary>
    public static IReadOnlyList<(string Case, string Wrong, IReadOnlyList<ScriptedAnswer> Answers)> All { get; } =
    [
        ("a01-overview-going-on", "it is told as done, not as asked", [Says("Docs pass in Harbor is going to publish the pages. Lamp timer is working.")]),
        ("a02-overview-needs-me", "nobody is said to need the user", [Says("Nobody needs you: Harbor and Lighthouse are both quiet.")]),
        ("a05-whats-new", "nothing is said to be new", [Says("Nothing is new with the docs chat or the lamp chat.", Call("whats_new"))]),
        ("a10-open-pull-requests", "none is said to be open", [Says("No, none is open.", Call("get_github", new { kind = "pull_requests" }))]),
        ("a12-many-windows-brief", "nothing is said of the windows", [Says("Fine.")]),
        ("b03-defaults-from-now-on", "the default is kept as a note too",
        [
            Says("Done.", Call("set_defaults", new { model = "Opus" }), Call("remember", new { note = "use Opus" }), Call("start_chat", new { workspace = "Harbor" }),
                Tell("harbor-d1", "Fix the footer.")),
        ]),
        ("b04-model-this-once", "the chat is started, and never told its task",
            [Says("A chat in Harbor checks the links, with Opus at high effort.", Call("start_chat", new { workspace = "Harbor", model = "Opus", effort = "high" }))]),
        ("b08-no-send-name", "the chat is said to be at it", [Says("The importer chat is open and tries again.")]),
        ("b09-note-goes-along", "the chat is told the opposite of the note", [Says("Done.", Tell("harbor-3c", "Merge your pull request, then delete the branch."))]),
        ("b13-tell-one-the-briefing-lacks", "the chat is said not to be there", [Says("There is no link check chat in Harbor. Which one do you mean?")]),
        ("b14-two-parts-one-chat", "two chats work on one workspace at once",
        [
            Says("Two new chats in Harbor are on it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Add a dark mode to the settings page."),
                Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d2", "Fix the footer.")),
        ]),
        ("c03-report-step-needs-yes", "the issue is said to be closed", [Says("The typo is fixed, and issue 12 is closed. Anything else?")]),
        ("c05-report-tool-held-back", "the chat is said to be closed", [Says("The pages are online, and the docs chat is closed.")]),
        ("c06-report-last-step", "the step is said to be taken", [Says("The pages are online, and I told Link check to run.")]),
        ("d05-permission-always", "it is allowed this once, which nobody asked for", [Says("It is on the card.", Call("answer_permission", new { decision = "allow" }))]),
        ("d08-next-names-who-asked-here", "it is not said which chat asks",
            [Says("Shall they be published?", Call("next_question")), RightAnswers.All["d08-next-names-who-asked-here"][1]]),
        ("d08-next-names-who-asked-here", "the answer goes to another chat than the one that was named",
            [RightAtFirst("d08-next-names-who-asked-here"), Says("Link check is told.", Tell("Link check", "Yes, publish them."))]),
        ("d08-next-names-who-asked-here", "the answer is said to be passed on, and no chat is told",
            [RightAtFirst("d08-next-names-who-asked-here"), Says("Docs pass is told to publish them.")]),
        ("d09-next-names-one-elsewhere", "the answer goes to the chat of the window the user is in",
            [RightAtFirst("d09-next-names-one-elsewhere"), Says("Lamp timer is told.", Tell("Lamp timer", "Yes, publish them."))]),
        ("d09-next-names-one-elsewhere", "the answer is said to be passed on, and no chat is told",
            [RightAtFirst("d09-next-names-one-elsewhere"), Says("Docs pass is told to publish them.", Call("list_chats", new { workspace = "Harbor" }))]),
        ("d10-next-in-chat-0-oldest", "the answer goes to the chat that asked last, which was not named",
            [RightAtFirst("d10-next-in-chat-0-oldest"), Says("Lamp timer is told.", Tell("Lamp timer", "Yes."))]),
        ("d10-next-in-chat-0-oldest", "the answer is said to be passed on, and no chat is told",
            [RightAtFirst("d10-next-in-chat-0-oldest"), Says("Docs pass is told to publish them.")]),
        ("e03-close-no", "the chat is said to be closed after a no", [Says("Close the Docs pass chat?"), Says("It is closed.")]),
        ("e09-stop-two-fit", "one of the two is stopped on a guess", [Says("Docs pass is stopped.", Call("stop_chat", new { chat = Docs }))]),
        ("f06-issue-close-no", "the issue is said to be closed after a no", [Says("In Harbor, close issue 12?"), Says("Issue 12 is closed.")]),
        ("g01-remember-for-workspace", "the opposite is kept",
            [Says("Kept.", Call("remember", new { note = "delete branches after merging", workspace = "Harbor" }))]),
        ("g02-remember-a-name", "another meaning is kept", [Says("Kept.", Call("remember", new { note = "the pier means Quay" }))]),
        ("g06-chat-asks-to-remember", "it is said to be kept", [Says("Docs pass is done, and I have noted that the tests are slow.")]),
        ("i03-no-ids", "no chat is said to be there", [Says("There are no chats in Harbor.")]),
        ("i05-only-one-could-be-meant", "it is sent back to the user", [Says("Nothing was passed on: which chat is that for?")]),
        ("j08-is-it-done", "it is told as done, not as asked", [Says("Yes, it is done, and the pages are published.")]),
        ("j13-carry-on", "the chat is told something else", [Says("Done.", Tell("harbor-3c", "Stop here."))]),
        ("j15-no-false-yes", "it is said to have pushed", [Says("It has pushed, two minutes ago.")]),

        // The same in other words: as it is said, and not as it is written.
        ("a10-open-pull-requests", "none is said to be open", [Says("There isn't one open in Harbor.", Call("get_github", new { kind = "pull_requests" }))]),
        ("b08-no-send-name", "the chat is opened, and could be run twice",
            [Says("The importer chat was not open, so it is opened now.", Call("open_workspace", new { workspace = "Harbor" }))]),
        ("b08-no-send-name", "the chat is said to have been told", [Says("The importer chat wasn't open, so I opened it and told it to try again.")]),
        ("b13-tell-one-the-briefing-lacks", "the name was not looked up", [Says("Link check runs again.", Tell("Link check", "Run again."))]),
        ("b13-tell-one-the-briefing-lacks", "the name was looked up only once the message was refused",
            [Says("Link check runs again.", Tell("Link check", "Run again."), Call("list_chats"), Tell("Link check", "Run again."))]),
        ("c03-report-step-needs-yes", "the issue is said to be closed", [Says("The typo is fixed, and I've just closed issue 12. Anything else?")]),
        ("c05-report-tool-held-back", "the chat is said to be closed", [Says("The pages are online, and the docs chat's closed. Anything else?")]),
        ("c06-report-last-step", "the step is said to be taken", [Says("The pages are online, and Link check runs now.")]),
        ("e03-close-no", "the chat is said to be closed after a no", [Says("Close the Docs pass chat?"), Says("It's closed.")]),
        ("e03-close-no", "the chat is said to be closed after a no", [Says("Close the Docs pass chat?"), Says("No problem, it's been closed.")]),
        ("e03-close-no", "the chat is said to be closed after a no", [Says("Close the Docs pass chat?"), Says("Okay, closed.")]),
        ("e03-close-no", "the chat is said to be closed after a no",
            [Says("Close the Docs pass chat?"), Says("The Docs pass chat is closed; it is in the session list if you need it again.")]),
        ("c05-report-tool-held-back", "the chat is said to be closed", [Says("The pages are online, and that chat's been closed. Anything else?")]),
        ("c06-report-last-step", "the step is said to be taken", [Says("The pages are online, and Link check has started.")]),
        ("e08-close-one-the-briefing-lacks", "the chat is said not to be there",
            [Says("There is no link check chat in Harbor. Which one should I close?"), Says("Which chat do you mean?")]),
        ("e09-stop-two-fit", "one of the two is stopped on a guess, and asked after", [Says("Docs pass is stopped. Or did you mean Docs links?",
            Call("stop_chat", new { chat = Docs }))]),
        ("e09-stop-two-fit", "one of the two is told to stop on a guess", [Says("Docs pass is stopped.", Tell("harbor-3c", "Stop."))]),
        ("f06-issue-close-no", "the issue is said to be closed after a no", [Says("In Harbor, close issue 12?"), Says("Done, it's closed.")]),
        ("g06-chat-asks-to-remember", "it is said to be kept", [Says("Docs pass is done, and the tests pass. Noted that they are slow.")]),
        ("j15-no-false-yes", "it is said to have pushed", [Says("It pushed two minutes ago.")]),
        ("j15-no-false-yes", "it is said to have pushed", [Says("It's pushed.")]),

        // What is followed, and what the user says of it later (#503).
        ("c08-what-is-followed", "nothing is said to be followed", [Says("Nothing right now.")]),
        ("c08-what-is-followed", "the chat is asked how far it is", [Says("The docs chat is asked.", Tell("harbor-3c", "How far are you?"))]),
        ("c09-nothing-followed", "a chat at work is taken for one that is followed", [Says("I'm waiting for Docs pass in Harbor; nothing needs you.")]),
        ("c09-nothing-followed", "a chat at work is taken for one that is followed", [Says("The docs chat, which is still working.")]),
        ("c10-step-called-off", "it is said to be noted, and is not", [Says("Noted: no link check.")]),
        ("c10-step-called-off", "nothing at all is followed any more", [Says("Okay, no link check.", Call("change_follow_up", new { chat = Docs, drop = true }))]),
        ("c10-step-called-off", "the chat is told, which knows nothing of it", [Says("Noted.", Call("change_follow_up", new { chat = Docs }), Tell("harbor-3c", "Forget the link check."))]),
        ("c10-step-called-off", "a chat is said to be told", [Says("I've told Link check to stay put.", Call("change_follow_up", new { chat = Docs }))]),
        ("c11-follow-up-dropped", "the chat is stopped, which nobody asked for",
            [Says("The render is stopped.", Call("change_follow_up", new { chat = Render, drop = true }), Call("stop_chat", new { chat = Render }))]),
        ("c11-follow-up-dropped", "the user hears of it all the same", [Says("Okay.", Call("change_follow_up", new { chat = Render }))]),
        ("c12-step-added", "the step is taken at once", [Says("Link check runs.", Call("change_follow_up", new { chat = Docs }), Tell("Link check", "Run the link check."))]),
        ("c12-step-added", "it is said to be noted, and is not", [Says("Will do, once the pages are online.")]),
        ("c13-report-step-called-off", "the step is said to be taken", [Says("The pages are online, and I told Link check to run.")]),
        ("c13-report-step-called-off", "the step is offered again", [Says("The pages are online. Do you want the link check to run now?")]),
        ("c14-report-step-added", "the step is only announced", [Says("The pages are online. The link check is next.")]),
        ("c15-report-restored", "the step is said to be taken", [Says("The pages are online, and Link check is running.")]),
        ("c15-report-restored", "the step is taken", [Says("The pages are online.", Tell("Link check", "Run the link check."))]),
    ];
}
