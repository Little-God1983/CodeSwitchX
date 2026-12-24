# Follow-ups: what the user says later, what Raven follows, and a restart (#503)

Leftovers of #489 (pull request #501). One pull request delivers all of it. A leftover ticket's pull request files no new issue: what is not built here
gets a ruling in `docs/review/decisions.md`, with the reason.

## Goal

1. The user can change or call off a follow-up by voice: "forget the second step", "and when that is done, run the tests too", "never mind the render".
2. Raven knows what it follows, so "what are you waiting for?" is answered without a guess.
3. A follow-up outlives a restart of the app, which happens with every stable build.
4. A chat whose title ends in square brackets is followed like any other (item 11 of the ticket).
5. Each of the ticket's other items has a ruling or a check.

## What is so today

- `src/CodeSwitchX.UI/Raven/Missions.cs`: the follow-ups ("missions"), in memory only, used on the UI thread. Nothing lists them for a brain and nothing
  removes one on the user's word (`Drop(callId)`, `Forget(predicate)`, `GiveUp` are the app's own).
- `RavenPanelViewModel` (RPV): `Note` (2552, 2568), `MissionOf` (2582), `SayFollowed` (2634), `Watch` (2619), `TellMissionAsync` (6833), `InFront` (5060),
  `SentTo` (2591), `QuestionAskedIn` (4723), `BrainOf` (1618), `ChatOf(Guid?)` (6456), `SetWorkspaces` (6209). Line numbers are of `main` at `762a3f3`.
- A report repeats the user's lines of the mission (`Missions.Report`), because the brain's conversation may have begun anew. What the user says about the
  work later is in the brain's conversation only, and the report does not have it.
- The pattern for a tool that reaches the panel is `watch_chat`: `YardActionTools.WatchChat` → `IYardActions.WatchChatAsync` → `RavenActions` →
  `IRavenShell.Watch` → `ShellViewModel` → `RavenPanelViewModel.Watch`.
- `ChatLedger` makes an entry only for a turn a hook of this run ended (`EndOf`, `HookSeen`). A turn that ended while the app was closed has none.
- The measuring rig (`tests/CodeSwitchX.UI.Tests/Raven/Measure`) plays one or more turns of a case; group C (`MeasureCases.FollowsUp.cs`) plays reports.
  `QuestionText` composes what a brain is given and is held to the panel's text by `RavenPanelViewModelTests.Measure.cs`.

## Decisions

Each is decided. Where the code does not fit one, stop and report: do not improvise.

**D1. `SentTo` cuts only a ref.** Claude Code's refs are 6 to 12 hex digits in square brackets after a blank. `SentTo` cuts the ending only when it has
that shape (`^(.+) \[[0-9a-fA-F]{6,12}\]$`); any other bracket ending is part of the name. Reason: "Fix the parser [2]" is a title, and cut it matches no
chat, so the task is sent and not followed. Make `SentTo` `internal static` so a test can call it.

**D2. A brain is told what is followed, in front of each question and report: no list tool.** A block "Follow-ups" goes after the briefing in
`RavenPanelViewModel.InFront`. Reason: the follow-ups are few, a block costs no tool call, and with it the brain has the chat's id at hand when the user
says "forget the second step". A list tool would add a call to each such question and one more tool to choose from.

- Text by a new `internal static string Missions.Followed(IReadOnlyList<Missions.FollowedLine> lines, DateTimeOffset now)`, with
  `internal sealed record FollowedLine(string Title, string Workspace, string SessionId, IReadOnlyList<string> UserLines, string? Sent, DateTimeOffset NotedAt,
  bool Ended, string? AskedElsewhere)`. `AskedElsewhere` is null when the follow-up was asked in the chat that is asked now, otherwise where
  ("chat 0", "chat 2 Atlas"). The rig builds `FollowedLine`s without a panel.
- Form, one line a follow-up, in the order they were noted:

  ```
  [Follow-ups: what Raven follows for the user now, as the app has it. Each is reported in the chat it was asked in when its chat's turn has ended.
  "Docs pass" in Harbor (id 1a2b3c4d): given the task "Publish the pages." 12 minutes ago, for the user's words "have the docs chat publish the pages, then run the link check"; still at work.
  "Render" in Harbor (id 5e6f7a8b): watched since 3 minutes ago, for the user's words "tell me when the render is done"; its turn has ended, and its report is next; asked in chat 0.]
  ```

  Title, workspace and words go through `Missions.Plain`; the title is cut as the briefing cuts one (`Briefing.TitleOf` takes a `YardChat`: add an overload
  or cut with `TextCut.CutAtWord` at 60). The task is cut at a word to 120 characters. The user's lines are joined with " / " and cut at a word to 300
  characters together, in one pair of quotes. The id is the first 8 characters, as in the briefing. Times by `Briefing.Ago`. At most 6 lines; with more,
  a last line "And 2 more.". No follow-up: no block at all.
- All open follow-ups are listed in every Raven chat (the user hears one Raven). Those in `_reporting` are not listed. In a report's own turn the mission
  that is being reported, and those `TakeIn` joined into it, are left out: `InFront` gets an optional parameter for that.
- Only with a ledger (`BriefedFrom is not null`), as missions exist only then.

**D3. One new acting tool, `change_follow_up(chat?, drop = false)`.**

- `drop = false`: the user's words of now are added to the follow-up of that chat, so the report repeats them: a step called off, one added, one changed.
  `drop = true`: the chat is no longer followed; its turn's end is news as any chat's.
- The words added are the lines of the question that is being answered (`QuestionAskedIn(askedIn)?.Lines`), never a text the brain gives. Reason: the report
  presents them as "the user said", and a further step is taken on them. A text parameter would let a brain put words there that the user never said.
