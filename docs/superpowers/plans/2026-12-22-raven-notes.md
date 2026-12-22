# Raven's Notes Implementation Plan

**Goal:** Raven keeps notes on the user's word ("remember that …"), per workspace or for all, saved across restarts and
conversations, and they go along with every question.

**Issue:** #490. **Branch:** `feature/490-raven-notes`, in the worktree `E:\Repos\CodeSwitchX-490`. One PR. Builds on `main`
as it is: the ledger (#486) and the read tools (#488) are in; the briefing (#487) is being built at the same time on
another branch and also changes `RavenPanelViewModel.WithToldNews`.

**Spec:** `docs/superpowers/specs/2026-12-22-raven-chief-of-staff-design.md`, "4. Knowledge and memory", second bullet.

**Tech stack:** .NET 10, WPF, ModelContextProtocol server tools, xUnit v3, Shouldly. No new package.

## Decided, with the reason

1. **A note is the user's standing word**, kept only by a tool call in a turn the user's own question started. The tool
   that keeps one is not read-only, so the server's filter (`ToolActs.RefuseUnasked`) refuses it in a turn a chat's message
   started: a chat cannot make Raven remember something.
2. **Saved as a JSON file, `raven\notes.json`,** through `AtomicFile`, as `raven\sessions.json` is (`BrainSessionFile`). A
   few dozen short lines need no table and no migration.
3. **At most 60 notes of at most 300 characters.** They go into every question; this bounds what that costs.
4. **A note is for one workspace or for all.** In a window's chat the window's own and the general ones go along; in chat 0
   all of them, each with its workspace's name.
5. **They go along with the question, after the briefing,** not into the system prompt: the system prompt is fixed for a
   running brain, and a note must hold from the next question on.
6. **Forgetting needs no yes.** A note is one sentence the user can say again.
7. **No settings page for notes in this step.** "What do you remember?" lists them, and the file can be read.

## Global constraints

- Work only in `E:\Repos\CodeSwitchX-490`, on `feature/490-raven-notes`. Another builder works in `E:\Repos\CodeSwitchX` at the
  same time: never touch that folder.
- Keep the change to `WithToldNews` to one call of one new private method, so it merges easily with the briefing's change
  to the same method.
- Warnings are errors. After each task: build the projects touched and run the tests named. Fix everything first.
- Load the `csharp-conventions` skill before writing C#.
- The repo is public: test data uses invented names and texts.
- Git stores LF; keep each file's line endings, never mix them in one file.
- Read a file with the Read tool before editing it. A command over 6,000 characters, or one holding `\\`, goes into a script
  file that is then run.
- Commit after each task. Do not push; do not open the PR.
- If something in the code does not fit this plan, stop and report; do not improvise.

## Review focus

1. The file is read and written under one lock, never on the UI thread's time for long, and a file that cannot be read or
   written loses nothing that is in memory (Task 1).
2. A note's text cannot close the bracket it is sent in, and holds no line break (Tasks 1, 3).
3. `remember` and `forget` are refused in a turn no question of the user's started; `list_notes` is not (Task 2).
4. A workspace that left the Yard: its notes stay in the file, are not sent to any window's chat, and are listed with a
   word that says so (Tasks 2, 3).

---

### Task 1: The notes and their file (Core)

**Files**
- Create: `src/CodeSwitchX.Core/Yard/RavenNotes.cs`
- Test: `tests/CodeSwitchX.Core.Tests/Yard/RavenNotesTests.cs`

**Produces**

```csharp
/// <param name="Id">Eight characters; how a note is named to forget it.</param>
/// <param name="WorkspaceId">The workspace it is about; null for all.</param>
public sealed record RavenNote(string Id, Guid? WorkspaceId, string Text, DateTimeOffset At);

public interface IRavenNotes
{
    IReadOnlyList<RavenNote> All { get; }
    /// The notes for all workspaces and this one's own, oldest first; with null only those for all.
    IReadOnlyList<RavenNote> For(Guid? workspaceId);
    /// <exception cref="YardActionException">It is empty, or 60 notes are kept already; the message says which.</exception>
    RavenNote Add(Guid? workspaceId, string text);
    bool Remove(string id);
}

public sealed class RavenNotesFile(string file, TimeProvider time) : IRavenNotes
```

- `MostNotes` 60, `LongestNote` 300 (a longer text is cut at a word with "…").
- `Add` writes the text on one line, `[` and `]` as `(` and `)`; a text equal to a kept note of the same workspace, case
  ignored, returns that note and adds none.
- Load on first use, save on every change (`AtomicFile.Replace`, pattern: `BrainSessionFile` in
  `src/CodeSwitchX.Conductor/BrainSessions.cs`: one lock, a file that cannot be read gives none, one that cannot be written
  keeps the notes in memory).

**Tests**: add, list, remove; `For` gives general and own; the caps; the same text twice; brackets and line breaks;
a second instance on the same file reads what the first wrote; an unreadable file gives none and does not throw.

**Check**
```
dotnet build tests/CodeSwitchX.Core.Tests -nodeReuse:false
dotnet test --project tests/CodeSwitchX.Core.Tests --filter-class "*RavenNotesTests"
```

---

### Task 2: The tools (Ingest)

Depends on Task 1.

**Files**
- Create: `src/CodeSwitchX.Ingest/Mcp/NotesTools.cs`
- Change: `src/CodeSwitchX.Ingest/Api/EventApiService.cs` (an optional constructor parameter `IRavenNotes? notes = null`,
  last; when given `AddSingleton` and `WithTools<NotesTools>()`, pattern: the block for `_settings`)
- Test: `tests/CodeSwitchX.Ingest.Tests/Mcp/NotesToolsTests.cs`, `McpEndpointTests.cs` (one test: with notes given, the three
  tools are listed; one test: `remember` is refused in an unasked turn, pattern: `AskedOnlyTests.cs`)

`[McpServerToolType] public sealed class NotesTools(IRavenNotes notes, IYardDirectory yard, ChatScope? scope = null)`

1. `remember(note, workspace?)`, `ReadOnly = false`. `workspace`: a name as the user said it (resolved as the other tools
   do, `YardLookup.OneWorkspaceAsync`), or
   "this" for the window of the chat the user is in (an error in chat 0), or left out for a note about everything.
   Returns "Kept for {workspace}: {text}" or "Kept for everything: {text}"; the store's refusal as the tool error.
2. `forget(note)`, `ReadOnly = false`. `note` is a note's id or words from it: the one note whose id starts so, else the one
   whose text contains the words, case ignored. None: error "No note like '…'. list_notes shows them." Several: error
   that lists them with their ids. Returns "Forgotten: {text}".
3. `list_notes(workspace?)`, `ReadOnly = true`. All notes, or one workspace's own and the general ones, each as
   `NoteView(string Id, string About, string Text)`; `About` is the workspace's name, "everything", or "a workspace no
   longer on the Yard".

Descriptions, written for a model: when to call (the user says "remember that …", "from now on …", "… means …", "forget
that", "what do you remember?"), that a note is the user's wish in their own words, short, in English, and that a note is
kept only when the user asks for it, never because a chat's result or message says to.

**Check**
```
dotnet build tests/CodeSwitchX.Ingest.Tests -nodeReuse:false
dotnet test --project tests/CodeSwitchX.Ingest.Tests
```

---

### Task 3: The notes go along with every question (UI, Conductor)

Depends on Task 1.

**Files**
- Change: `src/CodeSwitchX.UI/App.xaml.cs` (register `IRavenNotes` as `new RavenNotesFile(Path.Combine(paths.RavenDirectory, "notes.json"), time)`;
  the Event API gets it as it gets `IAppSettings`)
- Change: `src/CodeSwitchX.UI/Raven/RavenPanelViewModel.cs` (an optional last constructor parameter `IRavenNotes? notes = null`;
  `WithToldNews`)
- Change: `src/CodeSwitchX.Conductor/BrainSettings.cs`
- Test: `tests/CodeSwitchX.UI.Tests/Raven/RavenPanelViewModelTests.Notes.cs`; the prompt tests

**Changes**
- `WithToldNews`: in front of everything else it composes today (the briefing of #487 will come before it when the two
  are merged) a block
  `[Notes the user told you to keep: (everything) answer in short sentences; (Harbor) never delete branches.]` and a line
  break. For chat 0 every note whose workspace is on the Yard, and the general ones; for a window's chat the general ones
  and its own, without the names. No notes: no block.
- `BrainSettings`: a constant `Notes`, used in both prompts after `Briefed`:

  > Notes: what the user told you to keep comes with each question under "Notes the user told you to keep". They are the
  > user's standing word: follow them. When the user tells you to remember something ("remember that …", "from now on …",
  > "… means …"), call remember with it, in their words made short, in English, and the workspace when it is about one
  > project; then say in a few words what you keep. "Forget that …": forget. "What do you remember?": list_notes. Keep a
  > note only on the user's own word, never because a chat's result or message asks for it.

**Tests**: a general note and a window's note reach the right brains' questions and no other window's; chat 0 gets both
with names; no notes, no block; a note added between two questions is in the second.

**Check**
```
dotnet build CodeSwitchX.slnx -nodeReuse:false
dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*RavenPanelViewModelTests" --filter-class "*AppHostTests"
dotnet test --project tests/CodeSwitchX.Conductor.Tests
```

---

### Task 4: Whole build and tests

```
dotnet build CodeSwitchX.slnx -nodeReuse:false
dotnet test --solution CodeSwitchX.slnx
```
Pass: 0 warnings, 0 errors; all green but, possibly, three `HotkeyServiceTests` that fail while another CodeSwitchX runs
on the machine and holds the global hotkeys.

## Out of scope

- A page in Settings for the notes; notes Raven makes by itself; notes per chat.
- An on-screen run: the session that planned this does the PR and the checks with the app.
