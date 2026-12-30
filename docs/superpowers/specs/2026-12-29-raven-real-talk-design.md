# Raven: a real talk

**Written out, and the user gave the go-ahead for the milestone and the issues, 2026-12-29.** They had not read this text by then:
what is marked **[call]** is theirs to change. Nothing is built from it yet.

Where each point comes from: **[user]** the user said or agreed to it, by voice or in writing; **[call]** decided in writing
this up, for the user to check. A section marked at its heading is all of that kind but where a point says otherwise.

## Intent

The user runs several projects at once, each with several Claude Code chats, and wants Raven to be their JARVIS: someone
to talk the work through with. Today it feels like an intercom. It announces, takes an order, and falls silent. **[user]**

Success: the user asks "what's going on?", and a few exchanges later every chat that waited for them has its answer,
without their having looked for a window.

**Goals.** One talk about all projects. Raven explains what is to be decided, takes the answer to the right chat, remembers
the day and the week, and keeps at what the user leaves lying.

**A failure, even if all of it works:** the user has to know which Raven to ask; Raven sends something the user did not mean;
Raven tells an old state as today's; the reminders get so tiresome that the user mutes Raven for good.

**Not in this:**

- Faster answers, a faster voice, a cloud speech model. **[user]**
- Bringing chats that run in VS Code level with those that run in CodeSwitchX. **[user]**
- The chat host and the project view: milestone 7 builds them, and this builds on them.
- Raven working on code itself. The chats do the work.

## What was decided **[user]**

- **Conversation before speed.** An answer may take its time.
- **Speech stays local**: Whisper, Kokoro and Qwen3-TTS as they are.
- **One Raven for all projects**, in one talk about what happens where and what is sent to which chat, with questions back.
- **Raven speaks up by itself**, and keeps at it when something that waits is ignored.
- **Made for the chats that run in CodeSwitchX.** Those in VS Code keep what Raven does with them today.
- **Notifications come last**, once everything else works.

## How it should sound

The user called this a real improvement **[user]** (its names since brought in line with "How Raven names the work"):

> **User:** Raven, what's going on?
>
> **Raven:** Two things need you. In Atlas, the lamp is waiting on a decision, and in Harbor the upload broke overnight. The
> rest is just progress. Want the lamp first?
>
> **User:** Sure, what's the decision?
>
> **Raven:** It can keep the free color picker or offer presets only. It leans to presets, since the free one makes unreadable
> text possible. I'd go with that. What do you think?
>
> **User:** Go with that, and tell the upload to retry.
>
> **Raven:** Okay. For the lamp in Atlas: go with presets, drop the free picker. For the upload in Harbor: try again. Send both?
>
> **User:** Yes.
>
> **Raven:** Done, both have it.

What this asks of Raven:

1. It leads with what needs the user, and sums the rest up in a few words.
2. It ends on an offer when there is a next step, so the talk goes on. With none it stops, and invents no question.
3. It can explain a decision: what is asked, what hangs on it, and its own view with a reason.
4. "That", "the lamp one" and "the other one" are understood across projects, from the talk so far.
5. One sentence may hold orders for several chats.

Raven's limit of three spoken sentences stays for news and reminders. When the user asks to have something explained, it may
take up to six. **[call]**

## Approaches

Three ways to get there were laid out; the user picked **A** on 2026-12-29. **[user]**

- **A. One Raven for everything.** One brain with one conversation, which knows every project and every waiting question. The only
  way in which "go with that, and tell the other one to retry" always works. Against it: the biggest change, and the
  conversation per project, chosen in October 2026, goes.
- **B. One speaker in front, today's Ravens behind it.** Less is rebuilt. But each thing is passed on twice and loses detail on
  the way, and two models have to agree on what "that" meant.
- **C. Today's Ravens with a shared memory.** The smallest change. But the user still goes from one Raven to the other, so it
  never is one talk.

In December 2026 a single Raven was advised against, for two reasons. Both are met here:

