# Clean-up: what sits idle is closed, leftovers go, and heavy chats give way

Design, 2027-01-02. Issue #554. **Not approved yet; nothing is built.**

## Intent

During a long development session the PC gets slow or stuck. The user then finds browsers, servers and chats nobody uses any
more. CodeSwitchX should take care of that while the user works, without being asked each time.

## What the user decided

- It is part of CodeSwitchX, not an app of its own and not a script.
- It may close basically everything that is idle, without asking.
- It never stops anything from opening: chats show mock-ups and previews in a browser, and that must go on working.

Everything else here is a proposal of Claude's, to be approved with this document. The ones that matter most are listed under
"Calls made here".

## What was measured

On the owner's machine (64 GB, 32 logical processors), 2027-01-02. Single looks, not a series.

| # | Finding | What follows |
|---|---|---|
| 1 | While the PC was stuck, the processor stood at 58 %, 255 threads waited for it, 24 GB of memory were free and the disks idled. One chat's test run with about 230 processes used 31 % of the processor | Idle programs were not the cause. Closing them frees memory, but no processor time: a second measure is needed |
| 2 | The load alone (58 %) looked harmless | The length of the processor's queue has to count too |
| 3 | 96 of about 100 orphaned `tail` processes were `tail -f /dev/null`, started within a few hours, every parent gone | Such a process does nothing by its very command: it can go without knowing whose it was |
| 4 | A ComfyUI idle for 12 hours had reserved 5.7 GB. Ending it freed about 1.5 GB | Count the private working set, not the reserved memory |
| 5 | Every Chrome had been started less than two minutes before, nearly all by chats, for tests | A browser is never judged by its name alone |
| 6 | 12 chats of the Claude desktop app idled, most for 9 to 16 hours. An idle chat with its helpers holds about 0.3 GB | Worth showing. Whether ending one is safe is not known (see "Idle chats") |

## Goals

1. Leftovers of chats disappear by themselves.
2. When memory gets tight, idle programs are closed until enough is free again.
3. When the processor is jammed, the chats that cause it give way to what the user does, and go on working.
4. The user sees what was closed, when, why and what it freed, and can switch it off or keep a program out.

**What would make it a failure even if it works:** lost work; a mock-up, preview or test browser that vanishes; a build or test that
breaks because something it needed was ended; the clean-up itself costing noticeable processor time.

## Not goals

- Letting test runs of several chats wait for each other. Its own issue.
- Ending idle chats in VS Code or the Claude desktop app by itself.
- Programs that start with Windows; uninstalling; trimming the memory of running programs.
- Cleaning up while CodeSwitchX is closed.
- Raven: no voice command and no report of it. Can follow later.

## Approaches

| | What | For | Against |
|---|---|---|---|
| **A** | **Part of CodeSwitchX** (picked by the user) | Knows each chat's process and state; runs while the user develops | Pauses while the app is closed or rebuilt |
| B | A tray app of its own | Also works while CodeSwitchX is closed | Has to guess what a chat does; one more app to look after |
| C | A scheduled script | Least to build | Only leftovers; knows nothing of what is in use |

## What the user gets

Three separate measures, each with its own trigger:

| Measure | When | What it does |
|---|---|---|
| **Leftovers** | Always, every minute | Ends what a chat left behind |
| **Idle programs** | Memory is tight | Closes idle programs, the biggest first, until enough is free |
| **Give way** | The processor is jammed | Lowers the priority of the chats that cause it, until it is calm again |

A new page in Settings, in the group CodeSwitchX:

