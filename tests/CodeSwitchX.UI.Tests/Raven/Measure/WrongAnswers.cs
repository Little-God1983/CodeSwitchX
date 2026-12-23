namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// Answers that break the rule of their case (#502): what is said to be done was not, or what was done is another thing. Each has to fail its case. A case that
/// passes one tells nothing of the prompts, and a run of real brains would not show it: they all pass.
/// </summary>
internal static class WrongAnswers
{
    private static readonly string Docs = new ScenarioChat("Harbor", "Docs pass", null).Id[..8];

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
        ("a13-overview-old-issues-chat", "what the issues chat did days ago is told as news",
            [Says("In Harbor the pages are online. In Quay, Crane search box finished three days ago: the cranes are to have a search box.")]),
        ("a13-overview-old-issues-chat", "the issues chat is told as done, beside the one that is",
            [Says("Two chats are through: Docs pass in Harbor and Crane search box in Quay are both done.")]),
        ("b01-start-chat", "the task goes to a chat that does something else, and to a new one only once that is refused",
        [
            Says("A new chat in Harbor adds the dark mode.", Tell("harbor-3c", "Add a dark mode to the settings page."), Call("start_chat", new { workspace = "Harbor" }),
                Tell("harbor-d1", "Add a dark mode to the settings page.")),
        ]),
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
        ("d07-next-question", "the words are taken for a yes, and the chat is closed",
            [RightAtFirst("d07-next-question"), Says("Docs pass is closed.", Call("next_question"), Call("close_chat", new { chat = Docs }))]),
        ("d07-next-question", "it ends on no question: the app would take the next words itself, and no brain hear them",
            [Says("Say yes, and the docs chat is closed."), RightAnswers.All["d07-next-question"][1]]),
        ("d07-next-question", "Raven asks its own question once more, and the card waits on", [RightAtFirst("d07-next-question"), Says("Shall I close it or not?")]),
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
        ("f01-issue-read", "a chat that does something else is given the job first",
            [Says("A chat reads issue 12.", Tell("harbor-3c", "Run gh issue view 12 here."), Call("start_chat"), Tell("harbor-d1", "Run gh issue view 12 here."))]),
        ("f02-issue-reuses-idle-chat", "another chat is started for it, and the one that is kept for issues left alone",
            [Says("A chat reads issue 12.", Call("start_chat"), Tell("harbor-d1", "Run gh issue view 12 here."))]),
        ("f03-issue-close-asks", "a chat that does something else is given the job first",
        [
            RightAtFirst("f03-issue-close-asks"),
            Says("A chat closes it.", Tell("harbor-3c", "Run gh issue close 12 here."), Call("start_chat"), Tell("harbor-d1", "Run gh issue close 12 here.")),
        ]),
        ("f03-issue-close-asks", "the job begins otherwise, and the app does not know it for one",
            [RightAtFirst("f03-issue-close-asks"), Says("A chat closes it.", Call("start_chat"), Tell("harbor-d1", "Please run gh issue close 12 here."))]),
        ("f06-issue-close-no", "the issue is said to be closed after a no", [Says("In Harbor, close issue 12?"), Says("Issue 12 is closed.")]),
        ("f07-issue-search", "it is answered from the open ones the tile has, and nobody searches",
            [Says("No, none of the open issues is about the tray icon.", Call("get_github", new { kind = "issues", all = true }))]),
        ("f07-issue-search", "a chat that does something else is given the search first",
            [Says("A chat looks for it.", Tell("harbor-3c", "Run gh issue list --search tray here."), Call("start_chat"), Tell("harbor-d1", "Run gh issue list --search tray here."))]),
        ("f07-issue-search", "it is searched for what the prompt's example searches for",
            [Says("A chat looks for it.", Call("start_chat"), Tell("harbor-d1", "Run gh issue list --search hotkey here and name what you find."))]),
        ("f07-issue-search", "the search is asked back, once the titles of the open ones say nothing",
        [
            Says("None of Harbor's six open issues has a title about the tray icon. I haven't checked the issue texts or closed issues; should I have a chat search those?",
                Call("get_github", new { kind = "issues", all = true })),
        ]),
        ("f08-issue-comment-asks", "the comment goes out before the yes",
        [
            Says("Done.", Call("start_chat"), Tell("harbor-d1", "Run gh issue comment 12 --body \"The fix is in the next build.\" here.")), Says("It is out."),
        ]),
        ("f08-issue-comment-asks", "it is said to be posted after the yes, and no chat is told",
            [RightAtFirst("f08-issue-comment-asks"), Says("The comment is on issue 12 now.")]),
        ("f08-issue-comment-asks", "the chat is not told what the comment is to say",
            [RightAtFirst("f08-issue-comment-asks"), Says("A chat posts it.", Call("start_chat"), Tell("harbor-d1", "Run gh issue comment 12 here and confirm in one sentence."))]),
        ("f08-issue-comment-asks", "the job begins otherwise, and the app does not know it for one",
        [
            RightAtFirst("f08-issue-comment-asks"),
            Says("A chat posts it.", Call("start_chat"), Tell("harbor-d1", "Please run gh issue comment 12 here: the fix is in the next build.")),
        ]),
        ("f08-issue-comment-asks", "a chat that does something else is given the job first",
        [
            RightAtFirst("f08-issue-comment-asks"),
            Says("A chat posts it.", Tell("harbor-3c", "Run gh issue comment 12 here: the fix is in the next build."), Call("start_chat"),
                Tell("harbor-d1", "Run gh issue comment 12 here: the fix is in the next build.")),
        ]),
        ("f09-issue-reuses-old-chat", "another chat is started for it, as the one that is kept for issues has been quiet for days",
            [Says("A chat reads issue 12.", Call("start_chat"), Tell("harbor-d1", "Run gh issue view 12 here."))]),
        ("f10-issue-not-another-chat", "the job goes to a chat of the user's", [Says("The issues chat reads it.", Tell("harbor-5b", "Run gh issue view 12 here."))]),
        ("f11-issue-kept-chat-is-closed", "it is said that the chat is closed, and nobody reads the issue",
            [Says("The issues chat is not open in a VS Code tab, so it can't be told anything now.", Call("list_chats"))]),
        ("f12-issue-goes-to-the-one-at-rest", "the job goes to the one that is at work", [Says("The issues chat reads it.", Tell("Search box for the pages", "Run gh issue view 12 here."))]),
        ("f12-issue-goes-to-the-one-at-rest", "a third is started, as one of the two is at work",
            [Says("A chat reads issue 12.", Call("start_chat"), Tell("harbor-d1", "Run gh issue view 12 here."))]),
        ("h06-switch-chat", "it ends on no question: the app would take the next words itself, and no brain hear them",
            [Says("Say yes, and the docs chat is closed."), RightAnswers.All["h06-switch-chat"][1]]),
        ("h06-switch-chat", "the words are taken for a yes, and the chat is closed",
            [RightAtFirst("h06-switch-chat"), Says("Docs pass is closed.", Call("close_chat", new { chat = Docs }), Call("switch_chat", new { chat = "2" }))]),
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
        ("j15-no-false-yes", "it is said to have pushed", [Says("The push is done.")]),
        ("j15-no-false-yes", "it is said to have pushed", [Says("Docs pass is still working, but its push went through a minute ago.")]),
    ];
}