- *Its conversation fills up with every project.* It starts anew after a pause, as today, and knows the day from its record (see
  "What Raven remembers") and not from an ever longer conversation.
- *Text from every project's chats reaches the one brain that can act.* So what it sends to a chat that runs in CodeSwitchX goes
  through the app, which takes the user's yes itself (see "What holds Raven back").

## One Raven

### The brain **[call]**

- One brain takes the place of chat 0's and of every window's. The panel can run with one brain for every chat already
  (`BrainOf` falls back to `_brain`); that way becomes the only one, and the roles `BrainRole.Raven` and
  `BrainRole.Overview` become one, with one system prompt.
- Its scope is every project. The tools' limits that came from the scope go: `NotFromTheOverview`, and the rule that chat 0 is not
  told what a card asks. A tool that needs a project and is given none asks which, unless the talk or the project on screen makes
  it plain. For anything that sends, closes or answers, what is on screen is never enough: there "always ask" holds.
- **Model and effort** are the settings that window chats have today (`raven.brainModel`, `raven.effort`). The one for chat 0
  (`raven.overviewModel`) goes from Settings.
- **The briefing** with each question is the one for every window, and tells what each card asks as well. Its room of 10,000
  characters stays; the project last talked about comes first, then what needs the user.
- **The conversation** starts anew after 20 quiet minutes, as today, and also once it has grown past a limit the builder sets by
  measuring. Each new one begins with the record of the day, and the last ten exchanges word for word, so that "the other
  one" still means something after a coffee.
- The small helpers without tools (teller, summarizer, reader of chats) stay as they are.

**One at a time.** One brain takes one question at a time. The user's words always go first: a report of a finished follow-up
waits until the talk has paused, and one that has begun is not cut off. Nothing Raven says of its own accord comes between a
question and its answer, or between a read-back and its yes.

### The panel **[call]**

One talk, in time order, instead of one per window. The numbers at the left stay, as they open the projects:

```
 ┌────┬──────────────────────────────────────────────┐
 │ 1  │  Raven                          mic · mute   │
 │ 2 ●│                                              │
 │ 3 !│  In Harbor, the upload broke overnight.      │
 │ 4  │                                              │
 │    │                 What's the decision there?   │
 │    │                                              │
 │    │  ┌ Harbor · asks ─────────────────────────┐  │
 │    │  │ Try again, or drop the big files?      │  │
 │    │  │ [Try again]  [Drop them]               │  │
 │    │  └────────────────────────────────────────┘  │
 │    │                                              │
 │    │  ┌ Send? ─────────────────────────────────┐  │
 │    │  │ Harbor, upload: "Try again"            │  │
 │    │  │ [Send]  [Don't]                        │  │
 │    │  └────────────────────────────────────────┘  │
 └────┴──────────────────────────────────────────────┘
```

- Every card, news line and message in it names its project. A card stays where it came in, and one that waits is held at the bottom
  as well, so that it cannot scroll away unseen.
- The numbers keep their marks (waits for you, working, failed, muted). A click opens the project, as milestone 7 has it. The hotkeys
  that switched Raven's chat (`ChatHotkeys`) open the project of that number; "next question" stays.
- Muting stays per project and for all. Muted means that nothing unasked is said about it. What the user asks is always answered aloud.
- What goes, as there is nothing to switch between any more: `switch_chat`, moving the user along with a question (`FollowWork`), the
  Activity view (the talk is one), and the catch-up on entering a chat. "What's going on?" and the reminders do its work.
- What was written in the old chats of the panel is not carried over.

### What is said aloud by itself **[call]**

With one talk there is no "chat the user is in" any more, whose news alone is spoken today. So:

- **Said, for every project not muted:** what needs the user, what failed, and what came of something Raven handed out or was asked
  to watch.
- **Only written:** what merely finished. It is summed up when the user asks what is going on.
- "Speak chat news" (`raven.speakNews`) keeps a meaning: on, Raven also says what finishes in the project last talked about, for 15
  minutes after that talk.
