# Tests that hold on a busy machine (#500)

## Goal

A full test run is green whatever else the machine does: each test named in the ticket waits for what it checks, not for a time a busy machine does not
keep. And a full run is green while another CodeSwitchX runs: the three hotkey tests that cannot work then say so and are skipped.

Done when ten rounds of two full runs side by side fail on none of the tests below (the ticket's own measure).

## What is so today

No `xunit.runner.json` and no `CollectionBehavior`: each test class is its own collection, and classes run in parallel. Line numbers are of `main` at
`762a3f3`.

| Test | Why it fails under load |
|---|---|
| `tests/CodeSwitchX.Core.Tests/Workspaces/GitInspectorTests.cs:577` `Large_stderr_output_does_not_stall_the_run` | asserts under 15 s of real time; took 17 to 20 s |
| same file, `:590` `A_grandchild_that_keeps_the_output_open_…` | the run's timeout is 300 ms, and the grandchild has to have written its trace file within it; under 5 s asserted |
| same file, `:566` `A_killed_process_reports_no_exit_code` | timeout 300 ms on a real process; what exactly fails is not recorded |
| `tests/CodeSwitchX.Core.Tests/GitHub/GhCliTests.cs:152` `A_run_that_times_out_prints_nothing_to_go_on` | one second limits the token lookup too (`GhCli.cs:97, 107-108`): when that process starts slowly, the answer is "no token" and not "timed out" |
| `tests/CodeSwitchX.UI.Tests/Cab/HostAreaWatcherTests.cs:77` `Back_up_somewhere_else_the_area_is_told_there` | pumps the dispatcher once (`Pump`, 59) after minimise and after `ShowWindow`, then asserts at once |
| `tests/CodeSwitchX.UI.Tests/Yard/YardGitHubTests.cs` `:633`, `:963`, `:410` | `Eventually` (256) gives up after 10 s of real time; `Quiet` (267) takes 150 ms without a read for "nothing more comes" |
| `tests/CodeSwitchX.UI.Tests/Yard/GitHubListViewModelTests.Pull.cs:66` `A_pull_says_it_runs_and_a_second_press_starts_nothing` | waits for the first pull's message only; `GitHubPanelViewModel.ShowJob` sets the message (593) before `IsBusy` (616), and a press between the two starts a pull |
| `tests/CodeSwitchX.UI.Tests/Raven/RavenPanelViewModelTests.News.cs:284` `A_chat_that_changes_twice_before_Raven_gets_to_it_…` | `WithinAsync` (`RavenPanelViewModelTests.cs:98`) and `Until` (`…Speech.cs:11`) give up after 5 s of real time |
| `tests/CodeSwitchX.Data.Tests/Stores/SessionStoreTests.cs:136`, `DatabaseInitializerTests.cs:275` | every test class has its own `SqliteFixture`, whose `DisposeAsync` calls `SqliteConnection.ClearAllPools()` after each test: that clears the pools of the classes running beside it |
| one case of `BuildScriptTests` | failed once in a full run; which and why is not recorded |
| `tests/CodeSwitchX.UI.Tests/Infrastructure/HotkeyServiceTests.cs:467, 510, 551` | they register real global hotkeys, which another running CodeSwitchX holds |

## Decisions

Each is decided. Where the code does not fit one, stop and report: do not improvise.

**D1. The rule.** A test waits for the state it checks (a condition, a signal, a task). A limit of real time is there only to end a test that hangs: 60
seconds, in the shared helpers too. Nothing asserts that something took less than some real time, unless that time is what the test is about, and then
the bound is generous (60 s). No `Task.Delay` or sleep stands in for "it will have happened by now". Raising a limit does not slow a green run: the waits
end as soon as their condition holds.

**D2. Production code stays as it is.** These are faults of the tests. Where a test cannot be made right without a seam in the code under test, make the
smallest one (an optional parameter whose default keeps today's behaviour, or `internal` with the test project already a friend), and say so in the
report. A real fault found in production code on the way (a race the test was right about) is fixed here and said first in the report.

**D3. Test by test.**

- `Large_stderr_output_does_not_stall_the_run`: the assertion on elapsed time goes; the run's timeout becomes 2 minutes and `TimedOut.ShouldBeFalse()`
  stays: a stall runs into the timeout and fails by that.
- `A_grandchild_that_keeps_the_output_open_…`: the run's timeout becomes 5 seconds (the grandchild has that long to start and write its trace), and the
  bound on the whole becomes 60 seconds. The wait before deleting the trace file becomes a wait until it can be deleted, up to 60 seconds.
- `A_killed_process_reports_no_exit_code`: reproduce the failure under load first (D5's script, this test alone in a loop beside a full run) and read
  what fails; then fix by D1. If it cannot be made to fail in 200 runs under load, give it a timeout of 2 seconds in place of 300 ms and say that it was
  not seen failing.
- `GhCliTests.A_run_that_times_out_…`: the limit becomes 10 seconds and the fake `gh` script's sleeping call lasts far longer than that, so a slow start of
  the token lookup no longer reads as "no token". If the code offers a cheaper way to give the token lookup its own time without changing behaviour, take
  that instead and say so.
- `HostAreaWatcherTests`: `Pump()` gets a sibling that pumps until a condition holds (a `DispatcherFrame` or repeated `Invoke` at `ContextIdle`, up to 60
  s); the test waits with it for what it then asserts (`told.Count == 2`, the state change). Other tests of the class that assert right after one pump get
  the same.
- `YardGitHubTests`: `Eventually` gives up after 60 s. `Quiet` no longer goes by a quiet interval: "nothing more comes" is read from state (no read of
  the fake `gh` in flight, and the round over as the view model shows it). Where the fakes lack such a state, add it to the fakes. All three tests named,
  and any other use of `Quiet`.
- `GitHubListViewModelTests`: before the second press the test waits for `model.IsBusy && model.ActionMessage is not null`; `Eventually` there gives up
  after 60 s. Look at its sibling tests for the same gap.
- `RavenPanelViewModelTests`: `WithinAsync` and `Until` give up after 60 s.
- `SqliteFixture.DisposeAsync`: clears only its own pool, `SqliteConnection.ClearPool(connection)` on a connection made with the fixture's own connection
  string, in place of `ClearAllPools()`; the folder is deleted after that as now. If a file is still held then, that is a finding: say it, do not go back
  to clearing all.
- `BuildScriptTests`: find the case by running the class in a loop under load; fix by D1. If none fails in 20 loops under load, say so and change nothing.

**D4. The three hotkey tests are skipped while another program holds the chords.** Before such a test registers anything, it asks Windows for the chords
it needs with a window of its own (`HotkeyInterop.Register`, then `Unregister` right away); when one is refused, the test ends with
`Assert.Skip("Another program holds the global hotkeys (a running CodeSwitchX does): this test needs them.")` (xUnit v3). Only the three that fail today
(467, 510, 551) get it. Reason: they cannot work then, and three red tests in every run while the stable build is open hide real failures. A test that
holds the helper itself: with a chord held by a second window of the test's own, the probe says "held".
`CLAUDE.md` ("Gotchas") then says: "Three `HotkeyServiceTests` are skipped while another CodeSwitchX (e.g. the stable build) runs and holds the global
hotkeys."

**D5. The proof.** A script outside the repository (in the temp folder, not committed) that, ten times, starts two full runs at the same moment and waits
for both: one in the work folder, one in a second copy of the same commit (`git worktree add --detach <temp>\csx-500-load HEAD`, built once, removed with
`git worktree remove` at the end; never under `E:\Repos`). Each run is `dotnet test --solution CodeSwitchX.slnx --no-build` with its output kept in a file
per run. The report gives, per round and run: total, passed, failed, skipped, and every failed test by name. Any test that fails in these rounds, named in
the ticket or not, is fixed by D1 and the ten rounds are run again from the start. The ticket's own failures were seen on a machine where builds ran
too; two other builders build and test on this machine during your work, which is welcome load.

## Tasks

In this order; each ends with a build of what it touched with zero warnings and its tests green. Commit and push after each task.

1. **Data tests (D3, SQLite).** `tests/CodeSwitchX.Data.Tests/SqliteFixture.cs`. Check: `dotnet test --project tests/CodeSwitchX.Data.Tests` five times
   in a row, green each time.
2. **Core tests (D3: `GitInspectorTests`, `GhCliTests`).** Check: both classes green, alone and ten times in a loop beside a full run.
3. **UI tests (D3: `HostAreaWatcherTests`, `YardGitHubTests`, `GitHubListViewModelTests`, the panel's helpers).** Check: each class green, alone and ten
   times in a loop beside a full run.
4. **Hotkey tests (D4) and `CLAUDE.md`.** Check: with the user's stable CodeSwitchX running (it is; do not start or stop it) the three are skipped with
   the reason, and the rest of the class passes. That they still pass when nothing holds the chords cannot be shown on this machine now: say so.
5. **`BuildScriptTests` (D3).**
6. **The proof (D5).** Depends on 1 to 5.
7. **Everything.** `dotnet build CodeSwitchX.slnx` with zero warnings; the last of the ten rounds is the full run. This plan gets a section "What was
   built" with what differs from it and why, and the table of the ten rounds.

## Out of scope

- Any change of what the app does.
- Tests that were never seen failing and are not found failing in the ten rounds.
- Running test classes one after another instead of in parallel to hide a fault.
- New issues: none is filed. Do not start the app.

## What was built

Built on 2026-12-23. What differs from the plan, or was found on the way:

- **A fault in the app, mended here (D2).** `YardViewModel.InitializeAsync` started the first round of git and only then
  listened for what is read of GitHub and of the Comfy registry. A read that was over before that went unheard: the tiles
  had no pills until the next round, 30 seconds later. In the app the thread would have to be held up for as long as `gh`
  takes, so hardly anybody will have seen it. In the tests, whose `gh` answers at once, a busy machine was enough: three
  times in some 60,000 hammered tests, and most likely in a full run of `main` too (`A_repository_with_nothing_open_…`).
  The Yard now listens before any round can start. Two tests hold the thread up on purpose and were red before.
- **The three tests of `YardGitHubTests` were races, not slow.** With 60 seconds in place of 10 they would have failed 50
  seconds later. `Every_ten_minutes_…` and `An_origin_that_is_gone_…`: `ImmediateDispatcher` runs the posts of two threads
  at the same time, which the UI thread never does. A post of the round of git worked out a tile's lines, the round of
  GitHub put newer ones on it, and then the older ones went on top, for good, as the time of a test stands still. The class
  has a dispatcher now that runs one post after the other (`OneAtATimeDispatcher`, with tests of its own).
  `The_first_github_round_…`: the fake that holds the posts back went on holding those made after its `Release`; it lets
  them through now. `Quiet` goes by the reads themselves, as decided (exact since review round 2), and a few tests that
  went on from the first pill they saw wait for it too.
- **Two faults the ticket does not name showed in full runs, and are mended:**
  - The first test of a run that reads where the keyboard is (`A_strip_button_that_closes_…`; alone, `The_down_arrow_past_…`).
    A new process's first window becomes the foreground, the other run's window takes that from it, and WPF forgets the
    focused element. The windows of those tests (`KeyboardFocusCollection.NewWindow`) no longer hear of a loss to another
    program.
  - `GitPullerTests.After_a_merge_a_pushed_branch_…`: its push to a folder went out to github.com, which knew no such
    repository. `OriginLookupTests` gave the whole process another git configuration while a test of its own ran, and every
    git started meanwhile went by it. That one test runs on its own now, after the parallel ones, as the tests that change
    the current directory do.
- **Two runs beside each other took each other's hotkeys**, between the question of D4 and the test itself (3 of 16 runs,
  with chords that were free). While a CodeSwitchX runs nobody notices, as the three tests are skipped. The bodies that
  register hotkeys take turns across processes now, by a named mutex.
- `GitInspectorTests.A_killed_process_…` failed after its last line, in the class's `Dispose`: a killed process keeps the
  folder it runs in until it has gone, up to a third of a second. The class waits for that. The processes of these tests
  hang for five minutes now, so one that outlives its kill still fails its test: it keeps the folder. `A_hanging_process_…`,
  not named in the ticket, gave the same thing 200 ms and waits for it too.
- `GhCliTests.A_run_that_times_out_…` has the ten seconds. The cheaper way, a list read, which has a limit apart from the
  lookup's, would have left the `TimedOut` of a single read without a test.
- `SqliteFixture` clears its own pool, and then the file was still held in 16 tests: by connections the tests open
  themselves, whose string, and so whose pool, is another. They are opened without a pool now.
- For the second press in `GitHubListViewModelTests` D3 says `model.IsBusy`; it has to be `!model.IsBusy`, as in the
  sibling test. Two more tests of the class had the same gap.
- `HostAreaWatcherTests` waits as decided. The pump is in `StaThread`, where `HotkeyServiceTests` uses it too.
- `BuildScriptTests`: none of its cases failed in 24 loops of the class, four at once beside full runs (five to six minutes
  a loop), nor in any full run here, before or after. Nothing is changed.
- `CLAUDE.md` has the line of D4 from the session that planned this. The builder had written it and taken it back: that
  file is not for a subagent to change.

How often they failed before, and after:

| Test | Before | After |
|---|---|---|
| `Large_stderr_output_…` | 7 of 14 full runs | none |
| `A_grandchild_that_keeps_…` | 5 of 14 full runs | none |
| `A_killed_process_…` | 1 of 14 full runs; 19 of 1,600 repeats of its body | none |
| the data tests (`SessionStoreTests`, `WorkspaceStoreTests`) | 2 of 40 runs of the project | none |
| `The_first_github_round_…` | 136 of 200, each in a new process | none of 200 |
| `Every_ten_minutes_…` | 16 of 6,000 in one process | none of 6,000 |
| `An_origin_that_is_gone_…` | 4 of 6,000 in one process | none of 6,000 |
| `A_pull_says_it_runs_…` | 12 of 240, each in a new process | none of 240 |
| the first keyboard test of a run | 1 of 14 full runs; 11 of 66 loops | none of 40 loops |
| all of `YardGitHubTests`, 200 tests at once | 19 of 14,700 | none of 14,700 |
| the three hotkey tests | 14 of 14 full runs | skipped |

"None" is none in the rounds below and in at least ten loops of the class beside full runs. Not seen failing here before the
change either: `A_run_that_times_out_…` (24 loops of the class), `A_chat_that_changes_twice_…` (240 new processes) and
`HostAreaWatcherTests` (240 loops, twelve at once).

### The ten rounds

Ten rounds of two full runs started at the same moment (`dotnet test --solution CodeSwitchX.slnx --no-build`), after the last
change of code before the review; no test failed in any of the twenty. In every round builds or tests of another builder
were seen running too. In the first two rounds loops of single classes ran as well, up to eight programs at once. The
user's CodeSwitchX ran, so three of the five skipped tests are the hotkey tests; the other two are the measuring of the
prompts, which only runs when asked, and one that needs the right to make symbolic links.

| Round | Run in | Took | Total | Passed | Failed | Skipped | Processor, mean |
|---|---|---|---|---|---|---|---|
| 1 | the work folder | 397 s | 7185 | 7180 | 0 | 5 | 97 % |
| 1 | the second copy | 385 s | 7185 | 7180 | 0 | 5 | 97 % |
| 2 | the work folder | 334 s | 7185 | 7180 | 0 | 5 | 94 % |
| 2 | the second copy | 327 s | 7185 | 7180 | 0 | 5 | 94 % |
| 3 | the work folder | 249 s | 7185 | 7180 | 0 | 5 | 71 % |
| 3 | the second copy | 241 s | 7185 | 7180 | 0 | 5 | 71 % |
| 4 | the work folder | 286 s | 7185 | 7180 | 0 | 5 | 79 % |
| 4 | the second copy | 273 s | 7185 | 7180 | 0 | 5 | 79 % |
| 5 | the work folder | 272 s | 7185 | 7180 | 0 | 5 | 72 % |
| 5 | the second copy | 257 s | 7185 | 7180 | 0 | 5 | 72 % |
| 6 | the work folder | 261 s | 7185 | 7180 | 0 | 5 | 71 % |
| 6 | the second copy | 251 s | 7185 | 7180 | 0 | 5 | 71 % |
| 7 | the work folder | 274 s | 7185 | 7180 | 0 | 5 | 77 % |
| 7 | the second copy | 263 s | 7185 | 7180 | 0 | 5 | 77 % |
| 8 | the work folder | 281 s | 7185 | 7180 | 0 | 5 | 74 % |
| 8 | the second copy | 267 s | 7185 | 7180 | 0 | 5 | 74 % |
| 9 | the work folder | 261 s | 7185 | 7180 | 0 | 5 | 61 % |
| 9 | the second copy | 248 s | 7185 | 7180 | 0 | 5 | 61 % |
| 10 | the work folder | 300 s | 7185 | 7180 | 0 | 5 | 77 % |
| 10 | the second copy | 286 s | 7185 | 7180 | 0 | 5 | 77 % |

A first proof was stopped in its third round for the push that went out to github.com; its other three runs were green.

## Review round 1

A fresh review read the branch as it was at `0ff8de5`. What became of each finding; the faults named here were put into a
second copy, once as the branch was reviewed and once as it is now, and taken out again.

- **H1. Two tests no longer saw the fault they are named after.** The longer limits outlasted a gate in the test that opens
  by itself: code that wrongly waits for the gate got through in the end, and the test was green.
  `A_file_of_notes_that_takes_its_time_…` had a gate of 30 seconds, `A_listing_that_finishes_after_a_newer_one_…` one of 10.
  Their gates, that of one more test of the panel and all those of `YardGitHubTests` stay closed for `Patience.Gate` now, twice
  as long as a wait. Looking through the classes with longer limits found two more tests of that kind:
  `A_change_that_lands_between_…` of `YardGitHubTests` (pills held up until the round of git ends), and
  `A_post_made_while_another_threads_runs_…` of `OneAtATimeDispatcherTests`, where nothing told that the gate had opened by
  itself. With their fault in the code all four were green before, and all four are red now. The other gates of the panel's
  tests are as they were: what a test waits for beside them happened before the gate, so nothing is hidden, and where it
  asserts that a call was back within two seconds, a longer gate would only make it say so later.
- **H2. The host area told once too often went unseen.** The tests count after `PumpThrough` now, which lets the dispatcher
  run through what it holds, as `main` did: as the window shows, on its way down and on its way back up. An area told once
  more, a moment later, went unseen as the window shows and on its way back up, and turns the tests red now.
- **H3. The look that tells whether the Yard is at rest is exact now for what it reads.** Not yet for what a timed round then
  says of itself: that came with round 2 (K2). It is a post, so no other runs beside it; it asks first whether a read runs
  and then whether a post waits, and whatever follows from a read is posted before the read ends.
  Counting the commands of git in flight in the fake would not have been exact: there are none between two commands of one
  read, nor between the last one and the read's post. Reads of GitHub that no line shows count too, for which the Yard has
  a new internal property (`IsReadingGitHub`); the detour one test took for them is gone. The look slowed down on purpose
  showed a second fault: its answer counted only when the post ran on the test's own thread, so it could ask on until the
  test gave up, though all was at rest (4 of 34 runs of the class, on healthy code). It waits for its answer now: none of 60
  such runs failed, and a read too many, which the old look let pass once in 40 runs, was seen in all 40.
- **H4. One patience for the whole process** (`tests/Shared/Patience.cs`): a wait has a minute until one has given up, and
  ten seconds from then on. All helpers with the longer limit use it, `StaThread.RunAsync` twice of it. A failure says how long
  it waited (every one since round 2, K3), so the one that waited a minute can be told from those after it. With the Yard
  not listening to GitHub at all, 73 of the 123 tests of `YardGitHubTests` fail in 13 minutes and not in 73.
- **H5.** The hotkey tests name an earlier test of the same run among those that may hold the hotkeys (since round 2 they go on
  without their turn instead, K1). `YardViewModel.UiTimeout` has the long limit in `YardGitHubTests`; so has
  `YardGitJobs.CheckTimeout`, which became an internal property for that, as the other one is. `OriginLookupTests` is out of
  the collection of the tests that change the environment. The line on `CLAUDE.md` above is put right.

### The rounds after the review

After the last change of code: one full run by itself (7200 tests, 7195 passed, 0 failed, 5 skipped, 3 min 44 s), then three
rounds of two full runs side by side. No test failed; the five skipped ones are those of the ten rounds.

| Round | Run in | Took | Total | Passed | Failed | Skipped | Processor, mean |
|---|---|---|---|---|---|---|---|
| 1 | the work folder | 267 s | 7200 | 7195 | 0 | 5 | 62 % |
| 1 | the second copy | 254 s | 7200 | 7195 | 0 | 5 | 62 % |
| 2 | the work folder | 251 s | 7200 | 7195 | 0 | 5 | 58 % |
| 2 | the second copy | 241 s | 7200 | 7195 | 0 | 5 | 58 % |
| 3 | the work folder | 247 s | 7200 | 7195 | 0 | 5 | 54 % |
| 3 | the second copy | 235 s | 7200 | 7195 | 0 | 5 | 54 % |

## Review round 2

A second review read the branch at `8be91e3`. `main` was merged in first (#507, no conflict), and everything was green on the
merged state (7427 tests, 7422 passed, 0 failed, 5 skipped). What became of each finding, the faults tried in a second copy as
before:

- **K1. A broken run beside a healthy one made the healthy one red.** The wait for the turn at the hotkeys was as long as a
  wait inside the other run's hotkey body, which hung to its limit: the healthy run gave up a second before, and had short
  waits from then on. With a build whose recordings never end beside a healthy one, 4 of the healthy one's 26 hotkey tests
  failed, both times. A test waits for its turn for half the limit now, gives up nothing, and goes on without it: in three
  such pairs none of the healthy run's tests failed. Two tests hold it, one with a turn that does not come and one with a
  turn whose owner ended in the middle of it.
- **K2. The look did not wait for what a timed round says of itself.** The round posts its failure line after the end of its
  read, and `Quiet` could return between the two. The Yard keeps the timer's round now (`CurrentGitHubRefresh`, as it does
  the one of the tabs), and the look asks for it first. With every timed round showing the line, and 40 ms between the two
  posts, 1 of 180 tests saw it before and all 180 do now; with the 40 ms alone none fails.
- **K3. Two ways of giving up went past the shared patience.** `Patience.Within` fails by itself now and names the limit, and
  a look that does not come back is given up like any other wait, whatever it hangs on: each begins on a thread of its own.
  With a post that never ends, `Quiet` said "The operation has timed out." after a minute, in each test anew; now it says
  that the Yard never came to rest and that its last look did not come back, and the waits after it are short. The same bare
  words also came in 2 of 45 failures of another fault: there a task ended just as its limit passed, as one does whose own
  wait gives up at that moment. What became of the task counts then (none of 40 since), and a test holds it.
- **Found with that fault: a post that never ends could hang the class.** `OneAtATimeDispatcher` had whoever made a post also
  run those that waited behind it. So the endless one could catch the test itself, in the look (3 of 12 runs) or in any other
  call that posts; and `The_first_github_round_…` ran the posts it had held back in its own flow, where each of eight whole
  runs of the class stood still. Posts that had to wait run on a thread of their own now, as in the app the UI thread runs
  them, and that test releases them beside itself. Twelve of twelve runs of the class with that fault end by themselves, with
  the same 70 of 123 tests failed. What a post that waited throws is kept and fails its test in the end. The ten-minute test
  asks the dispatcher whether git is read in a post, where it went by the thread's number before. On healthy code none of
  116,000 hammered runs of the class's tests failed, nor any of 324 loops in processes of their own. (Round 3 found one that
  does fail, 2 times in 240,000: L1 below.)
- **K4. A test that hung instead of failing.** `While_a_refresh_runs_…` awaited the second press with no limit, beside a
  gate it opens only afterwards. It has the limit now, and so has every other await beside a gate in the classes this branch
  changed: with that one 11 in `YardGitHubTests`, 22 in the panel's tests (two of them in helpers many tests use), and all
  94 awaits on the panel in `GitHubListViewModelTests`, whose `gh` answers a list only when the test says so. Tried with six
  faults: each test hung before and fails after a minute now.
- **K5. One more timing test.** `GhCliTests.A_list_read_outlasts_…` gave the token lookup one second. It has ten now, the
  slow `gh` takes twenty and the list read may take two minutes. With a token that takes two seconds the test failed before
  and passes now; with a list read that goes by the usual limit it fails. The class ran 40 times beside full runs without a
  failure.
- **K6.** `GhCliTests` has no `[Collection]` any more: nothing else was in it, so it changed nothing.

### The rounds after it

After the last change of code: one full run by itself (7437 tests, 7432 passed, 0 failed, 5 skipped, 6 min 33 s, with another
builder's tests on the machine), then two rounds of two full runs side by side. No test failed; the five skipped ones are
those of the ten rounds.

| Round | Run in | Took | Total | Passed | Failed | Skipped | Processor, mean |
|---|---|---|---|---|---|---|---|
| 1 | the work folder | 352 s | 7437 | 7432 | 0 | 5 | 52 % |
| 1 | the second copy | 347 s | 7437 | 7432 | 0 | 5 | 52 % |
| 2 | the work folder | 344 s | 7437 | 7432 | 0 | 5 | 51 % |
| 2 | the second copy | 334 s | 7437 | 7432 | 0 | 5 | 51 % |

## Review round 3

A third review read what round 2 had changed (`7605146..62fac37`): the dispatcher, `Patience`, the turns at the hotkeys,
`CurrentGitHubRefresh`, the limits on the awaits and the one test of `GhCliTests`. Its verdict: ready once L1 is fixed. The
planner applied its four patches and added one test; the faults were tried in a throwaway copy by the reviewer.

- **L1. The new check for a post that threw could turn a healthy run red.** The class's `Dispose` closed the Yard on the
  test's own thread, beside a post. A post that followed the open panel then found the panel gone, threw, and `Failure`, new
  in round 2, failed the test: 2 times in 240,000 hammered runs, and 16 of 600 new processes with pauses put into the
  dispatcher. Before round 2 such a throw ended in the app's own catch and nobody saw it. The Yard is closed in a post now,
  as the app closes it on the UI thread: none of 600 with the same pauses, none of 240,000 without.
- **L2. The look could answer a moment before its own turn was over.** A post the test made right after `Quiet` then waited,
  and had not run when `Post` returned. Older than round 2 and never seen without pauses put in (6 of 40,000 with 10 ms in a
  tenth of the turns, none of some 190,000 without). The dispatcher says whether it is busy (`IsBusy`), and `Quiet` waits for
  that after the look: none of 24,000 under a stronger mix of pauses that gave 62 before.
- **L3. Two awaits beside a gate still had no limit**, both `InitializeAsync` with `gh` hanging. With an app whose start
  waits for GitHub both tests hung for good; they fail after 61 and 11 seconds now.
- **L4. The dispatcher's own tests missed two breaks of its rules**, of eleven tried: that it looks free between the end of
  a poster's turn and the start of the thread that runs those that waited, and that a post that throws on its poster hands
  nothing over. One more test and one more check hold them; a third test holds `IsBusy`.
- **L5, as it is:** `Failure` sees only some of the posts that throw. One that throws on its poster ends in the app's own
  catch, as with `ImmediateDispatcher`, and one that had waited is missed when it runs after `Dispose` has looked. Tests of
  what such a post was to do are red then all the same. Keeping every throw would be a wider net, and none was measured.

Found sound: 1,078,460 posts from 3, 6 and 24 threads, none beside another, lost, twice or out of order; every give-up goes
through the one path that shortens the waits after it; three pairs of a broken run beside a healthy one with no failure in
the healthy one; all 127 awaits that got a limit in round 2, none of which changes what its test proves.

### A fault of the database library, found in the full runs after it

One of three full runs after those fixes failed `WorkspaceStoreTests.Tracks_added_at_once_each_get_an_order_of_their_own`
with "SQLite Error 1" as a transaction began. Alone under load the test failed 12 times in 1,680 runs, with "cannot start a
transaction within a transaction" or, as a connection went back to its pool, "unable to delete/modify collation sequence
due to active statements". A copy of the test that noted which connection each of the twelve adds was on showed the cause in
every failed run: two adds, each with a context and a connection object of its own, on one and the same handle of SQLite;
the one failed in the millisecond in which the other got the write lock.

That is a fault of Microsoft.Data.Sqlite 10.0.12, known as dotnet/efcore#39008, "SQLite pool activation can lend the same
connection to two live owners": the pool marks a connection as in use before it notes its owner, and one who opens in
between takes it for leaked and hands it out once more. Read in the compiled library too: 10.0.12 has the two statements in
that order, 10.0.13, 10.0.15 and 10.0.16 the other way round. So it is not only a test's matter: two parts of the app that
open the database at the same moment can end up on one connection.

`Microsoft.Data.Sqlite`, `Microsoft.EntityFrameworkCore.Sqlite` and `Microsoft.EntityFrameworkCore.Design` are at 10.0.13
now, the first version with the fix and the one two other packages of Microsoft's are at here already, and the EF tool with
them; `Directory.Packages.props` says why not below. 10.0.16, the newest, would pull further packages along and is for an
update of its own. With 10.0.13 the test failed none of 1,680 runs, with two full runs going beside them most of the time.

### The runs after it

| Run | Total | Passed | Failed | Skipped |
|---|---|---|---|---|
| after the four patches, by itself | 7439 | 7433 | 1 | 5 |
| again | 7439 | 7434 | 0 | 5 |
| again | 7439 | 7433 | 1 | 5 |
| with 10.0.13, beside twelve loops of the track test | 7439 | 7434 | 0 | 5 |
| again, as the one before | 7439 | 7434 | 0 | 5 |

The failure in the third row is the track test. **The one in the first row is not explained:**
`ChatRowXamlTests.Without_an_entry_the_tooltip_is_the_state_alone`, which this branch does not touch, failed in half a
second, and its message was not kept. It failed none of 360 runs alone, six loops at a time, nor in any other full run
before or since.
