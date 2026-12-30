# Raven reads back before it sends (#535) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Raven says what it will send and to which work, and the app sends exactly that on the user's yes.

**Architecture:** `tell_chat` no longer sends: it puts orders on a card (`OrderCards`, UI thread). When the turn is over the app reads the card back, finds the yes
or no in the user's next words itself, as it does for a permission prompt, and delivers the orders through `IOrderDelivery` (`RavenActions`). What a chat in a VS Code
tab is to get goes back to the brain with the exact words, in a turn that counts as the user's. Steps ordered in advance are kept with the follow-up (`Missions`).

**Tech Stack:** .NET 10, WPF, CommunityToolkit.Mvvm, ModelContextProtocol (ASP.NET Core), xUnit v3, Shouldly.

**Spec:** `docs/superpowers/specs/2026-12-29-raven-real-talk-design.md`, "Sending something to a chat".

## Global Constraints

- Branch `feature/raven-reads-back`, cut from #534. One PR, base `main`, once #534 is merged.
- A message of up to **40 words** is read whole; of a longer one the teller says what it comes to, and the card has all of it.
- The spoken yes counts for **30 seconds** after the read-back was heard to its end (`ChatAsks.ProposalLifetime`). The card stays open after that.
- Up to **three steps** in all (`Missions.MostSteps`), the first message included.
- Setting `raven.askBeforeSending`, "Ask before sending", Settings > Raven, **on** by default. Turning it off by voice needs a yes the app asks for; turning it on does not.
- What is sent is word for word what the card says. A chat's words never confirm anything: only the app finds the yes.
- `RavenPanelViewModel.cs` and some of its tests are CRLF: keep each file's line endings.

## Decisions

1. **Every message goes through `tell_chat`, also to a chat in a VS Code tab.** The spec leaves those to an instruction. One tool and one card is one rule for the brain,
   and the user gets the same read-back everywhere; it costs one more turn of the brain before such a message is out. `SendMessage` is called only when the app says so.
2. **The card is read back when the turn is over,** not at the call: a brain often calls the tool once per order, and all orders of a turn belong on one card. Words of the
   brain after the first order are not shown, as after a proposed allow.
3. **A new proposal in the turn that answers a card takes that card's place.** Any other words leave it open.
4. **"No" alone is found by the app** (`SpokenNo`) and closes the card with "Not sent.". "No, the other one" goes to the brain.
5. **One yes at a time:** with an allow standing, the orders' card is read once the allow is confirmed; otherwise it stays open unread.
6. **A step for another chat** ("then tell the link check") is not kept: only steps for the same chat are; Raven proposes the other when the time comes.
7. **Cards are not kept over a restart.** Nothing was sent, and the talk that led to them is gone from the panel too.
8. **What changes something on GitHub needs the yes in the short form too.** The app knows it by `IssueChats.IsJob` and by the order's own `needs_yes`.

## Files

| File | What |
|---|---|
| `src/CodeSwitchX.Core/Sessions/SpokenYes.cs`, `SpokenNo.cs` (new) | the yes to a send; the no |
| `src/CodeSwitchX.Ingest/Mcp/RavenOrders.cs` (new) | `ChatOrder` (tool input) and `RavenOrder` (resolved) |
| `src/CodeSwitchX.Ingest/Mcp/YardActionTools.Orders.cs` (new) | `tell_chat`, `send_card`, `look_up_issue`; `YardActionTools` becomes partial |
| `src/CodeSwitchX.UI/Raven/OrderCard.cs`, `OrderCards.cs`, `OrderWords.cs` (new) | the card, which one stands and since when, what is said |
| `src/CodeSwitchX.UI/Raven/RavenPanelViewModel.Orders.cs` (new) | proposing, reading back, yes, no, click, sending |
| `src/CodeSwitchX.UI/Raven/RavenActions.cs` | `IOrderDelivery` |
| `src/CodeSwitchX.UI/Raven/Missions.cs`, `FollowUpsFile.cs` | steps ordered in advance |
| `src/CodeSwitchX.UI/Settings/*` | the setting |
| `src/CodeSwitchX.UI/Raven/RavenPanelView.xaml` | the card |
| `src/CodeSwitchX.Conductor/BrainSettings.cs`, `tests/.../Raven/Measure/*` | the prompt and its measuring |

## Review Focus

1. The user talks while the card is read out: the read-back stops, and a later "yes" to something else must not send it.
2. The chat was closed, or answered its question elsewhere, between the read-back and the yes: the user hears that it was not sent.
3. Two orders of which one fails: the user hears which one did not go out, and the other is followed.
4. A step ordered in advance, and the app is restarted, the chat fails, or the user types into the chat meanwhile: it is not sent, and the user is told.
5. A yes said while muted, in Open mic, or typed: counts as it does for an allow.

---

### Task 1: The yes to a send, and the no

**Files:** Modify `SpokenYes.cs`; create `SpokenNo.cs`; tests beside `SpokenYesTests`.