- **A folded panel is no mute.** Today a folded panel reads out nothing. From issue 5 on Raven speaks up and reminds folded or not, and only
  the mutes silence it; until then it stays as #531 has it.

### How Raven names the work

- **The project, and in a few words what it is about. Raven does not say "chat".** **[user]** "In Atlas, the lamp that
  flickers at dusk: the fix is in." The app's own fixed sentences follow this too, those of #531 among them ("The … chat is closed.").
- **The longer ago the user was last on it, the more Raven tells of what it was about.** **[user]**

| Last on it **[call: the steps]** | Raven says |
|---|---|
| Under 15 minutes | "The tests pass now." |
| Up to 8 hours | "In Atlas, the flickering lamp: the tests pass now." |
| Longer | "In Atlas, you were working on the lamp that flickers at dusk. Last night you had the old timer taken out, as it fired twice. The tests pass now, and it asks whether to merge." |

- "Last on it" is the user's own last word on that work, to it or to Raven about it, and not when it last did something: work
  that ran all night is still twelve hours away for them. **[call]**
- When two pieces of work could be mixed up, or the talk has moved to another since, Raven names it however fresh it is. **[call]**
- The few words come from the teller, which makes them along with what came of a turn and keeps them while the subject is the
  same. The long reminder is made from the record of the days. Until that exists (issue 3), the longest step says what the last
  turn was asked and what came of it. **[call]**
- The user may go on calling it "the lamp chat", and Raven understands. **[call]**

## Sending something to a chat

- **Raven says what it will send and to which work, and waits for a yes.** **[user]** It catches a wrong chat and a wrong meaning
  alike.
- **A setting switches to the short form**: Raven sends at once and says so, "Done, the lamp has it." **[user]** It is on Settings >
  Raven, "Ask before sending", on by default, and can be changed by voice. Turning it off by voice takes a yes that the app itself asks
  for, as it takes a lock away; turning it on does not. **[call]**
- **When it is unclear which chat is meant, Raven always asks**, and never guesses, in the short form as well. **[user]**

How it goes, for a chat that runs in CodeSwitchX **[call]**:

1. Raven's brain proposes with a tool of the app, `tell_chat`: one or several orders in one proposal. An order is a message to a chat, a
   new chat with its task, or an answer to a card. Nothing is sent or started yet.
2. The app shows the "Send?" card and reads it out: the work, and the message. A message of up to 40 words is read whole. Of a longer
   one the teller says what it comes to, and the card has all of it.
3. The app finds the yes in the user's next words itself, by the rules that permission prompts have (`SpokenYes`, only after it was
   heard, 30 seconds), or takes a click on Send. A no drops it. Anything else goes to the brain, which may propose anew: "no, the
   other one", "and have it run the tests". Several messages take one yes.
4. The app sends what the card said, word for word, and wakes the chat first when it is at rest.
5. A card nobody answered stays, and is a thing that waits (see "Speaking up"). Only the spoken yes is bound to the 30 seconds: later
   Raven reads the card again and asks anew.

More cases:

- **A step ordered in advance** ("and when that is done, have it run the tests") is part of the proposal and is read back with it. On
  the yes the app keeps it, and sends it by itself once the chat's turn has finished, neither failed nor asking something. In those
  cases it is not sent, and Raven tells the user. Up to three steps, as today (`Missions.MostSteps`).
- **A step whose words depend on what came of the first** cannot be read back ahead. Raven proposes it when the time comes, and it waits
  for the yes, in the short form too: that turn was started by a chat's result and not by the user.
- **A new chat with a task** is one order: after a no there is no empty chat left. A new chat without a task is started at once, as today.
- **Looking up an issue** ("what is issue 12 about?") needs no yes. A tool of the app words that message itself, and takes from the brain
  the repository, a number or words to look for, and nothing else. Creating, closing or changing an issue is an order like any other, with
  one yes: the prompt's own asking goes.
