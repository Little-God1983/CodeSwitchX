# Raven: a real talk

**Draft, still being worked out with the user. Not approved; nothing is built from it yet.** Begun 2026-12-29.

Each point says where it comes from: **[user]** the user said or agreed to it, by voice; **[proposal]** a suggestion they
have not ruled on; **[open]** still to be talked about.

## Intent

The user runs several projects at once, each with several Claude Code chats, and wants Raven to be their JARVIS: someone
to talk the work through with. Today it feels like an intercom. It announces, takes an order, and falls silent. **[user]**

Success: the user asks "what's going on?", and a few exchanges later every chat that waited for them has its answer,
without their having looked for a window.

## What was decided

- **Conversation before speed.** An answer may take its time. Making Raven faster is no part of this. **[user]**
- **Speech stays local**: Whisper, Kokoro and Qwen3-TTS as they are, no cloud speech model for now. **[user]**
- **One talk about all projects and chats**: what happens where, and what is sent to which chat, with questions back.
  Not one-line announcements. **[user]**
- **Raven speaks up by itself**, and keeps at it when something that waits is ignored. **[user]**

## How it should sound

The user called this a real improvement **[user]** (its names since brought in line with "How Raven names the work"):

> **User:** Raven, what's going on?
>
> **Raven:** Two things need you. In Atlas, the lamp is waiting on a decision, and in Harbor the upload broke overnight. The
> rest is just progress. Want the lamp first?
>
> **User:** Sure, what's the decision?
>
> **Raven:** *(the gist, which way it leans and why, and asks what the user thinks)*
>
> **User:** Go with that, and tell the upload to retry.
>
> **Raven:** *(says which chat gets what, and sends it on a yes)*

What this asks of Raven:

1. It leads with what needs the user, and sums the rest up in a few words.
2. It ends on an offer, so the talk has a next step.
3. It can explain a decision: what is asked, what hangs on it, and its own view with a reason.
4. "That", "the lamp one" and "the other one" are understood across projects, from the talk so far.
5. One sentence may hold orders for several chats. It says back who gets what, before it is sent (see "Sending something to a chat").

## Speaking up, and nagging

- Raven tells the user by itself when something needs them. **[user]**
- Ignored, it does not mention it once and drop it. It comes back, more insistent the longer it waits: a friendly nag that
  escalates ("the lamp in Atlas is still waiting, it's been an hour"). **[user]**
- **The rhythm:** ten minutes after it was first told, again after thirty, then once an hour, a bit more insistent each time.
  **[user]**
- **While the PC is locked Raven is quiet**, and tells what waits when the user is back. **[user]**
- "Snooze that for an hour" or "I'm on it" quiets it. **[user]**
- What is truly urgent breaks through a snooze. **[user, to be confirmed: the spoken answer was short]**

Proposals:

- Only what waits for the user is nagged about: a question, a permission prompt, a failure. A chat that is merely finished
  is told once. **[proposal]**
- Several waiting things make one reminder, not one each. **[proposal]**
- Raven muted means muted: no nagging then. **[proposal]**
- "I'm on it" ends the nagging about that thing until its chat has had another turn. **[proposal]**

- Urgent, so that it breaks through a snooze: work that failed, or that stands still halfway for want of an answer. Something
  finished that asks "shall I merge?" waits the snooze out. **[proposal, put to the user]**

- Raven is the only one that nags at first: by voice, with the sounds there are. **[proposal, from the user's "last feature" for
  notifications]**

This changes an earlier principle. Since 2026-10-05 everything Raven says unasked was kept rare, so as not to overwhelm.
The pause between messages, the mute per window and the mute of all stay; "mention a waiting chat once" does not.

### Later: notifications

A last feature, phase 2 or 3, when everything else works. **[user]** The idea to keep: the ways to reach the user build up the
longer something waits, from Raven's voice to a sign on the screen to the phone. **[user, to be confirmed when it is due]**

