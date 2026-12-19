# Yard Comfy Registry Row Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A ComfyUI pack's tile shows the version the Comfy registry last accepted, where the newest one stands, and the last four results on hover.

**Architecture:** Core reads `pyproject.toml` (`ComfyPack`) and the registry (`ComfyRegistryReader`), and keeps the results in memory (`ComfyRegistryActivity`), as `GitHubActivity` does for GitHub. The Yard puts pack and result on each `GitLine`; the tile makes its registry rows from its lines, as it makes its stable rows.

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, `HttpClient`, System.Text.Json, xUnit v3, Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-19-yard-comfy-registry-row-design.md`

## Global Constraints

- Branch `feature/481-comfy-registry-row`, one PR for #481. No new package.
- Words: `accepted`, `pending`, `rejected`. Colours: green `#22C55E`, grey, red `#F87171`.
- The repo is public: samples in tests use `acme-pack`, never a real pack.
- Warnings are errors; build and run the affected tests after every task.
- On-screen checks on the BenQ monitor only.

## Review Focus

1. The registry answers with an error page or something that is no list: the last result stays, nothing throws (Task 1).
2. `pyproject.toml` is held by an editor for a moment: the row stays (Task 1, Task 2).
3. `[tool.comfy]` only in a comment or a multi-line string: no pack (Task 1).
4. No version accepted yet: the row says so and shows no number (Task 2).
5. The first read fails (offline at the start): no row, not asked again every 30 s, and read by the next regular round (Task 2).

---

### Task 1: Read the pack and the registry (Core)

**Files:**
- Create: `src/CodeSwitchX.Core/ComfyRegistry/ComfyPack.cs`, `ComfyRegistryStatus.cs`, `ComfyRegistryReader.cs`, `ComfyRegistryActivity.cs`
- Test: `tests/CodeSwitchX.Core.Tests/ComfyRegistry/ComfyPackTests.cs`, `ComfyRegistryStatusTests.cs`, `ComfyRegistryReaderTests.cs`, `ComfyRegistryActivityTests.cs`

**Interfaces (produces):**
- `sealed record ComfyPack(string RepoPath, string Name, string? Version)`; `static ComfyPack? Parse(string repoPath, string toml)`; `static ComfyPack? Find(string top, IEnumerable<ComfyPack?>? known = null)` (a file held by another program gives the known one, pattern: `StableBuildRepo.Find`).
- `enum ComfyReview { Accepted, Pending, Rejected, Other }`
- `sealed record ComfyPackVersion(string Version, ComfyReview Review, string Word, string? Reason)`; `Reason` only for Rejected and Other.
- `sealed class ComfyRegistryStatus(IReadOnlyList<ComfyPackVersion> versions)`: `Versions` newest first, `Newest`, `Accepted`, `bool SameAs(ComfyRegistryStatus)`, `static ComfyRegistryStatus? Parse(string json)` (null: no list).
- `class ComfyRegistryReader(HttpClient http)`: `virtual Task<ComfyRegistryStatus?> ReadAsync(string name, CancellationToken ct)`; throws on an HTTP failure, null for an answer that is no list.
- `sealed class ComfyRegistryActivity(Func<string, CancellationToken, Task<ComfyRegistryStatus?>> read, ILogger<ComfyRegistryActivity> logger)`: `event EventHandler? Changed`, `ComfyRegistryStatus? For(string name)`, `IReadOnlyList<string> TakeUnasked(IEnumerable<string> names)` (each name once until `Retain` drops it), `void Retain(IReadOnlyCollection<string> names)`, `Task RefreshAsync(IReadOnlyCollection<string> names, CancellationToken ct)` (one round at a time, four reads at once, `Changed` once at the end when a result differs).

- [ ] Write the failing tests: pack found with comments, quotes and CRLF; no `[tool.comfy]`; in a comment; in a `"""` string; dynamic version; odd name refused; held file keeps the known one. Status: order by `createdAt`, the words, deleted left out, reason from JSON and from plain text, `[]` is an empty status, `{"error":""}` and an HTML page are null. Reader: the exact address asked, 500 throws. Activity: kept on failure, same instance when unchanged, `Changed` only on a change, a name asked once, `Retain` drops.
- [ ] Run `dotnet test --project tests/CodeSwitchX.Core.Tests --filter-namespace "*ComfyRegistry"`; expected: does not compile.
- [ ] Implement; the same command passes; commit `feat: read a ComfyUI pack's versions from the Comfy registry (#481)`.

### Task 2: The row on the tile (UI)

**Files:**
- Create: `src/CodeSwitchX.UI/Yard/ComfyRegistryRow.cs`
- Modify: `GitLine.cs` (`ComfyPack? Pack = null, ComfyRegistryStatus? Registry = null` at the end), `YardViewModel.cs`, `WorkspaceTileViewModel.cs`, `YardView.xaml`, `App.xaml.cs`
- Test: `tests/CodeSwitchX.UI.Tests/Yard/ComfyRegistryRowTests.cs`, `YardGitHubTests.ComfyRegistry.cs`, `ComfyRegistryXamlTests.cs`

**Interfaces:**
- `sealed record ComfyRegistryRow(string Name, string Lead, string? Version, ComfyReview Review, string Pill, string ToolTip)` with `string Url`, `string OpenText`, and `static IReadOnlyList<ComfyRegistryRow> Of(IReadOnlyList<GitLine> lines)`.
- Tile: `IReadOnlyList<ComfyRegistryRow> RegistryRows`, `OpenRegistryCommand(ComfyRegistryRow?)`.
- Yard: constructor parameter `ComfyRegistryActivity? comfy = null`; its own ten-minute timer; `internal Func<ProcessStartInfo, bool> Start`.

- [ ] Write the failing tests: the row for accepted, pending, rejected and none accepted; four lines at most; reason in brackets; the "not on the registry yet" line; one row for two checkouts; names where a tile has two packs; no row for an unknown pack. Yard: a first round reads the pack once and shows the row; the next git rounds do not ask again; the timer and the refresh button do; a failed read keeps the row; a tile without a pack has none. XAML: the row and its pill render, the section is collapsed without rows, and shows with only one of the two kinds.
- [ ] Implement: the pack is found where `StableBuildOf` is called; `AsShown` sets `Registry`; `RefreshGitLoopAsync` calls `Retain` and reads `TakeUnasked`; `RefreshAllAsync` and the timer read every pack shown; the rows are made in `OnGitLinesChanged`.
- [ ] Run `dotnet build CodeSwitchX.slnx` (0 warnings) and `dotnet test --project tests/CodeSwitchX.UI.Tests --filter-namespace "*Yard"`; commit `feat: a ComfyUI pack's tile shows its accepted registry version (#481)`.

### Task 3: Check and deliver

- [ ] `dotnet test --solution CodeSwitchX.slnx` is green (three `HotkeyServiceTests` fail while another CodeSwitchX runs).
- [ ] On screen, on the BenQ: the Utils pack's tile shows the row, the hover text matches the registry's answer, the pill opens the page.
- [ ] Push, open the PR ("Closes #481"), review by a fresh subagent, fix, merge.
