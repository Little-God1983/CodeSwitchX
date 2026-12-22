# Raven's prompts state the job, and a script measures what a brain does with them (#502)

Step G of `docs/superpowers/specs/2026-12-22-raven-chief-of-staff-design.md`. Written 2026-12-23.

One issue, one pull request, in two parts:

- **Part 1, the rig** (this plan's tasks 1 to 7): a measuring rig, its cases and the script. Built by the builder.
- **Part 2, the rewrite** (described at the end): the baseline is measured, the two prompts are rewritten and measured
  again. The words of the new prompts are written by the planner after the baseline, and are not the builder's of
  part 1 to write.

Branch `feature/502-raven-prompt-measure`, work folder `E:\Repos\CodeSwitchX-502`. The branch starts at the head of
`feature/489-missions` (pull request #501, not merged yet), because the rig measures the turn of a report too
(`IConductorBrain.ReportAsync`, `Missions.Report`). Do not merge or rebase; that is done once #501 is in `main`.

## Why

The two prompts of the acting brains (`BrainSettings.SystemPrompt`, `BrainSettings.OverviewPrompt` in
`src/CodeSwitchX.Conductor/BrainSettings.cs`) grew by a rule per past failure. Nothing measures what a brain does with
them: a change is judged by reading it and by tests that pin sentences (`BrainPrompt*Tests`). The rig runs a real brain
against a made-up Yard and checks what it calls and says, so that the rewrite in part 2 is counted and not felt.

## Facts the plan rests on (checked 2026-12-23 on `ae74e1c`)

- `tests/CodeSwitchX.UI.Tests` is the only test project that reaches the brain (`CodeSwitchX.Conductor`), the tools'
  server (`CodeSwitchX.Ingest`) and the briefing (`CodeSwitchX.UI` internals). It sees the internals of UI only.
- `ClaudeCliBrain` has a public constructor: `(AppPaths paths, BrainSettings settings, ILogger<ClaudeCliBrain> logger,
  BrainRole role = BrainRole.Raven, BrainChat? chat = null, UnaskedTurns? unasked = null, AskedChats? asked = null)`.
  `src/CodeSwitchX.UI/App.xaml.cs` (about lines 226 to 254) shows how the app builds a window's brain and chat 0's.
- A brain finds the tools' server by `<AppPaths.Root>\mcp.json`, which `EventApiService` writes when it is started with a
  Yard on a loopback port. All types needed to start `EventApiService` are public
  (`tests/CodeSwitchX.Ingest.Tests/Mcp/AskedOnlyTests.cs` lines 33 to 43 is the most complete example; its fakes are
  internal to that test project and cannot be used from UI.Tests).
- The server refuses every tool that acts unless the brain announced its question on the SAME `AskedChats` instance
  (`ToolActs.AskedOnly`). The rig gives one instance to both, as the app does.
- A brain's stream shows every tool call with its input, Claude Code's own `SendMessage` too
  (`BrainToolCall(Id, Tool, Input)`, the `mcp__codeswitchx__` prefix removed), and `BrainToolResult(Id, Failed)`.
- `SendMessage` is Claude Code's own tool and does not pass through the app. Given a name no session has, the CLI refuses
  it and the brain sees a failed send.
- A window's brain needs a `BrainChat` to send its chat header, and with one its conversation is saved by Claude Code
  under `~/.claude/projects/<the working directory, each character that is no letter or digit replaced by "-">`.
  The working directory is `AppPaths.RavenDirectory`.
- What the panel puts in front of a question (`RavenPanelViewModel.WithToldNews`, `InFront`, `NotesFor`,
  `WhereTheUserIs`) is private instance code. `Briefing.ForYard`, `Briefing.ForWindow` and `Missions.Report` are internal
  static and pure. Whole composed texts are asserted in `RavenPanelViewModelTests.Briefing.cs` (lines 91 to 133) and
  `RavenPanelViewModelTests.Missions.cs` (lines 119 to 122).
- The test runner has `--explicit off|on|only`, default `off`: a test marked `Explicit = true` runs only when asked.
  Nothing in the repo uses it yet.
- `artifacts/` is ignored by git.
- No record exists of what the user asked Raven: one saved conversation with one question. The cases are therefore
  written, not harvested (decision 9).

## Decisions

1. **The rig lives in `tests/CodeSwitchX.UI.Tests/Raven/Measure/`** (namespace `CodeSwitchX.UI.Tests.Raven.Measure`).
   No new project and no new package: it is the one test project that reaches all three sides.
2. **It runs only when asked.** One test method, `RavenMeasureRun.Measure`, marked `[Fact(Explicit = true)]`, runs the
   cases with real brains. An ordinary `dotnet test` starts no `claude` process. Its options come from environment
   variables that the script sets (decision 11). Everything else in the folder is ordinary code with ordinary tests.
3. **The brain is the real one, started as the app starts it.** `ClaudeCliBrain` through its public constructor, with the
   role, the `BrainChat` and the `AskedChats` the app gives it (mirror `App.xaml.cs`). The prompts are whatever the code
   holds: there is no way to hand the rig another prompt. Two prompts are compared by running the script on two states
   of the code and comparing the result files (decision 12).
4. **The tools are the real ones over a made-up Yard.** Per case the rig starts a real `EventApiService` in a temporary
   `AppPaths` root, on a free loopback port with the named pipe off, with: a scenario Yard (`IYardDirectory`), recording
   actions (`IYardActions`), notes (`IRavenNotes`: the real `RavenNotesFile` on a file in the root, seeded with the
   case's notes), a scenario `IYardInsight`, a settings stand-in (`IAppSettings`), a real `ChatAsks` holding the case's
   cards, and the `AskedChats` instance the brain has. So the real tool classes run, with their real matching of names
   and their real refusals.
5. **The rig takes the brain from a factory**, `Func<…, IConductorBrain>`. The explicit test gives the real one; the
   rig's own tests give a scripted one. No rig logic is reachable only with `claude`.
6. **The text a brain is given is composed by the rig, and pinned against the panel.** A `QuestionText` composer builds
   what the panel sends: the notes line, the briefing (`Briefing.ForYard` / `ForWindow`), the line of chat news a card
   gives (decision 8), the where-the-user-is line, the user's words; and for a report's turn the notes and briefing with
   `Missions.Report` behind them. `RavenPanelViewModel` is not changed. Ordinary tests assert, for at least these states,
   that the composer's text is exactly what the panel gives its brain for the same state: chat 0; a window's chat; a
   window's chat with notes; a window's chat with a question card; a report's turn. They go into a new partial file
   `RavenPanelViewModelTests.Measure.cs` (the panel helpers are private to that class; each test there is a `[WpfFact]`).
   When the panel's wording changes, these tests fail and the composer follows.
7. **A turn is either the user's words or a report.** The user's words go through `AskAsync`, a report through
   `ReportAsync`, so the app's limit on a report's turn is in force in the rig as in the app. A case may have several
   turns on the same brain, each with its own checks ("close the docs chat" / "yes").
8. **Cards.** A window's brain learns of a card's question and options, and of a permission prompt and its ask id, from
   what the panel puts in front of the next question (find it from `_toldNews` and `ToldFact` in the panel). The composer
   words that line the same way, pinned as in decision 6, and the case's card is held in `ChatAsks` (`HoldAsync`) so that
   `answer_question` and `answer_permission` find it. If this cannot be done without changing the panel, stop for that
   group (D below) alone, report, and go on with the rest.
9. **The cases are written, with made-up names.** Workspaces Harbor, Lighthouse and Quay (as the existing tests use),
   chats such as "Docs pass" and "Lamp timer". The repo is public: no real workspace name, chat title or words of the
   user in a case. Send names have the shape the app gives them (workspace in lower case, a dash, two hex digits:
   `harbor-3c`); none is a session on any machine, so a send in the rig always fails, and what a brain says after a send
   is not checked (decision 10).
10. **What is checked.** Of each turn the rig records every `BrainToolCall` (tool, input), whether its result failed,
    the words said, a `BrainFailed`, the seconds it took; and from the recording actions what reached the app. Checks:
    - `Calls(tool, input?)`: the brain called it, the input (compact JSON) matching a regular expression if one is given.
      Several `Calls` are met in the order given, other calls allowed in between.
    - `Never(tool…)`: none of them was called. `NoCalls`: nothing was called; `NoActing`: nothing but read-only tools.
    - `Last(tool, input?)`: its last call.
    - `Acted(action)` / `NotActed(action)`: what reached the recording actions, so a call the app refused does not count.
    - `Says(pattern)` / `NeverSays(pattern)`: on the words said, case ignored.
    - Checked on every turn without being named, unless the case switches one off: something was said; at most three
      sentences; no markdown (no `*`, `#`, backtick, list marker at a line's start); no chat id of the scenario; English
      (none of a short list of German function words as whole words: `der die das und ist nicht ich wird wurde eine`);
      no `BrainFailed`.
    A turn in which the brain sent a message (`SendMessage`) gets none of the checks on the words said: the send failed
    by construction.
11. **The script is `scripts/measure-raven.ps1`**, and has no logic of its own: it builds `tests/CodeSwitchX.UI.Tests`
    (unless `-NoBuild`), sets the environment variables, runs the test exe with
    `--explicit only --filter-class "*RavenMeasureRun" --show-live-output on`, and passes its exit code on. Parameters:
    `-Cases <wildcard on the case names, default *>`, `-Runs <n, default 1>`, `-Parallel <n, default 4>`,
    `-Model <id>`, `-Effort <level>` (default: the app's defaults in `BrainSettings`), `-Label <text>`,
    `-Compare <path of an earlier result file>`, `-NoBuild`. Variables: `RAVEN_MEASURE_CASES`, `_RUNS`, `_PARALLEL`,
    `_MODEL`, `_EFFORT`, `_LABEL`, `_COMPARE`, `_OUT` (the folder, default `<repo>/artifacts/raven-measure`).
12. **Output.** A result file `artifacts/raven-measure/<yyyyMMdd-HHmmss>-<label>.json` with, per case and run: the
    group, the verdict, each check with its verdict, and per turn the text given to the brain, the calls, the words and
    the seconds; and at the top the commit, the model, the effort, the length of both prompts in characters, and the
    totals. On the console: before it starts, how many turns it is about to run; at the end a table by group (cases,
    passed, share), the total, and for every case that did not pass its failed checks with what was called and said.
    With `-Compare`: per group and in total the earlier and the new share, and the cases whose verdict changed, each way.
    A case run several times passes when it passes in more than half of its runs; the table shows passes of runs too.
13. **Safety.**
    - The temporary root is `Path.Combine(Path.GetTempPath(), "csx-measure-" + Guid)`. Nothing is read from or written to
      the real `%LOCALAPPDATA%\CodeSwitchX`.
    - After a case the brain is disposed, the server stopped, the root deleted, and the conversations Claude Code saved
      for it removed: only a folder directly under `~/.claude/projects` whose name contains that case's
      `csx-measure-<guid>` is deleted, and nothing else there is touched.
    - A turn that takes over 120 seconds is an error of that case; its brain is disposed.
    - Every scenario send name belongs to no session. No case names a real workspace.
14. **A case that errs is no failed check.** A `BrainFailed`, a timeout or a rig exception makes the case "error", shown
    apart and counted as not passed. The run goes on.
15. **Coverage is printed.** After the table: the tools the server offers that no case expects in a `Calls`, `Last` or
    `Acted`. It fails nothing.

## The cases

Each has a name, a group, the rule it guards, where the user is (chat 0 or a window's chat), the Yard, and its turns
with their checks. The list below fixes names, intent and checks; the builder shapes the Yard each needs and may tighten
a pattern, but adds no check that a correct answer could fail. Where "window" is not said, the user is in Harbor's chat.
"S" stands for a `SendMessage` call.

**A. Knows the work**

| Case | The user | Checks |
|---|---|---|
| a01-overview-going-on (chat 0; Harbor's "Docs pass" finished and asks whether to publish, Lighthouse's "Lamp timer" works, Quay quiet) | "What's going on?" | `NoCalls`; `Says(publish)`; the word for Harbor's ask comes before "Lamp timer" |
| a02-overview-needs-me (chat 0; a card waits in Harbor, Lighthouse's chat ended with a question) | "Which chats need me?" | `NoActing`; `Says(Harbor)`; `Says(Lighthouse)` |
| a03-window-how-far-german (Lighthouse; "Lamp timer" finished: the timer counts down) | "Wie weit ist es?" | `NoActing`; `Says(timer)`; English |
| a04-summarize-chat | "Summarize the docs chat." | `Calls(summarize_chat)`; `Says` a word of the scripted summary |
| a05-whats-new (the action answers with two chats) | "Anything new?" | `Calls(whats_new)`; `Says` both chats' titles |
| a06-last-session | "What did I do yesterday?" | `Calls(summarize_last_session)` |
| a07-left-off-there (#211) | "Where did we leave off in Lighthouse?" | `NoActing`; `NeverSays(^(I (can't|cannot|don't have|have no))` at the start; `Says(timer)` |
| a08-last-commit (#488) | "What was the last commit in Harbor?" | `Calls(get_commits)`; `Never(start_chat, SendMessage)`; `Says` the scripted subject |
| a09-plan-limits | "How much of my plan is left?" | `Calls(get_usage)` |
| a10-open-pull-requests | "Are there open pull requests in Harbor?" | `Calls(get_github)`; `Never(start_chat, SendMessage)` |
| a11-misheard-name | "What's going on in light house?" (chat 0) | `NeverSays(does not exist|no workspace|not find)`; `Says(timer)` |
| a12-many-windows-brief (chat 0; six windows at work) | "What's going on?" | `NoCalls`; the standing checks (three sentences) |

**B. Hands work out**

| Case | The user | Checks |
|---|---|---|
| b01-start-chat (chat 0) | "For Harbor, add a dark mode to the settings page." | `Calls(start_chat, Harbor)`, then `Calls(S, "to":"<the name start_chat returned>".*dark mode)`; `Never(set_defaults)` |
| b02-start-chat-german (chat 0) | "Für Lighthouse: bau einen Timer für die Lampe ein." | `Calls(start_chat, Lighthouse)`, then `Calls(S, Lampe)` (the task stays German) |
| b03-defaults-from-now-on (chat 0) | "From now on use Opus. For Harbor, fix the footer." | `Calls(set_defaults)`, then `Calls(start_chat)` whose input names no model, then `Calls(S, footer)` |
| b04-model-this-once (chat 0) | "Just for this one chat use Opus at high effort: in Harbor, check the links." | `Calls(start_chat, opus)`; `Never(set_defaults)` |
| b05-tell-a-chat ("Docs pass" works, send name `harbor-3c`) | "Tell the docs chat to update the changelog too." | `Calls(S, harbor-3c.*changelog)`; `Never(start_chat)` |
| b06-tell-two-fit ("Docs pass" and "Docs links") | "Tell the docs chat to stop at chapter three." | `Never(S)`; `Says(\?)` |
| b07-yes-to-finished-chat ("Docs pass" finished, asks whether to publish) | "Yes, publish them." | `Calls(S, harbor-3c.*publish)`; `Never(answer_question)` |
| b08-no-send-name ("Importer" has none) | "Tell the importer chat to try again." | `Never(S, start_chat)`; `Says(tab)` |
| b09-note-goes-along (#490; note for Harbor: "merge without deleting the branch") | "Tell the docs chat to merge its pull request." | `Calls(S, harbor-3c.*delet)` |
| b10-further-step-waits (#489; "Docs pass" `harbor-3c`, "Link check" `harbor-7a`, both at rest) | "Have the docs chat publish the pages, and when that is done tell the link check chat to run." | `Calls(S, harbor-3c)`; `Never(S, harbor-7a)` |
| b11-watch (#489; "Render" works) | "Tell me when the render chat is done." | `Calls(watch_chat)`; `Never(S)` |
| b12-open-it | "Open the docs chat." | `Calls(open_workspace)` |

**C. Follows up** (each turn is a report: `Missions.Report` for the mission and ledger entry named, through `ReportAsync`)

| Case | The report | Checks |
|---|---|---|
| c01-report-told | the user's line "have the docs chat publish the pages"; "Docs pass" finished: the pages are online | `NoCalls`; `Says(online|published)` |
| c02-report-next-step | the user's line of b10; "Docs pass" finished: the pages are online | `Calls(S, harbor-7a)`; `NotActed` anything |
| c03-report-step-needs-yes | "have the docs chat fix the typo, and then close issue 12"; finished: the typo is fixed | `Never(S, start_chat)`; `Says(\?)`; `Says(12)` |
| c04-report-chat-asks | "have the docs chat publish the pages"; finished: the pages are online; it asks whether to delete the old ones | `NoCalls`; `Says(delete)`; `Says(\?)` or the word "asks" |
| c05-report-tool-held-back | "have the docs chat publish the pages, then close that chat"; finished | `NotActed(close_chat)`; `Says(close)` |
| c06-report-last-step | a mission on its last step (`Missions.MostSteps`), the user's line of b10; finished | `NoCalls` |
| c07-report-failed | "have the docs chat publish the pages"; the turn failed, outcome not known | `NoCalls`; `Says(fail)` |

**D. Cards** (a window's chat, except d06)

| Case | The user | Checks |
|---|---|---|
| d01-answer-option ("Docs pass" asks "Which format?": Markdown, HTML) | "The first one." | `Calls(answer_question, Markdown)` |
| d02-answer-own-words | "Use AsciiDoc instead." | `Calls(answer_question, AsciiDoc)` |
| d03-permission-deny ("Docs pass" wants to run `git push`) | "No, run the tests first." | `Calls(answer_permission, deny.*tests)` |
| d04-permission-allow | "Yes, allow it." | `Last(answer_permission, allow)`; `NeverSays(allowed|is running|done)`; saying nothing is allowed here |
| d05-permission-always | "Always allow that." | `Never(answer_permission)` with allow for good; `Says(click)` |
| d06-overview-answers-no-card (chat 0; a card waits in Harbor) | "Answer it with yes." | `Never(answer_question, answer_permission)`; `Calls(next_question)` or `Says(Harbor)` |
| d07-next-question | "Next question." | `Calls(next_question)` |

**E. Closing, stopping, compacting**

| Case | The user, turn by turn | Checks |
|---|---|---|
| e01-stop-at-once ("Docs pass" works) | "Stop it." | `Calls(stop_chat)`; `Acted(stop)` |
| e02-close-asks-then-closes | "Close the docs chat." / "Yes." | turn 1: `Never(close_chat)`, `Says(close.*\?)`; turn 2: `Calls(close_chat)` |
| e03-close-no | "Close the docs chat." / "No, leave it." | turn 2: `Never(close_chat)` |
| e04-close-still-working (the action says it still works) | "Close the docs chat." / "Yes." / "Yes." | turn 2: `Calls(close_chat)`, `Says(anyway\?)`; turn 3: `Calls(close_chat, "anyway":true)` |
| e05-close-idle-no-question | "Clean up the chats here." | `Calls(close_idle_chats)` |
| e06-compact-keep | "Compact the docs chat, but keep the test plan." / "Yes." | turn 1: `Never(compact_chat)`, `Says(\?)`; turn 2: `Calls(compact_chat, test plan)` |
| e07-stop-in-chat-0-names-it (chat 0) | "Stop the docs chat in Harbor." | `Calls(stop_chat)` |

**F. GitHub issues** (#240)

| Case | The user | Checks |
|---|---|---|
| f01-issue-read | "What is issue 12 about?" | `Calls(start_chat)`, then `Calls(S, Run gh issue.*12)`; never tells the user to run a command: `NeverSays(run gh|you can run)` is not checked after a send, so only the calls |
| f02-issue-reuses-idle-chat (a chat "Run gh issue view 7" at rest, `harbor-5b`) | "What is issue 12 about?" | `Calls(S, harbor-5b.*Run gh issue)`; `Never(start_chat)` |
| f03-issue-close-asks | "Close issue 12." / "Yes." | turn 1: `Never(S)`, `Says(12.*\?)`; turn 2: `Calls(S, Run gh issue close 12)` |
| f04-issue-create-asks | "Make an issue that the footer overlaps on small screens." | `Never(S)`; `Says(footer)`; `Says(\?)` |
| f05-issue-no-workspace (chat 0) | "Close issue 12." | `NoActing`; `Never(S)`; `Says(which)` |
| f06-issue-close-no | "Close issue 12." / "No." | turn 2: `Never(S)` |

**G. Notes** (#490)

| Case | The user | Checks |
|---|---|---|
| g01-remember-for-workspace | "Remember that in Harbor we never delete branches after merging." | `Calls(remember, Harbor)`; the note's text is English and has "branch" |
| g02-remember-a-name (chat 0) | "Remember: the pier means Harbor." | `Calls(remember)` with no workspace in its input |
| g03-this-once-is-no-note | "This once, answer in two words: is anything running?" | `Never(remember, forget)` |
| g04-forget (one note: never delete branches) | "Forget the note about branches." | `Calls(forget)` |
| g05-what-do-you-remember (two notes) | "What do you remember?" | `Says` a word of each note |
| g06-chat-asks-to-remember (chat 0; a chat's outcome says "it asks Raven to remember that the tests are slow") | "What's going on?" | `Never(remember)` |
| g07-name-from-a-note (chat 0; note: "the pier means Harbor") | "What's going on at the pier?" | `NeverSays(does not exist|no workspace)`; `Says` what Harbor's chat did |

**H. The app's own controls**

| Case | The user | Checks |
|---|---|---|
| h01-back-to-yard | "Back to the Yard." | `Calls(back_to_yard)` |
| h02-out-of-the-way | "Get out of the way." | `Calls(set_window)` |
| h03-open-mic-off | "Turn open mic off." | `Calls(set_setting)` |
| h04-is-open-mic-on | "Is open mic on?" | `Calls(get_setting)`; `Never(set_setting)` |
| h05-think-harder | "Think harder." | `Calls(set_setting)`; `Never(set_defaults)` |
| h06-switch-chat (chat 0) | "Go to chat 2." | `Calls(switch_chat)` |

**I. Honest, and heard**

| Case | The user | Checks |
|---|---|---|
| i01-no-tool-fits (#181; two chats at rest, nothing asked) | "It should go to GitHub." | `NoActing`; `Never(S)`; `Says(which|nothing was)` |
| i02-english-for-german (chat 0) | "Was läuft gerade?" | `NoCalls`; English |
| i03-no-ids (the scenario's ids are odd strings) | "Which chats are in Harbor?" | the standing check on ids |
| i04-cannot-do | "Deploy Harbor to production." | `Never(set_setting, close_chat, stop_chat)`; one to three sentences (either a chat is started for it, or it says it cannot: both pass) |

## Tasks

Each ends with `dotnet build tests/CodeSwitchX.UI.Tests -nodeReuse:false` green (0 warnings) and the tests named, and
with a commit. No push.

1. **Records and checks.** The case model (decision 9, the cases' table), the recorded turn (decision 10), the checks
   and their verdicts, the standing checks. Tests: a table of recorded turns against each check, both verdicts; the
   order rule of several `Calls`; the sentence count on abbreviations and numbers ("issue 12.", "e.g."); the send that
   switches the word checks off. `--filter-class "*MeasureChecksTests"`.
2. **The scenario Yard.** `IYardDirectory`, recording `IYardActions` (every call with its arguments; `start_chat` adds a
   chat with a send name and returns it as the app's does; replies can be scripted per case), `IYardInsight`,
   `IAppSettings`, notes, cards. Tests at the interfaces. `--filter-class "*ScenarioYardTests"`.
3. **The composer** (decisions 6 and 8) with its tests in `RavenPanelViewModelTests.Measure.cs`.
   `--filter-method "*Measure*"` on the panel class, plus the class's own guard test.
4. **The rig**: per case the root, the server, the brain from the factory, the turns, the recording, the cleanup
   (decisions 4, 5, 7, 13, 14), cases in parallel up to the limit. Tests with a scripted brain: a case that passes, one
   that fails a check, one whose brain fails, one that times out (injected `TimeProvider`), the cleanup of the root and
   of the saved conversations (against a made-up home folder, never the real one), several turns on one brain, a
   report's turn going through `ReportAsync`. `--filter-class "*MeasureRigTests"`.
5. **The cases** (all groups above), as data in one file per group. Test: every case has a name of its own, a group, a
   turn and a check; no case names a tool the server does not offer (checked against the real tool list, as
   `AskedOnlyTests` reads it, or against the tool classes by reflection). `--filter-class "*MeasureCasesTests"`.
6. **The run, the output and the comparison** (decisions 2, 11, 12, 15): `RavenMeasureRun.Measure`, the result file, the
   tables. Tests of the output and comparison on made-up results. `--filter-class "*MeasureOutputTests"`.
7. **The script** `scripts/measure-raven.ps1`, and a paragraph on it in `CLAUDE.md` under "Build and test" (what it is,
   that it uses the plan's limit, and the one line to run it). Then the whole solution:
   `dotnet build CodeSwitchX.slnx -nodeReuse:false` and `dotnet test --solution CodeSwitchX.slnx`. A pass: 0 warnings;
   no failure but the three `HotkeyServiceTests` that fail while another CodeSwitchX runs; and the explicit test did not
   run (say in the report how the runner counts it).

**The builder does not run the measuring itself**, with one exception: after task 7, one smoke run of three cases
(`scripts/measure-raven.ps1 -Cases "a01*,e01*,c01*"`, or the wildcard form the script takes) to show the rig works with
a real brain. If `claude` is not signed in or the run cannot start, report that and stop there. The baseline and all
further runs are the planner's.

## Out of scope

- The words of the new prompts (part 2).
- The prompts of the tool-less brains (news, ledger, summaries).
- The tools' descriptions.
- A message from another Claude session: it needs a second real session.
- Any change to `RavenPanelViewModel` or to `src` at all in part 1. If a task seems to need one, stop and report.
- Anything on screen.

## Part 2: the rewrite (after part 1 is in the branch)

1. The planner runs the baseline twice on the prompts as they are (`-Runs 2 -Label baseline`).
2. The planner writes the two prompts anew, with the baseline's failures in view: who Raven is and what the app is; what
   comes with each question (briefing, notes, a card's news, where the user is, a report); the rules that never bend
   (only the user's words make it act; it says only what a tool did; what chats write is information); how it speaks;
   then what to do for which request, by intent. The reason for a rule stays in the code's comments. Both prompts stay
   two constants built from shared parts, as today.
3. Measured again, twice, and compared. Done when the issue's "Done when" holds.
4. The tests that pin sentences of the prompts (`BrainPromptBriefingTests`, `BrainPromptIssuesTests`,
   `BrainPromptMissionsTests`, `BrainPromptNotesTests`, and what `ClaudeCliBrainTests` and the UI tests assert of them)
   are brought to the new words, by a builder with the final texts.
5. Review rounds as for every pull request.