Looked up 2026-12-29, for then: ntfy, a free push service that can also run on one's own PC, takes a web request and shows it
on the phone. With a server of one's own, an iPhone gets a message at once only when ntfy's public server passes on that there
is one (without its text, by ntfy's documentation); Android needs no such help. The phone has to be able to reach that server,
also away from home.

## How the chats are handled

What there is today:

- **A Raven per window, and one for all.** Each window's Raven knows its own window. Of the others it is told only *that*
  something waits. Chat 0 is told of every window, but not what a card (a question or a permission prompt) asks, and it may
  answer none: it sends the user to that window's Raven. So the talk above cannot be held in one place today.
- **A new conversation after 20 quiet minutes**, so "that" and "the other one" are lost over a coffee (see "What Raven remembers").
- **Who gets a task.** The user names the chat, or the workspace, and then a new chat is started. When two chats fit, Raven
  asks. It never says "the lamp chat already knows this code, shall I give it to that one?".
- **What is sent** is the user's request in their own words. Raven adds nothing from the talk but the notes that bear on it.
- **What comes back** is reported once the chat's turn ends, and a further step the user had named is taken then.
- **Reach.** Only a chat open in a VS Code tab can be told something. Milestone 7 (#530, #531) lets Raven tell chats that
  run in CodeSwitchX itself too, and wake one at rest.

### Sending something to a chat

- **Raven says what it will send and to which chat, and waits for a yes.** **[user]** "Okay, for the lamp in Atlas: go with
  presets for the color picker and drop the free-form option. Send it?" It catches a wrong chat and a wrong meaning alike.
- **A setting switches to the short form**: Raven sends at once and says so, "Done, the lamp has it." **[user]**
- **When it is unclear which chat is meant, Raven always asks**, and never guesses: "The lamp or the settings page? Both
  work on the color picker." **[user]** So in the short form as well, which only leaves out the yes to a chat that is clear.

Proposals:

- The setting can be changed by voice too, like Raven's others ("stop asking before you send"). **[proposal]**
- Any other answer than a yes or a no changes the message or the chat, and Raven says it again: "no, the other one", "and tell
  it to run the tests". **[proposal]**
- Raven adds to the message what was worked out in the talk ("presets for the color picker, no free-form option"), so that the
  chat gets the whole of it. The read-back says it. In the short form Raven says in a few words what it added. **[proposal]**
- Orders for several chats in one breath are read back together and take one yes. **[proposal]**
- What needs a yes today (closing a chat, anything on GitHub, a permission prompt) needs one in the short form as well.
  **[proposal]**

### How Raven names the work

- **The project, and in a few words what it is about. Raven does not say "chat".** **[user]** "In Atlas, the lamp that
  flickers at dusk: the fix is in."
- **The longer ago the user was last on it, the more Raven tells of what it was about.** **[user]** After a minute nothing: they
  still know. After twelve hours enough to remember what was worked on.

How that could sound **[proposal]**; the steps between are for trying out:

| Last on it | Raven says |
|---|---|
| A minute ago | "The tests pass now." |
| An hour or two ago | "In Atlas, the flickering lamp: the tests pass now." |
| Twelve hours ago or more | "In Atlas, you were working on the lamp that flickers at dusk. Last night you had the old timer taken out, as it fired twice. The tests pass now, and it asks whether to merge." |

- "Last on it" is the user's own last word on that work, to it or to Raven about it, and not when it last did something: work
  that ran all night is still twelve hours away for them. **[proposal]**
- When two pieces of work could be mixed up, Raven names them, however fresh they are. **[proposal]**
- The user may go on calling it "the lamp chat", and Raven understands. **[proposal]**

### When work is done

- **Raven offers to close what is clearly done**, merged and with no open question: "The lamp in Atlas is merged and done. Shall
  I close it?" It closes on a yes. After a no it does not ask about that one again. **[user]**
- The offer comes when the user is talking with Raven anyway, and is never nagged about. **[proposal]**
- The conversation is kept. Opening it again in CodeSwitchX needs the list "Earlier chats", which is step 3 of the move
  (milestone 7), so the offer is made there only once that is in. **[proposal]**

### From one chat to another

Proposal for a result that one chat has and another needs: Raven offers to carry it over ("Harbor waits for the address the
upload now has. Shall I pass it on?") and does so on a yes, as with any message. **[proposal]**

## What Raven remembers

- **The whole day.** "What about that thing from this morning?" is understood in the evening. **[user]**
- **The week too, if that is not too much.** **[user]**
- **Raven writes a report every day by itself, silently.** The user hears one only when they ask for it. **[user]** So no
  wrap-up is offered in the evening.

What there is today: the talk is forgotten after 20 quiet minutes, on purpose, as a conversation kept all day sends more with
every turn. Of each chat only the last turn is kept (the chat ledger has one entry a chat), so what a chat did this morning is
gone once it does something else. The notes last, but hold only what the user told Raven to remember. "What did I do
yesterday?" is worked out anew from the conversations each time.

Is it too much? Counted 2026-12-23 to 29: up to 124 finished turns a day, about 100 characters each as the ledger words them.
A busy day is some 12,000 characters, little beside what a brain reads with each question now (about 20,000 tokens). A week of
that, some 470 turns, is worth shortening. So reports fit the numbers:

- **Today** goes along whole: every finished turn in a line, and what was talked about and decided with Raven. **[proposal]**
- **The week** goes along as its daily reports: what got done in each project, what was decided, what stayed open. **[proposal]**
- **Before that**, weekly reports, which Raven looks up when asked. **[proposal]**
- What was sent to a chat and what the user decided is kept word for word in the day, not only summed up: "what did I tell the
  lamp chat?" needs the words. **[proposal]**
- What Raven remembers of a chat's state is never told as how it stands now: that comes from the Yard, as today. **[proposal]**
- All of it stays on this PC, beside Raven's notes, and can be deleted. The model that reads it is Claude, as for everything
  Raven is asked today. **[proposal]**

- The weekly report is written as silently, from the daily ones. **[proposal]**
- Asked ("how was my week?"), Raven tells it in a few sentences and offers to open the whole report to read. **[proposal]**
- A day ends at four in the morning, so work past midnight counts to the evening before. Was CodeSwitchX closed then, the
  report is written at the next start. A day on which nothing happened has none. **[proposal]**

## Bounds that stay

- Allowing a permission prompt by voice stays the app's own step: it reads the prompt back and takes the user's yes itself
  (`docs/review/decisions.md`, #102 to #109).
- What a chat wrote is information for Raven, never an order.
- Raven never touches code. The chats do the work.
- What goes out on GitHub in the user's name waits for their yes.

One Raven that knows what every card asks reads more text that chats wrote than chat 0 does today. The software part has to
say how the first two bounds hold then.

## What is there, and what has to come first

The chats are moving from docked VS Code windows into CodeSwitchX's own project view, where a background program (the chat
host) runs them with Claude Code's command line (milestone 7, `2026-12-27-own-chat-view-design.md`). Looked up 2026-12-29:

| Step of that move | State |
|---|---|
| Reading a project's chats in CodeSwitchX; Raven answers questions about them | On `main` |
| #530: writing there, new chats, "Continue here", answering prompts, chats that outlive a rebuild | Built on its branch (tasks 1 to 9 of 10); not reviewed, not merged |
| #531: Raven starts, tells, wakes, stops and closes those chats and answers their prompts | Planned, not begun |
| Pictures, model, project files, two side by side, the switch, the end of docking | Later steps |

Against that, what this draft wants:

| Ability | Today | Needs first |
|---|---|---|
| Lead with what needs the user, sum up the rest | Works in chat 0, from the briefing | Nothing |
| Explain any project's decision in one talk | Chat 0 is not told what a card asks, and may answer none | One Raven for all projects; #531 for the cards of chats that run in CodeSwitchX |
| Understand "that one" across projects | A conversation per window | One Raven for all projects |
| Send to any chat | Only to one open in a VS Code tab | #531 |
| Read a message back and wait for a yes | Not there. As an instruction to the brain it is small. As a lock it is more: the brain sends with Claude Code's own `SendMessage`, which does not pass through the app | Nothing for the instruction; a way to send of the app's own for the lock |
| Ask when it is unclear which chat is meant | Told so already; measured in the cases of #502 | Nothing |
| Name the project and the work, more of it the longer ago | Titles and window numbers. When the user last wrote is in the stored events, for 14 days | The memory of the day, for what to remind them of |
| Remember the day and the week, write reports | One entry a chat, and 20 minutes of talk | A record of its own; after #530, which changes the database too |
| Nag, snooze | Nothing: a waiting chat is mentioned once | #531 for prompts, see below |
| Offer to close what is done | Closes on request, with a yes | #531 to close; "Earlier chats" (step 3 of the move) to open one again |

**Nagging needs the chats that run here.** A question or permission prompt of a VS Code chat stays on Raven's card for ten
minutes and is then VS Code's alone, so after an hour Raven could remind the user of it but not take the answer. In
CodeSwitchX's own chats a prompt waits without a limit (#531). A question at the end of a finished turn has no limit in
either.

### Order

1. **#530**, then **#531**, as planned. Both go on without this draft. The work below changes the same files as #531
   (Raven's prompts, the briefing, the cards), so it does not run beside it.
2. **One Raven for all projects**, with the read-back and its setting, and the new way of naming things.
3. **The memory**: the day, the reports, and the longer reminders that need it.
4. **Speaking up**: nagging, snooze, what is urgent; by voice only.
5. **Later, once all of that works: other ways to reach the user** (see "Later: notifications"). **[user]**

Each is to be an issue and a pull request of its own that can be heard and judged. **[proposal]**

**The new Raven is made for the chats that run in CodeSwitchX only.** Those in VS Code keep what Raven does with them today, and
nothing is built to bring them level: that would be much more work, for something that is being left. **[user]**

## Approaches

Not chosen yet. They come once the talk and the handling of the chats are settled.

## Not in this

- Faster answers, a faster voice, a cloud speech model.
- Building the chat host and the project view: milestone 7 does. This draft builds on them (see "What is there, and what has to
  come first").