**Interfaces — Produces:** `SpokenYes.IsYesToSend(string)`; `SpokenNo.IsNo(string)`.

- [ ] Tests: `IsYesToSend` is true for "yes", "yes, send it", "send it", "send them both", "go ahead and send it", "ja, schick es ab", "okay"; false for "send it to the other one", "yes?", "don't send it", "send it after the build". `IsYes("send it")` stays false.
- [ ] Tests: `IsNo` is true for "no", "No.", "nope", "no, don't", "don't send it", "cancel that", "never mind", "forget it", "nein", "nein, nicht schicken", "no thanks"; false for "no, the other one", "no problem, send it", "not now?", "no, tell it to wait".
- [ ] RED, implement, GREEN, commit.

### Task 2: The card, and which one waits for a yes

**Files:** Create `OrderCard.cs`, `OrderCards.cs`, `OrderWords.cs`, `RavenOrders.cs`; tests `OrderCardsTests.cs`, `OrderWordsTests.cs`.

**Interfaces — Produces:**

```csharp
// CodeSwitchX.Ingest.Mcp
public abstract record RavenOrder(bool NeedsYes);
public sealed record MessageOrder(YardChat Chat, string Message, IReadOnlyList<string> Then, bool NeedsYes = false) : RavenOrder(NeedsYes);
public sealed record NewChatOrder(YardWorkspace Workspace, YardFolder? Folder, string? Model, string? Effort, string Message, IReadOnlyList<string> Then, bool NeedsYes = false) : RavenOrder(NeedsYes);
public sealed record AnswerOrder(YardChat Chat, string AskId, string Asks, IReadOnlyList<string> Answers) : RavenOrder(false);
public sealed record StopAskingOrder() : RavenOrder(true);

// CodeSwitchX.UI.Raven, UI thread only
public sealed partial class OrderCard : ObservableObject { int Number; IReadOnlyList<OrderLine> Lines; bool IsOpen; bool AwaitsYes; string? Outcome; DateTimeOffset At; }
internal sealed class OrderCards(TimeProvider time, IUiDispatcher ui) {
    IReadOnlyList<OrderCard> Open; OrderCard? Standing;
    OrderCard Add(IReadOnlyList<RavenOrder> orders);
    void Ask(OrderCard card);                       // stands from now on, not heard yet
    bool MarkHeard(OrderCard card, DateTimeOffset at);
    OrderCard? For(DateTimeOffset said);            // heard, open, said within 30 s of it; also just after it lapsed
    void Release(OrderCard card);                   // stands no more, stays open
    void Close(OrderCard card, string outcome);
    event Action<OrderCard, bool heard>? Lapsed; }
internal static class OrderWords {
    static string ReadBack(IReadOnlyList<RavenOrder> orders, IReadOnlyList<string?> summedUp);
    static bool IsLong(string message);             // over 40 words
    static string TellerQuestion(string message);
    static string Sent(IReadOnlyList<Delivery> of); }
```

- [ ] Tests, words: one message: `In Harbor, Docs pass: "Publish the pages." Shall I send it?`; two: `Two things to send. In Harbor, Docs pass: "Publish the pages." And in Atlas, the lamp: "Try again." Shall I send both?`; with a step: `… And when that is done: "Run the tests." …`; a new chat: `A new chat in Atlas, with this task: "…". Shall I start it?`; an answer: `In Harbor, Docs pass asks which database. I answer: "Postgres". Shall I send it?`; 41 words with a sum-up: `In Harbor, Docs pass, in short: it is to … The card has all of it. Shall I send it?`; 41 words with none: the first 40 words and `and so on; the card has all of it`; turning the setting off: `From now on I send at once and say so, without asking you first. Shall I?`
- [ ] Tests, cards: heard and yes in time → `For` gives it; said before heard → null; 31 s later → null and it lapsed; said at 29 s, asked for at 32 s → given; a card that is closed never is; a second `Ask` releases the first, which stays open; numbers go up and are not used twice.
- [ ] RED, implement, GREEN, commit.

### Task 3: The tools

**Files:** `YardActionTools.Orders.cs`, `YardActionTools.cs`, `YardActions.cs` (the interface), `ToolActs.cs`; tests `YardActionToolsTests.Orders.cs`, `AskedOnlyTests`, `FakeActions`.

**Interfaces — Produces:** on `IYardActions`: `Task<string> PlaceOrdersAsync(IReadOnlyList<RavenOrder> orders, string? askedIn, CancellationToken ct)`,
`Task<string> SendCardAsync(int? card, bool drop, string? askedIn, CancellationToken ct)`. `TellChatAsync` leaves the interface.
Tool input: `ChatOrder(string message, string? chat, string? project, string[]? then, string? folder, string? model, string? effort, bool needs_yes)`.

