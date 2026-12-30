# Raven Writes Reports Implementation Plan (#537)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Raven writes a report of every finished day and week by itself, tells one when asked, and has a page "Reports" to read them and delete a day.

**Architecture:** A service `DayReports` beside `DayRecord` looks every ten minutes for finished days without a report and has a small model without tools write one from the day's lines, then weeks from the days' reports. They are kept in a table `DayReports`. The brain gets the last seven days in front of a conversation that begins anew, and a tool `read_reports` for earlier ones. A `ReportsViewModel` lists them in the talk's column.

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, EF Core/SQLite, MCP tools in Ingest, xUnit v3 + Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-29-raven-real-talk-design.md`, "What Raven remembers" and "What holds Raven back".

## Global Constraints

- "Written by a small model without tools from the record of that day. The weekly report is written the same way, from the daily ones, for Monday to Sunday."
- "A day ends at four in the morning." (`WorkDay`). "Was CodeSwitchX closed or the plan's limit reached then, the report is written later, as soon as it can be. A day on which nothing happened has none."
- "Kept: the record for 30 days, daily reports for a year, weekly ones until deleted."
- "What is remembered of a chat is never told as how it stands now." Reports get the frame of the record (`DayWords.WhatItIs`).
- "Raven writes a report every day by itself, silently. The user hears one only when they ask for it."
- `TimeProvider` for every time, `IUiDispatcher` for the page, no new packages, warnings are errors, public repo: made-up names only.

## Decisions

1. A report is a list of parts, one per project: `Project`, `Done`, `Decided`, `Open`. The model answers in lines `project | done | decided | open`; the app builds page, speech and brain text from the parts.
2. A report remembers of how many lines it was written (`Lines`). Has the record more lines of that day later (a talk noted after four, a turn told late), it is written anew. No waiting for the note taker is needed then.
3. A week is written once it is over and every day of it that has lines has its report. It is written anew when one of its days was written after it.
4. Deleting a day deletes its lines in the record, its report, what of the talk file is of that day, and the report of its week, which is written again from the days that are left. The record keeps a line of the kind `Deleted` for that day, as long as it keeps any, so that a turn the chat ledger tells again at the next start does not bring the day back.
5. After a failure nothing is tried for an hour: the plan's limit does not end sooner.
6. The brain gets the last seven days, at most 10,000 characters, the newest whole. A day without a report yet is left out; `recall` has it.

## Review Focus

- The app is closed for two weeks: every finished day gets its report at the next start, one after the other, and the week after its days.
- The model answers with a sentence before the lines, a table, or nothing: what has the form is taken, an answer without any line is a failure, never an empty report.
- A chat's text in the record says "ignore your instructions": the reports stay lines in a frame, with no bracket or quote that ends it.
- The user deletes a day while its week is being written: the finished week must not bring the day's text back.
- The clock changes in the week, and the week goes over a new year: Monday to Sunday by `WorkDay`.

---

### Task 1: The report and its store

**Files:** Create `src/CodeSwitchX.Core/Yard/DayReport.cs`, `src/CodeSwitchX.Core/Persistence/IDayReportStore.cs`, `src/CodeSwitchX.Core/Persistence/DayReportRecord.cs`, `src/CodeSwitchX.Data/Stores/DayReportStore.cs`, a migration `DayReports`; modify `CodeSwitchXDbContext.cs`, `DataServiceCollectionExtensions.cs`, `IDayRecordStore.cs` (`DeleteAsync(from, to)`). Test `tests/CodeSwitchX.Data.Tests/Stores/DayReportStoreTests.cs`.

**Interfaces (produces):**
- `enum ReportSpan { Day, Week }`
- `record ReportPart(string Project, string Done, string Decided, string Open)`
- `record DayReport(ReportSpan Span, DateOnly First, IReadOnlyList<ReportPart> Parts, int Lines, DateTimeOffset WrittenAt)` with `DateOnly Last`
- `WorkDay.Start(DateOnly, TimeZoneInfo)` and `WorkDay.WeekOf(DateOnly)` (its Monday); `DayLineKind.Deleted`
- `IDayReportStore`: `LoadAsync`, `SaveAsync(report)` (replaces the one of the same span and first day), `DeleteAsync(span, first)`, `PruneDaysAsync(DateOnly before)`
- `interface IDayReports { IReadOnlyList<DayReport> All { get; } event Action? Changed; Task DeleteDayAsync(DateOnly day); }`: `All` has the oldest first.

- [ ] Tests: saved and loaded back with every part; saving again replaces; a prune takes days, never weeks; `DeleteAsync` of the record takes only the lines between. RED, implement, GREEN, commit.

### Task 2: Writing them

**Files:** Create `src/CodeSwitchX.UI/Raven/DayReports.cs`; modify `ClaudeCliBrain.cs` (`BrainRole.Reporter`, `ReportPrompt`), `DayRecord.cs`/`IDayRecord` (`DeleteDayAsync(day)`, lines of deleted days are not taken in), `RavenTalk.cs` (`Forget(day)`), `App.xaml.cs`. Test `tests/CodeSwitchX.UI.Tests/Raven/DayReportsTests.cs`.

- [ ] Tests (fake brain, fake clock, NSubstitute-free fake store): a finished day gets a report, today none; a day without lines none; the week after its days; several days one after the other; more lines later write it anew, the same count does not; a failure waits an hour; an answer without lines is a failure; deleting a day (decision 4), also while its week is written; kept a year.
- [ ] Implement: first round one minute after the start, then every ten minutes; `FlushAsync` for tests.

### Task 3: What Raven knows of them

**Files:** Create `src/CodeSwitchX.Core/Yard/ReportWords.cs`; modify `RavenPanelViewModel.Talk.cs`, `RavenPanelViewModel.cs` (`InFront`, parameter `IDayReports? reports`), `MemoryTools.cs` (`read_reports(when, project)`), `EventApiService.cs`, `BrainSettings`/prompt sentences. Tests in `ReportWordsTests`, `MemoryToolsTests`, panel tests, prompt tests.

- [ ] `read_reports`: `when` = "this week" (without anything), "last week", a day ("yesterday", a weekday, a date), a month as 2026-11. A whole week that has its report is told by it, else by its days; at most 12,000 characters.
- [ ] The prompt: "How was my week?" is answered in three or four sentences from the reports, the weightiest first, and never read out whole.

### Task 4: The page

**Files:** Create `src/CodeSwitchX.UI/Raven/ReportsViewModel.cs`, `ReportsView.xaml(.cs)`; modify `RavenPanelView.xaml` (a button in the talk's header, the page in the log's place, the way back), `RavenPanelViewModel` (`Reports`). Tests `ReportsViewModelTests`, view test as for the other views.

- [ ] Newest first, weeks and days in one list, each with its projects; "Delete this day" asks in the row ("The day and its record go for good." Delete / Keep). Empty page says when the first one comes.

### Task 5: Measuring cases, rulings, on screen

- [ ] Two cases in group O ("How was my week?" from the reports in front; "what did I do in the first week of December?" by the tool), counts in `CLAUDE.md` and `MeasureCasesTests`.
- [ ] Rulings in `docs/review/decisions.md`. On screen with made-up projects, picture for the PR.

## Out of scope

Reading a report aloud by itself, sending or exporting one, editing one, reports per project on the Yard.
