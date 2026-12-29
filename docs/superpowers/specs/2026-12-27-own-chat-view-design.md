# Chats in CodeSwitchX's own window

Design for running Claude Code chats inside CodeSwitchX instead of in docked VS Code windows. Written 2026-12-27.
Mock-up the user approved: a clickable page of the Yard, the project view and a rebuild (kept outside the repository; its
layout is drawn below).

## Intent

The user develops several projects at once, often with several chats per project. Docking VS Code windows feels like the
wrong tool for that:

- Every rebuild of CodeSwitchX lets go of all docked windows, and about ten VS Code windows are left lying around.
- Each project keeps a whole VS Code running, although the user mostly uses its chat panel, now and then looks at the
  project's code, and checks that the extensions are up to date.
- It uses a lot of memory.

So the chats move into CodeSwitchX's own window, and VS Code becomes a program that is opened when it is wanted.

## What was measured

On the owner's machine, 2026-12-27, Claude Code 2.1.358. The counts of chat use cover 30 days and are rough.

| # | Finding |
|---|---|
| 1 | With 8 VS Code windows, all hidden: VS Code's own processes hold about 5.5 GB of private memory, 22 Claude Code processes about 1.3 GB (some 60 MB each), their helpers about 1 GB |
| 2 | Used in the chat panel: `/compact` about 200 times, questions from Claude 185, messages with a picture about 100, `/model` about 50. Code selected in the editor went along twice; a plan was never put up for approval. Sub-agents were started more than 1,300 times |
| 3 | Claude Code's VS Code extension starts `claude` with `--input-format stream-json`, `--include-partial-messages` and `--permission-prompt-tool`, and controls it with the messages `interrupt`, `set_model`, `set_permission_mode`, `can_use_tool`, `get_context_usage` and `rewind_files`. A chat view of our own uses the interface the panel uses |
| 4 | `claude --bg` keeps a session running in the background, but its only views are a terminal (`attach`) and its terminal output (`logs`) |
| 5 | `claude -p` signed in with a Claude plan draws from the plan's ordinary limits. A change to that was announced and paused in June 2026 (Anthropic's help article "Use the Claude Agent SDK with your Claude plan") |

## Goals

1. All of a project's chats, and its files, in one CodeSwitchX window.
2. A rebuild or restart of CodeSwitchX cuts off no chat. Afterwards the window is in the same place and shows what the
   chats did meanwhile.
3. No VS Code has to run. Opened from CodeSwitchX it is an ordinary window, never docked, hidden or moved.
4. What the Yard and Raven do with chats today still works.

**Done means:** with two chats working, `scripts/build.ps1 -NoBump` replaces the running app and both turns run to their
own end; and with the same number of chats as in finding 1 and VS Code closed, at least 4 GB less memory is in use by
CodeSwitchX, its host, Claude Code and VS Code together.

## Not goals

- Editing files, a terminal, a debugger, extensions. That is what the VS Code button is for.
- Rewinding files to an earlier message, attaching a selection of code, comments on a plan. A plan put up for approval is
  shown as text with yes and no, like any permission prompt.
- A step-by-step view of a sub-agent's work: it is one line that says what it does and whether it still runs.
- Handing a chat over to VS Code. The button opens the folder, not the chat (see "Calls made here", 1).
- Chats in the cloud or on another PC.

**What would make it a failure even if it works:** a rebuild that stops chats; a chat that waits for an answer nobody can
see; two Claude Codes writing one conversation; a chat view so slow or poor that the user goes back to VS Code.

## Approaches

| | What | For | Against |
|---|---|---|---|
| A | Chats run inside CodeSwitchX | Least to build | Every rebuild cuts off the working chats and their background jobs |
| **B** | **Chats run in a small background program, CodeSwitchX shows and controls them** | **Rebuild at any time** | **A second program with a protocol, and its own updates to think of** |
| C | Keep VS Code, dock its windows again after a rebuild | A small fix | Keeps the memory use and the docking |
| D | Claude Code's own background sessions (finding 4) | No program of our own | Gives a terminal screen, not messages: the app would have to guess again what a chat does |

The user chose **B**, and the layout of the mock-up. Also ruled out: the terminal version of Claude Code embedded in the
window, for the reason under D.

## What the user sees