- [ ] Tests: an order names a chat or a project, never both nor neither; an unknown chat, a chat that neither runs here nor has a send name, a blank message, more than two `then` → an error that says nothing was put on a card, and **no** order of the call is; a project's order resolves folder as `start_chat` does; an order is passed on trimmed and word for word.
- [ ] Tests: `answer_question` with an option's label answers at once; with own words it places an `AnswerOrder`.
- [ ] Tests: `look_up_issue(project, number)` gives the issue chat at rest of that project (`YardChat.ForIssues`), else a new chat, `Run gh issue view 12 here and tell me in two sentences what it is about.`; with `words` `Run gh issue list --state all --search "…" here and name what you find.`, quotes and line breaks taken out of the words; both or neither is an error. It is sent at once: `PlaceOrdersAsync` gets it as `IsLookUp`.
- [ ] Tests: in a report's turn `tell_chat` may be called and `start_chat` may not.
- [ ] RED, implement, GREEN, commit.

### Task 4: Reading back, yes, no, and sending

**Files:** `RavenPanelViewModel.Orders.cs`, `RavenPanelViewModel.cs`, `RavenActions.cs`, `ShellViewModel.cs`; tests `RavenPanelViewModelTests.Orders.cs`, `RavenActionsTests.Orders.cs`.

**Interfaces — Produces:** `IOrderDelivery.DeliverAsync(RavenOrder order, bool asked, CancellationToken ct) → Task<Delivery>`;
`record Delivery(RavenOrder Order, YardChat? Chat, string? Failure, string? SendTo)` (`SendTo` set: the brain is to send it).

- [ ] Tests: two `tell_chat` calls in one turn make one card, read once, after the turn; the brain's words after the first are not shown; a yes sends both, word for word, and both are followed with the user's lines; "Done: …" is said; the yes goes to no brain.
- [ ] Tests: "no" closes the card with "Not sent." and asks no brain; other words leave it open and go to the brain; a proposal in that turn closes the old card with "Replaced by the next one."; one without leaves it open.
- [ ] Tests: Send and Don't by click, also after the 30 seconds; the read-back stops with a click.
- [ ] Tests: an order that fails is said by name, with the reason; the other one is followed; the brain is told both.
- [ ] Tests: a message for a VS Code tab goes to the brain with the exact text and send name after the yes; the call of `SendMessage` is followed with the first question's lines.
- [ ] Tests: the user talks over the read-back → not heard, a later yes sends nothing; muted → only written, and a typed yes counts; an allow and orders in one turn → the allow is asked first, the card read after its yes.
- [ ] Tests: open cards stand in front of the next question with their number, whom they are for and what they say; `send_card` reads one again and asks anew, or drops it.
- [ ] RED, implement, GREEN, commit.

### Task 5: Steps ordered in advance

**Files:** `Missions.cs`, `FollowUpsFile.cs`, `RavenPanelViewModel.cs` (`TellMissionAsync`); tests `MissionsTests`, `RavenPanelViewModelTests.Missions.cs`.

**Interfaces — Produces:** `Mission.Then` (`IReadOnlyList<string>`), `FollowUpRecord.Then`; `Missions.Report(..., StepTaken? step)` with `StepTaken(string Message, string? NotSentAs)`.

- [ ] Tests: the turn finished, asks nothing → the next step is sent by the app before the report, the report says so, and the chat is followed for the step after it; failed, asked something, unseen, restored after a restart, or the user has begun another turn in it → not sent, and the report names the step and why.
- [ ] Test: a step for a chat in VS Code is given to the brain in the report, with the exact words.
- [ ] RED, implement, GREEN, commit.

### Task 6: The short form

**Files:** `SettingKeys.cs`, `SettingsViewModel.cs`, `SettingsView.xaml`, `AppSettings.cs`, `ShellViewModel.cs`; tests of each.

- [ ] Tests: off, a user's order is sent at the call and the brain is told what became of it, so it can say it; an order with `NeedsYes`, a GitHub job, and any order in a report's turn still go on a card.
- [ ] Tests: `set_setting "ask before sending" off` puts a `StopAskingOrder` on a card and changes nothing until the yes; `on` is set at once.
- [ ] RED, implement, GREEN, commit.

### Task 7: The card on screen

- [ ] `SendEntry` template beside `PermissionEntry`: a line per order (whom, message whole, steps), "Say yes to send it, or click.", Send, Don't, and the outcome. Accessible names on both buttons.
- [ ] Offscreen render of an open, a waiting and a closed card, looked at; commit.

### Task 8: The prompt, and measuring it

- [ ] `HandingOut`, `FollowingUp`, `Cards`, `Issues`, `Rules` say the new way; the limit in `BrainPromptTests` is not raised: what goes out is longer than what comes in.
- [ ] In the rig a `tell_chat` call counts as what it orders: `start_chat` for a project, a message to each send name; cases about GitHub writes expect the card at once; new group N, six cases: two orders one card, a step in advance, a correction makes a new card, a look-up without a card, no double asking, a step that depends on the outcome is not made up.
- [ ] `docs/review/decisions.md`: decisions 1–8. Commit.

### Task 9: Proof

- [ ] The whole suite; review rounds; on screen: "Go with that, and tell the other one to retry."
