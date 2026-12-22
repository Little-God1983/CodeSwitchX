# Chat Ledger Implementation Plan

**Goal:** The app keeps a ledger of what every Claude Code chat last did (what it was asked, what came of it, what it asks
of the user), made once when a chat's turn ends and saved. The news and the catch-up take the entry instead of asking the
teller at the moment of speaking, and a chat's row on its tile shows it as a tooltip.

**Issue:** #486. **Branch:** `feature/486-chat-ledger`. One PR.

**Spec:** `docs/superpowers/specs/2026-12-22-raven-chief-of-staff-design.md`, "1. The work ledger".

**Tech stack:** .NET 10, WPF, CommunityToolkit.Mvvm, EF Core + SQLite, xUnit v3, Shouldly. No new package.

## How it fits

Since #483 the teller is asked, when news is told, for `outcome | ask` of each finished chat, from the chat's last turn
(`TranscriptLastReply.ReadTurn`, `RavenPanelViewModel.SummaryPrompt`, `Summed`). This plan moves that one call to the
moment a turn ends and keeps its result:

```
SessionChanged (a turn ended) -> ChatLedger -> ReadTurn -> teller -> ChatLedgerEntry -> saved, kept in memory, Changed
                                                                          |                |                    |
                                            TellLinesAsync awaits it (news, catch-up)   after a restart     tile tooltip
```

## Decided, with the reason

1. **One entry per chat, its latest turn.** The ledger says where a chat stands, not its history; the transcript has that.
2. **Made when the turn ends, for every chat the Yard shows**, also in windows the user is not looking at. That is the
   point: the entry is there before anyone asks. It costs one small-model turn per finished turn; the owner agreed.
3. **A brain of its own for the ledger** (`BrainRole.Teller`, a second instance). The news teller still words the remark
   about other waiting chats and long permission commands; one brain takes one question at a time, and the two must not
   wait on each other.
4. **Turns that end together share one question.** The teller's question already takes several chats, and several chats
   ending at once (a usage limit) would otherwise start a queue.
5. **The transcript is read as the turn ends, not when the teller is free, and again if it is behind.** Once the user
   answers, the chat's next turn writes into the same file. The reply's line carries a time: a reply later than the turn's end
   is not this turn's, and the entry is made without words; a reply older than the turn's start (its prompt, or the end of the
   background job it reacts to, when that was later) is the turn before, so the read is tried again (4 times, half a second
   apart). After the last read a reply since the chat's last prompt is taken: it is the turn's own, said before a background
   job that then ended with nothing reacting (review round 2). One from before that prompt gives an entry without words,
   since the turn wrote none of its own (review round 1: told under the new time, the older turn's outcome would be
   false). With no prompt seen in this run, what is there is taken. Today the transcript is read 1.5 s or more after the turn's end with no such check.
6. **A turn Raven stopped gets an entry that says so**, without a teller call: its last words are mid-work.
7. **Saved in the database, a table of its own, kept 30 days.** A chat's title is stored there already; the entry adds at
   most 200 characters of its last prompt and one line of outcome. It is added to `docs/review/decisions.md`, because
   that file rules that hook payloads are not stored.
8. **The panel takes the outcome from the ledger when it has one, and asks the teller as before when it has none.** The
   panel's tests that script the teller for summaries (about 150 uses) pin the teller's own wording and timing; they stay
   valid for a panel built without a ledger. The app always builds it with one.
9. **`SummaryPrompt`, `Summed` and their helpers stay in `RavenPanelViewModel`** as `internal static`; the ledger calls
   them. Moving them is a refactoring with no user-visible part.
