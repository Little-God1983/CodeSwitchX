# Raven Reaches The User By Notification Implementation Plan (#540)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** The longer something waits, the more ways Raven takes to reach the user: its voice, then a notification of Windows, at last a message on the phone.

**Architecture:** The clocks are those of the reminders (#538), and nothing new keeps time. `Reminders` also says what is due for the phone and keeps what went there. The panel decides,
the tray icon shows the notification, and `NtfyPhone` sends one web request to the address the user gave.

**Tech Stack:** .NET 10, WPF, H.NotifyIcon (there already), `HttpClient`, xUnit v3. No new package, no migration.

**Spec:** `docs/superpowers/specs/2026-12-29-raven-real-talk-design.md`, "Later: notifications" and "Speaking up, and nagging".

## Decisions

- **Three steps, by the reminders:** the first (ten minutes) is Raven's voice. From the second on (forty minutes) a notification of Windows comes with it, unless CodeSwitchX is the window in front.
  Once a thing was reminded of three times (after an hour and forty minutes) it also goes to the phone.
- **While the PC is locked** there is no voice and no notification on the lock screen, as whoever is there need not be the user. The phone gets what came up since the user last touched the PC, ten minutes after it began
  to wait. What waited before that the user knew of as they left: it does not follow them.
- **The phone gets a thing once,** and at most one message in ten minutes, which names all that waits. A phone that rings every hour of the night gets turned off for good.
- **All that quiets the reminders quiets these too:** the switch "Remind me of what waits", muted, a muted project, a snooze, "I'm on it".
- **The phone is off until the user enters an address.** It is the address of an ntfy topic. What is sent leaves the PC, so by default it says only how many things wait; "Say on the phone what waits" adds
  the project and the work, as Raven names them. The address is a password: it is not logged, not told to Raven, and not changed by voice.
- **A message that did not get through** is tried again after ten minutes, and says so in the log. "Send a test" in the settings says what is wrong.
- **Not built:** an answer from the phone, other services, a server of the app's own.

## Review Focus

- A thing answered while its message is on its way, or while the notification stands: the notification goes, and the message counts as sent.
- The user comes back while the app looks behind the lock: what waits is still told aloud.
- A reminder that is taken back, as nobody heard it, does not have the phone get the thing twice.
- An address that is none, one that forwards, a server that is not there: no exception, no stall of the app, no address in the log.
- A restart between the steps: what went to the phone does not go again.

## Tasks

### Task 1: What is due for the phone

**Files:** `src/CodeSwitchX.UI/Raven/Reminders.cs`, `tests/CodeSwitchX.UI.Tests/Raven/RemindersPhoneTests.cs`

- `ReminderRecord` gets `bool Phoned = false`. `IReadOnlyList<WaitingThing> ForPhone(Func<WaitingThing, bool> may, DateTimeOffset? lockedAt)` and `void Phoned(IReadOnlyList<WaitingThing>)`.
- [x] Tests: after the third reminder; behind the lock after ten minutes and only what came up since; all that waits named; once; not when quiet; kept over a restart and a reminder taken back.

### Task 2: The message

**Files:** `src/CodeSwitchX.UI/Raven/Phone.cs`, `tests/CodeSwitchX.UI.Tests/Raven/PhoneTests.cs`

- `IPhone.SendAsync(Uri address, string text, CancellationToken ct)` gives null, or what went wrong in a sentence. `NtfyPhone(HttpClient)`: POST, the text as the body, the header `Title: CodeSwitchX`, no redirects.
  `NtfyPhone.AddressOf(string)` gives the address or null. `PhoneWords.Of(waiting, names, now)`.
- [x] Tests: the request; each kind of failure; addresses; the words with and without names.

### Task 3: The panel

**Files:** `src/CodeSwitchX.UI/Raven/RavenPanelViewModel.Reach.cs`, `RavenPanelViewModel.Reminders.cs`, `tests/CodeSwitchX.UI.Tests/Raven/RavenPanelViewModelTests.Reach.cs`

- `ShowsSign`, `PhoneAddress`, `PhoneNames`, `event Action<ScreenSign?>? SignChanged` (null takes it away).
- [x] Tests: each step in its time; the sign goes with the answer; none while the window is in front; behind the lock; muted, snoozed and turned off; a failure tried again; one message at a time. (Back during a look cannot be: a look takes two seconds at most, and the user counts as back ten seconds after the unlock.)

### Task 4: Settings and the tray

**Files:** `SettingKeys.cs`, `SettingsViewModel.cs`, `SettingsView.xaml`, `AppSettings.cs`, `ShellViewModel.cs`, `App.xaml.cs`, `TrayIconService.cs`, their tests

- "Also show it on the screen" (on), "Also send it to my phone" (the address, "Send a test", "Say on the phone what waits", off). A click on the notification opens the chat, or the app for several.
- [x] Tests: stored and handed on; the test's answer; by voice only the first.

### Task 5: Docs, on screen, review

- [ ] The rulings in `docs/review/decisions.md`; the PR; the review; the check on screen, with a server of the test's own in place of ntfy.
