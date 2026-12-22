# Raven: chief of staff

A concept for reworking Raven's brain, with the measurements it rests on. Written 2026-12-22.
Milestone on GitHub: "Raven: chief of staff". The first step, #483, is specified at the end.

## Intent

The user wants to run several projects by voice, the way a chief of staff runs an office: say what is wanted, hear what
matters, and trust that what was handed out is followed up. Today Raven is a switchboard: it starts chats, passes messages
on and reads out that a chat finished. The user's own estimate is "10 percent there", and they have mostly stopped talking
to it.

## What was measured

All on the owner's machine, 2026-12-22. Scripts and raw results are not in the repository (they read private chats).

| # | Finding | Evidence |
|---|---|---|
| 1 | The news line of a finished chat is made from the last 300 characters of its reply, which is where the side notes are | 30 newest real turns: the headline names the outcome in about 6, and is false in 3. Given the turn instead, it names the outcome in all 27 turns that had ended |
| 2 | Every brain is started with the user's global CLAUDE.md and output style | A headless run started as the brains are named a rule from the CLAUDE.md and said it was told to begin with a TL;DR; one saved answer of Raven's begins with "TL;DR:". About 4,200 tokens before each question. `--settings` given twice does not merge: the last one wins |
| 3 | Raven is not used for talking any more | Of 18 saved Raven conversations, the newest in a window's chat is a month old; chat 0 was last asked nine days ago. The saved turns of the last month are almost all test phrases |
| 4 | What the user does hear, daily, is the news | 13 tellings in three days in the log; first word 1.9 s to 9.4 s after the telling began, 6 s in the middle, nearly all of it the teller |
| 5 | Chat 0 knows nothing about the work | The overview it is given with every question reads "1 Claude Code chat working: no summary yet" for each busy window: the summaries are made from talk with Raven in that window, and there is none |
| 6 | Raven cannot answer from what the app shows | Asked about the last commit, it said "I can't see commit details from here" and offered to start a chat. The Yard shows commits, pull requests, issues, changed files, plan limits and the stable build, and none of it is a tool |

## Why it is 10 percent

1. **Blind to the work.** The brain sees a chat's title, state and last tool. What a chat was asked and what came of it
   reaches only the tool-less tellers. Chat 0's picture of a window is a summary of the user's talk with Raven there, not
   of the chats (finding 5).
2. **A dispatcher, not a delegate.** `start_chat` and `SendMessage` end the turn. The result comes back as a news line
   worded by another model; the brain that handed the task out never learns the outcome, so it cannot say whether the goal
   was met, take the next step, or notice that nothing happened.
3. **No memory.** A conversation ends after 20 quiet minutes, and the prompt forbids answering from anything seen before.
   Nothing about a project, a decision or the user's ways outlives that.
4. **Cannot answer by itself.** No read access to git, GitHub, files or usage, though the app holds much of it (finding 6).
5. **Many small minds, one long rule book.** Sixteen window brains, chat 0, a teller and three summarizers, all on the
   smallest model, steered by a system prompt of about 4,000 tokens in which each past failure is one more rule. The
   context is polluted on top (finding 2).
6. **The one thing it does all day, it does badly** (findings 1 and 4).

## Assumptions

The user asked for no clarifying questions; these are the calls made instead. Each can be overruled.

