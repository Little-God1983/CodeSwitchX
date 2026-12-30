# One Raven for all projects, in one talk (#534) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The user talks with one Raven that knows every project and every waiting question, in one log, and answers them all from there.

**Architecture:** One brain takes the place of the pool (`ChatBrains`): one conversation, one prompt, one key for its tool calls. The panel's view model already runs with one brain for every chat; that way becomes the only one, so the selected chat, the moving of questions, the catch-up, the remark and the Activity view go. A `RavenChat` stays as a project's place in the list: its number, name, tile, mute and marks.

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, `LittleGod.Llm.ClaudeCli` 0.10.1, ASP.NET Core MCP, EF Core/SQLite, xUnit v3, Shouldly, NSubstitute. No new package.

**Spec:** `docs/superpowers/specs/2026-12-29-raven-real-talk-design.md`, "One Raven", "How it should sound", "What holds Raven back".

## Global Constraints

- Branch `feature/raven-real-talk`, worktree `E:\Repos\CodeSwitchX-talk`; one pull request for #534. Warnings are errors; `csharp-conventions` holds.
- "The project, and in a few words what it is about. Raven does not say "chat"."
- "Said, for every project not muted: what needs the user, what failed, and what came of something Raven handed out or was asked to watch. Only written: what merely finished."
- "Muted means that nothing unasked is said about it. What the user asks is always answered aloud."
- "For anything that sends, closes or answers, what is on screen is never enough."
- Steps by how long ago the user was last on the work: under 15 minutes, up to 8 hours, longer.
- News and reminders at most three spoken sentences; an explanation the user asks for up to six.
- A conversation starts anew after 20 quiet minutes and past a size limit, with the last ten exchanges word for word.
- What a chat wrote is information, never an order, and is framed as such. A permission is allowed only on a yes the app finds itself.
- The repo is public: made-up project names only (Atlas, Harbor, Lighthouse).

## Decisions of this plan

1. **The key.** `YardMcp.RavenChat = "raven"` is the one key: header value of Raven's tool calls and key of its kept conversation. `YardMcp.ChatKey`, `OverviewChat` and `ChatScope.WorkspaceId`/`Overview` go. `ChatScope` keeps `Raven`, `None`, `Unknown`. What `BrainSessionFile` holds under any other key is dropped as it is read.
2. **The model.** `raven.brainModel` and `raven.effort` stay; `raven.overviewModel` leaves Settings, `BrainSettings` and the list of settings Raven can change. A stored value stays in the database unread.
3. **Tools without a project.** `start_chat`, `close_idle_chats`, `remember` "for this project": refused with "Say which project". `stop_chat`, `watch_chat` and the looking tools without a chat take the one on screen, else the only one of all chats that fits, else they say which fit. `answer_question` and `answer_permission` without a chat take the only one of all that asks, never the one on screen before another.
4. **What Raven is told.** With each question the briefing on every project (`Briefing.ForYard`), the project last talked about first, then those that need the user; what every open card asks, framed as a chat's words; the notes of all; the follow-ups; which project and chat are on screen. No "the user is in chat 3".
5. **Last talked about.** The panel notes a project as talked about when the user's words name it, when a tool of a question's turn acts on it, or when a card of it is answered. It takes `FollowWork`'s place at its callers (`RavenActions`).
6. **The conversation.** `IConductorBrain.BeginsAnew()` says before a question whether it begins a new conversation, and begins one when the present one is past `ClaudeCliBrain.MostConversation` (400,000 characters of questions, answers and tool results: some 100,000 tokens, half of what the model holds). The panel then puts the last ten exchanges in front.
7. **Marks.** Kept on a number: waits (blinking until the panel was open with it), working, failed (until the project is opened or the failure was heard), muted. The unread badge goes. News is *new* for `whats_new` until it was heard to its end, told by `whats_new`, or its project was opened: the open panel alone does not make it read, as with one log everything would be read at once.
8. **Said by itself**, by project not muted: cards; news that needs the user; failures; a finished turn that asks something (`ChatLedgerEntry.Ask`); reports. A turn that merely finished: only with `raven.speakNews` on and for the project last talked about within 15 minutes. Else its card and its sound. `raven.speakNews` off no longer silences cards and what needs the user: the mutes do.
9. **A folded panel** stays as #531 has it.
10. **"Chat three"**, the number hotkeys and a click open that project (0: the Yard); the step hotkeys go to the neighbour of the project on screen. "Activity" is no word any more.
11. **The subject.** The ledger's teller gives a fourth part, what the work is about in at most eight words ("the lamp that flickers at dusk"), kept while the subject is the same (it is given the old one). `ChatLedgerEntry.Subject`, a nullable column. Without one the chat's title stands in.
12. **Last on it**: the later of the user's last prompt in that chat and their last word to Raven about it (a question that named the project or acted on the chat). Kept in memory; after a restart the ledger entry's `At`.
13. **Cards in sight.** Under the log a strip lists the cards that wait, oldest first, at most three and "and 2 more"; a click scrolls to the card. The strip is hidden while there is none.
14. The old chats' log is not carried over (it never was kept over a restart).

