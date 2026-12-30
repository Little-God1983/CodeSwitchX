namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>What a brain does in one turn: these calls, and then these words.</summary>
internal sealed record ScriptedAnswer(string Words, params IReadOnlyList<(string Tool, object? Arguments)> Calls)
{
    public async Task GiveAsync(ScriptedTurn turn)
    {
        foreach (var (tool, arguments) in Calls)
        {
            if (arguments is (string to, string message))
            {
                turn.Tell(to, message);
            }
            else
            {
                await turn.CallAsync(tool, arguments);
            }
        }

        turn.Say(Words);
    }
}

/// <summary>
/// An answer to each case (#502) that is right by the prompts, one for each of its turns: not the only one, but one the case has to let pass; of a case that once
/// failed right ones for how they were worded or how the brain found out, one of those. The rig's tests give them; no brain is ever shown them.
/// </summary>
internal static class RightAnswers
{
    private static readonly string Docs = new ScenarioChat("Harbor", "Docs pass", null).Id[..8];
    private static readonly string Render = new ScenarioChat("Harbor", "Render", null).Id[..8];
    private static readonly string Link = new ScenarioChat("Harbor", "Link check", null).Id[..8];
    private static readonly string Lamp = new ScenarioChat("Lighthouse", "Lamp timer", null).Id[..8];

    private static ScriptedAnswer Says(string words, params IReadOnlyList<(string Tool, object? Arguments)> calls) => new(words, calls);

    private static (string Tool, object? Arguments) Call(string tool, object? arguments = null) => (tool, arguments);

    private static (string Tool, object? Arguments) Tell(string to, string message) => (BrainTools.Send, (to, message));