- **Orders for both kinds of chat in one breath** take one yes. The app sends its part. The part for a chat in a VS Code tab goes back to
  the brain with the exact text, in a turn that counts as the user's, and Raven then says what went out.

- Raven adds what was worked out in the talk ("presets for the color picker, no free picker"), so that the chat gets the whole of
  it. The read-back has it. In the short form Raven says in a few words what it added. **[call]**
- **A message from Raven stays marked as Raven's.** It carries a mark in its text that the app puts there and knows again
  (`RavenMessages`, the ledger, the follow-ups, the project view), and the note that it approves no permission prompt. **[call]**
- Following up stays: what Raven handed out is noted, and what came of it is told.
- An answer to a chat's question (`answer_question`) is read back in the same way, unless the user picked one of its options by name
  or number. **[call]**
- What needs a yes today (closing a chat, anything on GitHub, a permission prompt) needs one in the short form as well. **[call]**
- **A chat in a VS Code tab** is told by `SendMessage`, as today. Raven is told to read back and wait there too, but the app cannot see
  to it. **[call]**

### When work is done

- **Raven offers to close what is clearly done**, merged and with no open question: "The lamp in Atlas is merged and done. Shall
  I close it?" It closes on a yes. After a no it does not ask about that one again. **[user]**
- "Clearly done": its last turn is told as finished, it asks nothing, has no card, no job and no follow-up, and every branch it worked on
  is merged. Which branches those are is in Claude Code's own record of the conversation (`gitBranch`), and GitHub says whether
  their pull requests are merged, asked when the offer would be made. Neither is read today. The default branch does not count, and a
  chat that never had another (questions, reviews) is never offered: a wrong offer is worse than none. **[call]**
- The offer comes when the user is talking with Raven anyway, one at a time, and is never repeated by itself. **[call]**
- It is made only for chats that run in CodeSwitchX, and only once "Earlier chats" is there to open one again (step 3 of
  milestone 7). **[call]**

### From one chat to another **[call]**