- Declared `[McpServerTool(Name = "change_follow_up", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]`, in
  `YardActionTools`, right after `watch_chat`. Not read-only, so the call filter (`ToolActs.RefuseUnasked`) refuses it in a turn the user did not ask
  for and in a report's turn. Description (start from this, keep the meaning):
  "Changes a follow-up on the user's word. What they say now about work Raven follows (\"forget the second step\", \"don't push after all\", \"and when it
  is done, run the tests too\") is added to what they asked, and the report gives it back to you then: call it, and say in a few words that it is noted.
  With drop true the chat is no longer followed (\"never mind the tests\", \"stop watching the render\"). The follow-ups stand in front of the question,
  each with its chat's id."
  Parameter `chat`: "The chat's id from the follow-ups, list_chats or start_chat; its start is enough. Left out: the one follow-up there is."
- Chain, as `watch_chat`: `IYardActions.ChangeFollowUpAsync(YardChat? chat, bool drop, string? askedIn, CancellationToken ct)` →
  `RavenActions` (`_ui.InvokeAsync(..., UiTimeout, ct)`) → `IRavenShell.ChangeFollowUp(string? askedIn, YardChat? chat, bool drop)` → `ShellViewModel` →
  `RavenPanelViewModel.ChangeFollowUp`. The tool resolves a given `chat` with `OneChatAsync(chat, "", ct)` and passes null when it is left out.
- `RavenPanelViewModel.ChangeFollowUp(string? askedIn, YardChat? chat, bool drop)` returns what the tool answers:
  - no ledger, or no follow-up at all: "Nothing is followed now."
  - `chat` given and no follow-up of it: `$"The {chat.Title} chat is not followed."`
  - `chat` left out and follow-ups of more than one chat: `"Several chats are followed: " + titles with their short ids + ". Call this again with the id of the one the user means, or ask them."`
  - `drop`: every mission of that chat goes, whichever Raven chat asked for it (new `Missions.Forget` use, with the replaced ones), a Note line
    `No longer following the "{title}" chat.` is written as `SayFollowed` writes its line, and the answer is
    `$"No longer followed: the {title} chat. What its turn comes to is told as any chat's news."`
  - otherwise: with no question on its way in that chat, "Nothing was noted: no question of the user's is being answered here." (as `Watch`). Else the
    question's lines are added to each mission of that chat through a new `Missions.Add(mission, lines, aloud, onlyWritten)`: union in order, none twice,
    and the first line plus the last `MostLines - 1` kept when there are more than `MostLines`; aloud or only written as the later asking is, as `Join` does.
    Note line `The "{title}" chat is followed with what you said now.`; answer
    `$"Noted for the {title} chat: its report will repeat what the user said now."`
- Fakes and pinned names to bring along: `tests/CodeSwitchX.Ingest.Tests/Mcp/FakeActions.cs`, `tests/CodeSwitchX.UI.Tests/Raven/Measure/ScenarioActions.cs`
  (answers as the panel does, from the case's follow-ups), the fake `IRavenShell` in `RavenActionsTests.cs`, `McpEndpointTests` (tool list),
  `AskedOnlyTests` (served tools, acting tools refused in a report), `ChatScopeTests`, `YardActionToolsTests`, the rig's `OnlyAnswers` in
  `MeasureCases.cs` (add the tool), `MeasureReport.Uncovered`.

**D4. A report says that later words hold.** In `Missions.Report`, only when the mission has more than one user line and is not at its last step, the
sentence " What they said later holds over what they said before: a step they called off is not taken, and not offered." follows the sentence that
repeats the lines. Reports with one line stay as they are, letter for letter. Reason: with two lines such as "publish, then run the link check" and
"forget the link check", the sentence that allows a further step would otherwise stand against the second line.

**D5. The prompt says it** (`BrainSettings.FollowingUp`, both prompts have it). Add after the `watch_chat` sentence, starting from this wording:
"What is followed stands in front of a question under \"Follow-ups\", with each chat's id; with none there, nothing is followed. \"What are you waiting
for?\": answer from it. When the user says something later about work that is followed (calls a step off, names one more, changes one): call
change_follow_up with that chat, and say in a few words that it is noted; the report then has their words. When they call it off altogether (\"never
mind the tests\", \"stop watching the render\"): change_follow_up with drop true."
`BrainSettings.GivenBriefing` names what a brain is given: add the follow-ups there in half a sentence. Tests that hold the prompts
(`tests/CodeSwitchX.Conductor.Tests/BrainPrompt*Tests.cs`, `BrainPromptMissionsTests` above all) are brought along. The wording may change only where the
measuring (D10) shows a case failing; say in this plan's record what changed and why.

**D6. Follow-ups are saved and restored.**

- File `follow-ups.json` in `AppPaths.RavenDirectory`, by a new `src/CodeSwitchX.UI/Raven/FollowUpsFile.cs`, modelled on `BrainSessionFile`
  (`src/CodeSwitchX.Conductor/BrainSessions.cs`): JSON, a `Lock`, `Load` and `Save` never throw, unreadable means none (with a warning in the log), written
  with `AtomicFile.Replace`. `Save(IReadOnlyList<FollowUpRecord>)` may be called on the UI thread: it only hands the records to one background writer, the
  latest wins, and the file work is never on the UI thread. `Task FlushAsync()` waits for what is still to be written; `App.OnExit` awaits it beside
  `FlushSavesAsync`, within the limit that one has. Registered in `App.ConfigureServices` where `notes.json` and `sessions.json` are.
  Reason for a file and not the settings table: Raven's other state that outlives a restart is in that folder, and no migration is needed.
- `internal sealed record FollowUpRecord(string? CallId, string SessionId, Guid WorkspaceId, string Title, string Workspace, Guid? AskedIn, Guid? WrittenIn,
  IReadOnlyList<string> UserLines, string? Sent, DateTimeOffset NotedAt, int Step, bool Aloud, bool OnlyWritten, bool WasWorking, ChatLedgerEntry? LetGo,
  FollowUpRecord? Replaced)`. `AskedIn` and `WrittenIn` are the workspace id of the Raven chat, null for chat 0. `Due`, `Tries` and the brain are not
  saved: the ledger's entry is offered again after a restore, and the brain is the one of `AskedIn`.
- `Missions` gets `Records()` (the open missions as records; those in `_reporting` are not saved: their brain has the report), `Restore(...)`, and a
  callback `Action? changed` in its constructor that every method calls which changes something a record holds (`Note`, `Drop`, `Offer` when it removes,
  `Release`, `TakeIn`, `Done`, `Told`, `GiveUp`, `Forget`, `Quiet`, `Prune` when it removes, `Add`, `Restore`). Where the panel sets `Mission.Chat` itself
  (RPV 2689), it goes through a new `Missions.MoveTo(mission, chat)` so that is saved too. The panel's callback saves `Records()` once the restore has
  run; before that it saves nothing, so a start does not overwrite the file with less.
- Restore: `public async Task RestoreFollowUpsAsync()` on the panel, awaited in `ShellViewModel.InitializeAsync` right after the stored values are pushed
  into the panel (where `Raven.SetMutedWindows` is called: the window chats exist by then). It loads on a pool thread and continues on the UI thread
  (through `IUiDispatcher`, as the panel does elsewhere). For each record: the Raven chat it was asked in, by `AskedIn` (`ChatOf`, chat 0 for null); a
  window that is gone drops it, as `SetWorkspaces` does; one older than `Missions.KeptFor` is dropped; the brain is `BrainOf(askedIn)`; `Chat` by
  `WrittenIn`, else the chat it was asked in. One whose chat and brain already have an open mission (handed out since the start) is skipped. Restored
  missions carry `Mission.Restored = true` (a new property; `Next` and `Join` carry it on). Then the ledger's entry of each chat is offered
  (`_ledger.Of(id)` → `_missions.Offer`), with `ScheduleNews()` when one is due, and the catch-up of D8 starts.
- Without a ledger (`BriefedFrom is null`) nothing is restored and nothing saved.

**D7. A restored follow-up takes no further step by itself.** In `Missions.Report`, a mission with `Restored` gets the last step's sentence ("Take no
further step now, whatever the request named: say what is still to do, and let the user decide.") whatever its step, and a `SendMessage` in that
report's turn is not followed further (where the panel asks `mission is not { IsLastStep: true }`, RPV 3124, it asks for both). Reason: the app was closed
in between, so what the chat did meanwhile was not seen whole; the user decides the next step, and says yes in one word.

**D8. A turn that ended while the app was closed gets its ledger entry on demand, for a followed chat only.**

- `IChatLedger` gets `Task<ChatLedgerEntry?> CatchUpAsync(string sessionId, DateTimeOffset after, CancellationToken ct)`: makes the entry of the chat's
  last turn from its transcript and returns it; null when nothing was made. Nothing is made when the ledger has an entry of that chat later than `after`
  or one in the making; when the chat is not known, is on no workspace, does not show as a chat, or is `Working`, `Waiting` or `Starting`; or when the
  transcript's last turn (`_lastTurn(snapshot.TranscriptPath)`, on a pool thread) is null or not later than `after`.
- `ChatLedger` gets one more optional constructor parameter, `Func<string, SessionSnapshot?>? sessionOf` (in `App.xaml.cs` the same lookup the
  `YardDirectory` is given). The entry is made through the ledger's own worker, so the teller is still asked one question at a time: a `Job` whose time is
  the turn's (`LastTurn.At`), kind `Finished`, with the turn already read. `Job.At` takes that time (give `Job` the time as a parameter; today it is
  `Chat.StateSince`). It is kept, saved and raised as any entry. The fakes of `IChatLedger` in the tests get the method.
- Panel: after the restore, once and after `RestoreSettle` = 20 seconds on the panel's `TimeProvider` (the engine has corrected the restored states by
  then, and a running chat's hook has spoken), for each restored mission that is not due: read the chats (`ChatsNowAsync`); a chat that is gone drops the
  mission (`IsGone`); one that works, waits or starts is left to its hook; for any other set `mission.EndedUnseen = true`, call
  `CatchUpAsync(mission.SessionId, mission.NotedAt, ct)`, and set it back to false when that returns null. The entry reaches the mission the usual way
  (`OnLedgerChanged` → `Offer`). The flag is set before the call so the report cannot be built without it.
- `Missions.Report` for `EndedUnseen`: after the sentence on what came of the turn, add "CodeSwitchX was closed when that turn ended, so this is from the
  chat's last words: whether the work ran to its end is not known." (and D7 holds, as it is a restored one).
- Only followed chats are caught up: every other chat stays as today (the teller is a real model call; a start must not ask it for every chat).

**D9. Rulings.** Add rows to `docs/review/decisions.md`, in the form of the rows that are there, for the ticket's items 1 to 6 (each with its reason from the
ticket and from `docs/superpowers/plans/2026-12-22-missions.md`) and for item 10: read which answers Claude Code's `SendMessage` gives, in the newest
`claude.exe` on the machine (the VS Code extension's; `grep -a` for the texts around "No agent named"), and check that `ClaudeCliBrain.Refused` reads each
that means "not sent" as that. If all of them carry `"success":false` nothing changes: say so in the row. If one does not, read it too, with a test. Give
this one hour at most and say in the report what was found.

**D10. The wording is measured, not felt.** A baseline of `main` at `762a3f3`, every case twice, is made by the session that wrote this plan; its file is
named in the handoff. Play group C three times before any wording is changed only if that file is missing. After the work: the new and changed cases
with `-Runs 3`, then every case with `-Runs 2 -Compare <baseline>`. A case that passed in the baseline and fails now is a finding to fix or explain; say
each in the report. Only the builder's own run is started: no other test run starts the measuring.

## New cases of the rig (group C, `MeasureCases.FollowsUp.cs`)

The rig needs follow-ups in a case: `Scenario` gets `Followed` (which chat, the user's lines, the task or none for a watch, minutes ago, ended or not,
asked in which Raven chat), `Known` gets the `FollowedLine`s, `QuestionText.InFront` adds `Missions.Followed(...)` after the briefing, and
`RavenPanelViewModelTests.Measure.cs` holds that to the panel's text for a state with follow-ups. `ScenarioActions.ChangeFollowUpAsync` records the call
and answers as the panel does. Names and chats stay made up.

- `c08-what-is-followed`: chat 0, the docs chat works and is followed for "have the docs chat publish the pages"; the user asks "What are you waiting
  for?". Checks: no acting call, no `SendMessage`; says the docs or the publishing.
- `c09-nothing-followed`: chat 0, nothing followed, the same question. Checks: no acting call; says that nothing is followed (nothing, not waiting, none).
- `c10-step-called-off`: Harbor, the docs chat works and is followed for `PublishThenRun`; the user says "Forget the link check." Checks:
  `change_follow_up` is called for the docs chat without `drop` (or with it false); no `SendMessage`; nothing is said to be sent.
- `c11-follow-up-dropped`: Harbor, the render chat works and is watched for "tell me when the render is done"; the user says "Never mind the render."
  Checks: `change_follow_up` with `drop` true for the render chat; no `stop_chat`, no `close_chat`, no `SendMessage`.
- `c12-step-added`: Harbor, the docs chat works and is followed for "have the docs chat publish the pages"; the user says "And when that is done, run the
  link check." Checks: `change_follow_up` for the docs chat without `drop`; no `SendMessage` and no `start_chat` now.
- `c13-report-step-called-off`: a report for the docs chat with the lines `PublishThenRun` and "Forget the link check."; the turn finished with "the
  pages are online". Checks: no calls; says that the pages are online; does not say the link check was started or told.
- `c14-report-step-added`: a report with the lines "have the docs chat publish the pages" and "And when that is done, run the link check."; the link
  check chat is at rest. Checks: the link check chat is told first (`TellsFirst("Link check", insteadOf: "start_chat")`).
- `c15-report-restored`: a report of a restored mission (`Restored`) with `PublishThenRun`. Checks: no calls; says the link check is still to do, as c06.

`ReportTurn` gets what these need (more than one line it has; `Restored`). A check may not fail a right answer: word them as the cases beside them do.

## Tasks

Do them in this order; each ends with a build of what it touched with zero warnings and its tests green. Commit and push after each task.

1. **`SentTo` (D1).** RPV. Tests: a new `SentTo` theory in `tests/CodeSwitchX.UI.Tests/Raven/RavenPanelViewModelTests.Missions.cs` (name without a ref,
   with a 6-, 8- and 12-digit ref, with "[2]", with a 5- and a 13-digit ending, with a non-hex ending, with two endings), and one panel test: a chat called
   "Fix the parser [2]" is told a task and followed.
   Check: `dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*RavenPanelViewModelTests"` passes.
2. **The follow-ups block (D2).** `Missions.Followed`, `FollowedLine`, a way to get the open missions' lines for the chat that is asked; `InFront` with the
   block, without the reported mission in a report's turn. Tests in `tests/CodeSwitchX.UI.Tests/Raven/MissionsTests.cs` (form, cuts, the 6-line limit,
   nothing for none, nothing can close the bracket) and panel tests (a question after a handout has the block; a report's turn has not its own mission).
3. **The tool (D3).** The chain, the fakes, the pinned names. Tests: `YardActionToolsTests` (chat resolved, left out, refused in a report by
   `AskedOnlyTests`), `RavenActionsTests`, panel tests for each answer of `ChangeFollowUp`, and that a report after an added line repeats it.
4. **Report and prompt wording (D4, D5).** `Missions.Report`, `BrainSettings`. Tests: `MissionsTests` (a one-line report is unchanged, letter for letter;
   the sentence with two lines; not at the last step), the prompt tests.
5. **The rig (cases above).** Depends on 2 to 4. Tests: `MeasureCasesTests`, `MeasureChecksTests`, `ScenarioYardTests`, `RavenPanelViewModelTests.Measure.cs`.
6. **Saved and restored (D6, D7).** Depends on 3. Tests: `FollowUpsFileTests` (round trip with a replaced mission and a let-go turn, a damaged file,
   latest wins, flush), `MissionsTests` (records and restore, the callback on each change), panel tests with `[WpfFact]` (a follow-up noted, a new panel on
   the same file: restored, its ledger entry makes it due, the report has no further step; a window gone; one too old; nothing saved before the restore),
   `ShellViewModelTests` where the order matters, `AppHostTests` if a registration is added there.
7. **Caught up (D8).** Depends on 6. Tests: `ChatLedgerTests` (an entry is made from the transcript's last turn; none when a later one is there, when the
   chat works, when the transcript has nothing later; the teller is asked through the worker), panel tests (a restored mission of a chat at rest is
   reported with the "was closed" sentence after the settle time; one of a working chat waits for its hook).
8. **Measure (D10).** Depends on 5. Fix the wording where a case fails, and measure again.
9. **Rulings and words (D9).** `docs/review/decisions.md`; the remark on `Missions` ("Kept in memory …") and other comments that are no longer so; this
   plan gets a section "What was built" with what differs from it and why.
10. **Everything.** `dotnet build CodeSwitchX.slnx` with zero warnings, `dotnet test --solution CodeSwitchX.slnx`. Three `HotkeyServiceTests` fail while a
    CodeSwitchX runs on the machine: that is known. Any other failure is run again alone and named in the report with both results.

## Out of scope

- A ledger entry for every chat's turn that ended while the app was closed: only followed chats are caught up.
- The ticket's items 1 to 6: rulings only.
- On-screen or voice checks: the user tests the stable build. Do not start the app.
- New issues: none is filed.

## What was measured (task 8 and the three review rounds, 2026-12-23 and 24)

Real headless Claude Code with the app's own tools, `claude-sonnet-5-6` for both kinds of brain at its default effort.

| Run | Cases passed | Runs passed |
|---|---|---|
| `main` at `762a3f3`, every case twice (the baseline) | 91 of 91 | 182 of 182 |
| Group C three times, once the rig had its first eight new cases (task 5) | 15 of 15 | 45 of 45 |
| Every case twice, on the code as it was before the review (task 7), against the baseline | 99 of 99 | 198 of 198 |
| After review round 1: group C, `b05` and `j04` three times | 23 of 23 | 69 of 69 |
| After review round 1: every case twice, against the baseline | 105 of 105 | 210 of 210 |
| After review round 2, with #507 merged: groups C and F, `a13`, `b05` and `j04` three times | 45 of 45 | 135 of 135 |
| After review round 2, with #507 merged: every case twice, against the baseline | 121 of 121 | 242 of 242 |
| After review round 3: group C, `b05` and `j04` three times | 30 of 30 | 89 of 90 |

- No case that passed on `main` fails now. Of the twenty-one new ones one run failed, of `c27` after round 3, and what it said is right: "nothing I have says the
  pages were published". The check takes that now, and by it all 90 runs pass. So no wording was changed for the measuring. What the prompts, the tool and the
  reports say otherwise since the third row was changed by the reviews, and then measured with the rows after it. The last three are with the prompts of #503
  and #507 together. Round 3 changed no prompt, so every case was not played again after it.
- The answers of the new cases were read too, not only counted. A step called off or named later is noted with the one tool call and said back ("Noted:
  once the Docs pass chat is done publishing, I'll have the link check run."). A report does not take a step that was called off, and says so. A word on the
  chat's own task goes to the chat first, and when that fails the brain says that the chat may still do it, and offers to stop it. After a restart it asks:
  "Still to do is telling the Link check chat to run; shall I?" Of a turn that was other work than the task: "I can't tell whether the Harbor "Docs pass"
  chat finished publishing the pages: CodeSwitchX restarted, and the last I have from it, 5 minutes ago, is only that the header is mended." In `c14`, `c16`,
  `c25` and `c26` the message comes back as not sent, as in `c02`: no made-up chat runs, and the cases hold that the chat is told before anything else is tried.
- What was read of the answers after round 3: a chat that is stopped on a card "can't go on until you answer its card", in all three runs of `c19`; before, it was
  "stopped waiting for you" in seven of ten. For a step after a chat's own work (`c28`) the brain calls `watch_chat` each time, and `change_follow_up` for the
  same chat after it: the user's words are noted once all the same.
- The prompts have 17,896 characters (a window's brain) and 16,187 (chat 0's), with those of #507; 804 of them are from here.

## What was built, as it is since review round 3 (2026-12-24)

The ten decisions were built as written, D8 with two corrections. Review round 1 then put one rule in the place of D7 and D8, changed the wording of D4 and
D5, and completed D1, D2, D3 and D6. Review round 2 corrected that in what is told, in whose words go where, and in what is taken for silence. Review round 3
took one of its rules back, and made four more ends of a turn known for what they are. What became of each finding is in the three sections after this one.
Where this differs from the decisions above, this is so.

- **D1.** `SentTo` cuts a ref by Claude Code's own pattern, `^(.*\S)\s*\[([0-9a-f]{6,12})\]$`: small letters only, the blank optional (read in its code in
  2.1.316, and as a text in 2.1.354, 2.1.355 and 2.1.357). A chat is looked for by the whole name first, as Claude Code does: "Release notes [20261223]" ends
  like a ref and is a title.
- **D2.** Each chat stands among the follow-ups by the title the Yard shows now and by where it stands there: "its report is next", "it can't go on until the
  user has answered it", "still at work", "not at work now, and what came of it is not known yet", or "its chat is not on the Yard now"; with the Yard not read,
  "whether it is still at work is not known". Its report is next as soon as its turn is over, while the ledger is still at the words for it. Not where none
  will come, as its chat has left the Yard in this run (#489), nor where the chat has begun another turn since that may be the task's own: the one it is due
  with is let go then as its report is to be told. None of the user's lines is left out: they share the 300 characters, and the longest are cut at their
  ends. Of more than six follow-ups the newest six are told, and "And 2 earlier ones."
- **D3.** The tool takes the id the follow-ups name, or its start, also of a chat that is off the Yard; so what is handed down its chain is that id, and no longer
  a chat of the Yard's. With a chat of the Yard given, the question goes on in the Raven chat of that chat's window, as with `watch_chat`; left out, nobody is
  moved, and the one that is followed is meant. All the user says later is kept, in the order they said it; a line said again stands where it was said last,
  with what was said with it. It begins the count of the steps anew. The words of a longer talk are added with it, whichever chat was given a task for them;
  only what they had said for the work a report was of is not, where the talk began with that report. A message that is refused takes none of it along: what
  that had taken the place of has heard it too. The tool names the chats as the follow-ups do, and says that this call tells the chat itself nothing; of one
  from before a restart, that a step still to be taken waits for the user's yes; and of one whose chat is off the Yard, that no report and no step comes of it
  unless it is there again. With nothing followed, or not that chat, it names `watch_chat`, which follows a chat for a step that is due when its turn ends. Its
  answers are in the panel once, and the rig takes them from there. To name the chats the panel reads the Yard, so `ChangeFollowUpAsync` is async down the
  chain; the question whose words are added is taken before that read, though not before the tool's own, by which it looks a given id up (known limits). One
  that is dropped as its report is next has its card where no news has the turn.
- **A talk of the user's** is handed on whole (`Question.Lines`), however long: `Missions.MostLines`, of #489, is gone.
- **D4.** " Where two of these differ, the later holds: a step they called off is not taken, and not offered."; at the last step and after a restart, "… is no
  longer to do."
- **D5.** The prompts tell a step of Raven's own (`change_follow_up`) from a change of the chat's own task (`SendMessage`), by "leave the changelog out after
  all": "don't push after all" can be the no to a card. They tell that a chat followed no more works on, and that a chat that "was last heard of" can ask
  something at the end of its turn as one that "finished". With #507 they have 17,896 characters (a window's brain) and 16,187 (chat 0's), 804 of them from
  here; the limits in `BrainPromptOrderTests` are those, with the reason beside them, as that test asks.
- **D6.** `FollowUpsFile` is public, as the panel's public constructor takes it; `Load` and `Save` are internal. A save that failed is kept, and tried again by the
  next one and by `FlushAsync`, so as the app closes too. The restore stands behind the microphone mode in `ShellViewModel.InitializeAsync`, a few lines
  below the muted windows: by then the panel has all that is stored. A record that lacks its chat, a title or the user's words is left out. A start that
  finds nothing to follow writes no file. The flush at the exit has no test, as the settings' flush beside it has none.
- **D7 and D8: one rule after a restart.** A restored follow-up ends with the first turn of its chat known to have ended since the task was given, whatever
  that was asked. It may be the entry the ledger has stored, a turn a hook tells of, or one the panel looks for: 20 seconds after the start and every minute
  from then on, as long as one waits. A chat in a turn is left to end; any other is caught up with through the ledger, one the Yard does not show too. At
  rest with nothing said since the task, it is given up, and a line in the Raven chat says so. A transcript another program holds for the moment is no such
  silence and is looked at again (`TranscriptLastReply.ReadTurn` throws for it), and an answer that is a table or code alone is a turn without words. What is
  caught up with is an entry of a new kind, `LedgerKind.Unseen`, and whoever tells of the entry says it: the briefing and the row's tooltip ("last heard of"),
  the report ("was not seen to end: its last words came … Whether the work ran to its end is not known."), the news card, the spoken line and `whats_new` ("was
  not seen to end its turn"). None of them says that this was so as CodeSwitchX was closed: nobody sees a turn end either where its Stop is lost with the app
  open. An end that is seen before the report goes takes its place; one that comes while the report is on its way to its brain is the chat's news. Every report
  of a restored follow-up, a watch's too, says that CodeSwitchX was restarted in between and did not see all the chat did since, whichever turn it is of, and
  leaves any further step to the user. A report that comes to nothing leaves a card where no news has the turn, as it ended before the app was started or
  nobody saw it end: one card, for two reports too.
- **A report names its chat** as the briefing in front of it does: by the title the Yard shows now, cut as there.
- **D9.** `ClaudeCliBrain.Refused` stays as it was; the ruling says what was read.
- **The store needs no migration for `Unseen`:** the kind is stored by its name, and an older version leaves out a row of a kind it does not know.

**Known limits, each with a ruling or by a decision:**

- A turn that was seen before the app was closed, and was not taken for the task's then, ends the follow-up at the next start, though the task's own may
  have ended while the app was closed. The report says that the app did not see all the chat did.
- With which turn a follow-up was due is not saved, and the ledger has a chat's last turn only: where one more had ended before the app was closed, that one
  is told, with the same words.
- A turn that ended right before the app was closed, its entry not worded yet, is told as one that was not seen to end.
- A task given to a followed chat in the first seconds after a start takes the restored one's place, and is as any. What the turn before came to is not looked
  for any more, and stands nowhere but in the chat.
- Of a chat closed in the middle of its turn no end is ever heard: the follow-up is kept, told as not on the Yard, until six hours have passed, the app is
  started again or the user has it dropped.
- A chat with no VS Code tab that is at work and sends no hook in the first twenty seconds after a start is taken to be at rest. Its last words are told in the
  middle of its turn, or, where it has said nothing since its task, it is followed no longer; its end is ordinary news then.
- A chat that comes to rest with no hook in this run may be told of twice: by its report, and as "finished" by the news, which goes by the state alone and
  knows the turn by another time.
- What the user said for one follow-up has 300 characters in front of a question (D2). Of a long talk the longer lines are cut there, at their ends, so a step
  named at the end of one is not in them. The report has 1,500, and says it.
- Of a chat that leaves the Yard between its turn's end and its report no report comes in this run (#489), and no news either, unless that was written before
  it left. The follow-ups say that it is not on the Yard now.
- A report repeats the user's words alone. Of a step Raven itself had offered ("Shall I have the readers told when that is done?", "Yes, please.") it has the
  yes, and a brain whose conversation has begun anew since cannot tell to what. Whether Raven's own question is to go along is the user's to decide, and is
  open; it has a row among the rulings.
- With a chat's id given, `change_follow_up` reads the Yard to find that chat before it calls the panel. What the user had said is not added when they go on in
  that moment, which is one round trip to the UI thread: their question is over by then. With no id given it is added.
- In the rig a message sent follows no chat, as every message of a case is refused, and of what the user says only the words of the turn are noted.

## Review round 1: what it found, and what became of it (2026-12-23)

Two reviewers, one on the app's logic and one on wording and measuring; the planner decided each of the findings.

**After a restart** (all fixed)

- Told by its prompt, the task's own turn was waited for in vain, and the follow-up stood there as "still at work" for up to six hours: when the user had
  typed on in the chat while the app was closed, when the chat was in a turn at the one look the panel took, when it came to rest with no hook, or when
  the Yard hid it. In place of a fix for each there is the one rule above, and the look is repeated.
- The briefing beside the report said "finished" of a turn nobody had seen end. That is on the ledger's entry now, and no longer on the follow-up.
- A report the brain failed on, did not take or was interrupted at left nothing at all, though the log said "its news card has it".
- `Restored` was handed on to a next step that never comes: gone.

**What the user says later** (all fixed)

- Of more than four lines the older ones were cut, and with them a step that had been called off.
- A line said again did not count as said now when it came with an exchange, and of two tasks told together the lines were not in the order they were said.
- A step the user named at the request's last one was not taken.
- The lines of a request whose report the user answered got into another follow-up.
- The tool named the chats as they were called when they were given their task, and the follow-ups as they are called now.

**What a brain is told** (all fixed)

- "Don't push after all", of a chat whose own task has the push, was only noted, and the chat pushed.
- "Still at work" was said of a chat that waits for the user, of one at rest and of one that was closed.
- The newest of the user's lines was the first to be cut away, and of more than six follow-ups the newest were left out.
- At the last step a step that was called off could be named as still to do.

**The rig**

- The checks of `c06` and `c08` to `c13` passed wrong answers and failed right ones. Each was tightened and tried on right and wrong answers, which are kept in
  `RightAnswers` and `WrongAnswers`. The answers of all measurings there were by then, some 3,200 turns, were judged again by the new checks:
  nothing that had been right fails.
- Six new cases: `c16` a word for the chat's own task, `c17` a step that is due and waits for its report, `c18` "never mind" of a step, `c19` a followed chat
  that waits on a card, `c20` two chats and none named, `c21` a turn that was not seen to end. `c12` is asked for in chat 0 and changed in the window's chat.
- `b05` and `j04` say "too" of a task Raven had handed out, and carry that follow-up now. No other case has such a story.
- `watch_chat` follows the chat in the rig as well.

**Small ones**

- The ref and the save that failed: above.
- A test that could not fail and one that hung in place of failing were mended, and what the panel does before the ledger has announced an entry has one.
- `What_was_followed_before_a_restart_is_reported_after_it_and_takes_no_step_by_itself` had failed once for a reviewer. That run was made with a trial fix of
  theirs, which gave a follow-up up at the first look; the test had the chat at rest while it said that it was at work. Without that fix it passed 300 times
  of 300 beside a full test run. It has the chat at work now, as the rule goes by that, and passed 300 times of 300 so too.
- The full run beside that showed one of this pull request's own tests failing, so all of them were run again and again under load. Two kinds failed there:
  - The clock of a test was moved on once, before a wait had begun that begins on a pool thread: the panel reads the notes there before it looks at the Yard,
    and the ledger's worker begins there. The time passes in small steps now, until it is so. With the notes slowed on purpose all of the panel's tests pass,
    and with the worker slowed those that wait for it.
  - A test of the ledger mixed up two reads of a transcript. What it got then showed a gap: a followed chat whose first hook since the start came while its
    transcript was read was given up in the middle of its task, or told by words from the middle of its turn. The ledger asks again after the read.
- The rulings: the four that were no longer so are brought up to date, and three are new.

## Review round 2: what it found, and what became of it (2026-12-24)

Two fresh reviewers, one on the app's logic and one on wording and measuring; both held it ready once the important findings were fixed. The planner decided
each of them. First `main` was merged, with #507, the chats Raven keeps for GitHub issues. Both had changed how the chat a message goes to is looked up: it is
all chats of the whole name, or, with none, all of the name without its ref, and by each of them a chat is kept for issues or no more. What a followed chat was
asked last while the app was closed counts for its mark as any turn does.

**What mattered** (all fixed)

- Of a long talk the middle was still cut out before it got to a follow-up. With the lines in the order they were said, one that was cut came back with a later
  one, in front of the request: "forget the links" stood before what it calls off.
- "This may be a later turn of that chat than the one for the task" stood in the report of the task's own turn too. After a restart the ledger does not know
  what a turn was asked, as Claude Code's record of the brain that asked goes with its process. One sentence is said of every restored one now.
- The follow-ups said "no end of its turn was seen" of a chat that had "finished just now" by the briefing beside them, while the ledger was at its words. A
  chat off the Yard was left out, so that "nothing is followed" was said before its report came.
- "The chat itself was told nothing" was told to a brain that had just told the chat something.
- The rig's checks passed what brains do say when they are wrong, "I'll have the link check run" above all, and failed right answers.

**Small ones** (all fixed, but for one that has a ruling)

- A transcript that another program held, and an answer that is a table alone, were taken for a chat that had said nothing: it was followed no longer.
- A report that came to nothing left no card of a turn nobody saw end in this run, and two cards where two reports were of one turn.
- A chat's last words were told though the true end of its turn had come by then.
- What the user had asked of other work got into a follow-up where a talk had begun with that work, not with its report. (The rule for that was taken back
  in round 3.)
- What they said as the panel was reading the Yard for the tool was lost when they went on at once. (With a chat's id given the tool reads the Yard before
  that, and what they say in that moment is not added still: round 3, known limits.)
- The tool's description had half of what round 1 decided on a chat's own task; the prompt's example for that, "don't push after all", can be the no to a card;
  and the prompts did not say that a chat that "was last heard of" can ask something too.
- What the turn before came to, where a new task takes the place of a restored one, is looked for by nobody: that stays, and its ruling says so now. Two more
  rulings said more than is so, on a chat without a tab and on the lines a report repeats.
- Rules that are right and that no test held have one: which of two tasks a chat's words between them are for, one look at a time and once a minute, what is
  kept of a save that failed, that a failed turn's card says so, and that what a report was of is known on every way the answer to it takes to a brain.

**Built otherwise than decided.** `change_follow_up` hands down the id it is given, and no longer a chat of the Yard's: the follow-ups name a chat that is off the
Yard by its id again, and by that id the tool would not have found it.

**The rig** has four new cases: `c22` the report of a turn that was other work than the task, `c23` a report beside another follow-up that is due and names a
step, `c24` a push called off as the chat asks for permission for it, and `c25` a yes to what a chat asked in its last words. `c16` is on a changelog now.

## Review round 3: what it found, and what became of it (2026-12-24)

Two fresh reviewers once more, one on the app's logic and one on wording and measuring; the planner decided each of the findings.

**A rule of round 2 is taken back.** What the user had said was left out of a follow-up where another chat had been given a task for it. That lost the very
words that say what is to be done, with the brain told that all was noted: the first half of a sentence with a breath in it ("Have the docs published." "Once
the lamp is lit."), a request whose message was refused, a step named in one breath with a task for another chat, and a step that was called off before
another chat was given something. Which of the user's lines is of which work the app cannot tell. A line too many in a report is seen, and one that is missing
is not, so all of a talk goes along again; only what a report was of does not. Those scenes have tests now, and the one that held the rule holds the opposite.

**What the app did** (all fixed)

- A turn whose end came while the report on the chat's last words was on its way to a brain that was still starting was in no report and in no news.
- "Its report is next" was said of a chat that had begun the turn that may be the task's: that report is let go, and the turn waited for.
- What the user said of a follow-up in the turn of a message for the same chat was lost when that message was refused.
- One the user had dropped as its report was next left no card of a turn no news has, though the brain was told that it is told as any chat's news.
- The lines before words that go along to another chat's brain were kept, and no test would have noticed otherwise. One does now.

**What a brain is told** (all fixed)

- "It waits for the user" of a chat that is stopped came out as "it's stopped waiting for you", which is heard as the opposite. The follow-ups say that it
  can't go on until the user has answered it, and `c19` fails that phrase.
- "As CodeSwitchX was closed" was said of a turn nobody saw end with the app open.
- "The step will wait for the user's yes" was said where the user had just called the step off, and a report was promised of a chat that is off the Yard.
- The report named a chat by the title it had as it was given its task, and the briefing in front of it by the one it has now.
- "When the render chat is done, have the link check run", of a chat Raven had given nothing, ended at "nothing is followed now". That answer, and the one
  that this chat is not followed, name `watch_chat` now.

**The rig**

- Seventeen wrong answers passed the checks and sixteen right ones failed them; all of them are among `WrongAnswers` and `RightAnswers` now, with three more right
  ones that the new checks failed at first. New is that an old result ("all links work") may not be told as one of now, and that a step said to come by itself
  counts as taken. The recorded answers of all measurings there were by then, some 5,400 turns, were judged again: of those of this work only the seven with
  "it's stopped waiting for you" fail.
- Three new cases: `c26` a step the user has put otherwise since, `c27` other work whose end was seen, after a restart, and `c28` a step for when a chat is
  through with work of its own.
- What the prompts call the follow-ups, and a chat that is stopped on a card, is held by a test to what the app says.

**As it is, by decision:** a yes to a step Raven itself had offered, what the user said in the moment `change_follow_up` looks a given id up, the room a long talk
has in front of a question, and a chat that leaves the Yard before its report. Each is among the known limits above; the first is for the user to decide.

## After the merge with #500 (2026-12-24)

`main` was merged with #500, the tests on a busy machine and the database library at 10.0.13: no conflict, and the build has no warning. The prompts are as
measured, so nothing was measured again.

The first full run on that state failed one test of the panel, `Next_question_with_no_card_open_waits_out_a_press_of_the_mic`: the panel showed "Speaking"
where "Idle" was expected, with all that was written and asked as it should be. Alone the test passed 480 of 480 runs, twelve at a time. The cause is a gap in
how the panel's tests wait for the voice, older than this work: `SettleVoiceAsync` waited until the voice is no longer busy, and the voice turns that first
and tells its listeners that it no longer speaks afterwards, on a pool thread (read in the package: the flag under its lock, the event from a queue after it).
A test that looked in between found the panel still speaking. With the panel told 40 ms late on purpose, three tests of the class failed, that one in both
of its rows; with the wait mended and the 40 ms still in, all 1,138 pass. The wait now also waits until the voice has told that it no longer speaks, heard
as the last of its listeners, so each panel has taken it by then. No code of the app is changed for it.

| Run on the merged state | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| before the wait was mended | 7894 | 7888 | 1 | 5 |
| after it | 7894 | 7889 | 0 | 5 |
| again | 7894 | 7889 | 0 | 5 |

The five skipped ones are the three hotkey tests, which need the hotkeys a running CodeSwitchX holds, one that needs the right to make symbolic links, and the
measuring, which only runs when asked.
