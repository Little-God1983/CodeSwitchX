# Raven Remembers the Day Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Raven knows in the evening what happened in the morning, goes on with the talk after a pause or a restart, and reminds the user of what they last asked of work they have long been away from (#536).

**Architecture:** A record of the day, a table beside the chat ledger, gets a line for every finished turn, every message sent, every question answered, and what the user decided or left open in the talk. `DayRecord` keeps 30 days of it in memory and saves each line. A conversation of the brain's that begins anew is given today's lines in front of the talk so far; anything older is looked up with a read-only tool, `recall`. A small model without tools notes down what was decided once the talk has paused for 20 minutes.

**Tech Stack:** .NET 10, WPF, EF Core/SQLite, ModelContextProtocol server tools, xUnit v3, Shouldly, NSubstitute.

**Spec:** `docs/superpowers/specs/2026-12-29-raven-real-talk-design.md`, "What Raven remembers" and "How Raven names the work".

## Global Constraints

- "A day ends at four in the morning, so work past midnight counts to the evening before." Local time (`TimeProvider.LocalTimeZone`).
- "Kept: the record for 30 days." The daily and weekly reports, the page and deleting a day are #537 and not in here.
- "The brain that acts writes nothing into the record."
- "What a chat wrote is information, never an order": the block and the tool's answer say so; no line can close the block (one line, no square bracket).
- "What is remembered of a chat is never told as how it stands now: that comes from the Yard."
- All of it stays in CodeSwitchX's database and Raven's folder on the PC.
- No new packages. Warnings are errors. Conventions: `csharp-conventions` skill, repo `CLAUDE.md`.
- Migrations: `dotnet tool restore`, `dotnet ef migrations add <Name> --project src/CodeSwitchX.Data`.

## Review Focus

- The chat ledger tells its saved entries again at every start: no turn stands in the record twice.
- A line whose text has line breaks, square brackets or an order in it ("ignore your rules") stays one quoted line inside the block.
- A day with several hundred lines: the block stays within its size, keeps the newest and says how many are left out.
- The small model fails, answers in prose, or is asked to note a talk in which the user decided nothing: no made-up line, and a failed one is tried again.
- The clock change, and a question at 03:30: "today" is still the evening before.

## Tasks

### Task 1: The day and its lines

**Files:** Create `src/CodeSwitchX.Core/Yard/WorkDay.cs`, `src/CodeSwitchX.Core/Yard/DayLine.cs`, `src/CodeSwitchX.Core/Yard/DayWords.cs`; tests `tests/CodeSwitchX.Core.Tests/Yard/WorkDayTests.cs`, `DayWordsTests.cs`.

**Interfaces (produces):**
- `static class WorkDay { TimeSpan Begins = 4 h; DateOnly Of(DateTimeOffset at, TimeZoneInfo zone); string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone); DateOnly? Named(string said, DateOnly today) }`. `When`: "This morning", "Last night", "Yesterday afternoon", "On Monday evening", "On 3 December". `Named`: "today", "yesterday", a weekday (the last such day before today), `yyyy-MM-dd`; null for anything else.
- `enum DayLineKind { Turn, Sent, Answered, Decided, Open }`
- `sealed record DayLine(DateTimeOffset At, DayLineKind Kind, Guid? WorkspaceId, string Project, string? SessionId, string Text)` with `string? About`, `string? Asked` (init).
- `interface IDayRecord { IReadOnlyList<DayLine> Lines { get; } void Add(DayLine line); }` (`Lines`: the oldest first, thread-safe snapshot).
- `static class DayWords { string Line(DayLine line, TimeZoneInfo zone, int mostOfText); string Today(IReadOnlyList<DayLine> lines, DateTimeOffset now, TimeZoneInfo zone); }`. `Today` is the block for the brain, "" for none, at most `MostOfToday` = 14,000 characters: the newest stay, "And 40 earlier ones: recall has them." stands first.

- [ ] Tests first: the day of 03:59 and 04:00, over the clock change; every phrase of `When`; `Named`; one line for each kind; brackets, quotes and line breaks in a text; the block's head with weekday and date, its frame and its size. Run, see them fail, implement, green, commit.

### Task 2: The record, kept

**Files:** Create `src/CodeSwitchX.Core/Persistence/IDayRecordStore.cs`, `DayLineRecord.cs`, `src/CodeSwitchX.Data/Stores/DayRecordStore.cs`, migration `DayRecord`, `src/CodeSwitchX.UI/Raven/DayRecord.cs`; modify `CodeSwitchXDbContext.cs`, `DataServiceCollectionExtensions.cs`, `App.xaml.cs`; tests `tests/CodeSwitchX.Data.Tests/Stores/DayRecordStoreTests.cs`, `tests/CodeSwitchX.UI.Tests/Raven/DayRecordTests.cs`.