```
+----+--------------------------------------------------------------------------+
| o  | <- Yard  (2) CodeSwitchX  feature/x  [2 changed]       [File] [VS Code]   |
|    +-------------------+-------------------------------+----------------------+
| 2 <| Chats             | * Scrolling in the chat view  | ChatView.xaml.cs   x |
| 4  | + New chat        |                               | [Changes | File]     |
| 5  | * Scrolling    [] |        what the user wrote    |  1   private void ...|
| 7  | ! Shortcut     [] | what Claude answers           |  2 - Log.Scroll...   |
| 9  | . Release notes[] | [Read ChatView.xaml.cs]       |  3 + if (_atEnd)     |
|    +-------------------+ [Changed ChatView.xaml.cs]    |                      |
|    | Project files     | * Working                     |                      |
|    | v src             | +---------------------------+ |                      |
|    |   ChatView.cs  M  | | Message this chat         | |                      |
|    | > tests           | | [pic][model] 34% Compact  | |                      |
|    | README.md         | |              [Stop][Send] | |                      |
+----+-------------------+-------------------------------+----------------------+
```

**From the Yard into a project.** A click on a tile makes the tile grow into the project view: its coloured frame becomes
the frame of the view, its number and name move into the top bar, in about a third of a second. A click on a chat in the
tile opens the project at that chat. The Yard button and Escape shrink the view back into its tile. With Windows'
animations switched off it changes at once.

