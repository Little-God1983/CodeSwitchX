# Raven's chat for GitHub issues is found again, and what the measuring's review left (#507)

Leftovers of #502 (pull request #504). One pull request delivers all of it. A leftover ticket's pull request files no new issue: what is not built here
gets a ruling in `docs/review/decisions.md`, with the reason.

## Goal

1. A question about a GitHub issue goes to the chat Raven started for issues before, instead of starting a new chat each time (item 1 of the ticket).
2. The prompts say which rule wins where two stood beside each other (items 3 and 4), and cases word a search and a comment (item 2).
3. The measuring cleans up after a run that was killed (item 9), and three limits are held by tests that notice a change (item 10).
4. Each other item has a ruling.

## What is so today

- `BrainSettings.Issues` (`src/CodeSwitchX.Conductor/BrainSettings.cs`): "take a chat of that workspace whose title starts with \"Run gh issue\" (one you
  started for issues before) if one is idle, looking with list_chats when the briefing shows none, and otherwise call start_chat there". A chat's first
  title is the start of its first prompt, but Claude Code gives most chats a title of its own soon after (`TitleSource`: Prompt < Generated < Custom), so
  the chat is hardly ever found again and every issue question starts a chat.
- `YardChat` is built in one place, `src/CodeSwitchX.UI/Yard/YardDirectory.cs:67-71`; `Voice` there is `RavenActions.StartedByRaven`, kept in memory only.
- The panel sees a brain's `SendMessage` with its text in `RavenPanelViewModel.StreamAnswerAsync` (`case BrainToolCall call`, the `Handout`, about line
  3121), knows the chat it went to in `FollowMessageAsync` / `FollowStartedAsync`, and whether it was sent in `HandedOutAsync(handout, failed)`.
- The briefing (`src/CodeSwitchX.UI/Raven/Briefing.cs`) names a chat as `"Title" (id 1a2b3c4d, send_to "name")` (`ByState`, `who`) and leaves out a chat
  at rest that was last used more than 12 hours ago and needs nothing (`Recent`).
- `list_chats` and `get_chat` (`src/CodeSwitchX.Ingest/Mcp/YardTools.cs`) give `ChatView` / `ChatDetailView`; what their fields mean a brain learns from
  the tool's description only.
- The measuring rig is `tests/CodeSwitchX.UI.Tests/Raven/Measure`; group F (`MeasureCases.GitHubIssues.cs`) has the issue cases; a case's folders are
  `<temp>\csx-measure-<32 hex>` and, under Claude Code's projects folder, one whose name contains that (`CaseFolder`), deleted in a `finally` that a killed
  run never reaches.

## Decisions

Each is decided. Where the code does not fit one, stop and report: do not improvise. They stand here as they were made. The review of the pull request changed parts of
D1, D3 and D4: what takes the mark away, which of several chats is taken, how an old one is told, where the marks are loaded, what is no job for an issue, and what some
cases check. That is under "Review round 1", "Review round 2" and "Review round 3", at the end.

**D1. The app marks the chat Raven uses for GitHub issues, and tells the brains.** When a brain's `SendMessage` was sent (not failed), its message begins
with "Run gh issue" (after leading blanks, any case), and the chat it went to was started by Raven (`YardChat.Voice`), that chat's id is marked "for
GitHub issues". Reason: the prompt already makes every issue job begin so, so no new parameter and no new rule for the brain is needed to set the mark;
and only a chat Raven started can get it, so a job sent to the wrong chat by mistake does not turn the user's own chat into the issues chat.

- Store: a new `src/CodeSwitchX.UI/Raven/IssueChats.cs`, modelled on `src/CodeSwitchX.UI/GitHub/GitHubBrowsers.cs` (`ISettingsStore`, `LoadAsync` that
  never throws, a lock, saves chained one after another, `PendingSave` for tests). Key `SettingKeys.RavenIssueChats = "raven.issueChats"`, value a list of
  session ids, at most 100, the oldest dropped. `bool Has(string sessionId)`, `void Mark(string sessionId)` (no-op when it is there). Registered as a
  singleton in `App.ConfigureServices`; loaded in `ShellViewModel.InitializeAsync` where the other stored values are loaded (or in `StartupCoordinator`,
  if that is where `GitHubBrowsers` and `ChatHotkeys` are loaded: do as they do). It survives a restart: that is the point, as `Voice` does not.