10. **The entry never goes to a brain that acts in this step.** `whats_new` and the facts told to the acting brains stay
    as they are (#487 changes that, with its own ruling).

## Global constraints

- Branch `feature/486-chat-ledger` in `E:\Repos\CodeSwitchX`. Another builder works in `E:\Repos\CodeSwitchX-488` at the
  same time: never touch that folder.
- Warnings are errors. After each task: build the projects touched and run the tests named. Fix everything first.
- Load the `csharp-conventions` skill before writing C#.
- The repo is public: test data uses invented names and texts.
- Git stores LF; keep each file's line endings, never mix them in one file.
- Read a file with the Read tool before editing it. A command over 6,000 characters, or one holding `\\`, goes into a script
  file that is then run.
- Panel tests are `[WpfFact]`/`[WpfTheory]` (a test enforces it); time is `FakeTimeProvider`; never `Task.Delay` without
  the `TimeProvider`.
- Commit after each task. Do not push; do not open the PR.
- If something in the code does not fit this plan, stop and report; do not improvise.

## Review focus

1. `SessionChanged` is published while the session engine holds its lock: the ledger's handler only notes the job, starts
   its read on another thread and returns (Task 3).
2. Two turns of one chat ending close together: the older job must not overwrite the newer entry, and whoever waits for
   the older turn gets null, not the newer entry (Task 3).
3. A teller that fails, hangs or answers fewer lines than asked: every job ends, with an entry that has no outcome
   (Task 3).
4. The panel waiting for an entry: bounded (6 s), and a stopped telling stops waiting (Task 5).
5. `ChatNewsLine` objects are tracked by reference for "heard": never replace a line with a copy (Task 5).
6. A row made after its entry (a tile re-arranged, a chat shown later, a restart) still gets its tooltip (Task 6).

---

### Task 1: The reply's time (Ingest)

**Files**
- Change: `src/CodeSwitchX.Ingest/Transcripts/TranscriptLastReply.cs`, `TranscriptDigest.cs`
- Test: `tests/CodeSwitchX.Ingest.Tests/Transcripts/TranscriptLastReplyTests.cs`

**Change**
- `LastTurn` gets a fourth, optional member: `public sealed record LastTurn(string? Asked, string Start, string? End, DateTimeOffset? At = null)`,
  "when the reply's line was written; null for a line without a time".
- `ReadTurn` fills it from the `timestamp` of the reply's own line. `TranscriptDigest.TimeOf(string line)` reads that field
  today and is private: make it `internal` and use it. `Read` does not change.

**Tests**: a reply line with `"timestamp":"2026-05-04T10:00:00.000Z"` gives that time; one without gives null (so every
existing test still passes unchanged).

**Check**
```
dotnet build tests/CodeSwitchX.Ingest.Tests -nodeReuse:false
dotnet test --project tests/CodeSwitchX.Ingest.Tests --filter-class "*TranscriptLastReplyTests" --filter-class "*TranscriptDigestTests"
```
Pass: 0 warnings; all green.

---

### Task 2: The entry and where it is saved (Core, Data)

Independent of Task 1.

**Files**
- Create: `src/CodeSwitchX.Core/Yard/IChatLedger.cs` (interface, entry record, kind)
- Create: `src/CodeSwitchX.Core/Persistence/IChatLedgerStore.cs`, `src/CodeSwitchX.Core/Persistence/LedgerRecord.cs`
- Create: `src/CodeSwitchX.Data/Stores/ChatLedgerStore.cs`; change `CodeSwitchXDbContext.cs`, `DataServiceCollectionExtensions.cs`
- Create: a migration `ChatLedger` (`dotnet tool restore`, then `dotnet ef migrations add ChatLedger --project src/CodeSwitchX.Data`;
  keep the block-scoped namespace it writes)
- Change: `docs/review/decisions.md` (one row under "By design", area Persistence, saying what is stored, for how long, and
  why it is not a hook payload; with the issue number)
- Test: `tests/CodeSwitchX.Data.Tests/ChatLedgerStoreTests.cs` (pattern: `SettingsStoreTests.cs` with `SqliteFixture`)

**Produces** (`CodeSwitchX.Core.Yard`)

```csharp
public enum LedgerKind { Finished, Failed, Stopped }

/// What a chat's last turn came to, as the app keeps it (#486).
/// <param name="At">When the turn ended.</param>
/// <param name="Asked">What it was asked, in short; null when the turn's prompt was no request in words.</param>
/// <param name="Outcome">What came of it, one headline; null when it could not be worded, or the turn was stopped.</param>
/// <param name="Ask">What it asks of the user ("it asks whether to merge"); null when it asks nothing.</param>
public sealed record ChatLedgerEntry(string SessionId, Guid? WorkspaceId, LedgerKind Kind, DateTimeOffset At, string? Asked, string? Outcome, string? Ask)
{
    /// The outcome and what it asks as one clause, as Raven says it after "Chat X finished:"; null with neither.
    public string? Said => Outcome is { Length: > 0 } && Ask is { Length: > 0 } ? $"{Outcome}; {Ask}" : Outcome ?? Ask;
}

public interface IChatLedger
{
    /// The chat's entry, its latest turn; null when it has none.
    ChatLedgerEntry? Of(string sessionId);
    /// Every entry kept, newest first.
    IReadOnlyList<ChatLedgerEntry> Entries { get; }
    /// The entry of the turn that ended then. Waits while it is being made. Null when nothing is known of that turn (the
    /// ledger was made after it), or a later turn of the chat has ended since. Never throws but for cancellation.
    Task<ChatLedgerEntry?> EntryAsync(string sessionId, DateTimeOffset turnEndedAt, CancellationToken ct);
    /// An entry was made, or loaded at the start. Raised on any thread.
    event Action<ChatLedgerEntry>? Changed;
}
```

(`CodeSwitchX.Core.Persistence`)

```csharp
public interface IChatLedgerStore
{
    Task<IReadOnlyList<ChatLedgerEntry>> LoadAsync(CancellationToken ct = default);
    /// The chat's entry is this one now.
    Task SaveAsync(ChatLedgerEntry entry, CancellationToken ct = default);
    Task PruneAsync(DateTimeOffset olderThan, CancellationToken ct = default);
}
```

- `LedgerRecord`: a mutable class as `Setting` is (`SessionId` key, max 128; `WorkspaceId`; `Kind` stored as a string,
  `HasConversion<string>()`; `At`; `Asked` max 400; `Outcome` max 400; `Ask` max 400), table `ChatLedger`, an index on `At`.
- `ChatLedgerStore` (pattern: `SettingsStore`, a context per call from `IDbContextFactory`): `SaveAsync` finds the row by
  key and updates it or adds one. One caller saves, one entry after another, so read-then-write is safe here; say so in a
  comment (the settings store needed one statement because two saves could race). `PruneAsync` with `ExecuteDeleteAsync`
  (pattern: `SessionStore.PruneEventsAsync`). Texts longer than the columns are cut before saving.
- Registered in `AddCodeSwitchXData` as the other stores are.

**Tests**: an entry round-trips with every field, null ones too; a second save for the same chat replaces the first; prune
removes only the older; an unknown kind in a row (written by a later version) is skipped on load, not thrown on.

**Check**
```
dotnet build tests/CodeSwitchX.Data.Tests -nodeReuse:false
dotnet test --project tests/CodeSwitchX.Data.Tests
```
Pass: 0 warnings; all green, including the test that the model has no pending changes.

---

### Task 3: The ledger (UI)

Depends on Tasks 1 and 2.

**Files**
- Create: `src/CodeSwitchX.UI/Raven/ChatLedger.cs`
- Change: `src/CodeSwitchX.UI/Raven/RavenPanelViewModel.cs` (two small additions to the static wording, below)
- Test: `tests/CodeSwitchX.UI.Tests/Raven/ChatLedgerTests.cs`

**Wording, reused**
- Add `internal static string SummaryPrompt(string kind, IReadOnlyList<(string What, LastTurn Turn)> turns)`; the private
  `Summaries` builds its lines from such pairs, and the existing overloads map their `ChatNewsLine`s to them. The text the
  existing overloads produce does not change by one character.
- Add `internal static (int? Number, string Outcome, string Ask) SummedParts(string line)`; `Summed` joins what it returns.

**`ChatLedger`**: `public sealed class ChatLedger : IChatLedger, IDisposable`

```csharp
public const string BrainKey = "raven-ledger";

public ChatLedger(IEventBus bus, IConductorBrain teller, IChatLedgerStore store, TimeProvider time,
    Func<string?, LastTurn?> lastTurn, Func<string, bool> stoppedOnPurpose, ILogger<ChatLedger> logger)
```

Constants: `Settle` 250 ms (turns that end within it share a question), `MostPerQuestion` 5, `Reads` 4 and `ReadAgainAfter`
500 ms (decision 5), `TellerLimit` 60 s, `KeptFor` 30 days.

- **At construction**: subscribes to `SessionChanged`; starts the load (not awaited, failures logged): `PruneAsync(now - KeptFor)`,
  `LoadAsync`, each loaded entry kept unless the chat already has a newer one, `Changed` raised for each kept.
- **The handler** (runs under the engine's lock: it must only take the ledger's own lock, note the job, start its read and
  return): a turn ended when the chat was `Working` or `Waiting` and is `Idle` or `Errored` now, a hook has spoken for it in
  this run (`HookSeen`), it is no keep-alive turn, failed or not, and the chat shows on a workspace; anything else is ignored.
  This is a rule of its own, not `ChatNews.KindOf`: a chat whose claude goes while it sits idle is news but no turn, and a turn
  that ends while the chat waits (a prompt denied, Esc) is a turn but no news. `Errored` or `TurnFailed` is kind `Failed`, else
  `Finished`; a turn for which `stoppedOnPurpose(sessionId)` is true is kind `Stopped`. The job is `(Current snapshot, kind,
  the task of its read)`; it becomes the chat's pending turn, keyed by `Current.StateSince`, with a `Task<ChatLedgerEntry?>`
  that `EntryAsync` hands out.
- **One worker at a time** (a loop started when a job is noted and none runs; pattern for a single runner:
  `RavenPanelViewModel.Summarize`/`SummarizeAllAsync`, but here thread-safe under the ledger's lock):
  1. Waits `Settle` (with the `TimeProvider`), then takes up to `MostPerQuestion` jobs, oldest first. A job whose chat has
     a newer job by now is ended with null and dropped.
  2. Awaits the jobs' reads, each begun by the handler and run off its thread (`Task.Run(() => lastTurn(path))`). A reply with
     a time later than the job's end is no turn of it. With none since the turn's start (the later of `Current.TurnStartedAt`
     and `Previous.JobsEndedAt`, as a reaction to a job's end has no prompt) the read waits `ReadAgainAfter` and reads again,
     up to `Reads` reads in all. Still behind then: a reply since `Current.TurnStartedAt` is taken, one from before it gives
     no words, and with no `TurnStartedAt` what is there is taken.
  3. Jobs of kind `Stopped`, and jobs with no turn, need no teller. For the rest, one question:
     `RavenPanelViewModel.SummaryPrompt("Turns ended", pairs)` with `What` "finished" or "failed"; the answer is read to its
     end, split into lines, each through `SummedParts`; a numbered line goes to its job, and when none is numbered the lines
     go in order (as `TellLinesAsync` does). A `BrainFailed`, an exception or `TellerLimit` passing leaves the jobs it did not
     answer without an outcome.
  4. Makes each job's entry: `Asked` from the turn; `Outcome` and `Ask` from its line, empty ones as null; `[` and `]` in
     all three texts written as `(` and `)` and line breaks as spaces (later steps put entries inside a bracketed block).
     Keeps it in memory unless the chat has a newer entry, saves it (a failure is logged and the entry still counts),
     completes the job's task with it, raises `Changed`.
  5. When no job is left: `teller.Rest()`.
- **`EntryAsync(sessionId, turnEndedAt, ct)`**: the chat's entry with `At == turnEndedAt` at once; its pending job's task
  when the job is for that time; null when the chat's entry or pending job is newer; otherwise nothing is known of that
  turn (the ledger was made after it): null. The wait follows `ct` (`WaitAsync(ct)`); cancelling a wait cancels no job.
- **`Dispose`**: unsubscribes; pending jobs end with null.
- Thread-safe: the bus calls on any thread, the panel from the UI thread.

**Tests** (`ChatLedgerTests`, plain `[Fact]`: no panel involved; `FakeBrain` as the teller, `FakeTimeProvider`, an
in-memory fake store, `ChatNewsTests.Chat(...)` for snapshots, a `lastTurn` function the test controls)
- A turn that ends gives an entry with what was asked, the outcome and what it asks, saved once, `Changed` raised once.
- A keep-alive turn, a chat going from Idle to Working, and a chat that waits for the user give none; nor do a keep-alive turn
  that fails, an idle chat whose claude goes (its entry stays), and an end no hook told of (a restore, a pause). A turn that
  ends while the chat waits gives one.
- Two turns ending within `Settle` are one question with "exactly 2 lines", and each chat gets its own line.
- Seven turns at once are two questions.
- A teller that fails, and one that answers one line for two chats: every job ends; the unanswered has no outcome but its
  `Asked`.
- The turn is read before the teller is free, and its end does not wait for the read. A reply later than the turn's end gives
  an entry without words and no question.
- A reply older than the turn's start (its prompt, or the later end of the job it reacts to) is read again; after four reads
  a reply since the last prompt is taken, one from before it leaves the entry without words, and with no prompt seen what is
  there is taken.
- A stopped turn gives kind `Stopped` with no teller question.
- `EntryAsync` for a turn being made waits and gets it; for an older turn of a chat that has ended a newer one, null; for an
  unknown chat, null; a cancelled wait throws `OperationCanceledException` and the entry is still made.
- A second turn of the same chat replaces the first entry; a late answer for the first never overwrites the second.
- Loaded entries are there after the start and raise `Changed`; a loaded entry does not replace a newer one made meanwhile;
  a store that throws on load or save is logged and nothing else breaks.
- Square brackets and line breaks in the teller's answer do not reach the entry.

**Check**
```
dotnet build tests/CodeSwitchX.UI.Tests -nodeReuse:false
dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*ChatLedgerTests" --filter-class "*ChatNewsTests"
```
Pass: 0 warnings; all green.

---

### Task 4: The app builds it (UI)

Depends on Task 3.

**Files**: `src/CodeSwitchX.UI/App.xaml.cs`

- `services.AddKeyedSingleton<IConductorBrain>(ChatLedger.BrainKey, (sp, _) => ToollessBrain(sp, BrainRole.Teller));` next
  to the teller's line.
- `services.AddSingleton<IChatLedger>(sp => new ChatLedger(...))` with `path => TranscriptLastReply.ReadTurn(path)` and
  `sp.GetRequiredService<TurnStops>().StoppedLately`, next to `ChatNews`.

**Check**
```
dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*AppHostTests"
```
Pass: green (it builds every registered service).

---

### Task 5: The news and the catch-up take the entry (UI)

Depends on Task 3.

**Files**
- Change: `src/CodeSwitchX.UI/Raven/ChatNews.cs`, `src/CodeSwitchX.UI/Raven/RavenPanelViewModel.cs`
- Test: new `tests/CodeSwitchX.UI.Tests/Raven/RavenPanelViewModelTests.Ledger.cs`; `ChatNewsTests.cs` for `At`

**Changes**
- `ChatNewsLine` gets `public DateTimeOffset At { get; init; }` (not a constructor parameter: about 60 places construct
  one): when the turn ended or the chat began to wait. `ChatNews.TakeAsync` sets it from the slot's `At`.
- `RavenPanelViewModel`'s constructor takes `IChatLedger? ledger = null` as its last parameter (about 40 tests construct
  the panel; they stay as they are).
- `public static readonly TimeSpan LedgerWait = TimeSpan.FromSeconds(6);` next to `SummaryWait`: how long a telling waits
  for entries, counted from its start.
- In `TellLinesAsync`, with a ledger:
  - A line that is not `NeedsYou` may have an outcome: for each such line among those told, `_ledger.EntryAsync(line.SessionId, line.At, floor)`
    is started at once, all together.
  - They are awaited in the order the lines are said, each until it completes or `LedgerWait` since the telling began has
    passed (pattern: `await Task.WhenAny(task, Task.Delay(left, _time))` as at the use of `SummaryWait`); the line's summary
    is the entry's `Said`, or none. After each, `SayReady(all: false)`, so a line is said as soon as it and those before
    it are known.
  - The teller is asked only when `others` wait, and then for the remark alone: `SummaryPrompt(kind, [], others)`, which is
    the question it already gets when no chat has anything to sum up. Its answer is taken exactly as in that case today.
  - Without `others` the teller is not asked, and the method's `Asked` result is false.
  - The simplest shape: one local list, "the lines the teller sums up", which is `summed` without a ledger and empty with
    one, used wherever the question is built and its answer parsed; `summed` and `summaries` stay what `SayReady` reads.
- With a ledger, news of the chat the user is in does not warm the teller when it arrives (`Arrived` handler), and a
  catch-up does not warm it for lines to sum up (`CatchUpOn`): only a long permission command still does. Without a ledger
  both stay as they are.
- `NeedsSummary` stays as it is; with a ledger the panel uses "not `NeedsYou`" where it decides whether a line waits for a
  summary.
- Nothing else changes: `WriteNews`, the facts told to the acting brains, `whats_new`, the sounds, "heard" marking.

**Tests** (`RavenPanelViewModelTests.Ledger.cs`; pattern: `RavenPanelViewModelTests.News.cs`: `NewsVmAsync`, `Changes`,
`GraceAsync`, `_speech.Spoken`; build the panel with a real `ChatLedger` over a second `FakeBrain` and a fake store, so the
news teller `_teller` and the ledger's teller are told apart)
- A chat finishes: Raven says "Chat X finished: <the ledger's outcome>; <its ask>." and the news teller was not asked.
- The entry is still being made when the telling begins: the line waits for it and is then said with it.
- The entry does not come within `LedgerWait`: the line is said as "Chat X finished." and the telling ends.
- The ledger's teller fails: "Chat X finished."
- Two chats finish: both lines with their own outcomes, in the order of today.
- Another chat waits elsewhere: the line with the ledger's outcome, then the remark from the news teller, whose question
  holds no chat line ("exactly" is not in it).
- A chat that needs the user is told with its notification, as today, and no entry is asked for it.
- Catch-up after being away: the lines are said with the entries made back then, and no teller is asked.
- A telling that is interrupted while it waits for an entry stops, and the news stays unread as today.
- News arriving for the current chat does not warm the news teller (`WarmUps` 0).
- Every existing panel test passes unchanged.

**Check**
```
dotnet build tests/CodeSwitchX.UI.Tests -nodeReuse:false
dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*RavenPanelViewModelTests" --filter-class "*ChatNewsTests" --filter-class "*ChatLedgerTests"
```
Pass: 0 warnings; all green.

---

### Task 6: The tooltip on a chat's row (UI)

Depends on Task 3.

**Files**
- Change: `src/CodeSwitchX.UI/Yard/ChatRowViewModel.cs`, `YardViewModel.cs`, `WorkspaceTileViewModel.cs` (where a row is
  made, `NewRow`), `YardView.xaml` (`ChatRowTemplate`, the title's tooltip)
- Test: `tests/CodeSwitchX.UI.Tests/Yard/ChatRowViewModelTests.cs`, `YardViewModelTests*.cs`, and one XAML test of the
  tooltip (pattern: `ComfyRegistryXamlTests.cs`)

**Changes**
- `ChatRowViewModel`: `[ObservableProperty] private string? _lastTurnTip;` and a static
  `internal static string? LastTurnTipOf(ChatLedgerEntry? entry, TimeProvider time)` that words it:
  ```
  Asked: add a retry to the upload
  Finished 14:05: the retry backs off and the tests pass
  It asks whether to merge PR 12
  ```
  - First line only with an `Asked`. Second line: "Finished", "Failed" or "Stopped", the local time (`HH:mm` today, else
    `d MMM HH:mm`), and ": outcome" when there is one, else a full stop. Third line only with an `Ask`, its first letter
    upper case. Null for no entry.
- `YardViewModel`: an optional last constructor parameter `IChatLedger? ledger = null`. It subscribes
  `ledger.Changed += entry => _ui.Post(() => ShowLastTurn(entry))`, and `ShowLastTurn` sets the tip on the chat's row
  wherever it is (pattern: `MarkVoice` and `_voiceLabels`). A row made later takes its tip from `ledger.Of(sessionId)`
  where rows get their voice label today (`NewRow`, `Apply`). Unsubscribe where the view model lets go of its other
  subscriptions.
- `YardView.xaml`: the title's tooltip keeps its first line (state, model, last tool) and shows the tip below it, in a
  second `TextBlock` that is collapsed without one (`NullToCollapsed`), wrapped at about 420 wide.

**Tests**
- `LastTurnTipOf`: all three lines; no `Asked`; no outcome; a stopped turn; yesterday's time; no entry gives null.
- An entry raised for a chat on a tile sets its row's tip; a row made after the entry has it; an entry for a chat on no
  tile does nothing and throws nothing.
- The XAML: a row with a tip shows it in the title's tooltip; a row without shows only the first line.

**Check**
```
dotnet build tests/CodeSwitchX.UI.Tests -nodeReuse:false
dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*ChatRowViewModelTests" --filter-class "*YardViewModelTests" --filter-class "*AppHostTests"
```
plus the new XAML test's class. Pass: 0 warnings; all green.

---

### Task 7: Whole build and tests

```
dotnet build CodeSwitchX.slnx -nodeReuse:false
dotnet test --solution CodeSwitchX.slnx
```
Pass: 0 warnings, 0 errors; all green but, possibly, three `HotkeyServiceTests` that fail while another CodeSwitchX runs
on the machine and holds the global hotkeys. A test that fails only while the other builder's tests run at the same time
is run again alone before it is called a failure.

### Task 8: With the real Claude Code (one small turn)

Write a throwaway test (not committed) that builds a real `ChatLedger` over a real `ClaudeCliBrain` with `BrainRole.Teller`
(pattern: how `App.xaml.cs` builds the tool-less brains; `AppPaths` pointed at a new temp folder), a fake store, the real
`TranscriptLastReply.ReadTurn`, and a transcript file written by the test: a prompt "Add a retry to the upload", then a
reply of four sentences that begins "The retry is in: the upload now backs off three times, and all 212 tests pass." and
ends "Shall I merge it into main?". Publish the `SessionChanged` for a turn that ended, await `EntryAsync`, and print the
entry.

Pass: `Asked` is the prompt; `Outcome` says the retry is in or the tests pass; `Ask` says it asks whether to merge. Report
the entry word for word and how long it took, then delete the test. If it cannot be made to run in 20 minutes, stop and
report what was tried.

## Out of scope

- Giving entries to the brains that act, the briefing, `whats_new` (#487).
- Missions (#489), read tools (#488), notes (#490).
- A setting to turn the ledger off, the ledger's own model, a second line on the row.
- An on-screen run: the session that planned this does the PR and the checks with the app.
