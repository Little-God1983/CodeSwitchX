# Yard: commit graph in the repository panel, and what runs on the repository line — design and plan

Date: 2026-12-13. Issue #441, one PR.

## Intent

Two things the Yard does not show today:

1. **Where a repository's branches stand.** To see whether a feature branch is merged, behind `main` or apart from it, the
   user opens SourceTree. A small graph of the last 50 commits in the repository panel answers it at a glance.
2. **That something runs.** A merge or a pull shows only on the open panel's button, and a read of GitHub (every ten
   minutes, after a merge) shows nowhere. The user wants to see on the Yard that an update is working.

## Decided with the user (2026-12-13)

- **What runs shows on the repository's own line**, not on the top bar: a blue pill with a turning ring, "Merging #405…" or
  "Pulling main…", in place of the state and behind pills until the job ends; a read of GitHub shows a turning ring in
  place of the line's branch icon, so nothing on the line moves.
- **The panel opens on the Graph when nothing is open**: pull requests when any are open, else issues when any are open,
  else the graph. A pill still opens its own tab.

## Decided from measurements

- **Every branch**, local and remote, with tags; no stash, no notes, no prefetch refs. Measured on 26 repositories of this
  PC: the last 50 commits need at most 5 lanes, with up to 383 branches; old branches fall outside the 50.
- **Repositories not on GitHub stay as they are** (their line opens the workspace): no registered workspace has one.
- **`git log` takes 0.2 to 0.4 s** on the largest of them, well under `GitInspector.DefaultTimeout` (5 s).

## Approaches

- **Lanes worked out in Core from the parent hashes, drawn by a small WPF element (picked).** Testable without git or WPF.
- **`git log --graph` and its ASCII parsed.** No layout code, but the characters say too little (which line is which
  branch) and their shape is git's to change. Ruled out by the issue.
- **A web view with a graph library.** A browser process and a dependency for 50 lines. Ruled out.

For what runs: **an observable object the line refers to (picked)**, as against a text in the `GitLine` record. A changed record
rebuilds every line of the tile: the open tooltip closes, the keyboard falls off the line, the ring starts over.

## Behaviour

### Graph tab

- The panel's last tab, "Graph", wherever the panel has a checkout. Read-only: a click on a commit does nothing.
- One row per commit, 24 px high so the lines join: the lanes, the labels, the subject (trimmed). Its tooltip: the whole
  subject, the short hash, author, date and time, and every label in full.
- Labels: the checked-out branch first and marked, then local branches, remote ones, tags. A remote branch at the same commit as
  the local one of its name shows as a short "origin" after it, as 560 px leave no room for the name twice. `origin/HEAD` is
  left out: it repeats the default branch. "HEAD" shows only when no branch is checked out. At most three labels, then "+2".
- A line above the rows: "The last 50 commits. Remote branches are as of the last fetch or pull."
- Read when the tab comes to the front, each time (it is a short local read); while it is in front also when a job of
  the checkout ends and when the checkout's commit or branch changes. The rows stay while they are read again.
- A read that fails says so in a line: alone when there are no rows, "showing what was last read" when there are. A
  repository without commits says "No commits yet."

### What runs, on the line

- The job pill shows on every line of the checkout the job runs on, the same ones whose panel names the job (`PanelCheckout.Key`).
- The ring turns from the moment a GitHub read is asked for until its result is in, on every line of the repositories it
  reads, also one no read has succeeded for yet, and on a folder no read has looked at yet, the first time. Never on a
  folder known not to be on GitHub.
- The local git round every 30 s shows nothing: the Yard would flicker twice a minute.
- With animations turned off in Windows the ring stands still.
- A screen reader hears it as the line button's item status.

## Not part of this

More than 50 commits, search, filters, commit details, any git action from the graph, a background `git fetch`.

## Plan

Each task ends with a green `dotnet build` and its tests.

1. **Core: read the history.** `src/CodeSwitchX.Core/Workspaces/GitHistory.cs`: records `GraphCommit`, `GraphRef`,
   `GraphRefKind`, and the parser. `GitInspector.HistoryAsync(root, ct)` runs `git log` through `_runGit`: null without an
   answer, empty without commits. `GitStartInfo` reads git's output as UTF-8 (author names).
   Check: `dotnet test --project tests/CodeSwitchX.Core.Tests --filter-class "*GitHistoryTests"`, with real git.
2. **Core: lanes.** `GraphLayout.Of(commits)` in `src/CodeSwitchX.Core/Workspaces/GraphLayout.cs`. A lane waits for one hash. A
   commit sits in the leftmost lane waiting for it, or the first free one; every other lane waiting for it joins it; its first
   parent keeps its lane, each other parent takes the lane already waiting for it or a free one. Lanes never shift sideways.
   Check: `*GraphLayoutTests`: linear, branch and merge, octopus, root, fewer than 50, a parent outside the 50.
3. **UI: the tab.** `Yard/GraphTabViewModel.cs`, `Yard/GraphCommitRow.cs`, `Yard/CommitGraphLines.cs` (drawing). `PanelCheckout` gets
   `History`. `GitHubPanelViewModel` gets `PanelTab` (List, Changes, Graph) in place of the Changes flag. Check: `*GitHubListViewModelTests`,
   `*GraphTabViewModelTests`.
4. **UI: what runs.** `Yard/GitLineBusy.cs` (observable), `Infrastructure/BusyRing.cs`; `GitLine.Busy`; the Yard keeps one per folder
   and brings it up to date from `YardGitJobs.Changed` and around `RefreshGitHubAsync`. Check: `*YardGitHubTests`.
5. **On screen, on the BenQ:** graph of CodeSwitchX and of a repository with several lanes, the opening tab, the ring on Refresh, the job pill
   on a pull of a scratch clone.