- **The app gates actions; reading is not the risk.** Today's rule is that a chat's words never reach the brain that
  acts, so they cannot steer it. `summarize_chat` already breaks it: its summary goes to the acting brain. The concept
  moves the wall to where it holds: the brain may read what the tellers made of a chat, and the app decides what an
  action needs (a turn the user asked for, a yes the app checks itself, a click). The rulings on permission prompts
  (`docs/review/decisions.md`, #102 to #109) stay as they are.
- **"Don't overwhelm" stays.** Raven speaks unasked only as it does today: news of the chat the user is in, sounds for the
  others, the pause setting. Following up on delegated work adds no speech of its own beyond that.
- **One Raven chat per window stays** as the place where things are shown. What changes is what the brains know.
- **Raven never touches code.** The chats do the work.
- **English replies, German or English speech**, as decided.

## The concept

Four layers. Each is useful without the next, and each is one or two issues.

### 1. The work ledger: one record of what every chat is doing

Kept by the app, per Claude Code chat, updated when a turn ends:

- what it was last asked (the prompt, in short),
- what came of it (the outcome, one sentence, by the teller),
- what it asks of the user, if it ended with a question,
- when, and its state as the Yard shows it.

Everything that tells the user about chats reads from it: the news line, the catch-up, "what's new", chat 0's overview,
the recap of the last session, and later a tooltip on the tile. One source, made once per turn, instead of a teller run
per telling. Because the entry exists when the telling begins, a news line no longer waits for a model: the 6 s become
the time the voice needs.

#483 is its first half: it makes the entry's content right, still on demand.

### 2. A briefing with every question

Each question to Raven carries the ledger's lines for what it concerns: every window for chat 0, the window's chats for a
window's chat. "What is going on?" is then answered from the briefing, at once and with substance: "CodeSwitchX merged the
whisper switch and waits for nothing; ContentAutomatorX asks whether to merge." The rule "call the tools again for every
question" goes; tools are for looking closer (`read_chat`: a chat's last turn in full).

With the briefing, the model matters: a small one copies, a middle one weighs. The acting brain moves to a middle model by
default; the tellers stay on the small one.

### 3. Missions: Raven follows what it handed out

When Raven gives a chat a task, the app notes it: the user's words, the chat, the Raven chat it was asked in. When that
chat's turn ends, the ledger entry goes to the brain that handed it out, as an event of its own, and it decides:

- report it against what was asked ("the upload fix is in, and its tests pass"),
- take the next step the user asked for in the same breath ("…and then build a stable version"),
- or ask the user.

Standing orders are the same mechanism with a condition: "tell me when the render is done", "when the tests chat is
through, tell the docs chat to carry on".

Guard rails: a mission step may call only what needs no yes today; anything outward or destructive still asks; a mission
takes at most a set number of steps without the user; a chat's words are still no instruction.

### 4. Knowledge and memory

- **Read tools from what the app already has:** commits and changed files of a workspace, its pull requests and issues
  with their checks, how far behind it is, the plan limits, the stable build's state. No chat is started to read a number
  off the Yard.
- **Notes:** `remember` and `recall`, per workspace and for the user ("in this repo, merge without deleting the branch",
  "Diffusion Nexus is what I call the DiffusionNexus folder"). Loaded into the briefing. They outlive the 20 minutes.

### Along the way

- **A prompt that states the job, not the scars.** With the briefing and the read tools, most of the "never say…" rules
  lose their cause. The rule book is rewritten once the ledger is in, and checked against recorded questions.
- **A check that can be run again.** The A/B used for #483 (real turns in, headlines out, counted) becomes a script in the
  repository that reads the user's own chats and prints a score, so a prompt change is measured, not felt.

## Order, by what it gives and costs

| Step | Gives | Effort | Risk | Needs a decision |
|---|---|---|---|---|
| A. News says the outcome; brains start clean (#483) | The daily news is right; no "TL;DR" answers | Small | Low | No |
| B. Work ledger, kept per turn; news and catch-up read from it | News without the 6 s wait; one truth for all tellings | Medium | Medium: when to make an entry, and its cost per turn | No |
| C. Briefing for chat 0 and the window chats | "What is going on?" answered with substance | Medium | Low | The model for the acting brain |
| D. Read tools (git, GitHub, limits, stable build) | Questions answered without starting a chat | Medium | Low | No |
| E. Missions: results come back to the brain that asked | Follow-up, next steps, standing orders | Large | High: unprompted action | How far Raven may act on its own |
| F. Notes | It remembers | Medium | Low | No |
| G. The prompt rewritten, with the check script | Fewer rules, fewer misfires | Medium | Medium | No |

A to D are the path to "it knows what is going on". E is what makes it a chief of staff, and is the one that needs the
user's word first.

## Approaches considered

1. **Keep the walls, tune the prompts.** Cheap, and what the last twelve weeks did. It cannot fix that the brain does
   not know the work: no prompt tells a model what it is never given. Dropped.
2. **One brain for everything**, with every chat's transcript in reach. Closest to the film. It undoes the per-window
   chats the user chose, puts untrusted text from every chat into the one context that acts, and a single conversation of
   sixteen projects fills up within the hour. Dropped.
3. **A shared record under many brains** (this concept). The brains stay small and separate; what they share is the
   ledger, made by models that cannot act. Chosen: it gives the knowledge without the single point of failure, and every
   step can be judged on screen by itself.

## Step A in detail (#483)

### What changes for the user

- "Chat X finished: the PR is merged and main is pulled." instead of "…: it left the worktree and branch, awaiting your
  word to clean up."
- A reply that ends with a question: "Chat X finished: the tokens should be replaced; it asks whether to merge PR 230."
- Raven's answers follow only Raven's own instructions.

### The turn

`TranscriptLastReply.ReadTurn(path)` gives a `LastTurn`:

- `Asked`: the prompt the last reply answers, in short, when it is a request in words; null otherwise (a slash command,
  a background task's end, a hand-back from a sub-agent).
- `Start`: the reply as prose (`Prose`), whole when it has at most 850 characters; otherwise its first 500, cut at a word.
- `End`: null when `Start` is the whole reply; otherwise its last 350 characters, cut at a word.

A keep-alive ping and its "ok" are passed over, as today.

### The teller's question and answer

The question gives, per chat: `1. finished. Asked: "…". Its reply begins: "…" and ends: "…"` (or `Its whole reply: "…"`).
The answer is one line per chat: the outcome in at most twelve words, and, only when the reply ends with a question put to
the user or something it needs from them, ` | ` and that in at most ten words.

The app takes the two parts apart, drops a second part that says there is none ("it asks nothing"), cuts each as it cuts a
long headline today, and joins them with "; ".

### The clean start

`ClaudeCliBrain` and `KeepAliveSender` give `--settings` once more, last, with hooks off, the output style set to the
default and `CLAUDE.md` files excluded. The last `--settings` is the one Claude Code uses, so it carries all three.

### Not in this step

- The ledger (step B): the teller is still asked when the news is told.
- The news line for a chat that needs the user: its notification is told, as today.
- The package `LittleGod.Llm.ClaudeCli`: its `UserSettingsNoHooks` keeps its meaning; other apps that use it have the
  same leak and are not changed here.