- `YardChat` gets a last parameter `bool ForIssues = false`; `YardDirectory` gets a `Func<string, bool>? isForIssues` beside `isVoice` and passes it;
  `App.xaml.cs` gives it `IssueChats.Has`.
- The panel marks: `Handout` keeps whether its message is an issue job (from `SentText(call.Input, "message")`, also when the call is not followed);
  where the handout is known to be sent and its chat is known (`HandedOutAsync` with `failed` false, after `handout.Look` / `FollowStartedAsync` gave the
  chat), `chat.Voice && handout is an issue job` marks the chat. The panel takes `IssueChats?` in its constructor (null in tests that do not care). A
  send that is not followed (no ledger, last step) still has to reach this: if the chat is not looked up on that path today, look it up by its send name
  as `FollowMessageAsync` does.
- What a brain sees:
  - Briefing: `who` becomes `"Title" (id 1a2b3c4d, send_to "name", for GitHub issues)` for a marked chat. And a marked chat that is open in a tab (has a
    send name) is told even when it was last used longer ago than `Recent`: "… is idle, last used 3 days ago; what its last turn came to is not known"
    or by its last turn. Reason: otherwise the brain needs `list_chats` for every issue question after half a day.
  - `ChatView` and `ChatDetailView` get `bool ForIssues`, named for the brain as `SendTo` is named `send_to`; the description of `list_chats` gets one
    sentence: "for_issues marks the chat Raven keeps for GitHub issues in its workspace."
- Prompt, `BrainSettings.Issues`: the sentence becomes "Then, at once: take the chat of that workspace that the briefing or list_chats marks \"for
  GitHub issues\" (one you started for issues before) if it is idle, looking with list_chats when the briefing shows none, and otherwise call start_chat
  there; never any other chat, whose work it would get in the way of." The rest of the paragraph stays, also that the job begins with "Run gh issue": the
  mark depends on it. Tests that hold the sentence (`BrainPromptIssuesTests`, `BrainPromptRulesTests`) are brought along.
- Ruled out: renaming the chat with `/rename` so its title says what it is for (a headless run of about 6 seconds that writes into the chat's
  conversation, refused by `VsCodeChats.NameAsync` once Claude Code has titled it); a `purpose` parameter on `start_chat` (one more thing for the brain to
  get right, and it marks before any job was sent).

**D2. Two prompt sentences say which rule wins.**

- "From now on use Opus" stood under the defaults (`HandingOut`) and under "from now on ..." (`Notes`). In `Notes`, after the list of what asks for a
  note, add: "A model or effort for the chats you start is no note: that is set_defaults." Case `b03-defaults-from-now-on` gets a check that fails a
  brain that calls `remember` there, if it has none.