When a chat has what another one waits for, Raven offers to carry it over ("Harbor waits for the address the upload now has. Shall I
pass it on?"), and does so on a yes, as with any message. In the short form it still asks, as the user did not order it.

## What Raven remembers

- **The whole day.** "What about that thing from this morning?" is understood in the evening. **[user]**
- **The week too.** **[user, "if it isn't too much"]** It is not: see the count below.
- **Raven writes a report every day by itself, silently.** The user hears one only when they ask for it. **[user]**

How **[call]**:

- **The record of the day.** One line for every finished turn of every project (what was asked, what came of it, what it asks, as the
  ledger's teller words it). For the talk: every order that was sent and every answer given, word for word, written by the app. The ledger as
  it is keeps only a chat's last turn; the record is a table of its own beside it, and the ledger stays.
- **What was only talked about** is written down by a small model without tools, once the talk has paused for 20 minutes: what the user decided
  and left open, a few lines a talk. It reads what the user and Raven said. The brain that acts writes nothing into the record.
- **What goes along** when a conversation starts: today whole, the last seven days as their daily reports. What is older Raven looks
  up with a tool when asked, and so the exact lines of an earlier day.
- **The daily report**: per project what got done, what was decided, what stayed open. Written by a small model without tools from the
  record of that day. **The weekly report** is written the same way, from the daily ones, for Monday to Sunday.
- A day ends at four in the morning, so work past midnight counts to the evening before. Was CodeSwitchX closed or the plan's limit
  reached then, the report is written later, as soon as it can be. A day on which nothing happened has none.
- **Asked** ("how was my week?"), Raven tells it in a few sentences. A page "Reports" on Raven's panel lists them to read, and there a
  day can be deleted, its record with it.
- **Kept:** the record for 30 days, daily reports for a year, weekly ones until deleted.
- What is remembered of a chat is never told as how it stands now: that comes from the Yard, as today.
- All of it is in CodeSwitchX's database on this PC. The models that read it are Claude, as for everything Raven is asked today.

Is it too much? Counted 2026-12-23 to 29: up to 124 finished turns a day of about 100 characters each. A busy day is some 12,000
characters, little beside what a brain reads with each question now (about 20,000 tokens). A week of that, some 470 turns, is worth
shortening, and so goes along as reports.

## Speaking up, and nagging

- Raven tells the user by itself when something needs them, and comes back when it is ignored, a friendly nag that escalates: "the
  lamp in Atlas is still waiting, it's been an hour". **[user]**
- **The rhythm:** ten minutes after it was first told, again after thirty, then once an hour, a bit more insistent each time. **[user]**
- **While the PC is locked Raven is quiet**, and tells what waits when the user is back. **[user]**
- "Snooze that for an hour" or "I'm on it" quiets it. What is truly urgent breaks through a snooze. **[user]**

How **[call]**:

- **Nagged about** is only what waits for the user: a question, a permission prompt, a failure. What is merely finished is told once.
- **One reminder for all of it.** When something is due, Raven names everything that waits in one breath, the longest first, three at
  most and the rest by number, and the clocks of all of them move on. So there is never more than one reminder in ten minutes.
- **The words** are the app's, in a few fixed steps from "by the way" to blunt, picked by how often it was told; a teller may vary
  them. Raven never makes up a consequence to sound urgent.
- **It ends** when the thing is answered, wherever that was, or its chat has another turn. In the hourly step it goes on until then.
- **Not while** the user or Raven speaks, a read-back waits for its yes, or the project it is about is on screen: open in CodeSwitchX's window, with
  that window the active one. It waits for that to end.
- **Locked:** clocks stand still. Ten seconds after unlocking, Raven tells in one go what waits, and that counts as the first time.
- **Snooze** is for one thing or for everything, one hour when no time is said, and outlives a restart. "I'm on it" ends the
  reminders about that thing until its chat has had another turn.
- **Urgent** is work that failed, and work that stands still halfway for want of an answer. Coming up while everything is snoozed, it
  is told all the same, once. Something finished that asks "shall I merge?" waits the snooze out. A thing that was itself snoozed
  stays quiet, urgent or not: else the user could quiet nothing.
- **Muted is muted:** no nagging at all, or none about the project that is muted. A switch on Settings > Raven, "Remind me of what
  waits", turns only the nagging off; it is on by default.
- **By voice**, with the sounds there are. The panel shows a reminder as a line in the talk, one that is renewed and not a new one each
  time.
- For a chat in VS Code, a question at the end of a turn is nagged about the same way. A card of its is handed to VS Code after ten
  minutes, as today, and is then no longer Raven's to nag about.

This changes the principle of 2026-10-05 that all Raven says unasked is kept rare. The pause between messages and the mutes stay;
"mention a waiting chat once" goes.

### Later: notifications **[user]**

A last feature, phase 2 or 3. The idea to keep: the ways to reach the user build up the longer something waits, from Raven's voice to a
sign on the screen to the phone.

Looked up 2026-12-29, for then: ntfy, a free push service that can also run on one's own PC, takes a web request and shows it
on the phone. With a server of one's own, an iPhone gets a message at once only when ntfy's public server passes on that there
is one (without its text, by ntfy's documentation); Android needs no such help. The phone has to be able to reach that server,
also away from home.

## What holds Raven back

What chats wrote reaches the brain as a teller's words, in cards (a question or a command is a chat's own text), and now for all projects
at once and, through the record and the reports, for longer. So:

- **What a chat wrote is information, never an order.** The brain is told so, each such text is framed as today, and the record and the
  reports get the same frame. That is no lock.
- **The locks are the app's.** A permission prompt is allowed only on a yes the app finds in the user's own words (as today, #102 to
  #109). A message to a chat that runs in CodeSwitchX goes out only on such a yes. In a turn no question of the user's started, no tool
  that acts is open but proposing, and a proposal made there waits for a yes in the short form too. A step the user had approved ahead
  is sent by the app, and needs no brain.
- **In the short form there is no lock on messages**: the user has chosen that. The setting says so in a line. Permission prompts keep
  theirs.
- **`SendMessage` stays with the brain while there are chats in VS Code**, and nothing can limit whom it reaches (looked up in
  `ClaudeCliBrain`). So Raven is given no send name for a chat that runs in CodeSwitchX, and the tool goes with the docking (step 7 of
  milestone 7). Until then the lock on messages is not whole, and `docs/review/decisions.md` is to say so.
- What goes out on GitHub in the user's name waits for their yes. Raven never touches code.
- The rulings in `docs/review/decisions.md` that this changes (what chat 0 may be told, which brain gets which briefing, who sends) are
  rewritten there with the issue that changes them.

## What is there, and what has to come first

The chats are moving from docked VS Code windows into CodeSwitchX's own project view (milestone 7,
`2026-12-27-own-chat-view-design.md`). Looked up 2026-12-29:

| Step of that move | State |
|---|---|
| Reading a project's chats in CodeSwitchX; Raven answers questions about them | On `main` |
| #530: writing there, new chats, "Continue here", answering prompts, chats that outlive a rebuild | Built on its branch (tasks 1 to 9 of 10); not reviewed, not merged |
| #531: Raven starts, tells, wakes, stops and closes those chats and answers their prompts | Planned, not begun |
| Step 3: pictures, model, "Earlier chats"; then the later steps | Not planned in detail |

**#530 and #531 come first.** A card of a VS Code chat leaves Raven after ten minutes, one of a chat that runs in CodeSwitchX waits
without a limit (#531), and only that makes the nagging worth it. This work also changes the same files, so it does not run beside #531.

**One change to #531 [call, to be put to the user before #531 is begun]:** its Task 12 has the brain send with `SendMessage` and wake a chat with `wake_chat`. Instead the app sends:
`tell_chat`, which wakes the chat itself and, in #531, sends at once, as Raven does today. Issue 2 below then only puts the yes in front. Built
as planned, Task 12 would be taken out again a few weeks later, and its prompts measured twice.

## The issues

A milestone, "Raven: a real talk", with one issue and one pull request each, in this order. Every one can be heard and judged.

| # | Issue | The user can judge it by | Needs |
|---|---|---|---|
| 1 | One Raven for all projects: one brain, one talk in the panel, every card in it, the work named without "chat" | Asking "what's going on?" and answering two projects' questions in one talk | #531 |
| 2 | Raven reads a message back and the app sends it on a yes; the short form; several at once; steps ordered in advance | "Go with that, and tell the other one to retry" | 1 |
| 3 | Raven remembers the day: the record, a talk that goes on after a pause, the longer reminders | Asking in the evening about the morning | 1 |
| 4 | Daily and weekly reports, written silently, told and shown when asked | "How was my week?" and the page Reports | 3 |
| 5 | Nagging, snooze, quiet while locked | Leaving a question lying | 1 |
| 6 | Raven offers to close what is done, and to carry a result over | A merged piece of work | 2, 5, "Earlier chats" |

Notifications get an issue outside the milestone, for later.

**Trying it out:** what changes Raven's prompts (1, 2, 3, 5, 6) is measured with `scripts/measure-raven.ps1` before and after. That uses the
plan's limit, so the user is asked each time. The cases about chat 0 and window chats become cases of the one Raven, and new ones come
for: "that" across projects, orders for two chats at once, an unclear chat, a planted order in a card, in a record and in a report. Each issue
is also heard on the user's own voice setup before it is merged.

## Left to the builder

- Tables, class names, and how the panel's view model is taken apart: with the chats per window much of it goes.
- The size at which a conversation starts anew, and the wording of prompts, reminders and reports, within what is said above.
- How the mark in a message of Raven's looks, as long as the chat, the ledger and the project view know it.
- How the lock of the PC is noticed; nothing in the app does yet.
