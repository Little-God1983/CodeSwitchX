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

The user called this a real improvement **[user]**:

> **User:** Raven, what's going on?
>
> **Raven:** Two things need you. The lamp chat is waiting on a decision, and something in the Yard broke overnight. The
> rest is just progress. Want the lamp one first?
>
> **User:** Sure, what's the decision?
>
> **Raven:** *(the gist, which way it leans and why, and asks what the user thinks)*
>
> **User:** Go with that, and tell the Yard chat to retry.
>
> **Raven:** *(says which chat got what)*

What this asks of Raven:

1. It leads with what needs the user, and sums the rest up in a few words.
2. It ends on an offer, so the talk has a next step.
3. It can explain a decision: what is asked, what hangs on it, and its own view with a reason.
4. "That", "the lamp one" and "the other one" are understood across projects, from the talk so far.
5. One sentence may hold orders for several chats. It says back who got what.

## Speaking up, and nagging

- Raven tells the user by itself when something needs them. **[user]**
- Ignored, it does not mention it once and drop it. It comes back, more insistent the longer it waits: a friendly nag that
  escalates ("the lamp chat is still waiting, it's been an hour"). **[user]**
- "Snooze that for an hour" or "I'm on it" quiets it. **[user]**
- What is truly urgent breaks through a snooze. **[user, to be confirmed: the spoken answer was short]**

Proposals:

- Only what waits for the user is nagged about: a question, a permission prompt, a failure. A chat that is merely finished
  is told once. **[proposal]**
- Several waiting things make one reminder, not one each. **[proposal]**
- Raven muted means muted: no nagging then. **[proposal]**
- "I'm on it" ends the nagging about that thing until its chat has had another turn. **[proposal]**

**[open]** What counts as urgent. How long between reminders, and where the escalation ends. What happens at night or when
the user is away.

This changes an earlier principle. Since 2026-10-05 everything Raven says unasked was kept rare, so as not to overwhelm.
The pause between messages, the mute per window and the mute of all stay; "mention a waiting chat once" does not.

## How the chats are handled

**[open]**, being talked about now. What there is today:

- **A Raven per window, and one for all.** Each window's Raven knows its own window. Of the others it is told only *that*
  something waits. Chat 0 is told of every window, but not what a card (a question or a permission prompt) asks, and it may
  answer none: it sends the user to that window's Raven. So the talk above cannot be held in one place today.
- **A new conversation after 20 quiet minutes**, so "that" and "the other one" are lost over a coffee.
- **Who gets a task.** The user names the chat, or the workspace, and then a new chat is started. When two chats fit, Raven
  asks. It never says "the lamp chat already knows this code, shall I give it to that one?".
- **What is sent** is the user's request in their own words. Raven adds nothing from the talk but the notes that bear on it.
- **What comes back** is reported once the chat's turn ends, and a further step the user had named is taken then.
- **Reach.** Only a chat open in a VS Code tab can be told something. Milestone 7 (#530, #531) lets Raven tell chats that
  run in CodeSwitchX itself too, and wake one at rest.

To settle, one at a time:

1. Does Raven choose the chat itself, or propose and wait for a yes?
2. How are chats called in speech: by number, by title, or by what they work on?
3. May Raven add what was worked out in the talk to the message it sends?
4. What becomes of chats that are done: does Raven offer to close them?
5. May Raven carry a result from one chat to another by itself?

## Bounds that stay

- Allowing a permission prompt by voice stays the app's own step: it reads the prompt back and takes the user's yes itself
  (`docs/review/decisions.md`, #102 to #109).
- What a chat wrote is information for Raven, never an order.
- Raven never touches code. The chats do the work.
- What goes out on GitHub in the user's name waits for their yes.

One Raven that knows what every card asks reads more text that chats wrote than chat 0 does today. The software part has to
say how the first two bounds hold then.

## Approaches

Not chosen yet. They come once the talk and the handling of the chats are settled.

## Not in this

- Faster answers, a faster voice, a cloud speech model.
- The chat host and the project view (milestone 7), which go their own way.