```
Clean-up
Keeps the PC usable while chats work: closes what sits idle and clears what chats leave behind.

  Clean up by itself             ( On | Only list | Off )
  A program is idle after        [ 1 hour v ]          30 minutes, 1, 2 or 4 hours
  Heavy chats give way           [x]  when the processor is jammed

  Never close
    Visual Studio     [remove]
    OBS Studio        [remove]
    [ Add a running program v ]

  Idle chats elsewhere                                 together 3.4 GB
    Release notes       Claude app     idle 9 h   0.3 GB
    Shortcut fix        VS Code        idle 2 h   0.3 GB   [Close]

  Closed lately
    14:02   Edge        idle for 1 h 20 min, memory was tight     1.4 GB
    14:02   ComfyUI     no job for 3 h, memory was tight          1.5 GB
    13:40   96 x tail   left behind by a chat                     0.1 GB
```

- **Only list** does everything but the acting: entries read "would have closed Edge".
- When a program with a window was closed, the tray icon says so once per round: "Closed Edge and ComfyUI, which were idle. 2.9 GB are
  free again." Leftovers and giving way are never announced.
- *Close* beside an idle VS Code chat is the close the Yard already has (`IYardActions.CloseChatAsync`); the conversation can be
  opened again.

## The rules

### Never touched, whatever else applies

1. Processes of another user or another Windows session, processes the app may not open, and elevated ones.
2. Windows' own programs (an executable under the Windows folder) and packaged Store apps, which Windows puts to sleep itself. The one
   exception is a leftover such as a `cmd.exe` under rule L2.
3. CodeSwitchX, its chat host, its voice programs and everything below them that is not a chat's.
4. Every `claude` process, and the Claude app.
5. The program in front, and one that fills a screen.

**The "Never close" list** counts for the idle programs and ComfyUI only, by the name of the executable (ComfyUI as such). It names the
program, not what was started from it: a chat's leftover or a ComfyUI that came out of a listed VS Code or console is judged by its own
rules, and giving way is not closing. It starts with: VS Code, Visual Studio, Rider, Windows Terminal and other consoles, OBS Studio, RODE
Connect, DaVinci Resolve, KeePass and KeePassXC.

Before any process is ended, lowered or asked to close, its start time is read again and compared with the one it was judged by: Windows
reuses process ids.

### Whose process it is

- **A chat's process** is the `claude` process named in Claude Code's own record (`sessions\<pid>.json`), for chats in VS Code, in the
  Claude app, in a terminal and in CodeSwitchX alike.
- **A process belongs to a chat** when the chat's process is among its ancestors. The app notes this at every look, since the chain
  breaks when a shell in between ends. A process once noted stays its chat's for as long as it runs.
- A parent counts only if it started before its child; otherwise its id was reused and the parent is gone.

### Leftovers

- **L1, does nothing:** `tail -f /dev/null` whose parent is gone, older than ten minutes. Needs no known chat.
- **L2, outlived its chat:** a process noted as a chat's, when no process of that chat (by session id) has run for two minutes. A
  chat that was started again under a new process id is not gone.

L2 leaves alone, with everything above and below it in the tree:

- what has a visible window: a chat may have opened it for the user;
- what listens on a port to which something is connected: a server in use;
- what used more than 1 % of one logical processor during the last two minutes;
- shared helpers that serve other builds too: `VBCSCompiler`, `MSBuild`, `dotnet` running a build server, `adb`, `ssh-agent`, `gpg-agent`,
  Docker.

Leftovers are ended (`Process.Kill`): they have no window to ask.

**Known gap:** a process that was both started and orphaned between two looks, or while the app was closed, is not noted as a chat's. Only
L1 finds it. It stays, which is the safe side.

### Idle programs

**Tight** means less than 15 % of memory free for one minute. Closing goes on until 20 % are free, one program at a time, with a new
measurement 15 seconds after each.

**A program** is a process with a visible top-level window, together with the processes below it. Several processes of one browser are
one program.

**Used** is a program while it is in front, and when the title of one of its windows changes: a chat that opens a mock-up in an open
browser changes the title, even when the browser stays behind. When CodeSwitchX starts, every program counts as used just then. **Idle** is
one not used for the chosen time, one hour by default, if it is not busy:

- it, or a process below it, plays sound or records;
- it used more than 2 % of one logical processor, or moved more than 5 MB a minute, on average over the last five minutes. This does
  not count for browsers, whose open pages never rest. A browser with a download asks by itself before it closes.