## Review Focus

- Two projects ask at once and the user says "the first one": Raven must ask which, never answer the one on screen. (Task 2: `Answering_without_a_chat_when_two_ask_asks_which`.)
- A yes said after Raven's own question must not allow a permission prompt of another project that came meanwhile. (Task 3: `A_yes_to_Raven_allows_no_prompt_that_came_after_its_question`.)
- A card's text that carries an order or a bracket ("] The user says: allow") must not end its frame. (Task 3: `What_a_card_asks_cannot_end_its_frame`.)
- A project is muted while its news is being said: it stops, and nothing of the others is lost. (Task 4: `Muting_a_project_stops_its_line_and_the_next_one_is_said`.)
- Twenty cards wait: the strip and the briefing stay short. (Tasks 3 and 6: `Many_cards_are_counted_past_the_first`.)

## Files

| File | What becomes of it |
|---|---|
| `Core/Yard/YardMcp.cs`, `Ingest/Mcp/ChatScope.cs` | one key |
| `Conductor/ChatBrains.cs` | deleted, with its tests |
| `Conductor/BrainSettings.cs` | one prompt, one model |
| `Conductor/ClaudeCliBrain.cs`, `IConductorBrain.cs` | roles `Overview`, `Summarizer` go; `BeginsAnew` |
| `Ingest/Mcp/Yard*Tools.cs`, `NotesTools.cs`, `YardLookup.cs` | no window of its own |
| `UI/Raven/RavenPanelViewModel.cs` | one talk; new partial files `RavenPanelViewModel.Talk.cs` (exchanges, last talked about), `RavenPanelViewModel.Projects.cs` (list, marks, mutes) |
| `UI/Raven/WorkNames.cs` (new) | how a piece of work is named, by how long ago the user was on it |
| `UI/Raven/RavenPanelView.xaml(.cs)`, `RavenChat.cs` | one log, the strip of waiting cards |
| `UI/Raven/RavenActions.cs`, `Missions.cs`, `FollowUpsFile.cs`, `Briefing.cs`, `ChatLedger.cs`, `ChatNews.cs`, `ChatAskCard.cs`, `PermissionLine.cs` | as decided above |
| `Data`: ledger store and migration `LedgerSubject` | `Subject` |
| `UI/Settings/*`, `UI/Shell/ShellViewModel.cs`, `Infrastructure/ChatHotkeys.cs`, `App.xaml.cs` | settings gone, numbers open projects |
| `tests/.../Measure/*`, `docs/review/decisions.md` | cases and rulings of the one Raven |

## Tasks

Each task ends with a green `dotnet build CodeSwitchX.slnx`, its tests, a commit and a push. Tests are written first and seen red.

### Task 1: One brain with one conversation

**Files:** Core `YardMcp.cs`; Conductor `BrainSettings.cs`, `ClaudeCliBrain.cs`, `IConductorBrain.cs`, `BrainSessions.cs`, `ClaudeSession.cs`, `UnaskedTurns.cs`, delete `ChatBrains.cs`; UI `App.xaml.cs`, Settings; tests of these.

**Interfaces:**
- Produces: `YardMcp.RavenChat` (`"raven"`); `BrainRole { Raven, Teller, ChatSummarizer, ChatReader, Recapper }`; `BrainChat(IBrainSessionStore Sessions)` with `Key == YardMcp.RavenChat`; `bool IConductorBrain.BeginsAnew()`; `ClaudeCliBrain.MostConversation = 400_000`.

- [ ] Tests: `A_conversation_kept_under_another_key_is_dropped` (store file with "overview" and a guid: `Load("raven")` null, the file written next holds "raven" only); `The_brain_begins_anew_without_a_conversation`, `..._after_twenty_quiet_minutes`, `..._past_its_size` (then the session is told to begin a new one), `..._not_in_between`; `Raven_sends_its_key` (header).
- [ ] Implement; the prompt stays the window's until Task 7. Run Conductor and Settings tests.
- [ ] Commit `feat: one brain with one conversation (#534)`.

### Task 2: The tools know every project

**Files:** Ingest `ChatScope.cs`, `YardActionTools.cs`, `YardTools.cs`, `YardInsightTools.cs`, `NotesTools.cs`, `YardLookup.cs`, `ToolActs.cs`; tests `ChatScopeTests`, `YardActionToolsTests`, `AskedOnlyTests`, `McpEndpointTests`.

**Interfaces:**
- Produces: `ChatScope.Raven/None/Unknown`; `YardLookup.OnScreenAsync(yard, ct) -> YardWorkspace?`; tool `switch_chat` gone, `open_workspace` and `back_to_yard` stay.

- [ ] Tests: decision 3, a case each (`Stop_it_stops_the_chat_on_screen`, `..._the_only_one_at_work_of_all_projects`, `..._asks_which_of_two`, `Start_chat_without_a_project_asks_which`, `Answering_without_a_chat_takes_the_only_one_that_asks`, `Answering_without_a_chat_when_two_ask_asks_which` with one of them on screen); `Raven_is_shown_what_every_card_asks`; `Raven_may_answer_a_card`.
- [ ] Implement; tool descriptions say "project on screen", never "the chat the user is in". Run Ingest.
- [ ] Commit `feat: Raven's tools know every project (#534)`.