**Between projects.** The numbers on the left (Raven's folded panel) open their project; the view slides over without
going through the Yard. A mark on a number says that a chat there works or waits for an answer. The Cab's row of other
workspaces goes away, as the numbers do its job. Raven's panel opens and folds as today.

**Chats.** All chats of the project the Yard shows, with the same state, age and title. A click shows a chat; the split
button beside it opens it next to the one shown, two at the most. Closing a column closes no chat.

*Close chat* in a chat's menu takes it off the list and ends its Claude Code, as closing its tab does today; one at work
asks first. The conversation stays: *Earlier chats*, below New chat, lists the project's conversations by title and age,
and opens one again. A chat on the list stays there over a rebuild, "Stop all chats" and a restart of Windows, idle and
ready to go on.

*New chat* starts in the project's first folder, as in VS Code today. A project of several folders has an arrow beside the
button to pick another; the chat may read and change the project's other folders too.

**A chat.** What the user wrote, what Claude answers (as it is written), the steps it takes as one line each, and the
changes to files as red and green lines. Text stays where the user scrolled to and follows only at the newest line. A
question or permission prompt is a card in the chat with its options and room for an answer in words. Sub-agents and
background jobs are one line each, with their state.

**Writing.** Enter sends, Shift+Enter starts a line. A message sent while the chat works is shown as waiting until Claude
takes it. Pictures are pasted or dropped. Below: model, effort, permission mode, how full the context is, Compact, and
Stop while it works. Text not sent yet is kept over a restart. A `/` at the start offers the commands Claude Code reports.

**Files.** The project's folders and files as a tree, folders with their files on demand, what git ignores left out,
changed files marked. A click on a file, there or in a chat, opens it read-only on the right: a changed one at its
changes, with a switch to the whole file. A project of several repositories shows each as a folder at the top.

**VS Code button.** Opens the project in an ordinary VS Code window, or brings forward the one that has it open.

**A rebuild.** The window closes and the new one comes up in the same project, with the same chats and file. Where a chat
went on meanwhile, a line "While CodeSwitchX was closed" stands before what is new.

**Exit.** Exit asks "Keep the chats running", "Stop all chats" or "Cancel", when a chat is at work. Closed in any other way (a
build, Windows' own close), the chats keep running without a question.

## How it is built

### The parts

| Part | What it is |
|---|---|
| `src/CodeSwitchX.ChatHost` | New. `CodeSwitchX.ChatHost.exe`, no window. Runs the hosted chats' `claude` processes, one per chat, and serves CodeSwitchX over a named pipe |
| `src/CodeSwitchX.Chats` | New library, no UI: the messages between app and host, the model of a conversation (items: user text, answer, step, change, prompt, note), the reader that makes those items out of Claude Code's lines and transcripts, and the client the app uses |
| `src/CodeSwitchX.UI/Project` | New feature folder: the project view, chat view, file tree and file view, replacing `Cab` |
| `tests/CodeSwitchX.ChatHost.Tests`, `tests/CodeSwitchX.Chats.Tests` | As for every project |

`LittleGod.Llm.ClaudeCli`'s `ClaudeCliSession` stays with Raven's brains and is not used for hosted chats: it is made for
a question and its answer (one turn at a time, another model starts a new conversation, tools refused rather than asked
about). The host uses the package to find Claude Code (`ClaudeCliLocator`: the newest of the extension's and the installed
one), and speaks stream-json itself.

### At work

One meaning everywhere below. A chat is **at work** while its turn runs, while a question or permission prompt waits, while
a message waits to be taken, or while a background job or command it started still runs. So nothing the user is waiting
for is ended by a rest, by an update of the host or by the host's own end. The Yard keeps its own rule for the word
"Working" (#458: a background command alone is not); this one only decides what may be stopped.

### The host

- **One per Windows user**, and only one: a second start ends at once. The pipe admits the current user only; there is no
  network port.
- **Started by the app** when the first hosted chat needs it, and found again by the next start of the app.
- **Runs from a copy.** The app copies the host to `%LOCALAPPDATA%\CodeSwitchX\chathost\<its version>` and starts it
  there, outside the app's process tree and with no inherited handles. A running host would otherwise lock its files in
  `bin` and fail the next build.
- **Never ends with the app.** It ends by itself after ten minutes without the app and without a chat at work, and when
  "Stop all chats" is chosen. Its `claude` processes are tied to it, so none is left behind when it dies.
- **Kept small and rarely changed.** What is shown, counted or decided is the app's business; the host holds processes,
  passes messages and remembers.
- **Updates.** The host has its own version, raised only when it changes. A newer app goes on with a running older host and
  replaces it once no chat is at work; the chats go on in the new one from their conversation. A forgotten server that a
  chat started would hold that up for good, so after a day Settings names the chats it waits for, with a button to stop
  them. Messages are only ever added to the protocol. If one day that is not enough, the app says that chats are still
  finishing in the old version, and offers to wait or to stop them.

### A hosted chat

- One `claude -p` with stream-json both ways, partial messages, replayed user messages and prompts answered by the host,
  in the project's folder. It loads the user's own settings, CLAUDE.md files, skills, plugins, hooks and MCP servers, as
  in VS Code, and uses the same login. The host sets no API key.
- New chats start with the user's own model, effort and permission mode, as in VS Code. The model and effort in
  `ChatSettings` stay what they are: those of the chats Raven starts.
- **Which chats are on the list** is kept by the app, in its database: chat, project, folder, model, effort. The host
  knows only what runs. So a new host, or a restarted Windows, loses no chat from the list.
- Its conversation is Claude Code's own transcript. The app stores no second copy.
- **Rest.** A chat not at work for an hour has its process stopped, as its prompt cache is cold by then; one kept warm
  rests only when that ends. The next message starts it again with `--resume`. In the list it stays what it was: idle.
- **Prompts wait** as long as it takes, also while the app is closed. The host never answers one by itself.
- **If a chat's process dies**, the chat says that it was cut off and goes on with the next message. If the host dies, the
  app starts it again and says the same of each chat that was at work.

### What the app gets

On connecting, the app is told every hosted chat with its state, the prompts that wait, and the messages not taken yet.
**The conversation itself is read from the transcript**, by the reader of step 1, for a hosted chat as for any other. The
host adds only what is not in it yet: the answer as it is written, messages not taken, open prompts. The two are put
together by the ids Claude Code gives a line in both. (Changed 2026-12-29. Before, the host was to be the only source, with
numbered items: it would have had to keep a history of its own.)

The ledger, usage and Raven's news go on as today, from hooks and transcripts, which hosted chats write too. What counts a
VS Code tab today counts the list of hosted chats beside it:

- **Rows.** A tile shows a chat while its tab is open, by VS Code's list of tabs (`WorkspaceTileViewModel.InTab`). A
  hosted chat is shown while it is on the app's list. The end of its process, which comes as `SessionEnd` and sets a chat
  to Ended, means a rest or a stop there, not a closed chat.
- **Keep warm and Compact now** work on chats recorded as VS Code tabs only (`ClaudeLiveSessions`, `KeepWarm`); for a
  hosted chat they go through the host.

- **State.** Where the app asks the record of a VS Code tab today (`IChatTabs`), it asks the host for a hosted chat. So a
  restart knows at once what each chat does.
- **Prompts.** They come from the host and take a way of their own beside `ChatAsks`: that gives a prompt up after ten
  minutes and hands it to VS Code, and a hosted chat has no VS Code to hand it to. The chat view and Raven's card show the
  same prompt; the first answer counts, and it waits until there is one. The hook that holds a VS Code chat's question
  must let a hosted chat's pass at once: the host marks its processes with an environment variable, and `csx-hook` leaves
  at the mark for the `Ask` and permission entries.
- **Who tells of a prompt.** As today: Raven reads it out only while Raven's panel is open and that project is not the one on
  screen, and only where the settings allow it. (Until the chat view has the card, in step 1, Raven reads it out with the
  project on screen too: it could not be answered there.) With the project on screen, or the panel folded, it is shown and not read:
  the card in the chat, the mark in the chat list and on the number, and today's sound for a waiting chat.

### Chats that are not hosted

A chat in a VS Code tab or a terminal is listed as today. Opened, it shows its conversation read-only from its transcript
(the same reader), with **Continue here**. That closes its VS Code tab through the companion, waits for its Claude Code to
end, and resumes it in the host. While it works or waits, or when it runs in a terminal, Continue here is off and says why.
At no time do two Claude Codes run one conversation: the host checks Claude Code's own session records before it starts one.

### Raven

`start_chat`, `close_chat`, `stop_chat`, `compact_chat`, naming and opening a chat act on the host for a hosted chat and as
today for another. `RavenActions` calls `IVsCodeChats` for all of this but stopping, which goes through `TurnStops` and
the chat's next hook. Both come behind one interface for chats wherever they run, with an implementation that asks which
kind a chat is. For a hosted chat, stopping works in the middle of a step and compacting runs in the chat itself.

**A message from Raven stays a message from Raven.** It must never look like the user's own words: Raven's messages carry
the note that they approve no permission prompt (`RavenMessages`), and the ledger and the follow-ups tell the two apart.
So the brain goes on sending with Claude Code's own `SendMessage`, which reaches a hosted chat as any other Claude Code on
the machine. A chat at rest is started first, so that it can be reached. What Raven may do without asking does not change.

**What a chat wrote never reaches a brain that acts.** A question about a chat is answered by a model without tools that
reads its conversation; showing a place and reading an answer aloud are done by the app itself.


### Libraries

One new package: **Markdig**, to read the Markdown of Claude's answers, which are then drawn with WPF's own text. No web
view: it would bring back part of the memory this is to save. Code is shown in one colour for now.

## Prove first

Before the first issue is planned, a throwaway check on the installed Claude Code answers these. The first four decide the
design: if one fails, stop and come back to the user.

1. A question and a permission prompt reach the host as `can_use_tool`, wait for an hour, and take the answer.
2. A host started as described lives on when `build.ps1` replaces the app, also when a hosted chat started that build.
3. A stop in the middle of a step ends the turn, and the chat goes on with the next message.
4. The user's settings, CLAUDE.md, skills, plugins, hooks and MCP servers load as in VS Code.
5. Another model and permission mode take effect without losing the conversation; and whether effort does or needs a new
   start of the process with `--resume`.
6. `/compact` works in the running chat, and whether it reads the warm cache.
7. Whether the prompt cache of a hosted chat lasts an hour, and whether a chat started again with `--resume` reads it. If it
   lasts five minutes only, the user is told before anything is built, as it costs plan limit.
8. Whether Claude Code's idle compaction works for a hosted chat.
9. `SendMessage` from a brain reaches a hosted chat, idle and at work, and arrives marked as another session's message.

### Results, 2026-12-27

Throwaway scripts that drove Claude Code 2.1.358 as the host will, in scratch projects.

| # | Result |
|---|---|
| 1 | A question and permission prompts reached the host and took the answers; a refused file was not written. A question left waiting for 63 minutes was not given up, and its answer was taken |
| 2 | A chat ran the swap of the app itself: the old app ended, the new one started and found the host, the chat's turn ran to its end. The app was a stand-in, closed and started the way `build.ps1` does it. When the host was killed, the chat's `claude` and its running command ended with it, and the app stayed |
| 3 | A stop during a command ended the turn within 0.1 s and the command with it; the chat went on |
| 4 | Output style, plugins, skills, MCP servers, hooks, the global and the project's CLAUDE.md, and the project's own settings, hook and skill were loaded; the user's permission mode `auto` works. Not loaded: the CLAUDE.md of a project inside the Windows temp folder, twice; the same file in an ordinary folder was |
| 5 | Another model and another permission mode took effect at the next message and the chat still knew what was said; the first message on another model writes most of the cache anew. A change of effort was accepted; that it has an effect was not checked |
| 6 | `/compact` ran in the chat in 6 s and read the warm cache (45,000 tokens read, 1,900 paid anew) |
| 7 | The prompt cache is written for one hour, and a chat started again with `--resume` read all of it |
| 8 | Not checked: it needs a chat of 100,000 tokens and more that is idle for an hour. To be watched in step 2 |
| 9 | Another session's `SendMessage` reached a hosted chat and came marked as another session's. The other cases (at work, at rest) are for step 2 |

Learned for the build: an app or host started from inside a chat inherits some twenty of Claude Code's own environment
variables (`CLAUDECODE`, `CLAUDE_CODE_*`, `VSCODE_*`). The host starts its chats without them.

## Steps

One milestone, one issue and one pull request each (steps 1 and 2 have two), in this order. Raven comes along in every step, not at
the end: the user asked on 2026-12-27 for the best Raven possible in each. Until step 6 a setting on Settings > Yard, "Open
projects in", keeps VS Code as the default, so every step can be used and judged beside today's way. A project can have a
place of its own (its tile's menu, "Opens in", #520), so the user moves the simple projects over first.

1. **The project view, to read.** A tile grows into it; chats, their conversations from the transcripts, the numbers as the
   way between projects. As an issue of its own: Raven knows which chat is on screen, answers questions about what was said
   in a chat, shows the place, and reads an answer aloud.
2. **Chats that run here.** The host; New chat, writing, Stop, Close chat, questions and permission prompts; a rebuild
   leaves them running; the Exit question; rest; and Continue here, for the chats that began in VS Code (moved here from
   step 3 by the user, 2026-12-29). As an issue of its own: Raven starts, messages, stops, compacts and closes them, and answers their prompts,
   which wait without a limit.
3. **Everything for a day's work.** Pictures, model, effort, permission mode, context, Compact, Keep warm, commands,
   Earlier chats. Raven changes a chat's model, effort and permission mode.
4. **Project files.** The tree, the file view, changes, file names in chats, the VS Code button.
5. **Two chats side by side.** Raven puts them there.
6. **The switch.** The project view is the default. Settings show Claude Code's version and say when it is out of date.
7. **Docking goes.** After at least two weeks of daily use, and only when the user says so: the Cab, window docking, hiding
   and the companion's start and compaction of chats are removed; opening VS Code as an ordinary window stays.

## Testing

- The reader and the host are tested against recorded lines of the installed Claude Code (made-up conversations; none of
  the user's), and against a fake `claude` that plays them, also slowly, broken off and with prompts.
- App and host are tested over a real pipe: closing and connecting again in the middle of an answer loses and doubles
  nothing.
- On screen (BenQ), per step, and from step 2 on always: two chats at work, a rebuild, both go on.

## Risks

- **Anthropic's rules for headless use may change** (finding 5). Today that would touch Raven only, afterwards every chat.
  Until step 7 the way back to VS Code is a setting; after it, chats remain Claude Code's own and open in its terminal.
- **The control messages are Claude Code's own, not a documented promise.** The recorded lines in the tests, a check of the
  version at start and a plain message for what is not understood keep a change from breaking chats silently.
- **A chat view is never finished.** The steps stop at what the user was measured to use; more comes from use.

## Calls made here

The user has not decided these; each can be overruled.

1. A chat that runs here does not show up in VS Code's own Claude panel. Listing it there needs a hosted chat to pass itself
   off as the VS Code extension's, and nothing in the user's day needs it.
2. "Continue here" is asked for per chat; no chat is moved by itself.
3. Exit without a question keeps the chats running.
4. An idle chat's process rests after an hour.
5. Markdig is added; files and code have no colours for now.
6. Docking is removed last, after two weeks of use.
7. Close chat, Earlier chats and the list of hosted chats work as closing a tab, VS Code's session list and its remembered
   tabs do today.
8. A background command a chat started counts as work that nothing may cut off, also when that holds up the host's update.
9. Raven reads a prompt out under today's rules, and Raven's messages stay marked as Raven's.

## Left to the builder

The pipe's format, the names of messages and classes, how the reader is split, the exact look within the app's present
style, how much of a conversation is loaded at once, and how the tree notices changes on disk.