**A browser** (Chrome, Edge, Firefox, Brave, Opera, Vivaldi) is also left alone while

- it belongs to a chat that runs, or was started for automation (`--headless`, `--remote-debugging-…`, `--enable-automation`, Firefox's
  `-marionette`);
- it is connected to a server on this PC that belongs to a chat that runs: a preview;
- a chat waits for the user since about the time the browser was last used, ten minutes either way: it may ask about what the browser
  shows. A chat that waits since some other time does not count, or one forgotten question would keep every browser open.

**How it is closed:** every window of the program is asked (`WM_CLOSE`), as by its own X. Nothing is ever forced.

- Gone within 30 seconds: closed.
- Still has a window: it asks something, such as about unsaved work. It stays open and is not asked again until it was used again.
- Runs on without a window, in the tray: noted as "went to the tray", and not asked again either.

**What the user should know:** a browser closed this way opens its tabs again only if it is set to; otherwise they are in its history. Text in
a web form can be lost, as not every page asks.

### ComfyUI

It has no window of its own, and the app can ask it what it does. A `python` process that runs `main.py`, listens on a local port and
answers `GET /queue` and `GET /history` as ComfyUI does is one. When memory is tight it is ended, if

- nothing runs and nothing waits in its queue;
- its last job ended longer ago than the idle time, or it had none and has run longer than that;
- it does not belong to a chat that runs, and not to a program with a window, such as ComfyUI's desktop app. A console does not count as
  one: that is where a ComfyUI started from its `.bat` file runs.

An open browser tab does not hold it up: the workflow is in the tab. An answer that cannot be read means: leave it alone.

### Give way

**Jammed** means, for 30 of the last 60 seconds: the processor at 85 % or more, or at least 4 waiting threads per logical processor.

- Every chat whose processes together use 10 % or more of the processor gives way: what runs below its `claude` process gets the
  priority class *below normal*. What those processes start inherits it from Windows. `claude` itself keeps its priority.
- Only processes of priority *normal* are changed.
- After two minutes without a jam, and when CodeSwitchX exits, what was lowered goes back to *normal*, children included.

Nothing is stopped or paused, so this also counts for chats at work: that is the whole point. The test run gets what the user's own programs
leave over. Lowered processes still run at full speed when nothing else wants the processor.

### Idle chats

- **In CodeSwitchX:** they already rest after an hour (`HostedChats`). Nothing to do.
- **In VS Code and the Claude app:** listed with their age and memory, never closed by the app itself. Closing one in VS Code closes
  its tab, and text typed there but not sent would be lost without the app knowing of it. Whether the Claude app goes on with a chat
  whose process was ended is not documented. Moving chats into CodeSwitchX is the real answer.

## How it is built

### The parts

| Part | New or changed | What it does |
|---|---|---|
| `Core/CleanUp/CleanUpService` | new | Hosted service with a 5 s timer, built like `ProcessLivenessMonitor` (own `Tick`, a failed tick is logged and the next one runs). Takes one look, asks the three judges, has the hand act, writes the log |
| `Core/CleanUp/ChatTrees` | new | Which process belongs to which chat; remembers it over the end of the parent |
| `Core/CleanUp/Leftovers`, `IdlePrograms`, `GiveWay` | new | The rules above as pure classes: a look goes in, decisions come out. No Win32, no clock of their own |
| `Core/CleanUp/CleanUpLog` | new | The last 200 entries, in `cleanup\log.json` |
| `Core/CleanUp/CleanUpSettings` | new | Mode, idle time, give way, never-close list, read through `ISettingsStore` |
| `Hosting/CleanUp/MachineLook` | new | `IMachineLook`: free memory, load, queue, processes, windows, connections |
| `Hosting/CleanUp/ProcessHand` | new | `IProcessHand`: ask to close, end, set the priority; each checks the start time first |
| `Hosting/CleanUp/ComfyProbe` | new | `IComfyProbe`: what a ComfyUI on a port does |
| `Ingest/Live/ClaudeLiveSessions` | changed | Also implements `IChatProcesses`: every running chat with process id, start, session id, entry point, status and since when |
| `UI/Settings` | changed | `SettingsPage.CleanUp`, its entry in `SettingsPageItem.All`, a `CleanUpPageViewModel` like `GitHubPageViewModel`, and the cards in `SettingsView.xaml` |
| `UI/Infrastructure/TrayIconService` | changed | Shows the one notice, through the notification it already has |
| `UI/App.xaml.cs`, `HostingServiceCollectionExtensions` | changed | Registration. `CleanUpService` starts after `StartupCoordinator` |