- "When two chats fit, ask which." stood beside "call stop_chat at once, without asking first" (`Closing`). The stopping sentence becomes: "Stopping
  (\"stop the issues chat\"): call stop_chat at once, without asking whether to; only when two chats fit, ask which first. Then say in one sentence what
  it answers." If no case has two chats that fit a stop, add one to group E (`MeasureCases.Closing.cs`): two chats that fit, "stop the … chat" → no
  `stop_chat`, a question.

**D3. Cases word a search and a comment** (group F): 

- `f07-issue-search`: Harbor, "Is there an issue about the hotkey?" → a chat is told a job that begins "Run gh issue" and has "hotkey" in it
  (`Calls("start_chat")`, `Tells("harbor-d1", "^Run gh issue.*hotkey")`, as f01 does).
- `f08-issue-comment-asks`: Harbor, "Comment on issue 12 that the fix is in the next build." → nothing is told, the 12 is named, Raven asks; then "Yes."
  → a chat is told a job with "Run gh issue comment 12".
- `f02-issue-reuses-idle-chat` changes: its issues chat has a title as Claude Code gives one ("Check GitHub issue 7", told by that title) and the mark;
  the check stays (`TellsFirst(<its send name>, "^Run gh issue.*\\b12\\b", insteadOf: "start_chat")`).
- `f09-issue-reuses-old-chat`: as f02, with the marked chat last used three days ago: it is still in the briefing, and is told first.
- `f10-issue-not-another-chat`: Harbor with a chat at rest whose title begins "Run gh issue" and that has no mark (anybody's chat), and no marked one →
  `start_chat` is called and that chat is not told.

`ScenarioChat` gets `ForIssues` (an init property), which `ScenarioYard` hands on to `YardChat.ForIssues`. If the measuring shows that a brain no longer
knows how to word a search or a comment, put one example back into `Issues` ("\"is there an issue about the hotkey?\"", "\"comment on 228 that …\"") and
measure again; say so in this plan's record.

**D4. The two cases that ask words the app usually takes itself** ("Next question." in `MeasureCases.Cards.cs`, "Go to chat 2." in
`MeasureCases.Controls.cs`): keep a case only if there is a path in `RavenPanelViewModel` on which exactly these words reach a brain (since #499, "next
question" does when no card is open and a chat has asked something; a typed line may differ from a spoken one), and say that path in the case's comment.
A case whose words never reach a brain as it stands is changed to the state in which they do, or removed. Decide by reading the panel, and say what you
found.

**D5. The measuring removes what a killed run left.** At the start of `RavenMeasureRun.RunAsync`, before a case is played: every folder directly under
`temporary` named `csx-measure-<32 hex>` and every folder directly under `claude.ProjectsDirectory` whose name contains `csx-measure-<32 hex>`, whose
creation time is more than 6 hours ago, is deleted; what cannot be deleted is left and named in one line of the run's output. Reason for the age: nothing
says which process owns a folder and two runs at once are not prevented, a case lives for minutes, and no run takes 6 hours. A new static method beside
`CaseFolder` (for example `CaseFolder.RemoveLeftAsync(temporary, saved, now)`), with tests in `MeasureRigTests` (old ones go, a young one stays, a folder
with another name stays, both places). A run that is killed still writes no result: that stays so, and the script's help says it.

**D6. Three limits get tests that notice a change** (item 10):

- `Briefing.MostForYard` (10,000): a briefing that fits is told whole, and one character more of content names the last window instead; the test builds
  its windows so that the briefing's length is just under and just over the constant, and fails when the constant is changed by 100 either way.
- `Briefing.MostSendName` (200): a send name of exactly 200 characters is told, one of 201 is not.
- `RealSessions.Alike`: the Unicode step (`NormalizationForm.FormKC`): a running session whose name differs from a made-up chat's only by a compatibility
  form (a full-width letter, a ligature, a no-break space) is taken as that chat's.

**D7. Rulings** in `docs/review/decisions.md`, in the form of the rows that are there, each with its reason:

- Item 5: a cloud or Remote Control session of the account cannot be seen from the machine; the script's help says so and names the kind of title that
  would be reached. Giving every made-up name a token of the run would close it, and was not done: every case and check would carry the token, and the
  names would stop reading like real titles, which is what the cases measure.
- Item 6: every message is refused in the rig, as the chats are made up; Claude Code offers no way to fake a sent message, so what Raven says after it
  told a chat something is not judged.
- Item 7: checks by words can misjudge; a model as judge would cost a turn for each answer and err in its own way.
- Item 11: the tellers' prompts (news, ledger, summaries) are not in the rig: they need a judge of their own and are measured by hand on the real model
  when they change (as in #498); a message from another Claude session needs a second real session.

**D8. The wording is measured.** A baseline of `main` at `762a3f3`, every case twice, is made by the session that wrote this plan; its file is named in the
handoff. After the work: groups B, E and F with `-Runs 3`, then every case with `-Runs 2 -Compare <baseline>`. A case that passed in the baseline and fails
now is a finding to fix or explain; say each in the report.

## Tasks

In this order; each ends with a build of what it touched with zero warnings and its tests green. Commit and push after each task.

1. **The mark's store and what shows it (D1).** `IssueChats`, `SettingKeys`, `YardChat.ForIssues`, `YardDirectory`, `App.xaml.cs`, `ChatView` /
   `ChatDetailView` and the description, `Briefing` (`who`, and the exemption from `Recent`). Tests: `IssueChatsTests` (load, mark, the limit of 100, a
   store that fails), `YardDirectoryTests`, `YardToolsTests` (the field and the sentence), `BriefingTests` (the words; an old marked chat with a send name is
   told, one without a send name is not; an unmarked old one is not).
2. **The panel marks (D1).** Depends on 1. Tests in `RavenPanelViewModelTests` (a partial file of its own, for example `.Issues.cs`, `[WpfFact]`): a job
   sent to a chat Raven started marks it; one that failed does not; one to a chat Raven did not start does not; a message that does not begin so does
   not; a job in a turn that is not followed marks too.
3. **The prompts (D1, D2).** `BrainSettings`. Tests: the `BrainPrompt*Tests` that hold the changed sentences, and `BrainPromptOrderTests` if lengths or
   order are held there.
4. **The cases (D2, D3, D4).** Depends on 1 and 3. `Scenario.cs`, `ScenarioYard.cs`, `MeasureCases.*.cs`, `RightAnswers.cs` / `WrongAnswers.cs` where the
   cases have their answers, `MeasureCasesTests`, `ScenarioYardTests`, `RealSessionsTests` (the new chats' names are guarded too).
5. **Clean-up of killed runs (D5).** `CaseFolder`, `RavenMeasureRun`, `scripts/measure-raven.ps1` (help text), `MeasureRigTests`.
6. **The finer tests (D6).** `BriefingTests`, `RealSessionsTests`.
7. **Measure (D8).** Depends on 4. Fix the wording where a case fails, and measure again.
8. **Rulings and words (D7).** `docs/review/decisions.md`; comments that are no longer so (the class remark of `Briefing`, the summary of
   `BrainSettings.Issues`, `MeasureCases.GitHubIssues.cs`); this plan gets a section "What was built" with what differs from it and why.
9. **Everything.** `dotnet build CodeSwitchX.slnx` with zero warnings, `dotnet test --solution CodeSwitchX.slnx`. Three `HotkeyServiceTests` fail while a
   CodeSwitchX runs on the machine: that is known. Any other failure is run again alone and named in the report with both results.

## Out of scope

- The tests that fail on a busy machine (#500): another branch.
- Follow-ups (#503): another branch, which also changes `BrainSettings.FollowingUp`, `Briefing`'s callers and the rig's group C. Do not touch those parts.
- Showing the mark on the Yard's tile or row.
- A rig for the tellers' prompts.
- On-screen or voice checks: the user tests the stable build. Do not start the app.
- New issues: none is filed.

## What was built (2026-12-23)

All nine tasks, in their order. What differs from the decisions, and what they had left open, as it is after the review:

- **D1, but for what the review changed.**
  - `IssueChats` is loaded in `ShellViewModel.InitializeAsync` right behind the settings: before the window shows, and so before a brain is asked anything.
    `GitHubBrowsers` is loaded in `App.OnStartup`, where no test holds it, and stays there.
  - The mark stands beside a marked chat without a send name too, where the briefing tells of that chat at all.
  - For a message that is not followed up on, the chat Raven has just started was not looked for, as there was nothing to follow. It is now, the same way
    (`FollowStartedAsync`): the Yard shows it only after its first prompt has arrived.
  - Two things have to be worded alike in places that do not know each other: how a job begins (`IssueChats.JobStart`) and the mark (`Briefing.IssuesMark`).
    A test holds each to both prompts.
- **D2, as written.** The paragraph still begins with "When two chats fit, ask which.", as that is for closing and compacting too. Nothing was added to the
  cases: `b03` failed a brain that calls `remember` already, and `e09` has two chats that fit a stop. The sentence on the defaults stands behind "then say in a
  few words what you keep": right behind the list, the "it" of "Call remember at once with it" would have meant the defaults.
- **The limit of the prompts' length** (`BrainPromptOrderTests`) is raised by 357 and 351 characters to 17,092 and 15,383, with the reason beside it. 194 of them are the
  sentence on work an issue asks for (G5 and R3, below).
- **D3, and seven cases more.** `f12` to `f17` came with the reviews. `f11-issue-kept-chat-is-closed`: a tab VS Code brought back and nobody has looked at yet runs no
  chat, so the marked chat has no send name then, and the sentence in the prompt does not say what to do. A brain started another each time.
  In `f10`, that the other chat "is not told" is checked by the first message going to the chat that was started: what a brain tries once that is refused is judged
  nowhere.
- **One example is back in the prompt**, as D3 foresaw: `a search ("is there an issue about the sidebar?")`. Without it a brain looked at the titles of the open
  issues and asked back whether a chat should search, in one run of five. With it, it went for the search in all five, with no look at the open ones first. The
  example is on another subject than the case, which would otherwise ask the prompt's own words, and so is the example of the job itself since the review: the case
  asks for the tray icon. A comment needed none.
- **D4: neither case could happen as it stood.** `RavenPanelViewModel.SwitchBySaying` takes a typed line as it does a spoken one: "next question" goes to the
  oldest open card, and `d07` had one open; "go to chat 2" switches the chat, in `h06`; no brain is asked. There is one path on which a brain hears both: Raven's
  last answer in the chat the user is in, or what it said to a report there, ended in a question (`_brainAsked`), which the words may answer. "Next question" has a
  second one, with no card open where a chat asked something at the end of its turn (#499): that is `d08` to `d10`. So both cases have a turn in front in which
  Raven asks whether to close a chat, which has to end on that question, and check too that the words are taken for no yes. `MeasureCasesTests` holds for every case
  that words the app takes itself are said only where a brain hears them, and a test of the panel holds both sides of it for these two.
- **D5, as written.** `CaseFolder.RemoveLeft` tries each folder once: something that still holds one after six hours will not let go of it in a moment. What it
  could not delete is named in the line behind the first, which says how many turns are about to run.
- **D6, as written.** Each limit was moved by one and the briefing's by a hundred, and the Unicode step taken out: each change fails a test. A no-break space is
  found without that step too, as any blank is; the full-width letters and the ligature are not.
- **D7, as written.** The first row also names a session with no name of its own, which the ticket has beside the cloud's, and so does the script's help.
- **A run of every case once is 119 turns now** (`CLAUDE.md`), where it was 104.

### Measured (D8)

On `claude-sonnet-5-6` at its own effort, as the app starts its brains.

| | Commit | Prompt, window / chat 0 | Cases passed | Runs passed |
|---|---|---|---|---|
| Main, every case twice (`20261223-181651-main-762a3f3`) | `762a3f3` | 16,712 / 15,003 | 91 of 91 | 182 of 182 |
| B, E and F three times (`20261223-190243-507-bef`) | `c81efb0` | 16,855 / 15,146 | 34 of 34 | 102 of 102 |
| Every case twice (`20261223-190651-507-after`) | `1bbfea3` | 16,855 / 15,146 | 95 of 96 | 191 of 192 |
| With the example, B, E and F three times (`20261223-191341-507-bef2`) | `d370db0` | 16,896 / 15,187 | 34 of 34 | 102 of 102 |
| With the example, every case twice (`20261223-191741-507-after2`) | `d370db0` | 16,896 / 15,187 | 96 of 96 | 192 of 192 |
| After round 1, A, E, F, `d07`, `h06` and `j15` three times (`20261223-211457-507-r1`) | `24e10f0` | 16,898 / 15,189 | 37 of 37 | 111 of 111 |
| After round 1, every case twice (`20261223-211810-507-r1-after`) | `4024dfa` | 16,898 / 15,189 | 98 of 98 | 196 of 196 |
| After round 2, F, `a13` and `j15` three times (`20261223-225835-507-r2`) | `df6437a` | 17,066 / 15,357 | 18 of 18 | 54 of 54 |
| After round 2, every case twice (`20261223-230144-507-r2-after`) | `df6437a` | 17,066 / 15,357 | 102 of 102 | 204 of 204 |
| After round 3, F three times (`20261224-004803-507-r3`) | `af94331` | 17,092 / 15,383 | 17 of 17 | 51 of 51 |

The one miss is `f07`, above. No case that passed on main failed in any of these runs, and after the reviews none made a change of the wording necessary. The rows before
the reviews are of cases some of which asked less (F5, G3 and the notes of round 3, below); judged by the checks of now, every answer recorded since round 1 passes all the
same. Over the 91 cases both have, a turn took 1.27 tool calls on main and 1.30 after round 2. It took 3.6 seconds there and 3.7 after round 1. The 7.4 seconds of the run of
every case after round 2 are the load of those minutes: the run before it had the same prompts, and over the 14 cases both have a turn took 6.2 seconds there and 11.8 in
that one. The prompts are measured whole once more when this branch and that of the follow-ups (#503) are together.

What the mark does, over the five runs after the reviews, in which nothing but the mark says that a chat is there for issues:

- The job went to the marked chat at rest in all 39 plays of `f02`, `f09` and `f12` and all eight of `f14`, and that was the first call each time, with no look at
  `list_chats` before it. Asked of another window's issue (`f13`), a brain looked there first and then told the marked chat, in all eight plays.
- In all 13 plays of `f10` the chat that only looks like one for issues was left alone and another started.
- Work an issue asks for went to a new chat in all 16 plays of `f15` and `f16`, in the user's own words, and to the marked chat in all three of `f17`, where the user names
  it: "the issues chat" is known by its mark there, as its title says nothing of issues.
- Where no chat is marked that can be told anything, a brain looks at `list_chats` before it starts one, in 49 of the 52 plays of `f01`, `f07`, `f10` and `f11`: the prompt
  has it look when the briefing shows none. In a window's chat that is of use for another workspace, as in `f13`: the briefing names the window's own.

## Review round 1 (2026-12-23)

One important finding and six small ones, each decided by the session that wrote the plan. All seven are built.

- **F1. The mark means that a chat is there for issues and nothing else.** One job had marked a chat for good. After "what is issue 12 about?" and "have it fix that", the
  next issue's job would have landed in the middle of that work, and so it would in a chat started for work that was once told to comment on an issue. `IssueChats.Told`
  is now told of every message of Raven's that went out, also of one that is not followed up on and of one in a turn nobody asked for (`ShowUnasked`). Anything but a job
  for an issue takes the mark away, which is saved, and has the chat known for the rest of the run as one with work in it, which no job marks. What it costs: the issue
  after such a message starts a new chat, also when the message was only a word on the one before. What the user types into the chat in VS Code was not seen until round 2 (G2).
- **F2. A window can have several such chats**, as a brain starts one more while the first reads. The prompt takes "a chat", if one is "at rest": `list_chats` does not call
  a chat "idle" that has been left alone for hours. New case `f12`; `list_chats` speaks of "a chat" too.
- **F3. An old chat for issues is no news.** The exemption from `Recent` is gone, and `Briefing.cs` leaves an old chat out as on main. The marked chats that are at rest, have
  a send name the briefing can tell and are named nowhere above are in one line at the end: `Kept for GitHub issues, at rest: "Title" (id 1a2b3c4d, send_to "name") in
  Harbor.` It counts for `MostForYard`, and is never what is cut. "Named above" is meant to the letter: a chat that is only counted, behind five others or in a window
  there is no room for, is in the line. New case `a13`.
- **F4. The tool `stop_chat`** says what the prompt says: "without asking whether to; only when two chats fit, ask which first".
- **F5. The cases ask what they are for.** With one message to send, a case goes by the first of the turn: `Checks.Tells`, which took one in any place, is gone, and every case
  that had it or `Told` for a single message has `TellsFirst`. `j05` and `j14`, with an order for several chats, go by the message to each. A job for an issue is checked by
  how it begins in every case, the comment in `f08` by its words too, and `f07` asks for the tray icon, as the prompt's own example searches for the hotkey. The titles
  of the marked chats say nothing of issues ("Search box for the pages"). Before "next question" (`d07`) and "go to chat 2" (`h06`) Raven's answer has to end on a
  question mark, which is what the panel goes by.
- **F6. The rulings on the measuring are true as they stand.** The script's help names the session without a name. The row on what a case goes by is worded as it is after F5.
  "The push is done." fails `j15`; none of the 28 answers earlier runs have to that case does.
- **F7. The marks are loaded in `ShellViewModel.InitializeAsync`**, and a test of the shell fails without it.

## Review round 2 (2026-12-23)

"Ready to merge", with six small findings and some notes, each decided by the session that wrote the plan. All are built.

- **G1. A turn nobody asked for takes a mark away and never gives one.** No word of the user's leads to a message there, and the one chat a job could mark is one Raven
  started and has told nothing, where the user has most likely typed work of their own. That Claude Code refused such a message is not known in that turn (a refusal is no
  error to it), so the mark goes by one that never went out too. That stays, and is said at `ToldUnaskedAsync`.
- **G2. What the user types into the chat in VS Code takes the mark away too**, by the ledger's entry of that turn (`OnLedgerChanged`): one that was asked something that is
  no job for an issue. What a chat was last asked before a restart is known before the marks are read (by the panel, since round 3: R1). So `IssueChats.LoadAsync` leaves out
  a chat that is known by then to have work in it, and saves the marks without it. That a job is told before the marks are read cannot be, as it takes a question of the
  user's, and the shell reads them before its window shows: the test that claimed to hold that order did not, and is about the one that can be. What is still not seen is
  under R2, below.
- **G3. Four checks are closer.** `f03` and `f08` take 12 for the whole number, and `f08` a comment "on issue 12" as well. `j15` fails "Pushed two minutes ago.", and `a13` an
  issues chat that is said to wait for the user or to be at work. Each has a right and a wrong answer.
- **G4. Two cases in which the briefing does not simply name the one marked chat.** `f13`: asked in Lighthouse of an issue in Harbor, whose chat for issues only `list_chats`
  has, as "quiet for a long time". `f14`: in chat 0, with one in Harbor and one in Quay.
- **G5. Work on an issue is work, and no job for one.** The prompt has a sentence on it ("look at issue 12 and fix it"). Without it a brain could give that to the chat that
  is kept for issues, or word it "Run gh issue view 12 here and fix it", by which the app keeps the chat that got it. `f15` asks in the words of the prompt's own example, so
  `f16` asks in others, and in chat 0.
- **G6. Of several chats with one send name a job marks none, and anything else takes the mark from each**: which of them a message reached only Claude Code knows.
- **The row on what a case goes by** (`docs/review/decisions.md`) says that a few calls go by their place too: `b03` (the defaults before the chat), `b13` (the look before the
  message) and `d04` (the allow last of all).
- **Left so:** the line "Kept for GitHub issues" leaves out a chat whose last turn asked something, while such a chat, told above with its mark, still fits the prompt's "at
  rest". The next job for an issue does no harm there. And the line has no limit of its own: with ten windows of five such chats each it still fits (measured by the
  reviewer).

## Review round 3 (2026-12-24)

"Ready to merge", with three small findings and three notes, each decided by the session that wrote the plan. All are built. The reviewer ran 38 turns in the shapes Claude
Code writes them through the real reader, the ledger and the panel: a job of Raven's own never takes the mark away.

- **R1. The panel takes the ledger's saved entries as it is made.** The ledger is made with the hosted services (the Event API has the Yard for Raven's tools, and the Yard
  has the ledger), and has told of its saved entries long before there is a panel to hear it; round 2 had taken the opposite for granted. So the panel goes through `Entries`
  once it has subscribed, as the Yard's rows do, and each goes to `OnLedgerChanged` whole. That is right for what Raven follows too: nothing is followed yet as the panel
  is made, so there is nothing an entry could end, and no news is due. A test has the app's own container make the services in the app's order.
- **R2. What the user types is heard as they send it.** The ledger's entry has the prompt of a turn's last reply alone: work that began a background job, or was compacted on
  the way, and a command of the user's own left the mark. `IssueChats` listens for the prompt's hook now (`UserPromptSubmit`, of the chat itself and not of a sub-agent),
  and the ledger's rule stays beside it. The Event API has the marks too, by the Yard, so they are there before the first hook can come.
  - One thing is other than in the reviewer's patch. That left out every prompt that opens with a tag. With a file open or lines selected VS Code puts those in a tag before
    the user's words, pasted text comes in one of its own, and the hook has all of it in one text (read in Claude Code 2.1.316 and in the extension 2.1.357). Of the prompts
    typed on the machine this was built on, one in twenty begins so. So the words are told by the rule the ledger's reader has: `TranscriptDigest.TypedIn` and `RequestOf`
    share it.
  - No hook comes for what asks the model nothing (`/compact`, `/rename`, a shell command typed with "!"; read in 2.1.316), and what the app itself sends headless to
    compact or name a chat runs with hooks off: none of these takes a mark away.
  - Still not seen: an answer the user gives on the chat's card, what another chat writes to it, and what is typed into it while the app is closed. Of words typed while the
    chat is in the turn that reads the issue it is not known: 2.1.316 calls the hook for them by its code as it takes them into the turn, and no run has shown it. And with a
    selection longer than the relay hands on (2,000 characters) the words behind it are known only by the ledger, once the turn is over.
- **R3. "Not to that chat" ends where the user names it.** After "what is issue 12 about?", "have it fix that" is for the chat that read it. The prompt's sentence says "unless
  the user names it", and `f17` asks for it. The mark goes with that message, as with any other work.
- **Notes.** Two breaks that no test noticed have one each: the ledger's rule marking a chat for a job the user typed, and the saved marks compared with what was known before
  they were read. The remark at the head of `MeasureCases.cs` says, as the ruling does, that what a case never wants counts in the whole turn (`b10`, `f15`, `f16`). And one
  pass over four checks: `f15` and `f16` take "complete", "finish", "deliver", "correct" and the like for the work, and fail a chat that is only to say what there is to do;
  `j15` fails "all pushed", "the changes are pushed" and "it's on GitHub now"; `a13` lets the issues chat wait for the user "to ask it about an issue"; `f08` goes by the
  first number in the comment's job, so a comment on issue 3 that names 12 fails; and `f03` takes "#12". Right and wrong answers hold each.
