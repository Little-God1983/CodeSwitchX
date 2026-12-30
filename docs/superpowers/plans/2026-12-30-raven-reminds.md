# Raven Reminds Implementation Plan (#538)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** Raven comes back to what waits for the user, until it is answered, snoozed or taken over.

**Architecture:** `Reminders` (UI/Raven) is a clock over what waits: pure, on `TimeProvider`, saved in a small file. The panel (`RavenPanelViewModel.Reminders.cs`) gathers what waits
from the open cards, the Yard and the ledger every fifteen seconds, and tells one reminder at a free floor, after everything else it has to say. `PcLock` tells the panel when Windows is locked.

**Tech Stack:** .NET 10, WPF, `Microsoft.Win32.SystemEvents` (part of the framework), xUnit v3.

**Spec:** `docs/superpowers/specs/2026-12-29-raven-real-talk-design.md`, "Speaking up, and nagging".

## Global Constraints

- The rhythm: 10 minutes after it was first told, 30 minutes after that, then every 60 minutes.
- One reminder names everything that waits, the longest first, three at most and the rest by number; the clocks of all of them move on.
- Snooze: one thing or everything, one hour when no time is said; it outlives a restart. "I'm on it" ends the reminders of a thing until its chat has had another turn.
- Locked: quiet; ten seconds after unlocking everything that waits is told in one go, and that counts as the first time.
- The words are the app's. Raven never makes up a consequence to sound urgent.
- The switch "Remind me of what waits" is on by default (`raven.remind`).

## Decisions

- **What waits** is: an open card of a question or a permission prompt; a chat whose last turn ended with a question (`Briefing.AskedAtTurnsEnd`); a chat that failed and has not worked since.
  A chat that waits without a card (its card was handed to VS Code) is not Raven's to remind of.
- **"First told" is when the reminders first see it.** News and cards are told at the next free floor, seconds later; a second clock for that would only drift from it.
- **A question from before the start of the app is reminded of only if it was before the restart too.** Otherwise a first start would bring up every old question on the Yard. What the file
  has goes on, ten minutes after the start at the earliest.
- **During "snooze everything"** a card and a failure that come up are told as ever, once: that is the news. A finished turn that asks something is only written, and reminded of once the snooze is over.
- **"On screen"** is: the project the app shows, with the app's own window the active one.
- **The panel is passive without a file:** no `RemindersFile` given, no timer. The tests of the panel that are not about it stay as they are.

## Review Focus

- The PC stays unlocked over night with nobody there: once an hour, not more, and one line in the talk that is renewed.
- A thing is answered between the look and the reminder: it is not named.
- Two things that came five minutes apart: never two reminders within ten minutes.
- The clock of the PC jumps, or the PC sleeps: at most one reminder afterwards.
- The file is broken or cannot be written: reminders go on without it.

---

### Task 1: The clock

**Files:** Create `src/CodeSwitchX.UI/Raven/Reminders.cs`, `RemindersFile.cs`; test `tests/CodeSwitchX.UI.Tests/Raven/RemindersTests.cs`.

**Produces:** `record WaitingThing(string SessionId, DateTimeOffset Since, Guid? Project, string ProjectName, string Work, WaitingFor For)`, `enum WaitingFor { Answer, Permission, Failed }`;
`Reminders(TimeProvider, RemindersFile?)` with `See(things)`, `Due(may)`, `Told(things)`, `Back()`, `Snooze(sessionId?, TimeSpan)`, `OnIt(sessionId?)`, `Resume(sessionId?)`, `IsSnoozed`.

- [ ] Tests first: the rhythm; all clocks move on; gone when answered; a new turn is a new thing; snooze of one, of all; on it; back after a lock; restart.

### Task 2: The words

**Files:** `ReminderWords.cs`; test `ReminderWordsTests.cs`.

- [ ] One thing in four steps; several; how long; nothing invented.

### Task 3: The panel

**Files:** `RavenPanelViewModel.Reminders.cs`, small changes in `RavenPanelViewModel.cs` (`HasSomethingToTell`, `MayTell`, `MaySound`, `Queue`, `TellNewsIfFree`, `TellNewsAsync`); `Infrastructure/PcLock.cs`,
`MainWindow.xaml.cs`, `App.xaml.cs`; tests `RavenPanelViewModelTests.Reminders.cs`, `AppHostTests`.

- [ ] A question left lying is told again after ten minutes; not while its project is on screen; not muted; not off; locked; the line is renewed; a folded panel does not silence it.

### Task 4: By voice, and the switch

**Files:** `IYardActions.SnoozeAsync`, `RavenActions`, `IRavenShell`, tool `snooze_reminders` in `YardActionTools`, `BrainSettings.cs`, `SettingKeys`, `SettingsViewModel`, `SettingsView.xaml`, `AppSettings`, `ShellViewModel`.

- [ ] Tool tests, settings tests, measuring cases, `docs/review/decisions.md`, CLAUDE.md's number of turns.

## Out of scope

Notifications, sounds of its own, and a sign on the screen: an issue of their own. A chat that finished without a question is told once, as today.