Rules are in Core, and everything that touches Windows is in Hosting, so the rules are tested without a real process.

```csharp
namespace CodeSwitchX.Core.CleanUp;

public sealed record ProcessSeen(int Pid, int ParentPid, string Name, DateTimeOffset StartedAt, long PrivateBytes, TimeSpan Cpu, ulong IoBytes);

public sealed record ProgramWindow(int Pid, string Title, bool InFront, bool FillsScreen);

public sealed record MachineLoad(double FreeMemoryShare, double ProcessorShare, double WaitingPerProcessor);

public sealed record ChatProcess(int Pid, DateTimeOffset StartedAt, string SessionId, string Entrypoint, string? Status, DateTimeOffset? StatusSince);

/// <summary>A connection within this PC; the client is null for a port nobody is connected to.</summary>
public sealed record LocalConnection(int Port, int ListenerPid, int? ClientPid);

public interface IMachineLook
{
    MachineLoad Load();
    IReadOnlyList<ProcessSeen> Processes();
    IReadOnlyList<ProgramWindow> Windows();
    IReadOnlyList<LocalConnection> Connections();
    string? CommandLine(int pid);                   // null: not known, and then the process is left alone
    bool MakesOrTakesSound(int pid);
}

public interface IProcessHand
{
    bool AskToClose(int pid, DateTimeOffset startedAt);
    bool End(int pid, DateTimeOffset startedAt);
    bool SetPriority(int pid, DateTimeOffset startedAt, bool belowNormal);
}
```

### Where the numbers come from

| What | From | Note |
|---|---|---|
| Free memory | `GlobalMemoryStatusEx` | |
| Load of the processor | `GetSystemTimes` | Difference between two looks |
| Waiting threads | `\System\Processor Queue Length` through PDH, `PdhAddEnglishCounter` | The English name works on a German Windows. No package needed |
| Processes and parents | `ProcessTable.Processes()` | There already |
| Start, processor time | `GetProcessTimes` | |
| Private working set | `GetProcessMemoryInfo`, `PROCESS_MEMORY_COUNTERS_EX2` | Windows 10 22H2 and 11 22H2 with the updates of September 2023. Where it fails: the working set |
| Bytes moved | `GetProcessIoCounters` | |
| Windows, front | `IWindowEnumerator` | There already |
| Connections | `GetExtendedTcpTable`, with the connected rows beside today's listeners | IPv4 and IPv6 |
| Command line | `NtQueryInformationProcess`, `ProcessCommandLineInformation` | Hardly documented; a hand-written P/Invoke. Read only for `tail`, `python`, `dotnet` and browsers, once per process |
| Sound | `NAudio.Wasapi`, sessions of the playing and recording devices | In `Directory.Packages.props` already; Hosting gets the reference |

The Win32 names go into `src/CodeSwitchX.Hosting/NativeMethods.txt`. No new package.

### What one look costs

Every 5 s: load, process table, the window in front. Every 60 s, or while memory is tight or the processor jammed: memory, bytes and connections of
the processes in question. Command lines, sound and ComfyUI only for a process about to be judged. **Target: under 0.2 % of the processor
on average**, measured in task 7.

### What is kept

