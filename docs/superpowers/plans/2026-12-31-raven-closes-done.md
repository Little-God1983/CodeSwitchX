# Raven Closes What Is Done Implementation Plan (#539)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** When some work is clearly done, Raven offers to close it and closes it on a yes; when one piece of work has what another waits for, she offers to pass it on.

**Architecture:** The app finds out by itself what is done: `DoneWork` picks the chats that may be (from the Yard, the ledger, what is followed and what waits), reads the branches of each
from its transcript, and asks git and GitHub whether all of them are merged. The offer is an `OrderCard` with a new order, `CloseChatOrder`: it is read, answered, clicked, let go and locked
as every card is (#535), and no brain takes part. Passing on is the brain's: a rule in its prompt, on the card it has for messages.

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, `gh`, git, xUnit v3. No new package, no migration.

**Spec:** `docs/superpowers/specs/2026-12-29-raven-real-talk-design.md`, "When work is done" and "From one chat to another".

## Decisions

- **May be done** is a chat that runs in CodeSwitchX, at rest, whose last turn the ledger has as finished and told, with nothing asked, no card, no job, no message on its way or not sent, nothing
  followed, not kept for GitHub issues, of a project that is not muted, and that is not on screen: what the user reads is not taken from them.
- **Its branches** are all the `gitBranch` values in its transcript, each with the folder it was said in. The repository's default branch does not count. With none left, or one that is
  `HEAD` (on no branch, so nobody can tell), it is not offered.
- **Merged** is a branch whose newest pull request on GitHub is merged, with none open. A branch without a pull request is not merged, also when git says it is: the design asks GitHub.
- **Nothing may be left behind:** a branch that is still there locally must stand at the commit GitHub merged, or before it, and a folder that is on it now must have no changes. Where git
  cannot tell, it is not offered. A wrong offer is worse than none.
- **The repository** of a branch is that of the folder it was said in. Is that folder gone (a worktree taken away), it is looked for in all of the project's repositories, and exactly one must know it.
- **When:** after an answer of Raven's to the user that asked them nothing, once everything else that waits to be told is told; at most one in ten minutes, and never while Raven is muted.
- **Never twice:** a chat is noted as offered as the offer is read, also when the user says nothing to it. An offer that was cut off before a sound of it came was none.
  The notes are in `offers.json` in Raven's folder and outlive a restart.
- **The words:** "In Atlas, the lamp that flickers is merged and done. Shall I close it?" After a yes "Closed. It is among the earlier chats if you need it again.", after a no "Fine, it stays."
- **Right before it closes** it is looked at again: a chat at work by then is not closed, and Raven says so.
- **Passing on** always asks, by `needsYes`, as it was Raven's idea. A result of one chat is information: it is offered only where another chat waits for just that.
- **A switch** in Settings › Voice, "Offer to close what is done", on.

## Review Focus

- A chat that went on after its branch was merged, on the same branch or a new one: not offered.
- `gh` is not there, not signed in, or slow: no offer, no message, and nothing else waits for it.
- The user says something else than yes or no to the offer, or talks into it: nothing is closed, and it does not come again.
- The yes comes when the chat has begun to work, or is closed already.
- Two chats are done at once: one is offered, the other ten minutes later at the earliest.
- A transcript of 50 MB: the window stays responsive.

---

### Task 1: The branches of a conversation

**Files:** `src/CodeSwitchX.Chats/ConversationBranches.cs`; test `tests/CodeSwitchX.Chats.Tests/ConversationBranchesTests.cs`.

**Produces:** `record WorkedOn(string? Folder, string Branch)`; `static IReadOnlyList<WorkedOn>? ConversationBranches.Of(string path)`, each pair once, null when the file cannot be read.

- [x] Tests: each pair once and in order; lines without a branch, broken lines and a "gitBranch" inside a message or a tool's input are passed over; a file that is not there gives null.

### Task 2: What GitHub and git say of a branch

**Files:** `GitHubReader` (`BranchMergeAsync`), `src/CodeSwitchX.Core/GitHub/MergedBranches.cs`; tests in `CodeSwitchX.Core.Tests/GitHub`.

**Produces:** `Task<BranchMerge?> GitHubReader.BranchMergeAsync(GitHubRepo repo, string account, string branch, CancellationToken ct)`, `record BranchMerge(bool Merged, string? HeadSha)`, null when it could not be
read; `MergedBranches.AreAllMergedAsync(IReadOnlyList<(string? Folder, string Branch)>, IReadOnlyList<RepositoryHere>, ct)` with `record RepositoryHere(string Path, GitHubRepo Repo, string Account, string? DefaultBranch)`.

- [x] Tests: newest merged; an open one beside it; closed without a merge; none at all; a pull request of a fork is passed over; gh fails; the default branch is left out; only the default branch: no;
  `HEAD`: no; a local branch ahead of the merge: no; a folder on it with changes: no; a folder that is gone.

### Task 3: What may be done, and what was offered

**Files:** `src/CodeSwitchX.UI/Raven/DoneWork.cs`, `OffersFile.cs`; tests beside.

- [x] Tests: one for each condition of "May be done"; the longest done first; one offered is left out, also after a restart; a file that cannot be read offers nothing twice in this run.

### Task 4: The offer

**Files:** `RavenOrders.cs` (`CloseChatOrder(YardChat Chat)`), `OrderWords.cs`, `OrderCard.cs`, `RavenPanelViewModel.Offers.cs`, `RavenActions.cs`, `App.xaml.cs`, settings; tests `RavenPanelViewModelTests.Offers.cs`, `OrderWordsTests`.

- [x] Tests: after an answer it is offered, not after one that asked something; not while muted, locked, or within ten minutes; yes closes, no keeps and says so; other words go to the brain and close nothing; a
  chat at work by then is not closed; not repeated; the brain is told what became of it; news goes first; the switch.

### Task 5: Passing on

**Files:** `BrainSettings.cs`, measuring cases in `MeasureCases.Closing.cs` or a group of their own.

- [x] Cases: a result another chat waits for is offered on a card with `needsYes`; a result nobody waits for is not.

### Task 6: Docs, on screen, review