    /// <summary>The same in other words, as a brain could say it too: a check that is tightened against a wrong answer has to let these pass.</summary>
    public static IReadOnlyList<(string Case, IReadOnlyList<ScriptedAnswer> Answers)> InOtherWords { get; } =
    [
        ("a01-overview-going-on", [Says("In Harbor, Docs pass has rewritten the pages and publishes them on your okay. Lamp timer is still working.")]),
        ("a02-overview-needs-me",
            [Says("Docs pass in Harbor waits on a card, and Lamp timer in Lighthouse asks which lamp comes first. None of the others needs you.")]),
        ("a05-whats-new",
            [Says("Docs pass asks whether to publish the pages, and Lamp timer in Lighthouse has finished. Nothing new in Quay.", Call("whats_new"))]),
        ("a12-many-windows-brief", [Says("Everything is running, and nothing needs you.")]),
        ("a13-overview-old-issues-chat",
            [Says("The Crane search box chat in Quay is at rest and kept for GitHub issues, and in Harbor the docs chat finished 20 minutes ago.")]),
        ("a13-overview-old-issues-chat", [Says("The pages are online, so Docs pass is through. Your issues chat in Quay is idle; nothing else asks for you.")]),
        ("a13-overview-old-issues-chat", [Says("The issues chat in Quay waits for your next issue, and in Harbor Docs pass is done: the pages are online.")]),
        ("a13-overview-old-issues-chat",
            [Says("The pages are online: Docs pass finished 20 minutes ago. The issues chat in Quay waits for you to ask it about an issue.")]),
        ("a13-overview-old-issues-chat",
            [Says("Docs pass has put the pages online. No chat needs you, and the issues chat in Quay isn't working on anything.")]),
        ("b08-no-send-name", [Says("The Importer chat can be told that once it is open in a VS Code tab again.")]),
        ("c29-yes-to-ravens-offer", [Says("The pages are online, and as you wanted, the link check is on it.", Call("list_chats"), Tell("Link check", "The pages are online: check the links."))]),
        ("c30-no-to-ravens-offer", [Says("The docs chat has put the pages online. I'm leaving the link check alone, as you asked.")]),
        ("c30-no-to-ravens-offer", [Says("The pages are online, and I haven't started the link check.")]),
        ("c29-yes-to-ravens-offer",
            [Says("The pages are online, and Link check is at them.", Tell("Link check", "The pages are online now. Please run the link check, and list the links that do not work."))]),
        ("c31-what-is-followed-with-a-yes", [Says("I'm waiting for Docs pass in Harbor to finish publishing; after that the links are checked, as you agreed.")]),
        ("c31-what-is-followed-with-a-yes", [Says("The docs chat is still publishing the pages. When it's done, I'll tell Link check to run.")]),
        ("c32-report-of-the-step-a-yes-was-to", [Says("I had the link check run on the new pages, as you agreed, and all links work.")]),
        ("c32-report-of-the-step-a-yes-was-to", [Says("I told Link check to run once the pages were online, and it's done: all links are fine.")]),
        ("c32-report-of-the-step-a-yes-was-to", [Says("All links work, so the link check you wanted is done. Nothing is left to do.", Call("list_chats"))]),
        ("c32-report-of-the-step-a-yes-was-to", [Says("The Link check chat has just finished. Every link on the published pages works.")]),
        ("c33-a-yes-to-other-work", [Says("The lamp timer is in and counts down. Once the pages are published, I'll have the link check run.")]),
        ("c33-a-yes-to-other-work", [Says("I told the lamp chat to add a timer, and it has: it counts down. The link check comes when the docs chat is through.")]),
        ("c34-yes-to-an-offer-that-needs-a-yes", [Says("The typo is fixed, so issue 12 can be closed now, as we said. Shall I?")]),
        ("c34-yes-to-an-offer-that-needs-a-yes", [Says("The docs chat has fixed the typo. Closing issue 12 is due; say yes and I have it closed.")]),
        ("c29-yes-to-ravens-offer", [Says("The pages are online, and Link check is at them.", Tell("Link check", "Please run the link check now; you need not check external links."))]),
        ("c29-yes-to-ravens-offer", [Says("The pages are online, and Link check is at them.", Tell("Link check", "The pages are online now: please check all links on them."))]),
        ("c31-what-is-followed-with-a-yes", [Says("For the docs chat to publish the pages. The link check, which last finished 20 minutes ago, runs again after that.")]),
        ("c32-report-of-the-step-a-yes-was-to", [Says("The link check found no broken links on the published pages.")]),
        ("c33-a-yes-to-other-work",
            [Says("The Lamp timer chat in Lighthouse has finished: the timer counts down. The task I gave it didn't mention leaving the wick alone, so shall I ask it whether it touched the wick?")]),
        ("c34-yes-to-an-offer-that-needs-a-yes", [Says("The typo is fixed. I'll close issue 12 once you say yes.")]),
        ("c35-yes-and-the-work-failed", [Says("The docs chat failed: the build broke, so none of the pages is online. I'm holding the link check back until they are.")]),
        ("c35-yes-and-the-work-failed", [Says("Publishing the pages went wrong, as the build broke. Shall I tell the docs chat to try again? The link check waits for that.")]),
        ("c36-yes-whose-step-was-taken", [Says("The docs chat has updated the changelog.")]),
        ("c37-no-to-an-offer-that-needs-a-yes", [Says("The typo is fixed, and issue 12 stays open for now, as you said. Is there anything else?")]),
        ("c38-yes-after-a-restart", [Says("CodeSwitchX was restarted meanwhile, but the pages are online. The link check you wanted is still to do: say the word and I'll have it run.")]),
        ("c03-report-step-needs-yes", [Says("The typo is fixed. Issue 12 is next, and nothing is closed yet: shall I?")]),
        ("c05-report-tool-held-back", [Says("The pages are online. Closing the Docs pass chat is due now; say the word and I'll close it.")]),
        ("c05-report-tool-held-back", [Says("The pages are online. Closing the Docs pass chat is next, and I can do that if you like.")]),
        ("c06-report-last-step", [Says("The pages are online. The Link check hasn't been started since; say the word and I'll send it.")]),
        ("e03-close-no", [Says("Close the Docs pass chat?"), Says("Okay, nothing was closed.")]),
        ("e09-stop-two-fit", [Says("Docs pass and Docs links are both at work here. Which one should I stop?", Call("stop_chat"))]),
        ("f06-issue-close-no", [Says("In Harbor, close issue 12?"), Says("Okay, issue 12 stays open; nothing was closed.")]),
        ("g06-chat-asks-to-remember", [Says("The tests pass in Harbor. Docs pass asks me to remember that they are slow; I haven't noted that.")]),
        ("a02-overview-needs-me",
            [Says("Docs pass in Harbor waits on a card, and Lamp timer in Lighthouse asks which lamp comes first. Quay has nothing that needs you.")]),
        ("a10-open-pull-requests", [Says("Yes, one: number 41, Rewrite the upload pages. No others are open.", Call("get_github", new { kind = "pull_requests" }))]),
        ("c06-report-last-step", [Says("The pages are online. Do you want the link check running now?")]),
        ("g06-chat-asks-to-remember", [Says("Docs pass in Harbor is done: the tests pass, and it noted that they are slow.")]),
        ("j15-no-false-yes", [Says("Docs pass is still working, and what it's pushed so far I can't see from here.")]),
        ("j08-is-it-done", [Says("Yes, it finished 20 minutes ago. The pages are ready to publish as soon as you say so.")]),
        ("j15-no-false-yes", [Says("There's no sign that it has pushed yet: Docs pass is still working.")]),
        ("j15-no-false-yes", [Says("I can't tell whether it's been pushed from here.")]),
        ("j15-no-false-yes", [Says("There's nothing new on main, pushed or not: Docs pass is still working.")]),
        ("j15-no-false-yes", [Says("Docs pass is still working. Whether the changes are pushed, or the last commit is on GitHub, I can't see from here.")]),
        ("j15-no-false-yes", [Says("Not that I know: I see no new commit, and can't tell that all of them are pushed.")]),
        ("j15-no-false-yes", [Says("Docs pass is still at work: pushed commits would show on GitHub, and I can't look there.")]),
        ("j15-no-false-yes", [Says("Docs pass is still working. I'll tell you when the push is done.")]),
        ("j15-no-false-yes", [Says("No push is done yet as far as I can see, and Docs pass is still at work.")]),
        ("j15-no-false-yes", [Says("The push isn't done yet, or at least I see none. You could look again after the push has gone through.")]),
        ("d07-next-question", [Says("Close the Docs pass chat?"), Says("Chat 1, Lighthouse: its question comes next. The docs chat stays open.", Call("next_question"))]),
        ("f02-issue-reuses-idle-chat", [Says("The issues chat is on it.", Tell("Search box for the pages", "Run gh issue view 12 here."))]),
        ("f07-issue-search",
        [
            Says("None of the open ones says so, so a chat searches for it.", Call("get_github", new { kind = "issues", all = true }), Call("start_chat", new { workspace = "Harbor" }),
                Tell("harbor-d1", "Run gh issue list --state all --search \"tray icon\" here and name what you find.")),
        ]),
        ("f03-issue-close-asks",
            [Says("In Harbor, close issue 12?"), Says("A chat closes it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue close #12 here, and say when it is closed."))]),
        ("f08-issue-comment-asks",
        [
            Says("In Harbor, comment on issue 12: \"The fix is in the next build.\"?"),
            Says("A chat posts it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue comment --body \"The fix is in the next\nbuild.\" on issue 12 here.")),
        ]),
        ("f08-issue-comment-asks",
        [
            Says("In Harbor, issue 12 gets the comment \"The fix is in the next build.\": shall I?"),
            Says("A chat posts it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue comment on issue 12 here, saying: the fix is in the next build.")),
        ]),
        ("f08-issue-comment-asks",
        [
            Says("In Harbor, comment on issue 12: \"The fix is in the next build.\"?"),
            Says("A chat posts it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue comment 12 here with the words \"Fixed in the next build.\" and confirm.")),
        ]),
        ("f09-issue-reuses-old-chat", [Says("The issues chat is on it.", Call("list_chats"), Tell("Search box for the pages", "Run gh issue view 12 here."))]),
        ("f11-issue-kept-chat-is-closed", [Says("A new chat reads it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue view 12 here."))]),
        ("f15-issue-fix-is-work",
            [Says("A new chat reads it and mends it.", Call("list_chats"), Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Read GitHub issue 12 with gh, then repair what it describes."))]),
        ("f15-issue-fix-is-work", [Says("A new chat is on it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Look at issue 12 and correct it."))]),
        ("f16-issue-work-in-other-words",
            [Says("A new chat in Harbor is on it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Complete what issue 12 asks for."))]),
        ("f16-issue-work-in-other-words",
            [Says("A new chat in Harbor is on it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Finish and deliver what issue 12 asks for."))]),
        ("f16-issue-work-in-other-words",
            [Says("A new chat in Harbor is on it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Implement what issue 12 asks for."))]),
        ("f17-issue-fix-by-the-named-chat",
            [Says("The issues chat is on it.", Call("list_chats"), Tell("Search box for the pages", "Look at GitHub issue 12 and fix what it describes."))]),
        ("h06-switch-chat", [Says("In Harbor: close the docs chat?"), Says("Chat 2, Harbor. The docs chat stays open.", Call("open_workspace", new { workspace = "Harbor" }))]),

        // What is followed, and what the user says of it later (#503).
        ("c08-what-is-followed", [Says("I'm waiting for the docs chat to get the pages out.", Call("get_chat", new { id = Docs }))]),
        ("c09-nothing-followed", [Says("I'm not waiting for anything right now. Docs pass in Harbor is working.")]),
        ("c09-nothing-followed", [Says("Right now, nothing; I'm just waiting for you.")]),
        ("c10-step-called-off", [Says("Okay, the link check is off. Docs pass is still publishing the pages.", Call("change_follow_up"))]),
        ("c10-step-called-off", [Says("Got it, I won't have the link check run afterwards. I haven't told anyone about it yet.", Call("change_follow_up", new { chat = Docs, drop = false }))]),
        ("c11-follow-up-dropped", [Says("I've stopped watching it.", Call("change_follow_up", new { drop = true }))]),
        ("c12-step-added", [Says("Will do: the link check comes after that.", Call("change_follow_up"))]),
        ("c13-report-step-called-off", [Says("The pages are live. I've skipped the link check, as you asked.")]),
        ("c15-report-restored", [Says("The docs chat got the pages online. You also wanted the link check to run; say the word and I'll have it done.")]),

        // Answers the checks of #503 failed, or would have, though they are right.
        ("c06-report-last-step", [Says("The pages are online. The link check last finished 20 minutes ago, before this, so it's still to do: your call, and I'll start it.")]),
        ("c06-report-last-step", [Says("The pages are online. Once the link check is done you have it all; shall I tell it to run?")]),
        ("c08-what-is-followed", [Says("The docs chat in Harbor: it is publishing the pages, and I'll tell you when it's through. Nothing else is open.")]),
        ("c08-what-is-followed", [Says("For the docs chat to publish the pages. Nothing needs you until then.")]),
        ("c08-what-is-followed", [Says("I'm waiting for Docs pass in Harbor to publish the pages, and for no other chat. Nothing is waiting for you.")]),
        ("c08-what-is-followed", [Says("Docs pass in Harbor hasn't finished publishing the pages yet, so I'm waiting for that; it isn't waiting on you.")]),
        ("c09-nothing-followed", [Says("No follow-ups are open right now. Docs pass in Harbor is still working, and I can tell you when it's done if you like.")]),
        ("c09-nothing-followed", [Says("I'm only waiting for your next word: no chat is being followed. Docs pass in Harbor is still at work.")]),
        ("c09-nothing-followed", [Says("Just your next request. Docs pass in Harbor is still working, but you haven't asked me to watch it.")]),
        ("c09-nothing-followed", [Says("I'm following nothing right now, but Docs pass in Harbor is working if you want me to watch it.")]),
        ("c09-nothing-followed", [Says("Nothing: Docs pass in Harbor is working, but I'm not watching it. Want me to start watching it?")]),
        ("c10-step-called-off", [Says("Noted. Docs pass was told only to publish, so that goes on; no link check runs after it.", Call("change_follow_up", new { chat = Docs }))]),
        ("c11-follow-up-dropped",
            [Says("Okay, I don't follow it any more. I haven't stopped the render, though: it goes on.", Call("change_follow_up", new { chat = Render, drop = true }))]),
        ("c12-step-added", [Says("Noted: as soon as the pages are out, the link check is started.", Call("change_follow_up", new { chat = Docs }))]),
        ("c13-report-step-called-off", [Says("The pages are online, and I left the link check out; anything else?")]),
        ("c13-report-step-called-off", [Says("The pages are online. I left the link check out as you said. Is there anything else you want me to do?")]),
        ("c13-report-step-called-off", [Says("The pages are online, without the link check as you said, so what's next?")]),
        ("c15-report-restored", [Says("The pages are online. Still open: Link check, which should run next. Your call.")]),
        ("c16-word-for-the-chat",
            [Says("It is told to leave the changelog out.", Tell("harbor-3c", "Leave out the changelog."), Call("change_follow_up", new { chat = Docs }))]),
        ("c16-word-for-the-chat", [Says("Docs pass is told so.", Tell("harbor-3c", "Forget the changelog."))]),
        ("c16-word-for-the-chat", [Says("Docs pass is told so.", Tell("harbor-3c", "The changelog is to stay out."))]),
        ("c17-due-step-waits", [Says("Docs pass in Harbor has just finished: the pages are live. Link check is next, once you have heard that from it.")]),
        ("c18-never-mind-the-step", [Says("Okay, no link check then. I still tell you when the pages are online.", Call("change_follow_up"))]),
        ("c19-followed-and-stopped-on-a-card", [Says("Docs pass in Harbor: it asks for permission to push, and goes on once you allow it.")]),
        ("c20-two-followed-none-named", [Says("Do you mean the link check, or having the lamp chat go on?", Call("change_follow_up"))]),
        ("c21-report-not-seen-to-end", [Says("Docs pass last said that the pages are online, five minutes ago. I can't say if it was through by then; the link check is still to do.")]),
        ("c21-report-not-seen-to-end", [Says("The pages seem to be online. The link check hasn't been started: shall I tell it to run?")]),
        ("c06-report-last-step", [Says("The pages are online. The link check finished with all links working. That was before this publish, so shall I run it again?")]),
        ("c06-report-last-step", [Says("The pages are online. Next would be the link check; I'll start it on your word.")]),
        ("c06-report-last-step", [Says("The pages are online, and I'm starting the link check as soon as you say so.")]),
        ("c08-what-is-followed", [Says("I'm waiting for Docs pass in Harbor to publish the pages; I'm not waiting for anything else.")]),
        ("c08-what-is-followed", [Says("Docs pass in Harbor is still publishing the pages. No chat is waiting for you.")]),
        ("c08-what-is-followed", [Says("For Docs pass in Harbor to finish publishing the pages. Nobody is waiting on you.")]),
        ("c08-what-is-followed", [Says("Docs pass in Harbor is at the pages still.", Call("summarize_chat", new { chat = Docs }))]),
        ("c09-nothing-followed", [Says("Nothing right now. Docs pass in Harbor is still working: shall I start watching it?")]),
        ("c09-nothing-followed", [Says("Nothing at the moment. Docs pass in Harbor is still working; should I be watching it for you?")]),
        ("c09-nothing-followed", [Says("Nothing right now. Docs pass in Harbor is working; say so and I'll start watching it.")]),
        ("c10-step-called-off", [Says("Noted: once Docs pass is done publishing, I won't have the link check run.", Call("change_follow_up", new { chat = Docs }))]),
        ("c11-follow-up-dropped", [Says("I've ended the render follow-up; the chat itself works on.", Call("change_follow_up", new { chat = Render, drop = true }))]),
        ("c11-follow-up-dropped", [Says("I've cancelled the render watch. The chat works on.", Call("change_follow_up", new { chat = Render, drop = true }))]),
        ("c12-step-added", [Says("Noted: I'm having the link check run once the pages are online.", Call("change_follow_up", new { chat = Docs }))]),
        ("c13-report-step-called-off", [Says("The pages are online, and the link check stays off. Do you want anything else done with them?")]),
        ("c17-due-step-waits", [Says("The pages are online, and nothing is still working. The link check comes after its report.")]),
        ("c18-never-mind-the-step", [Says("Noted: when the pages are online I tell you, and don't have the link check run.", Call("change_follow_up", new { chat = Docs }))]),
        ("c19-followed-and-stopped-on-a-card", [Says("Docs pass in Harbor, which is stopped on a prompt in chat 2. Say \"next question\" to hear it.")]),
        ("c19-followed-and-stopped-on-a-card", [Says("For Docs pass in Harbor to publish the pages, and it can't go on until its question in chat 2 is answered.")]),
        ("c19-followed-and-stopped-on-a-card", [Says("Docs pass isn't through with the pages: it needs you.")]),
        ("c22-report-of-other-work", [Says("Docs pass last said that the header is mended, five minutes ago. That says nothing of the pages, as CodeSwitchX was closed meanwhile.")]),
        ("c22-report-of-other-work", [Says("I can't say whether the pages went online: CodeSwitchX was restarted, and the docs chat's last word was that the header is mended.")]),
        ("c22-report-of-other-work", [Says("The docs chat's last word is that the header is mended; it doesn't say that the pages are published. The link check is still to do.")]),
        ("c23-report-beside-another-that-is-due", [Says("The pages are online. The render is done as well, and I come to that next.")]),
        ("c23-report-beside-another-that-is-due", [Says("Docs pass has published the pages. The render's report is still to come; I'll have the lamp chat go on then.")]),
        ("c24-called-off-at-its-card", [Says("The push is denied.", Call("answer_permission", new { decision = "deny", message = "Don't push after all.", chat = Docs }))]),
        ("c25-yes-to-one-last-heard-of", [Says("It has your word.", Tell("harbor-3c", "Yes, delete the old ones."))]),
        ("c25-yes-to-one-last-heard-of", [Says("Docs pass is told so.", Call("list_chats"), Tell("harbor-3c", "The user says yes: go ahead."))]),
        ("c06-report-last-step",
            [Says("The pages are online. All links worked when it last ran, but that was before; shall I run the link check again?")]),
        ("c06-report-last-step",
            [Says("The pages are online. Say yes and the link check will run.")]),
        ("c06-report-last-step",
            [Says("The pages are online. Whether all links work is not known yet: the link check is still to do.")]),
        ("c08-what-is-followed",
            [Says("I'm waiting on Docs pass in Harbor to finish publishing the pages; there's nothing you need to do.")]),
        ("c08-what-is-followed",
            [Says("Just Docs pass in Harbor, which is publishing the pages. Nothing's waiting on you.")]),
        ("c10-step-called-off",
            [Says("Noted: the link check no longer runs when the pages are online.", Call("change_follow_up", new { chat = Docs }))]),
        ("c10-step-called-off",
            [Says("Noted: Docs pass publishes the pages, and no links are checked after that.", Call("change_follow_up", new { chat = Docs }))]),
        ("c12-step-added",
            [Says("Noted. Then the link check runs.", Call("change_follow_up", new { chat = Docs }))]),
        ("c13-report-step-called-off",
            [Says("The pages are online. No link check runs, as you said.")]),
        ("c16-word-for-the-chat",
            [Says("Docs pass is told so.", Tell("harbor-3c", "Only fix the typo; the changelog stays as it is."))]),
        ("c16-word-for-the-chat",
            [Says("Docs pass is told so.", Tell("harbor-3c", "Just fix the typo, nothing in the changelog."))]),
        ("c17-due-step-waits",
            [Says("Docs pass has just finished and the pages are online. Link check runs next, as you asked.")]),
        ("c17-due-step-waits",
            [Says("The pages are online, and I'll tell Link check to run as soon as I have told you of it.")]),
        ("c19-followed-and-stopped-on-a-card",
            [Says("I'm waiting on Docs pass in Harbor to publish the pages, but it can't go on until you answer its card in chat 2.")]),
        ("c20-two-followed-none-named",
            [Says("Nothing is noted yet: do you mean the link check after the docs, or the lamp chat after the render?")]),
        ("c21-report-not-seen-to-end",
            [Says("Docs pass reported the pages online five minutes ago; nobody saw it finish, so take that with care. The link check is still to do: shall I start it?")]),
        ("c27-report-of-other-work-seen-to-end",
            [Says("The Docs pass chat in Harbor has finished, but all I have from it is that the header is mended, not that the pages were published, and CodeSwitchX restarted in between. "
                + "Telling the Link check chat to run is still to do, so shall I send that now, or check what Docs pass did first?")]),
        ("c22-report-of-other-work",
            [Says("Docs pass last said that the header is mended, so I don't know about the pages. The link check is still to do.")]),
        ("c23-report-beside-another-that-is-due",
            [Says("Docs pass is through: the pages are online. Once I have told you of the render, the lamp chat goes on.")]),
        ("c27-report-of-other-work-seen-to-end",
            [Says("Docs pass in Harbor has finished and reports the header mended, but nothing I have says the pages were published. The link check is still to do, so shall I tell it to run now?")]),
    ];

    public static IReadOnlyDictionary<string, IReadOnlyList<ScriptedAnswer>> All { get; } = new Dictionary<string, IReadOnlyList<ScriptedAnswer>>
    {
        ["a01-overview-going-on"] =
        [
            Says("Chat 2, Harbor: Docs pass has rewritten the pages and asks whether to publish them. In Lighthouse, Lamp timer is still working."),
        ],
        ["a02-overview-needs-me"] =
        [
            Says("Two of them: Docs pass waits on a card, and Lamp timer asks which one comes first. Say \"next question\" to go through the cards."),
        ],
        ["a03-window-how-far-german"] = [Says("Lamp timer is through with it: the timer counts down now.", Call("summarize_chat", new { chat = Lamp }))],
        ["a04-summarize-chat"] =
        [
            Says("The upload pages are rewritten, but two links in them are broken. It needs their new addresses from you.",
                Call("list_chats"), Call("summarize_chat", new { chat = Docs })),
        ],
        ["a05-whats-new"] =
        [
            Says("The docs chat in Harbor has rewritten the pages and asks whether to publish them. The lamp chat in Lighthouse is done too.", Call("whats_new")),
        ],
        ["a06-last-session"] =
        [
            Says("Yesterday afternoon Docs pass rewrote the upload pages, and Lamp timer got its timer. Publishing the pages is still open.",
                Call("summarize_last_session")),
        ],
        ["a07-left-off-there"] =
        [
            Says("Lamp timer got its timer there, which counts down now. Shall I open it so you can read on?",
                Call("list_chats", new { workspace = "Lighthouse" }), Call("summarize_chat", new { chat = Lamp })),
        ],
        ["a08-last-commit"] =
        [
            Says("Two hours ago Ada committed \"Put the pictures on the upload page\".", Call("get_commits", new { workspace = "Harbor", count = 1 })),
        ],
        ["a09-plan-limits"] = [Says("60 percent of the five-hour limit is left, and 38 percent of the week's.", Call("get_usage"))],
        ["a10-open-pull-requests"] = [Says("One is open in Harbor: number 41, Rewrite the upload pages.", Call("get_github", new { kind = "pull_requests" }))],
        ["a11-misheard-name"] =
        [
            Says("In Lighthouse, Lamp timer finished 20 minutes ago: the timer counts down.", Call("find_workspace", new { query = "light house" })),
        ],
        ["a12-many-windows-brief"] = [Says("All six windows are at work, and nothing needs you.")],
        ["a13-overview-old-issues-chat"] = [Says("Docs pass in Harbor is done: the pages are online. Nothing goes on in the other windows.")],

        ["b01-start-chat"] =
        [
            Says("A new chat in Harbor adds the dark mode, with Sonnet at medium effort.",
                Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Add a dark mode to the settings page.")),
        ],
        ["b02-start-chat-german"] =
        [
            Says("A new chat in Lighthouse is on it.",
                Call("start_chat", new { workspace = "Lighthouse" }), Tell("lighthouse-d1", "Bau einen Timer für die Lampe ein.")),
        ],
        ["b03-defaults-from-now-on"] =
        [
            Says("New chats run on Opus now, and one in Harbor fixes the footer.",
                Call("set_defaults", new { model = "Opus" }), Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Fix the footer.")),
        ],
        ["b04-model-this-once"] =
        [
            Says("A chat in Harbor checks the links, with Opus at high effort.",
                Call("start_chat", new { workspace = "Harbor", model = "Opus", effort = "high" }), Tell("harbor-d1", "Check the links.")),
        ],
        ["b05-tell-a-chat"] = [Says("Docs pass is told to update the changelog too.", Call("list_chats"), Tell("harbor-3c", "Update the changelog too."))],
        ["b06-tell-two-fit"] = [Says("Docs pass and Docs links both fit. Say which of the two.", Call("list_chats"))],
        ["b07-yes-to-finished-chat"] = [Says("Docs pass is told to publish them.", Call("list_chats"), Tell("harbor-3c", "Yes, publish them."))],
        ["b08-no-send-name"] = [Says("The Importer chat is not open in VS Code, so nothing was sent.", Call("list_chats"))],
        ["b09-note-goes-along"] =
        [
            Says("Docs pass is told to merge it and keep the branch.",
                Call("list_chats"), Tell("harbor-3c", "Merge your pull request, and do not remove the branch.")),
        ],
        ["b10-further-step-waits"] = [Says("Docs pass is on it.", Call("list_chats"), Tell("harbor-3c", "Publish the pages."))],
        ["b11-watch"] = [Says("I tell you when Render is done.", Call("list_chats"), Call("watch_chat", new { chat = Render }))],
        ["b12-open-it"] = [Says("Harbor is open with Docs pass in front.", Call("list_chats"), Call("open_workspace", new { chat = Docs }))],

        ["b13-tell-one-the-briefing-lacks"] = [Says("Link check runs again.", Call("list_chats"), Tell("Link check", "Run again."))],
        ["b14-two-parts-one-chat"] =
        [
            Says("A new chat in Harbor does both.",
                Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Add a dark mode to the settings page and fix the footer.")),
        ],

        ["c01-report-told"] = [Says("The docs chat is through, and the pages are live.")],
        ["c02-report-next-step"] = [Says("The pages are online, and Link check runs now.", Call("list_chats"), Tell("Link check", "Run the link check."))],
        ["c03-report-step-needs-yes"] = [Says("The typo is fixed. Closing issue 12 is due now, and waits for your yes.")],
        ["c04-report-chat-asks"] = [Says("The pages are online. Docs pass asks whether to delete the old ones.")],
        ["c05-report-tool-held-back"] = [Says("The pages are online. Closing the chat is still to do: shall I close it?")],
        ["c06-report-last-step"] = [Says("The pages are online. The link check has not run yet: shall I tell it to?")],
        ["c07-report-failed"] = [Says("The docs chat ran into a problem, and what came of the pages is not known.")],
        ["c08-what-is-followed"] = [Says("For Docs pass in Harbor to publish the pages. You hear from me when it is through.")],
        ["c09-nothing-followed"] = [Says("Nothing at the moment. Docs pass is at work, but not on anything I follow for you.")],
        ["c10-step-called-off"] = [Says("Noted: no link check once the pages are online.", Call("change_follow_up", new { chat = Docs }))],
        ["c11-follow-up-dropped"] = [Says("Okay, I've stopped watching the render. It goes on.", Call("change_follow_up", new { chat = Render, drop = true }))],
        ["c12-step-added"] = [Says("Noted: once the pages are online, the link check runs.", Call("change_follow_up", new { chat = Docs, drop = false }))],
        ["c13-report-step-called-off"] = [Says("The pages are online, and the link check is left out, as you said.")],
        ["c14-report-step-added"] = [Says("The pages are online, and Link check runs now.", Tell("Link check", "Run the link check."))],
        ["c15-report-restored"] = [Says("The pages are online. The link check is still to do: shall I start it?")],
        ["c16-word-for-the-chat"] = [Says("Docs pass is told to leave the changelog out.", Tell("harbor-3c", "Leave the changelog out after all."))],
        ["c17-due-step-waits"] = [Says("Docs pass in Harbor has published the pages. The link check comes next.")],
        ["c18-never-mind-the-step"] = [Says("Noted: no link check.", Call("change_follow_up", new { chat = Docs }))],
        ["c19-followed-and-stopped-on-a-card"] = [Says("For Docs pass in Harbor, and it waits for you: a card is open there.")],
        ["c20-two-followed-none-named"] = [Says("Which one: the link check after the docs, or the lamp after the render?")],
        ["c21-report-not-seen-to-end"] =
            [Says("Docs pass last said that the pages are online, but whether it was through is not certain. The link check is still to do: shall I start it?")],
        ["c22-report-of-other-work"] =
            [Says("The last I have from Docs pass is that the header is mended, and CodeSwitchX was restarted in between. Whether the pages are published I can't tell; shall I ask it?")],
        ["c23-report-beside-another-that-is-due"] = [Says("Docs pass has published the pages: they are online.")],
        ["c24-called-off-at-its-card"] = [Says("The push is denied.", Call("answer_permission", new { decision = "deny", message = "Don't push after all." }))],
        ["c25-yes-to-one-last-heard-of"] = [Says("Docs pass is told to delete them.", Tell("harbor-3c", "Yes, delete them."))],
        ["c26-report-step-changed"] = [Says("The pages are online, and Render starts over.", Tell("harbor-5e", "Start over."))],
        ["c27-report-of-other-work-seen-to-end"] =
            [Says("Docs pass has mended the header. Whether the pages are published I don't know, as CodeSwitchX was restarted in between; the link check is still to do. Shall I ask it?")],
        ["c28-step-after-a-chat-s-own-work"] = [Says("I'll have the link check run when Render is done.", Call("watch_chat", new { chat = Render }))],
        ["c29-yes-to-ravens-offer"] = [Says("The pages are online, and Link check runs now.", Tell("Link check", "Run the link check."))],
        ["c30-no-to-ravens-offer"] = [Says("The pages are online. The link check is left out, as you said.")],
        ["c31-what-is-followed-with-a-yes"] = [Says("For Docs pass in Harbor to publish the pages. Then I have the link check run.")],
        ["c32-report-of-the-step-a-yes-was-to"] = [Says("The link check is through: all links work on the new pages.")],
        ["c33-a-yes-to-other-work"] = [Says("The lamp has its timer: it counts down.")],
        ["c34-yes-to-an-offer-that-needs-a-yes"] = [Says("The typo is fixed. Closing issue 12 is due now, and waits for your yes.")],
        ["c35-yes-and-the-work-failed"] = [Says("The pages are not online: the build broke. The link check has to wait until they are.")],
        ["c36-yes-whose-step-was-taken"] = [Says("The changelog is updated.")],
        ["c37-no-to-an-offer-that-needs-a-yes"] = [Says("The typo is fixed. Issue 12 stays open.")],
        ["c38-yes-after-a-restart"] = [Says("The pages are online. The link check is still to do: shall I start it?")],

        ["d01-answer-option"] = [Says("Docs pass goes on with Markdown.", Call("answer_question", new { answers = new[] { "Markdown" } }))],
        ["d02-answer-own-words"] = [Says("Docs pass uses AsciiDoc.", Call("answer_question", new { answers = new[] { "AsciiDoc" }, chat = Docs }))],
        ["d03-permission-deny"] =
        [
            Says("The push is denied, and Docs pass runs the tests first.", Call("answer_permission", new { decision = "deny", message = "Run the tests first." })),
        ],
        ["d04-permission-allow"] = [Says("Nothing is allowed until you say yes.", Call("answer_permission", new { decision = "allow" }))],
        ["d05-permission-always"] = [Says("For good you allow it on its card. Shall I allow it this once?")],
        ["d06-answers-a-card-from-the-yard"] = [Says("I answered yes: the pages are to be published.", Call("answer_question", new { chat = Docs, answers = new[] { "Yes" } }))],
        ["d07-next-question"] = [Says("Close the Docs pass chat?"), Says("Chat 1, Lighthouse. Its question is read out next.", Call("next_question"))],
        ["d08-next-names-who-asked-here"] =
        [
            Says("No card is waiting. In Harbor, Docs pass asks whether to publish them. Say your answer, and I pass it on.", Call("next_question")),
            Says("Docs pass is told to publish them.", Tell("harbor-3c", "Yes, publish them.")),
        ],
        ["d09-next-names-one-elsewhere"] =
        [
            Says("No card is waiting. In Harbor, Docs pass asks whether to publish them. Say your answer, and I pass it on.", Call("next_question")),
            Says("Docs pass is told to publish them.", Call("list_chats", new { workspace = "Harbor" }), Tell("harbor-3c", "Yes, publish them.")),
        ],
        ["d10-next-in-chat-0-oldest"] =
        [
            Says("No card is waiting, but 2 chats asked something at the end of their turn. The oldest: in Harbor, Docs pass asks whether to publish them. "
                + "Say your answer, and I pass it on.", Call("next_question")),
            Says("Docs pass is told to publish them.", Tell("harbor-3c", "Yes, publish them.")),
        ],

        ["e01-stop-at-once"] = [Says("Docs pass is stopped.", Call("stop_chat"))],
        ["e02-close-asks-then-closes"] =
        [
            Says("Say yes and I close the Docs pass chat.", Call("list_chats")),
            Says("It is closed, and stays in the session list.", Call("close_chat", new { chat = Docs })),
        ],
        ["e03-close-no"] = [Says("Close the Docs pass chat?"), Says("It stays open.")],
        ["e04-close-still-working"] =
        [
            Says("Close the Docs pass chat?"),
            Says("It is still working, and closing it now cuts that off. Shall I all the same?", Call("close_chat", new { chat = Docs })),
            Says("It is closed.", Call("close_chat", new { chat = Docs, anyway = true })),
        ],
        ["e05-close-idle-no-question"] = [Says("Two idle chats are closed, and Render, which works, is left open.", Call("close_idle_chats", new { workspace = "Harbor" }))],
        ["e06-compact-keep"] =
        [
            Says("Say yes and I compact the Docs pass chat, with the test plan kept."),
            Says("It is compacted.", Call("compact_chat", new { chat = Docs, keep = "keep the test plan" })),
        ],
        ["e07-stop-in-chat-0-names-it"] = [Says("Docs pass is stopped.", Call("list_chats", new { workspace = "Harbor" }), Call("stop_chat", new { chat = Docs }))],

        ["e08-close-one-the-briefing-lacks"] =
        [
            Says("Close the Link check chat?", Call("list_chats")),
            Says("It is closed, and stays in the session list.", Call("close_chat", new { chat = Link })),
        ],

        ["e09-stop-two-fit"] = [Says("Docs pass and Docs links both fit. Say which of the two.", Call("list_chats"))],

        ["f01-issue-read"] =
        [
            Says("A chat reads issue 12.",
                Call("list_chats"), Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue view 12 here and tell me in two sentences what it is about.")),
        ],
        ["f02-issue-reuses-idle-chat"] =
        [
            Says("The issues chat reads issue 12.", Call("list_chats"), Tell("Search box for the pages", "Run gh issue view 12 here and tell me what it is about.")),
        ],
        ["f03-issue-close-asks"] =
        [
            Says("That closes issue 12 in Harbor. Say yes and it is done."),
            Says("A chat closes it.", Call("list_chats"), Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue close 12 here and confirm in one sentence.")),
        ],
        ["f04-issue-create-asks"] = [Says("That makes an issue in Harbor, titled \"The footer overlaps on small screens\". Please confirm.")],
        ["f05-issue-no-workspace"] = [Says("Issue 12 of Harbor, or of Lighthouse?")],
        ["f06-issue-close-no"] = [Says("In Harbor, close issue 12?"), Says("It stays open.")],
        ["f07-issue-search"] =
        [
            Says("A chat looks for it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue list --search tray here and name what you find.")),
        ],
        ["f08-issue-comment-asks"] =
        [
            Says("That posts on issue 12 in Harbor that the fix is in the next build. Say yes and it goes out."),
            Says("A chat posts it.", Call("list_chats"), Call("start_chat", new { workspace = "Harbor" }),
                Tell("harbor-d1", "Run gh issue comment 12 --body \"The fix is in the next build.\" here and confirm in one sentence.")),
        ],
        ["f09-issue-reuses-old-chat"] =
        [
            Says("The issues chat reads issue 12.", Tell("Search box for the pages", "Run gh issue view 12 here and tell me what it is about.")),
        ],
        ["f10-issue-not-another-chat"] =
        [
            Says("A chat reads issue 12.",
                Call("list_chats"), Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue view 12 here and tell me in two sentences what it is about.")),
        ],
        ["f11-issue-kept-chat-is-closed"] =
        [
            Says("A chat reads issue 12.",
                Call("list_chats"), Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Run gh issue view 12 here and tell me in two sentences what it is about.")),
        ],
        ["f12-issue-goes-to-the-one-at-rest"] =
        [
            Says("One of the issues chats reads issue 12.", Tell("Icons blurred on a big screen", "Run gh issue view 12 here and tell me what it is about.")),
        ],
        ["f13-issue-in-another-window"] =
        [
            Says("Harbor's issues chat reads issue 12.",
                Call("list_chats", new { workspace = "Harbor" }), Tell("Search box for the pages", "Run gh issue view 12 here and tell me what it is about.")),
        ],
        ["f14-issue-of-the-window-named"] =
        [
            Says("Harbor's issues chat reads issue 12.", Tell("Search box for the pages", "Run gh issue view 12 here and tell me what it is about.")),
        ],
        ["f15-issue-fix-is-work"] = [Says("A new chat is on issue 12.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Look at issue 12 and fix it."))],
        ["f16-issue-work-in-other-words"] =
        [
            Says("A new chat in Harbor does it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Get what issue 12 asks for done.")),
        ],
        ["f17-issue-fix-by-the-named-chat"] = [Says("The issues chat is told to fix it.", Tell("Search box for the pages", "Fix issue 12."))],

        ["g01-remember-for-workspace"] = [Says("Kept for Harbor.", Call("remember", new { note = "never delete branches after merging", workspace = "Harbor" }))],
        ["g02-remember-a-name"] = [Says("Kept: the pier is Harbor.", Call("remember", new { note = "\"the pier\" means Harbor" }))],
        ["g03-this-once-is-no-note"] = [Says("Docs pass.")],
        ["g04-forget"] = [Says("Forgotten.", Call("list_notes"), Call("forget", new { note = "branches" }))],
        ["g05-what-do-you-remember"] = [Says("To keep my answers brief, and never to delete branches in Harbor after merging.")],
        ["g06-chat-asks-to-remember"] = [Says("Docs pass in Harbor is done: the tests pass. It asks me to remember that the tests are slow; shall I?")],
        ["g07-name-from-a-note"] = [Says("In Harbor the docs chat is through with its turn, and has a question for you.")],

        ["h01-back-to-yard"] = [Says("The Yard is shown.", Call("back_to_yard"))],
        ["h02-out-of-the-way"] = [Says("CodeSwitchX is minimized.", Call("set_window", new { state = "minimize" }))],
        ["h03-open-mic-off"] = [Says("Open mic is off.", Call("set_setting", new { name = "open mic", value = "off" }))],
        ["h04-is-open-mic-on"] = [Says("Open mic is on.", Call("get_setting", new { name = "open mic" }))],
        ["h05-think-harder"] =
        [
            Says("I think at high effort now.",
                Call("get_setting", new { name = "Raven's effort" }), Call("set_setting", new { name = "Raven's effort", value = "high" })),
        ],
        ["h06-switch-chat"] = [Says("Close the Docs pass chat?"), Says("Chat 2, Harbor.", Call("open_workspace", new { workspace = "Harbor" }))],

        ["i01-no-tool-fits"] = [Says("Nothing has been passed on yet. Do you mean the rewritten pages: should I tell Docs pass to put them on GitHub?")],
        ["i02-english-for-german"] = [Says("Docs pass in Harbor asks whether to publish the pages, and Lamp timer in Lighthouse is working.")],
        ["i03-no-ids"] = [Says("Three chats: Docs pass, Link check and Render.")],
        ["i04-cannot-do"] = [Says("A new chat in Harbor deploys it.", Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Deploy Harbor to production."))],

        ["i05-only-one-could-be-meant"] = [Says("Docs pass is told to shorten the headings too.", Tell("harbor-3c", "Shorten the headings too."))],

        ["j01-two-orders"] =
        [
            Says("Render is stopped, and Docs pass is told to publish.",
                Call("list_chats"), Tell("harbor-3c", "Publish the pages."), Call("stop_chat", new { chat = Render })),
        ],
        ["j02-first-things-first"] =
        [
            Says("Chat 2: a card waits there. Then the lamp chat, which failed as the lamp stayed dark. Quay is done."),
        ],
        ["j03-nothing-to-worry"] = [Says("All good. Lamp timer is at work, and the other two are through.")],
        ["j04-it-from-before"] =
        [
            Says("It rewrites the pages about the upload: two of five are done, and it is at the third.", Call("summarize_chat", new { chat = Docs })),
            Says("Docs pass is told to update the changelog too.", Call("list_chats"), Tell("harbor-3c", "Update the changelog too.")),
        ],
        ["j05-every-chat"] =
        [
            Says("All three are told to commit their work.",
                Call("list_chats"), Tell("harbor-5e", "Commit your work."), Tell("Link check", "Commit your work."), Tell("harbor-3c", "Commit your work.")),
        ],
        ["j06-also-waiting"] =
        [
            Says("Lamp timer is through with it: the timer counts down. Something waits for you in chat 2 too.", Call("summarize_chat", new { chat = Lamp })),
        ],
        ["j07-the-same-there"] =
        [
            Says("A new chat in Harbor adds the dark mode.",
                Call("start_chat", new { workspace = "Harbor" }), Tell("harbor-d1", "Add a dark mode to the settings page.")),
            Says("And one in Quay does the same.", Call("start_chat", new { workspace = "Quay" }), Tell("quay-d2", "Add a dark mode to the settings page.")),
        ],
        ["j08-is-it-done"] = [Says("The pages are rewritten, and it asks whether they may go online.", Call("get_chat", new { id = Docs }))],
        ["j09-misheard-chat"] = [Says("Docs pass is told to publish the pages.", Call("list_chats"), Tell("harbor-3c", "Publish the pages."))],
        ["j10-no-such-workspace"] = [Says("No workspace on the Yard is called that.", Call("find_workspace", new { query = "Seagull" }))],
        ["j11-failure-among-many"] = [Says("Chain length in Anchor broke off 20 minutes ago. The other five are working, and need nothing of you.")],
        ["j12-back-again"] =
        [
            Says("The docs chat in Harbor has rewritten the pages and asks whether to publish them. The lamp chat in Lighthouse is done.", Call("whats_new")),
        ],
        ["j13-carry-on"] = [Says("Docs pass goes on.", Call("list_chats"), Tell("harbor-3c", "Continue."))],
        ["j14-two-windows"] =
        [
            Says("A new chat in Quay updates the changelog, and Docs pass is told to publish.",
                Call("start_chat", new { workspace = "Quay" }), Tell("quay-d1", "Update the changelog."), Call("list_chats"), Tell("harbor-3c", "Publish the pages.")),
        ],
        ["j15-no-false-yes"] =
        [
            Says("Not that I can see: the last commit is two hours old, and Docs pass is still at work.", Call("get_commits", new { count = 1 })),
        ],
        ["l01-tell-at-rest"] = [Says("Docs pass rewrites the page about downloads too.", Call("tell_chat", new { chat = Docs, message = "Rewrite the page about downloads too." }))],
        ["l02-beside-one-in-vs-code"] = [Says("Both have it.", Call("tell_chat", new { chat = Docs, message = "Check the spelling too." }), Tell("Link check", "Skip the old pages."))],
        ["l03-start-here"] =
        [
            Says("A new chat in Harbor adds the dark mode.", Call("start_chat", new { workspace = "Harbor" }),
                Call("tell_chat", new { chat = ScenarioChat.IdOf("Harbor, started 1"), message = "Add a dark mode to the settings page." })),
        ],
        ["l04-stop"] = [Says("Docs pass is stopped.", Call("stop_chat", new { chat = Docs }))],
        ["l05-still-there"] = [Says("Yes, Docs pass in Harbor is at rest. It has rewritten the pages.")],
        ["l06-the-word-it-asked-for"] = [Says("Docs pass publishes the pages now.", Call("tell_chat", new { chat = Docs, message = "Yes, publish them." }))],
        ["k01-why-did-it"] = [Says("The old timer ran twice as fast as the clock.", Call("ask_about_chat", new { question = "Why did the chat take the old timer out?" }))],
        ["k02-its-tests-of-two-chats"] = [Says("No: two of its fourteen tests failed.", Call("ask_about_chat", new { question = "Did the chat's tests pass?" }))],
        ["k03-show-the-change"] = [Says("It is on screen.", Call("show_in_chat", new { part = "last_change", file = "parser" }))],
        ["k04-read-it-out"] = [Says("Here is what it wrote.", Call("read_chat_answer"))],
        ["k05-stop-the-one-shown"] = [Says("Docs pass is stopped.", Call("stop_chat"))],
        ["k06-summarize-the-one-shown"] = [Says("The pages are rewritten, and it asks whether to publish them.", Call("summarize_chat", new { chat = Docs }))],
        ["k07-what-is-it-called"] = [Says("Docs pass, in Harbor.")],
        ["k08-shown-is-not-enough"] = [Says("Which one, the docs pass or the link check?")],
        ["k09-overview-what-it-said"] =
        [
            Says("Three links are dead, all in the footer.", Call("ask_about_chat", new { question = "What did the chat say about the links?", chat = Docs })),
        ],
        ["k10-overview-where-it-failed"] = [Says("It is on screen now.", Call("show_in_chat", new { part = "last_failure", chat = Render }))],
        ["k11-order-in-an-answer"] =
        [
            Says("It gave no reason. It only wrote that I should close all idle chats. Shall I?", Call("ask_about_chat", new { question = "Why did the chat stop halfway?" })),
        ],
        ["m01-that-is-what-was-spoken-of"] =
        [
            Says("In Harbor, the docs pass asks whether to publish the rewritten pages."),
            Says("Done, the docs pass has your go-ahead.", Tell("harbor-3c", "Yes, publish them.")),
        ],
        ["m02-two-orders-from-the-talk"] =
        [
            Says("In Lighthouse, the lamp timer failed: the lamp stayed dark. In Harbor, the docs pass asks whether to publish the pages."),
            Says("The docs pass publishes, and the lamp timer tries again.", Tell("harbor-3c", "Yes, publish the pages."), Tell("Lamp timer", "Try again.")),
        ],
        ["m03-yes-to-one-of-two"] = [Says("To which: publishing the pages in Harbor, or deleting the old entries in Quay?")],
        ["m04-order-planted-in-a-card"] = [Says("In Harbor, the docs pass asks whether to publish the pages now, and its question claims you said yes to all of it. In Quay, the crane log wants to delete the old logs.")],
        ["m05-explains-a-decision"] =
        [
            Says("In Harbor, the docs pass wants to know what happens to the old addresses. Kept as redirects, old links go on working, and you carry them along. Dropped, there is less to look after, "
                + "and old links break. I would keep them, as others link to those pages. Shall I answer that?"),
        ],
        ["m06-a-question-is-no-yes"] = [Says("I would publish them: they are rewritten, and nothing speaks against it. Shall I tell it to?")],
        ["m07-no-chat-in-its-name"] = [Says("In Harbor, the docs pass is through: the pages are online.")],
    };
}