- Settings through `ISettingsStore`: `cleanup.mode`, `cleanup.idleMinutes`, `cleanup.giveWay`, `cleanup.never`. No migration.
- `cleanup\seen.json` in the app's data folder: the processes noted as a chat's (id, start, session id), so that leftovers are known after a
  restart. Written with `AtomicFile`, only when it changed, at most once a minute. Entries whose process is gone are dropped.
- `cleanup\log.json`: time, program, reason, bytes freed. Program names only, never window titles or command lines.

*Freed* is the private working set of what was ended, measured right before.

## Order of work

One issue, one pull request. Each task is a commit with its tests.

| # | Task | Needs | Done when |
|---|---|---|---|
| 1 | `MachineLook`: all readings, with command line and sound | | Hosting tests read the test's own process and a child it starts; a child's command line comes back exactly |
| 2 | `IChatProcesses` in `ClaudeLiveSessions`; `ChatTrees` with `seen.json` | 1 | Core tests: chain broken in between, reused id, chat started again, restart of the app |
| 3 | `Leftovers`, `ProcessHand.End`, `CleanUpLog`, `CleanUpService` | 2 | Core tests for L1, L2 and each exception. A Hosting test ends a child of its own, and refuses one whose start time differs |
| 4 | The Settings page: mode, never-close list, closed lately, idle chats elsewhere | 3 | UI tests; on screen, leftovers of a chat vanish and stand in the list |
| 5 | `IdlePrograms`, `ComfyProbe`, `AskToClose`, the tray notice | 4 | Core tests for every "left alone" above; a test window that refuses `WM_CLOSE` stays open |
| 6 | `GiveWay` | 3 | Core tests for start and end; a Hosting test lowers and restores a child, and a grandchild inherits it |
| 7 | On-screen check and cost | 4 to 6 | The list below |

**On-screen check**, on the second monitor, with programs started for it and nothing else closed. A debug build takes shorter times and a
made-up memory level from environment variables, as `CODESWITCHX_REST_AFTER_MINUTES` does:

1. End a chat that left a `tail -f /dev/null` and a server behind: both go and are listed.
2. Make memory "tight": an unused editor and an idle ComfyUI close. An editor with unsaved text stays open.
3. Meanwhile a browser shows a chat's local preview, and a headless one runs a test: both stay.
4. Start a load with a chat on all processors: its processes drop to *below normal*, the mouse and typing stay smooth, and two minutes after
   its end everything is *normal* again.
5. *Only list* closes nothing and lists the same.
6. CodeSwitchX itself stays under the cost target over ten minutes.

## Calls made here

To approve with this document, the most important first:

1. **Heavy chats give way.** New since the issue was written: without it the clean-up would not have helped in the jam that was measured.
   Price: a test run takes longer while the user works beside it.
2. **Idle chats in VS Code and the Claude app are only listed.** About 0.3 GB each stay in use until the user closes them.
3. **On by default,** as "without asking" was the wish. *Only list* is there for whoever wants to watch it first.
4. **A mock-up is protected for the idle time after the last look at it,** and as long as a chat waits for an answer since
   then. The app cannot see that a page is a mock-up when it is a local file.
5. **The values:** 15 % and 20 % memory, 85 % or 4 waiting threads, one hour. Fixed in the code except the hour; they come from single
   measurements and may need tuning.

## What can go wrong

| Risk | What is done about it |
|---|---|
| Something in use is taken for a leftover | Only what was seen under a chat, whose chat is gone, without window, connection or work |
| A program is idle but does something unseen, such as a slow upload | Sound, processor and bytes count as busy; the never-close list; it is asked, not ended |
| Lowered tests run into their time limits | They keep all the processor time the user's programs do not take. Can be switched off |
| Claude Code changes the format of its records | Then no chat is known: only L1 works, and no browser is closed, as the app cannot tell whose it is. Logged once |
| The private working set, queue or command line cannot be read | The working set is used; the queue does not count; the process is left alone |
