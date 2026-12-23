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