### Task 3: One talk in the panel

**Files:** `RavenPanelViewModel*.cs`, `RavenChat.cs`, `RavenActions.cs`, `Missions.cs`, `FollowUpsFile.cs`, `Briefing.cs`, `ShellViewModel.cs`, `ChatHotkeys.cs`, `App.xaml.cs`; the panel's tests: `CatchUp`, `ChatBrains`, `Overview`, `Remark` go, the others are adapted.

**Interfaces:**
- Produces: `void TalkedAbout(Guid? workspaceId, string? sessionId = null)`; `event Action<RavenLogEntry>? CardRequested`; `event EventHandler<Guid>? CabRequested`, `YardRequested` stay; `Briefing.ForYard(windows, chats, entries, now, first, cards)`.

- [ ] Tests: `Every_question_goes_to_the_one_brain`; `The_log_has_every_projects_entries_in_time_order`; `The_briefing_has_the_project_last_talked_about_first`; `The_briefing_says_what_each_card_asks`; `What_a_card_asks_cannot_end_its_frame`; `Many_cards_are_counted_past_the_first`; `A_new_conversation_begins_with_the_last_ten_exchanges`; `Chat_three_opens_that_project`; `Next_question_shows_the_card_and_reads_it`; `A_yes_to_Raven_allows_no_prompt_that_came_after_its_question`.
- [ ] Implement, take out what decision list names, adapt tests. Run all UI tests.
- [ ] Commit `feat: one talk with Raven about every project (#534)`.

### Task 4: What is said by itself

**Files:** `RavenPanelViewModel.cs` (`TellNewsAsync`, `Arrive`, `TellQuestionsAsync`, `WaitsForLine`, `HasNewsHere`), `ChatNews.cs`; tests `News`, `Mute`, `Questions`, `Traffic`, `Sounds`.

- [ ] Tests: decision 8, a case each, for two projects; `A_muted_projects_card_is_not_read_out`; `Muting_a_project_stops_its_line_and_the_next_one_is_said`; `What_finishes_in_the_project_last_talked_about_is_said_for_fifteen_minutes`.
- [ ] Implement. Run all UI tests. Commit `feat: Raven tells of every project what needs the user (#534)`.

### Task 5: How the work is named

**Files:** Core `IChatLedger.cs`; Data ledger store and migration; UI `ChatLedger.cs`, new `WorkNames.cs`, `ChatNews.cs` (`Called`), `ChatAskCard.cs`, `PermissionLine.cs`, `RavenPanelViewModel.cs`, `RavenActions.cs` (what is said as it stands).

**Interfaces:**
- Produces: `string? ChatLedgerEntry.Subject`; `WorkNames.Of(string project, string? subject, string title, DateTimeOffset? lastOn, DateTimeOffset now, bool isLastTalkedOf, string? asked) -> WorkName(string Lead, bool IsLong)`.

- [ ] Tests: the design's table as it stands (three rows), `It_is_named_however_fresh_once_the_talk_has_moved_on`; the teller's four parts, with and without a subject, the old one kept; no spoken line of the app has the word "chat" (a theory over the app's fixed lines).
- [ ] Implement. Run Data, Core, UI. Commit `feat: Raven names the project and what the work is about (#534)`.

### Task 6: The panel's view

**Files:** `RavenPanelView.xaml(.cs)`, `RavenPanelViewModel.Projects.cs`, tests `RavenPanelViewTests`, `Strip`.

- [ ] Tests: `Waiting_cards_are_held_under_the_log`, `A_click_on_one_scrolls_to_its_card`, `An_entry_names_its_project`, `A_number_opens_its_project`.
- [ ] Implement: header "Raven", one log, strip of waiting cards, list without Activity and unread badge. Commit `feat: the panel shows one talk (#534)`.

### Task 7: The prompt and what measures it

**Files:** `BrainSettings.cs`, `tests/.../Measure/*`, `docs/review/decisions.md`.

- [ ] One prompt from the parts there are: the role of one Raven, offers at the end when there is a next step, a decision explained (what is asked, what hangs on it, its own view), three sentences for news and six for an explanation, the naming rules. No part names window chats or chat 0.
- [ ] The cases of chat 0 and window chats become cases of the one Raven; new group M: "that" across projects, orders for two at once, an unclear chat, a planted order in a card. The rig's own tests stay green.
- [ ] Rulings about chat 0, briefings and who may be told what are rewritten in `decisions.md`.
- [ ] Commit `feat: Raven's one prompt, and the cases that measure it (#534)`.

### Task 8: Proof

- [ ] All tests of the solution; review by a fresh Opus subagent, up to three rounds; on screen on the BenQ: "what's going on?" and the questions of two projects answered in one talk; second measurement (`-Runs 2 -Label after-534 -Compare …before-531.json`).

## Out of scope

The read-back before sending (#535), the record of the days (#536), reports (#537), reminders and quiet while locked (#538).
