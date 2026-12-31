# Earlier Chats Implementation Plan (#548)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** A conversation that is not on a project's list any more can be found by its title, read, and gone on with.

**Architecture:** The app's database has every chat with its project, title, last use and transcript. `ISessionStore` gives those of one project; `EarlierChats` leaves out what is on the list
or has no file any more; the project view shows them in place of the chat list, and Raven gets two tools on the same source. Going on with one is "Continue here" (`ChatMove`), as it is.

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, EF Core/SQLite, xUnit v3. No new package, no migration.

**Spec:** `docs/superpowers/specs/2026-12-27-own-chat-view-design.md`, "Chats" and step 3.

## Decisions

- **The source is the database, not Claude Code's folders.** It knows the project of a chat, also of one that worked in a worktree, and the title the Yard showed. Conversations from before
  CodeSwitchX was used are not listed.
- **Listed is** a chat of the project in which something was said, that has no row on the tile, does not run here, and whose transcript is still on disk (Claude Code deletes old ones).
- **A click shows it, "Continue here" goes on with it.** Reading an old conversation starts nothing.
- **The list takes the place of the chat list** while it is open: the column is 270 wide and the list long. It closes when one of its chats is gone on with.
- **One that began in a terminal or in VS Code is listed too.** "Continue here" refuses one that runs somewhere, as today.
- **Closing asks only while a chat is at work, or holds a message not sent.** What it warned of is gone.
- **Raven opens an earlier chat in CodeSwitchX's own view**, also in a project that opens in VS Code, and says so: VS Code does not list those that ran here.

## Review Focus

- A project with hundreds of earlier chats: the list opens at once and scrolls.
- The user goes to another project while the list is being read: the first project's chats do not show up in the second.
- A chat is closed, or gone on with, while the list is open: it comes or goes.
- A title of several words typed in another order, or in capitals, is found.
- The transcript, or the folder the chat worked in, was deleted: a plain sentence, no crash, and no chat stuck on the list.

---

### Task 1: The store

**Files:** `src/CodeSwitchX.Core/Sessions/EarlierChat.cs`, `ISessionStore`, `SessionStore`; test `tests/CodeSwitchX.Data.Tests/…SessionStoreTests`.

**Produces:** `sealed record EarlierChat(string Id, string Title, Guid WorkspaceId, DateTimeOffset LastUsedAt, string TranscriptPath)`;
`Task<IReadOnlyList<EarlierChat>> ISessionStore.GetConversationsOfAsync(Guid workspaceId, CancellationToken ct = default)`, the latest used first.

- [ ] Tests: another project's, one without a word, and one without a title or transcript are left out; the order is by last use, and by the last event where no use is known.

### Task 2: What is earlier

**Files:** `src/CodeSwitchX.UI/Project/EarlierChats.cs`; test `tests/CodeSwitchX.UI.Tests/Project/EarlierChatsTests.cs`.

**Consumes:** Task 1. **Produces:** `EarlierChats(ISessionStore store, IHostedChats hosted, Func<string, bool> exists)` with
`Task<IReadOnlyList<EarlierChat>> OfAsync(Guid workspaceId, IReadOnlyCollection<string> shown, CancellationToken ct)`, and `static bool Fits(EarlierChat chat, string words)`.

- [ ] Tests: on the list, hosted, or without a file is left out; every word has to be in the title, in any order and case.

### Task 3: The list in the project view

**Files:** `EarlierChatsViewModel.cs`, `ProjectViewModel.cs`, `ProjectView.xaml`; tests beside them.

- [ ] Tests: opens and reads; searches; says when there is none or none fits; another project closes it; a late answer for the project before is dropped; a click shows the chat with "Continue here";
  going on with it closes the list; a chat closed meanwhile appears. View test at 1400×900 and 900×600.

### Task 4: Closing does not warn of a terminal any more

**Files:** `ChatRowMenu.cs`, `HostedChatWork.cs`, `YardActionTools.cs` (close_chat's words); their tests.

- [ ] Tests: an idle chat closes without a question; one at work asks; one with a draft asks and says what is lost; Raven says where it is found again.

### Task 5: Raven

**Files:** `IYardDirectory`, `IYardActions`, `YardTools.cs`, `YardActionTools.cs`, `RavenActions.cs`; their tests.

**Produces:** tools `find_earlier_chats(workspace?, words?)` (read-only, ten at most) and `reopen_chat(chat)`.

- [ ] Tests: found by words in one project and in all; an id's start is enough; opened again it runs here and is shown; one that is on the Yard already is only shown; one that runs elsewhere is refused with the reason.

### Task 6: On screen, docs

- [ ] Rulings in `docs/review/decisions.md`; the check on the BenQ: close a chat, find it, read it, go on with it; by Raven too.

## Out of scope

Pictures, model, effort and permission mode of a running chat, deleting conversations, searching what was said in them.
