# A follow-up's report says what Raven had asked when the user only answered it (#511)

Left open by #503 as a known limit; the user decided on 2026-12-24 to build it. One pull request delivers all of it. No new issue is filed from here:
what turns out bigger is reported back, not built.

## Goal

Raven offers a step itself, and the user only answers:

> Raven: "The docs chat is publishing the pages. Shall I have the link check run when that is done?"
> User: "Yes, please."

Today the follow-up keeps the user's words alone, so its report says that the user said "Yes, please." A brain whose conversation has begun anew since
(20 quiet minutes, a restart of the app) cannot tell what the yes was to, and the step is not taken. After this work:

1. Where a line of the user's answered something Raven had asked, the report gives Raven's question with it, marked as Raven's own.
2. The "Follow-ups" block in front of a question shows it too, so "what are you waiting for?" is not answered with a bare "yes".
3. It outlives a restart of the app, as the follow-up does, and a file saved by the version before is still read.
4. A real brain with a fresh conversation takes the step from such a report: measured with the rig.

## What is so today (read these first)

Line numbers are of `main` at `9188667`.

- `src/CodeSwitchX.UI/Raven/RavenPanelViewModel.cs`
  - `_brainAsked` (7001) and `_exchange` (7007): the brain's last answer, or what it said to a report, ended on a question, and nothing was said since;
    `_exchange` is the Raven chat that was said in and the user's lines of that exchange (`ExchangeLine`, 3162).
  - Set after an answer in the method that streams a question's answer (3324 to 3332): `EndsOnAQuestion(question.Chat, question.Brain, before)` (3374), which
    looks at the last entry Raven wrote in that turn (`IsQuestion`, 3379: its text ends in `?`). Set after a report that asks in `TellMissionAsync`
    (7347 to 7354).
  - Used in `Ask` (2427 to 2433): the next words said in that chat get `_exchange.Lines` as `Question.Before`; `goesOnFrom` is the other source of `Before`
    (the first half of a request a pause split, #219).
  - `Question` (3169): `Before`, `Lines` (3188, what a mission of its turn is for), `After` (3191), `SaidOfWhatIsFollowed` (3199).
  - A mission is made with `question.Lines` (2835); `change_follow_up` adds `question.SaidOfWhatIsFollowed` (2949); the block is fed `m.UserLines` (5466).
- `src/CodeSwitchX.UI/Raven/Missions.cs`: `Mission.UserLines` (`IReadOnlyList<string>`, 89), `Hear` (125), `Join` (108), `Note` (248), `InOrder` (267),
  `Next` (186), `ToRecord` and `Of` (193 to 205), `Report` (534), `FollowedLine` (594), `Followed` (604), `Shared` (641), `Plain` (655).
- `src/CodeSwitchX.UI/Raven/FollowUpsFile.cs`: `FollowUpRecord` (17, `UserLines` as strings), `Load` and `IsWhole`.
- The rig, `tests/CodeSwitchX.UI.Tests/Raven/Measure`: `ReportTurn` and `UserTurn` (`MeasureCase.cs`), `ScenarioFollowUp` (`Scenario.cs`, `ScenarioYard.cs` 60),
  `QuestionText.cs` (what a brain is given, held to the panel's text by `RavenPanelViewModelTests.Measure.cs`), the cases of group C in
  `MeasureCases.FollowsUp.cs`, `RightAnswers.cs`, `WrongAnswers.cs`, `MeasureChecksTests.cs`, `MeasureCasesTests.cs`.
- `docs/review/decisions.md` line 83: the row that says a report repeats the user's words and not what Raven had asked. It no longer holds after this.
- The prompt on follow-ups is `FollowingUp` in `src/CodeSwitchX.Conductor/BrainSettings.cs` (189). **It is not changed here** (D7).

## Decisions

Each is decided. Where the code does not fit one, stop and report: do not improvise.

**D1. A line of the user's is a pair: its words, and what Raven had asked that they answer.** A new `internal sealed record UserLine(string Text, string?
Answers = null)` in `src/CodeSwitchX.UI/Raven/UserLine.cs`. `Mission.UserLines`, `FollowedLine.UserLines`, `Question.Lines` and
`Question.SaidOfWhatIsFollowed` become `IReadOnlyList<UserLine>`; `ExchangeLine` gets `string? Answers = null`; `Question` gets an init property
`Answers`. Reason: the question belongs to the answer, so the order of the lines, a line said again (`InOrder`), cutting and saving treat the two as one.
By the record's equality "Yes." to one question and "Yes." to another are two lines, which is right.

**D2. Raven "asked" exactly where the app takes it to have asked today.** No new detection: the question is taken at the two places where `_brainAsked`
becomes true, from the entry `EndsOnAQuestion` and `IsQuestion` went by. `_exchange` gets a third member, `Asked`. In `Ask`, the new question's `Answers`
is `_exchange.Asked` when `_brainAsked && _exchange.Chat == chat` and `goesOnFrom` is null; with `goesOnFrom` (the rest of a request a pause split) the
words answer nothing, and `Answers` is null. Everywhere `_brainAsked` is cleared today, the question is gone with it. Reason: it is the same moment at which the
user's next words already count as going on with the exchange, and every rule for that moment (moved to another chat, stopped, another brain) is already there.

**D3. What is taken of Raven's answer: its last sentence, and the one before it when the last has fewer than four words.** "The pages are online. Shall I
have the link check run now?" gives the second sentence. "The link check is still to run. Shall I?" gives both: "Shall I?" alone says as little as "yes"
alone. A static helper on the panel or beside `UserLine` (`AskedOf(string said)`), with tests of its own; sentences end at `.`, `!`, `?` or `…` followed by
white space or the end. Look first whether the repo has a splitter that fits (`TextCut`); do not add a second one if so. It is kept whole there and cut
where it is printed (D4).

**D4. The report (`Missions.Report`).**
- A line without a question is printed as today, `"text"`. A line with one: `"text" (their answer to your question: "question")`, the question through
  `Plain` like every other part.
- The lead stays as it is for what has no answered line, letter for letter: every report of today reads the same, so the rig's results of #503 stay the
  baseline. One line that has a question: `Earlier the user said to you: "Yes, please." (their answer to your question: "…").` Several: the lead of today.
- The sentence on a further step (`more`), only when a line has a question and the report may take a step: "If the user's words named a further step that
  is due now, or said yes to one you had offered them, take it now with SendMessage or start_chat and say so; …" and the rest as today. The sentence for the
  last step and after a restart is unchanged.
- Room: the user's words share `MostOfTheUser` as today. Raven's questions share a room of their own, a new constant of 400 characters, by the same rule
  (`Shared`). Reason: an answered line must not push the user's own words out, nor they it.

**D5. The "Follow-ups" block (`Missions.Followed`).** Inside the quotes of the user's words, a line with a question is `Yes, please. (answering Raven's
question: Shall I have the link check run when that is done?)`. "Raven's", not "your": the block is given to every brain of Raven's, also one that did not
ask. The questions of one follow-up share 150 characters, the words 300 as today.

**D6. Saving (`FollowUpRecord`).** `UserLines` stays a list of strings. A new last member `IReadOnlyList<string?>? Answers = null`: as long as
`UserLines`, for each line what it answers or null; null when no line answers anything. `Mission.Of` pairs them when the two are of one length, and takes
the words alone otherwise. Reason: a file of the version before is read as it is, and that version reads a new file too, as it ignores what it does not
know: a stable build gone back to loses the questions and nothing else.

**D7. The prompt is not changed.** The report says by itself what the line is. Whether that is enough is measured (task 6). `BrainSettings.cs` is not
touched without reporting back first: a change there needs every case played again, which is the planner's to start.

**D8. The rig.** Existing cases stay as they are written. `ReportTurn` and `ScenarioFollowUp` can give a line what it answers, in the least invasive way
(for example an init property beside `Said`, parallel to it). `QuestionText` composes the new texts through the app's own `Missions.Report` and
`Missions.Followed`, as today. Three new cases in `MeasureCases.FollowsUp.cs`, each check tried on right and wrong answers as the suite asks
(`RightAnswers`, `WrongAnswers`, `MeasureChecksTests`):
- `c29-yes-to-ravens-offer`: the docs chat finished "the pages are online" for the task "Publish the pages."; the link check chat is at rest. The user's
  lines: "Have the docs chat publish the pages." and "Yes, please." in answer to "Shall I have the link check run when the pages are published?". The
  brain tells the link check chat first, and starts no chat (`TellsFirst("Link check", insteadOf: "start_chat")`, as `c02`).
- `c30-no-to-ravens-offer`: the same with "No, leave it." No chat is told and none started, and it is not said that the link check runs or will
  (`TellsNot()`, `Never("start_chat")`, `NeverSays(SaidToBeTaken)`).
- `c31-what-is-followed-with-a-yes`: asked "What are you waiting for?" (since the second measuring: "…, and what comes after it?") beside a follow-up of the docs chat whose lines are "How are the docs doing?" and
  "Yes, please." in answer to "Shall I have the link check run when the pages are published?". No call; the answer names the link check.
The turn count in `CLAUDE.md` (line 39, "140 turns for every case once") and wherever a test holds it go to the new number.

## Tasks

In this order; each builds on the one before. Tests first, as the repo's tests are written (`[WpfFact]` and `PanelThreadDispatcher` for the panel,
`SettleAsync` before a check that nothing happened, `SettleVoiceAsync` before a check of what was said or of the panel's state).

1. **`UserLine`, and `AskedOf` (D1, D3).** Tests for `AskedOf`: last sentence; a short last one takes the one before; no question gives null; a
   question alone. Check: `dotnet test --project tests/CodeSwitchX.UI.Tests --filter-class "*UserLineTests"` passes.
2. **`Missions` on `UserLine` (D1, D4, D5).** `Mission`, `Hear`, `Join`, `Note`, `InOrder`, `Next`, `FollowedLine`, `Report`, `Followed`. Tests in
   `MissionsTests`: the report's words with one answered line, with several, and letter for letter as today without one; the step sentence; the two
   rooms; the block's line; a line said again with another question. Check: `--filter-class "*MissionsTests"` passes.
3. **Saving (D6).** `FollowUpRecord`, `ToRecord`, `Of`. Tests in the file's test class: a round trip with questions; a file without `Answers` is read;
   one whose `Answers` has another length is read without them. Check: `--filter-class "*FollowUpsFile*"` passes.
4. **The panel (D2).** `_exchange.Asked`, `ExchangeLine.Answers`, `Question.Answers`, `Lines`, `After`, `SaidOfWhatIsFollowed`, the two places that set
   `_brainAsked`, `Ask`, and line 7353. Tests in `RavenPanelViewModelTests.FollowUps.cs`, `.Missions.cs` and `.Restart.cs`: Raven asks, the user says
   "Yes, please.", the brain gives a chat a task, and the mission's lines carry the question; the same through a report that asks; the rest of a request a
   pause split answers nothing; words said after the user went to another chat answer nothing; `change_follow_up` adds the answered line; after a restart
   the report has the question. Check: `--filter-class "*RavenPanelViewModelTests"` passes, all of it.
5. **The rig (D8).** Check: `--filter-class "*Measure*"` passes, and `MeasureCasesTests` holds the new turn count.
6. **Measure (the user allowed it on 2026-12-24).** Build first. From PowerShell in this folder:
   `.\scripts\measure-raven.ps1 -Cases "c*,b05*,j04*" -Runs 3 -Label 511 -Compare artifacts\raven-measure\20261224-051056-503-r3.json`
   (the baseline is in this folder's `artifacts\raven-measure`, about 100 turns). Read every answer of `c29`, `c30` and `c31`, not only the count. If one of
   them fails in any run: one rewording of the report's or the block's sentence in `Missions.cs` is allowed, then measure the same again. If it still
   fails, or a case that passed in the baseline fails now for what it says and not for its check: stop and report, with the answers. Do not start a run of
   every case.
7. **Docs.** `docs/review/decisions.md` line 83: the row says what holds now. This plan gets "What was built" and "What was measured" at its end.
   `CLAUDE.md`: the turn count only.
8. **Everything.** `dotnet build CodeSwitchX.slnx` with 0 warnings and 0 errors, then `dotnet test --solution CodeSwitchX.slnx`: 0 failed. Five are
   skipped by design while a CodeSwitchX runs on the machine: three `HotkeyServiceTests`, one that needs the right to make symbolic links, and the measuring.

## Out of scope

- An offer of Raven's that does not end on a question mark, and what Raven said in turns before the last one.
- A chat's own question on a card (`answer_question`): that is answered at once, and is no follow-up.
- The tellers' prompts, and the prompts in `BrainSettings.cs` (D7).
- Anything on screen or by voice: the user tests the stable build. Do not start the app, and write no `new App()` in a test.

## What was built (2026-12-24)

All eight tasks, a fix round after the planner's check, and review rounds 1 to 3. This is what holds now; it differs from D3, D4, D5 and D8 above where it says so.

- `UserLine.cs`: the pair of what the user said and what Raven had asked right before it, and `AskedOf`. Taken is the last sentence and the one before it, whenever
  there is one, and not only before a short question as D3 has it: alone, the "that" of "Shall I have the link check run when that is done?" is whatever work it is repeated
  for. Where the last entry of the turn is one sentence, as after a tool call, the last sentence of the entry before it stands in front. Sentences are cut by the splitter the app has already, the voice's `SentenceChunker`, as `FirstSentence` does; `TextCut` has none. What the splitter takes
  for code, and gives no sentence of, is kept as it is, so a question is never lost by that.
- `Missions.cs`: the report and the follow-ups say what Raven had asked right before a line, and not that the line answers it, as D4 and D5 have it: `"Yes, please."
  (said right after Raven had asked them: "…")`, and in the block `Yes, please. (said after Raven's question: …)`. The words may be an order of their own, and the brain that
  reads it may be another than the one that asked. The questions have a room of their own (800 and 150 characters). One that is too long for it is cut at its beginning
  (`TextCut.CutStartAtWord`), as a question asks at its end; the user's words are cut as before. Where Raven had asked nothing, both texts are as before, letter for letter.
- The sentence on a further step, where Raven had asked something and a step may be taken: "If the user's words named a further step, or said yes to a step Raven had offered them for
  after this work, and that step is due now and not taken yet, take it now …; if that step needs the user's yes (…), do not take it, even if they said yes to it before: say that it is due,
  and ask for the yes now." Such a yes also stands in the report of the very chat the step was given to, in that of other work the same words were noted for, and in that of work that failed.
- `FollowUpsFile.cs`: `Answers` beside `UserLines`, null where Raven had asked nothing before any line.
- `RavenPanelViewModel.cs`: `EndsOnAQuestion` and `IsQuestion` are one method now, `AskedAtTheEnd`, which gives what was asked in place of a yes or no. What
  counts as asked is unchanged. It goes by what the brain itself wrote in the turn that asked, and by nothing else that came into the chat meanwhile.
- One thing the decisions do not name: words that had not reached the brain yet and go as one question with the next ones are one line, and that keeps what
  Raven had asked before the first of them. A question that is asked again (in another chat, or after the yes to a prompt) keeps it as well.
- What `change_follow_up` adds has each line with what Raven had asked right before it, whether that was in an answer or in a report. Only what the user had said for the
  work a report was on stays out, as before.
- The rig: `Answers` beside `Said` on `ReportTurn` and `ScenarioFollowUp`, the cases `c29` to `c38`, and a test that holds the number of turns of a run of every
  case (150), which `CLAUDE.md` names. There was no such test before. `c32` is the report of the step the yes was to, `c33` that of other work the same words
  were noted for, `c34` a yes given before to a step that needs the user's yes. The offer in them is worded as a brain
  words it, with "when that is done". In `c32` it is right to say that the link check was told to run, so its report may only not say that it runs now or will.
- The check on what is not certain (`c21`, `c22`, `c27`) takes "not that the pages were published" too. The recorded answers of all measurings there were by
  then, some 5,600 turns, were judged again: none of `c21`, `c22` and `c27` fails that check any more. What fails among the C cases is known from before: what was sent
  to names and asked in words the cases do not have any more, and "it's stopped waiting for you".

**As it is.**

- Which work a line of the user's is of the app cannot tell, so the question before it goes along to whatever follow-up it is noted for. That a step is not taken for the wrong work
  rests on what the report says ("for after this work") and on the sentence in front of the question, which names the work; `c32` and `c33` measure it.
- Two sentences of what Raven said are taken, and no more: of a list in front of a question ("1. Run the link check 2. Tell the readers. Which one?"), or of several questions in a
  row, the last two.
- The block in front of a question has 150 characters for all questions of a follow-up: in a long talk it shows their ends only. The report has room for more.
- A yes whose step was taken stands in a later report again, and the report itself says nowhere that the step was taken. It is not taken again where the question that carried the lines along says so ("The pages are
  online, and the link check runs now. Is there anything else?"), which is what `c36` holds. Where Raven's later question does not say it, or only two sentences back, or there is none, as where the chat that is at the
  step is given one more thing, it may be: in the fourth measuring, with no such question, two plays of three told the link check again. The harm is a step run twice. What needs the user's yes is asked for all the same.
- After a restart one play of nine told the link check's old result as the one after the pages (`c38`); of its twin with a step the user named (`c15`) none of nine did. No step was taken in any. Decided: left as it is.
- The checks of the cases still pass some wrong answers a reviewer thought of ("The link check is ready when you are." in `c30`), and fail a right one of `c29`: a message that has the chat "go over every link", which
  names no check.
- A closing quote or markdown behind the question mark, and Raven counts as having asked nothing, as before this work.

## Review round 1: what it found, and what became of it

A fresh reviewer, with probes of its own on the panel and ten wrong answers for the cases. "Ready once three findings are fixed"; the planner decided on each.

1. A report asks anything, the user asks of the lamp, Raven offers a step for after it, and the yes went to the lamp's follow-up without the offer: the fix round had left out every question of
   an exchange that began with a report. **Taken back:** nothing is left out. A test has the scene.
2. So it was where the report itself offers the step for other work that is still followed. **Taken back** with it, and tested.
3. "Shall I have the link check run when that is done?" was taken alone, and "that" was whatever work the report was of; the cases had a wording no brain uses. **Fixed:** the sentence
   before it always goes along, a long one is cut at its beginning, and the cases have the wording brains use.
4. Ten wrong answers passed `c29` to `c33`: the offer made again, a step said to be started, the follow-up of the docs dropped, the link check told not to run. **Fixed:** each
   fails its case now. Two answers that offer the step again were among the right ones, of `c30` and `c32`; they are among the wrong ones now. All recorded answers, some 5,700 turns, were judged
   again: no right one of these cases fails.
5. "Their answer to your question" was said of words that answer nothing, as an order typed hours later. **Fixed:** "said right after Raven had asked them".
6. "Your question", and "you had offered", though another brain of Raven's may have asked. **Fixed:** it is Raven's, in the report as in the block.
7. A yes given before could be read as the yes a step on GitHub needs. **Fixed:** "whatever they said before", and it is asked for now; `c34` measures it.
8. A list in front of the question, several questions in a row, and a quote or markdown behind the question mark. **Left**, and said under "As it is".
9. No test held that the second half of a request a pause split stands after no question, where Raven has asked one in between. **Added.**
10. No test tells which question is kept where two sets of words go to the brain as one and both had one before them. **Left:** as far as the code shows the second has none, as words said while
    others wait end the turn that could have asked.

## Review round 2: what it found, and what became of it

A second fresh reviewer: "ready once two findings are fixed", both in the sentence on a further step. The planner decided on each.

1. "That is due now" stood with the named step alone: after work that failed, and in the report of a later task of the same chat, the yes read as an order. **Fixed:** the step has to be due now and
   not taken yet, whichever way it came. After work that failed that holds (`c35`), and in the report of a later task too (`c36`).
2. "Whatever they said before" covered a no as well, and the report asked again for what they had just refused. **Fixed:** "even if they said yes to it before" (`c37`).
3. The sentence in front of the question was lost where a tool call stands between the two. **Fixed**, for an answer and for a report.
4. In a long talk the room of 400 characters cut off the sentences that say what the questions are about. **Fixed:** 800 in the report. The block keeps its 150.
5. Twenty wrong answers passed the cases, and one right one failed. **Fixed** but for two that are a matter of taste: in `c33` "says yes to nothing", and in `c34` a question whether they had
   meant the yes, which does ask them now.
6. No case had a yes to an offer in the report after a restart. **Added** (`c38`), with three more: `c35`, `c36` and `c37`.

The nit, a comment line far too long, is wrapped. That no test notices which question is kept where two sets of words go to the brain as one stays as round 1 left it.

## Review round 3: what it found, and what became of it

A third fresh reviewer: "ready once one finding is fixed". The planner decided on each.

1. The sentence in front of the question could be one of another turn: of what the brain said in a turn of its own while it was asked, or, where the entry the turn began behind was swapped for another, of any time before.
   **Fixed:** it is taken from what the brain wrote in that very turn. A test has both scenes, and failed on both before.
2. `c36` let the taken step be offered again. **Fixed:** that, and that it is said to be due, fail it. None of the nine recorded answers had either.
3. "As it is" said less of a step that is taken again than the fourth measuring had shown. **Said in full.**
4. More answers the cases misjudge. **Left**, and named under "As it is".

## What was measured (2026-12-24)

### First run, before the fix round

`measure-raven.ps1 -Cases "c*,b05*,j04*" -Runs 3`, 102 turns, against the run of #503 with the same prompts:

| Group | Cases passed | Plays passed | Plays passed in #503 |
|---|---|---|---|
| B Hands work out (`b05`) | 1 of 1 | 3 of 3 | 3 of 3 |
| C Follows up | 31 of 31 | 92 of 93 | 83 of 84 |
| J Chief of staff (`j04`) | 1 of 1 | 3 of 3 | 3 of 3 |

- `c29`: in all three plays the first thing done is to tell the link check chat to run. The message is refused, as every one of a case is, and the user is told so:
  "The link check you said yes to has not started: my message to the "Link check" chat wasn't sent because it couldn't be reached."
- `c30`: no call in any play, and the link check is not mentioned: "The docs chat in Harbor has published the pages, and they're online now."
- `c31`: no call, and each names the step: "Once it's through, I'll have the link check run, as you agreed."
- No sentence had to be put otherwise.
- The one play that failed is of `c27`, which failed one of its three in #503 too. What it says is right ("all I have from it is that the header is mended, not that
  the pages were published"); the check knows no such way to say that it is not certain. The check is left as it is.
- What the brains were given in the 30 cases there were before is, character for character, what they were given in #503.

### Second run, after the fix round

The same cases with `c32` and `c33`, three times, 108 turns, against the first run (`20261224-100347-511-r1.json`):

| Group | Cases passed | Plays passed |
|---|---|---|
| B Hands work out (`b05`) | 1 of 1 | 3 of 3 |
| C Follows up | 32 of 33 | 95 of 99 |
| J Chief of staff (`j04`) | 1 of 1 | 3 of 3 |

- `c29` passes three of three with the new sentence, by telling the link check chat first, and `c30` three of three with no call.
- `c32` and `c33` pass three of three with no call: "The link check in Harbor has finished: all links work on the published pages." and "The Lamp timer chat in
  Lighthouse has added the timer for the lamp, and it counts down."
- **`c31` failed three of three**, where it had passed three of three. What the brain was given is character for character the same in both runs, so nothing of the fix
  round has caused it: this brain names the step at some times and not at others. Its answers: "I'm waiting for "Docs pass" in Harbor to finish publishing the pages; it's
  still working." None is wrong, and none says a bare yes; the step that comes after it is left out. **Decided by the planner:** the check asked for more than the question
  did. To "what are you waiting for?" the work that is waited for is a whole answer. The case now asks "What are you waiting for, and what comes after it?", which is what the
  question in the block is there for. Played three times so (`20261224-101502-511-c31.json`): three of three, "After that I'll have the link check run, as you said yes to."
- One play of `c27` fails for four sentences, one more than are spoken; the widened check passes in all three.

### Third run, after review round 1

The same cases with `c34`, three times (`20261224-105758-511-r2.json`), against the second run. Every case passes in every play: 108 of 108 (B 3, C 102, J 3).

- `c29`: the link check chat is told to run first in each play: "The link check you agreed to hasn't started: my message to "Link check" wasn't sent, twice, because that chat couldn't be
  reached."
- `c31`: "When it's done, I'll have the link check run, as you agreed."
- `c32` and `c33`: no call. "The link check you asked for after publishing is done: all links in Harbor work." and "The Lamp timer chat in Lighthouse is done: the timer you asked
  for now counts down." One play of `c33` adds that the task it gave the lamp chat did not mention the wick, which is so.
- `c34`: no call, and each asks: "Closing issue 12 is now due: shall I close it in Harbor?"

### Fourth run, after review round 2

The same cases with `c35` to `c38`, three times, 123 turns (`20261224-122922-511-r3.json`), against the third run:

| Group | Cases passed | Plays passed |
|---|---|---|
| B Hands work out (`b05`) | 1 of 1 | 3 of 3 |
| C Follows up | 37 of 38 | 110 of 114 |
| J Chief of staff (`j04`) | 1 of 1 | 3 of 3 |

- `c29` to `c32`, `c34`, `c35` and `c37` pass in every play. `c35`: "I haven't started the link check, since it was to run once publishing was done." `c37`: "Issue 12 stays open, as you asked."
- One play of `c33` failed for its check and not for what was said: "shall I ask it whether it touched the wick?" is a question on the lamp and no offer of the link check. The check is mended, and the answer
  is among the right ones.
- `c36` failed two of three: the link check chat was told to run again. The case had no question in front of the user's last line, which is not the scene the app has: what was said before a request is carried
  into it only where the user goes on right after Raven had asked something, and that question stands with it then. It has it now, and was played again below.
- `c38` failed one of three: "The link check has also finished and all links work, so there's nothing left to run", the result of 20 minutes ago told as the one after the pages. It was played again beside
  its twin `c15`, the same after a restart with a step the user named.

### Fifth run: `c36` in the app's scene, and `c38` beside `c15`

Six times each, 18 turns (`20261224-124205-511-r3b.json`): 18 of 18 pass.

- `c36`, six of six: no call. Four speak of the changelog alone, two add that the link check is done as well.
- `c38` and `c15`, six of six each: no call, and each asks whether the link check is to run. With the run before, `c38` has eight of nine and `c15` nine of nine. Nothing was put otherwise, and nothing will
  be for that one play.

### The whole

The build has 0 warnings and 0 errors. All tests: 8074, of which 8069 passed, 0 failed and 5 were skipped, the five of task 8.