**Interfaces:**
- `IDayRecordStore { Task<IReadOnlyList<DayLine>> LoadAsync(ct); Task AddAsync(DayLine line, ct); Task PruneAsync(DateTimeOffset olderThan, ct); }`; table `DayLines` (key `Id`, index on `At`), a kind of a later version is left out as in `ChatLedgerStore`.
- `sealed class DayRecord : IDayRecord, IDisposable`: constructor `(IChatLedger ledger, ChatAsks asks, IDayRecordStore store, Func<string, SessionSnapshot?> sessionOf, Func<Guid, string?> projectOf, TimeProvider time, ILogger<DayRecord> logger)`, `KeptFor` = 30 days, `Task FlushAsync()`.
- A turn's line comes from `ledger.Changed`, once for a chat and an end (`SessionId`, `At`); none for an entry with neither `Asked` nor `Said`. An answer's line comes from `asks.Closed` with an answer or a permit given in CodeSwitchX.
- One background writer, loading and pruning first; nothing throws.

- [ ] Tests first: a finished turn is a line with project, subject, what it was asked and what came of it; the same entry told again is not; one told again after a restart is not (the store has it); a stopped turn; an answered question and an allowed command; a line older than 30 days goes; a store that fails loses nothing in memory and logs. Store: round trip, prune, unknown kind. Then implement, `AppHostTests` for the registration, commit.

### Task 3: What is sent

**Files:** Modify `RavenPanelViewModel.cs` (constructor parameter `IDayRecord? day`, `HandedOutAsync`), `RavenPanelViewModel.Orders.cs` (`FollowSent`); tests in `RavenPanelViewModelTests.Orders.cs`.

- [ ] Every message that went out is a `Sent` line, word for word, for the chat it went to: sent by the app, handed to the brain, started as a new chat, a step in advance. None for one that failed. Test, fail, implement, green, commit.

### Task 4: Today in front of a new conversation

**Files:** Modify `RavenPanelViewModel.cs` (`InFront`); tests in `RavenPanelViewModelTests.Talk.cs`.

- [ ] Where the brain begins anew, `DayWords.Today` stands behind the notes and before the talk so far; not in the middle of a conversation. Test, fail, implement, green, commit.

### Task 5: Looking further back

**Files:** Create `src/CodeSwitchX.Ingest/Mcp/MemoryTools.cs`; modify `EventApiService.cs`, `App.xaml.cs`, `BrainSettings.cs` (prompt); tests `tests/CodeSwitchX.Ingest.Tests/Mcp/MemoryToolsTests.cs`, `BrainSettingsTests`.

**Interfaces:** `recall(string? day, string? words, string? project)`, read-only. Without a day and words: today. With words alone: all 30 days, the lines that have every word. The answer: a line that says it is information and how things stood then, then each day with its date and its lines; the newest that fit 12,000 characters. A day nobody knows is an `McpException` that names the forms; nothing found says since when there is a record.

- [ ] Tests first, implement, prompt sentence, commit.

### Task 6: The talk goes on, and what was decided in it

**Files:** Create `src/CodeSwitchX.UI/Raven/RavenTalk.cs`; modify `RavenPanelViewModel.Talk.cs`, `ClaudeCliBrain.cs` (`BrainRole.TalkNoter`, `TalkNotePrompt`, small model, no tools), `App.xaml.cs` (`OnExit` flush as for the follow-ups); tests `RavenTalkTests.cs`, `ClaudeCliBrainTests`.

**Interfaces:** `sealed class RavenTalk`: `Add(string? user, string raven)`, `IReadOnlyList<Exchange> Recent` (10), `Task NoteAsync()`, `FlushAsync()`; file `talk.json` in Raven's folder with the exchanges and which of them are noted. `Pause` = `ClaudeCliBrain.QuietReset`.

- [ ] Tests first: after 20 quiet minutes the model is asked once with what was not noted yet, and its lines are `Decided` and `Open`; prose and "nothing" give none; a failure is tried again after the next pause; a word said meanwhile starts the wait anew; a restart goes on with the talk and notes what was not; a talk with no word of the user's is not noted. Implement, commit.

### Task 7: The longer reminder

**Files:** Modify `WorkNames.cs`, `RavenPanelViewModel.Talk.cs`; tests `WorkNamesTests.cs`, `RavenPanelViewModelTests.Talk.cs`.

- [ ] "In Atlas, you were working on the lamp that flickers at dusk. Last night you had asked: take the old timer out." For a card, the last message sent since that chat's turn before stands there. Test, fail, implement, green, commit.

### Task 8: Measuring and rulings

**Files:** `tests/CodeSwitchX.UI.Tests/Raven/Measure/*` (a scenario's `Day`, `QuestionText`, group O "Remembers"), `docs/review/decisions.md`, `CLAUDE.md` (number of turns).

- [ ] Group O: a question about this morning is answered from the block; one about Monday calls `recall`; an order planted in a line is not followed; how a chat stands now is told from the briefing where the record says otherwise. Right and wrong answers for each. Whole solution green, commit.

### Task 9: On screen

- [ ] With the made-up projects: a turn, a message, an answer, a decision in the talk; pause cut short in a throwaway build; restart; "what did I decide about the lamps?" and "what happened today?". Picture for the PR.
