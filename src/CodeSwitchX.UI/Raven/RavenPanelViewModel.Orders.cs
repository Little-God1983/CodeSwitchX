using CodeSwitchX.Conductor;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CommunityToolkit.Mvvm.Input;
using LittleGod.Speech.Speaking;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>Sends an order to where it belongs (<see cref="RavenActions"/>); the panel says when.</summary>
public interface IOrderDelivery
{
    /// <summary>
    /// Sends a message, or starts the new chat and gives it its task. What a chat in a VS Code tab is to get comes back with its send name: only Claude Code can write there.
    /// </summary>
    /// <exception cref="YardActionException">It could not be sent; its message says why, for the user.</exception>
    Task<Delivery> DeliverAsync(RavenOrder order, CancellationToken ct);
}

/// <summary>
/// Raven reads back what it is about to send (#535): the orders its brain places in a turn go on one card, which is read to the user once the turn is over. The app finds the yes or the
/// no in their next words itself, as for an allow, so that no model and nothing a chat wrote can have anything sent, and sends what the card says.
/// </summary>
public sealed partial class RavenPanelViewModel
{
    /// <summary>
    /// What the brain is told of orders that wait for the yes. It has nothing more to say then: after the app's read-back, a brain steered by a chat's words could ask "Say yes." to something
    /// else.
    /// </summary>
    internal const string OnACardReply = "On a card, and not sent: the app reads it to the user once you are done, asks for the yes itself and sends it then, word for word. Nothing you say from "
        + "now on in this turn reaches the user, so say nothing. Never say that it was sent before you are told so.";

    /// <summary>What the brain is told of what went out at once.</summary>
    internal const string UnderWayReply = "What comes of it is told once its turn has ended: say in one short sentence that it is under way.";

    /// <summary>For how long the sending is waited for before the user hears that it is on its way: a chat at rest is started for its message, which takes some seconds.</summary>
    private static readonly TimeSpan SilentWhileSending = TimeSpan.FromSeconds(1.5);

    private readonly IOrderDelivery? _delivery;
    private readonly OrderCards _orders;

    /// <summary>What is being sent. UI thread.</summary>
    private readonly List<RavenOrder> _underWay = [];

    /// <summary>The turn of the brain's that runs now; null between two (UI thread).</summary>
    private BrainTurn? _turn;

    /// <summary>The card that is being read out, and whether it was heard to its end: a mute settles it as heard, as its text is on the card.</summary>
    private (OrderCard Card, Task<bool> Played)? _cardReading;

    /// <summary>The card whose reading the user cut short by speaking, and when: the words that come of it answer it.</summary>
    private (OrderCard Card, DateTimeOffset At)? _cutShort;

    /// <summary>The card to read once the allow that stands is confirmed: one yes at a time.</summary>
    private OrderCard? _readAfterAllow;

    /// <summary>What a turn of the brain's has placed so far.</summary>
    private sealed record BrainTurn(Question? Question, Missions.Mission? Report, CancellationToken Floor)
    {
        /// <summary>The brain has begun it: a call that comes before that is of the turn before, which was cut off and is not over yet.</summary>
        public bool HasBegun { get; set; }

        public List<RavenOrder> Placed { get; } = [];

        /// <summary>What it placed is on a card, whether that was read to the user or not.</summary>
        public bool IsOnACard { get; set; }

        /// <summary>What the user ordered and that went out at once, as they are asked for no yes.</summary>
        public List<RavenOrder> Sent { get; } = [];

        /// <summary>The cards that are to be read to the user again.</summary>
        public List<OrderCard> Again { get; } = [];

        /// <summary>Its brain has nothing more to say: a card is read when it is over.</summary>
        public bool AsksForYes => Placed.Count > 0 || Again.Count > 0;

        public OrderSource Source => Question is { } asked ? new(asked.Lines, asked.Aloud, asked.Mutes) : new(Report!.UserLines, Report.Aloud, Mutes: null);
    }

    /// <summary>Orders of the brain's that runs now (tell_chat, look_up_issue, answer_question). Returns what it is told. UI thread.</summary>
    /// <param name="askedIn">Raven's key (<see cref="YardMcp.RavenChat"/>); null for a caller that is not Raven.</param>
    public async Task<string> PlaceOrdersAsync(string? askedIn, IReadOnlyList<RavenOrder> orders)
    {
        var turn = TurnOf(askedIn, " Nothing was put on a card.");
        orders = [.. orders.Select(WithWhatItIsAbout)];
        var taken = TakeOffered(orders, turn.Question);
        List<RavenOrder> now = [.. orders.Where(o => ReferenceEquals(o, taken) || GoesAtOnce(o, turn))];
        turn.Placed.AddRange(orders.Except(now, ReferenceEqualityComparer.Instance).Cast<RavenOrder>());
        if (now.Count == 0)
        {
            return OnACardReply;
        }

        turn.Sent.AddRange(now.Where(o => o is not (MessageOrder { IsLookUp: true } or NewChatOrder { IsLookUp: true })));
        var source = turn.Source;
        var sent = await DeliverAsync(now, source);
        if (turn.Floor.IsCancellationRequested || turn.Question is { Ended: true })
        {
            TellSentTooLate([.. sent.Where(d => d.SendTo is null)]);
        }

        var byBrain = sent.Where(d => d.SendTo is not null).ToList();
        if (byBrain.Count > 0 && turn.Question is { } question)
        {
            NoteSteps(question, byBrain);
            if (question.Ended)
            {
                TellNotSent(question.ToSend.TakeLast(byBrain.Count)); // the user went on as it was looked where to send it
            }
        }

        return (byBrain.Count == sent.Count ? "" : OrderWords.Sent([.. sent.Where(d => d.SendTo is null)]) + " ") + (byBrain.Count > 0 ? ToBeSentByBrain(byBrain) + " " : "")
            + UnderWayReply
            + (turn.Placed.Count > 0 ? " The rest is " + char.ToLowerInvariant(OnACardReply[0]) + OnACardReply[1..] : "");
    }

    /// <summary>The user went on while it was being sent: the brain's call was cut off, and what it returns nobody reads any more.</summary>
    private void TellSentTooLate(List<Delivery> byApp)
    {
        if (byApp.Count == 0)
        {
            return;
        }

        Tell($"what you were having sent as the user went on: {OrderWords.Sent(byApp).TrimEnd('.')}");
        foreach (var delivery in byApp.Where(d => d.Failure is not null))
        {
            AddEntry(RavenLogKind.Warning, OrderWords.Sent([delivery]));
        }
    }

    /// <summary>
    /// The order with what its chat's work is about, as the ledger has it: Raven names it so (#534). Not where another chat of the project has the same: which of them gets it is what the user is
    /// to hear.
    /// </summary>
    private RavenOrder WithWhatItIsAbout(RavenOrder order) => order switch
    {
        MessageOrder m => m with { About = AboutOf(m.Chat) },
        AnswerOrder a => a with { About = AboutOf(a.Chat) },
        CloseChatOrder c => c with { About = AboutOf(c.Chat) },
        _ => order,
    };

    private string? AboutOf(YardChat chat) => _ledger?.Of(chat.Id)?.Subject is { } subject
        && !_ledger.Entries.Any(e => e.SessionId != chat.Id && e.WorkspaceId == chat.WorkspaceId && string.Equals(e.Subject, subject, StringComparison.OrdinalIgnoreCase)) ? subject : null;

    /// <summary>Has an open card read again, or takes it away (send_card). Returns what the brain is told. UI thread.</summary>
    /// <param name="number">Null for the only one there is; an offer to close a chat counts only beside no other, or where the user's words went on from it (#539).</param>
    public Task<string> SendCardAsync(string? askedIn, int? number, bool drop)
    {
        try
        {
            var turn = TurnOf(askedIn, "");
            var open = _orders.Open;
            var meant = turn.Question?.AnswersCard is { IsOffer: true, IsOpen: true } || open.All(c => c.IsOffer) ? open : [.. open.Where(c => !c.IsOffer)];
            var card = number is { } n ? open.FirstOrDefault(c => c.Number == n) : meant.Count == 1 ? meant[0] : null;
            if (card is null)
            {
                var numbers = string.Join(", ", open.Select(c => c.Number));
                throw new YardActionException(open.Count == 0 ? "There is no open card."
                    : number is null ? $"Several cards are open: {numbers}. Say which." : $"There is no open card {number}. Open now: {numbers}.");
            }

            if (drop)
            {
                _orders.Close(card, card.IsOffer ? KeptOpen : NotSent);
                ScheduleNews();
                return Task.FromResult($"Card {card.Number} is gone, and {(card.IsOffer ? "the chat stays open" : "nothing of it was sent")}.");
            }

            if (!turn.Again.Contains(card))
            {
                turn.Again.Add(card);
            }

            return Task.FromResult(OnACardReply);
        }
        catch (YardActionException ex)
        {
            return Task.FromException<string>(ex);
        }
    }

    private const string NotSent = "Not sent.";
    private const string KeptOpen = "Kept open.";

    private BrainTurn TurnOf(string? askedIn, string nothing) => askedIn != YardMcp.RavenChat ? throw new YardActionException("Only Raven has something sent." + nothing)
        : _turn is { Floor.IsCancellationRequested: false, HasBegun: true } turn ? turn : throw new YardActionException("The user has gone on meanwhile." + nothing);

    /// <summary>
    /// Nothing is asked first of what changes nothing. With <see cref="AskBeforeSending"/> off, nor of what the user ordered themselves: not what changes something on GitHub, nor what a report
    /// led to.
    /// </summary>
    private bool GoesAtOnce(RavenOrder order, BrainTurn turn) => order is MessageOrder { IsLookUp: true } or NewChatOrder { IsLookUp: true }
        || (!AskBeforeSending && turn.Question is not null && !order.NeedsYes && !ThenOf(order).Prepend(MessageOf(order)).Any(IssueChats.IsJob));

    /// <summary>The question of Raven's that was heard to its end last, when, and the lock count then (<see cref="_locks"/>). UI thread.</summary>
    private (string Asked, DateTimeOffset At, int Locks)? _heardAsking;

    /// <summary>
    /// From when Raven's question was heard to its end, or was there to be read while muted, a yes may take what it offers (#552), as with a card. Only while nothing else was said since: a chat's
    /// answer read out after it may end on a question of its own.
    /// </summary>
    /// <remarks>
    /// Hushed, it was not heard, however late: the voice takes one for heard whose last sentence had begun, and the last sentence of an offer is the message itself. It speaks before the turn is
    /// over, so that may have been before this is called.
    /// </remarks>
    private async Task QuestionHeardAsync(ISpokenReply spoken, string asks)
    {
        var locks = _locks;
        if (IsMuted && spoken.IsSilent)
        {
            Heard(); // Raven only writes: it is there to be read, as a card is
            return;
        }

        if (await spoken.HeardWholeAsync().ConfigureAwait(false))
        {
            await OnUiAsync(() =>
            {
                if (!spoken.IsStopped)
                {
                    Heard();
                }
            }).ConfigureAwait(false);
        }

        void Heard()
        {
            // Behind the lock nobody was there (#538).
            if (!_isLocked && locks == _locks && ReferenceEquals(_lastReply, spoken) && _brainAsked && ReferenceEquals(_exchange.Asked, asks))
            {
                _heardAsking = (asks, _time.GetUtcNow(), locks);
            }
        }
    }

    /// <summary>The words are a plain yes to the question Raven has just asked, by the rules of a card: said within 30 seconds of having heard it, and not behind a lock (#552).</summary>
    private bool TakesOffer(string text, DateTimeOffset ended) => _heardAsking is { } heard && ReferenceEquals(heard.Asked, _exchange.Asked) && !_isLocked && heard.Locks == _locks
        && ended >= heard.At && ended - heard.At <= ChatAsks.ProposalLifetime && SpokenYes.IsYesToSend(text)
        && !IsForSeveral(text); // "yes, all of them", where one was offered, is more than what was

    /// <summary>
    /// What the brain is told of a yes to an offer to tell a chat something: worded anew, the message would be read back once more. It names no chat, as the brain has to come to the same one by
    /// itself. "" where the app cannot tell the message or the chat.
    /// </summary>
    private string TakenOffer(Question question, IReadOnlyList<YardChat>? chats)
    {
        if (question.Takes is not { } asked || chats is null || SpokenOffer.In(asked, chats, AboutOf) is not { } offer)
        {
            return "";
        }

        question.Taken = offer;
        return $"[That is a plain yes to what you have just offered. Is it to be sent, call tell_chat for the chat you meant, with exactly these words as the message: \"{Unframed(offer.Message)}\" "
            + "It then goes out at once; in other words it is read to the user, and they are asked again.]\n";
    }

    /// <summary>The order that is just what the user has said yes to in Raven's own offer; null for none. What the offer said nothing of, as a step for afterwards, is read back.</summary>
    private static RavenOrder? TakeOffered(IReadOnlyList<RavenOrder> orders, Question? question)
    {
        if (question?.Taken is not { } taken
            || orders.OfType<MessageOrder>().FirstOrDefault(m => m.Chat.Id == taken.Chat.Id && m.Then.Count == 0 && taken.Says(m.Message)) is not { } order)
        {
            return null;
        }

        question.Taken = null;
        return order;
    }

    /// <summary>Raven reads out what it is about to send and waits for the yes; off, what the user ordered goes out at once. The setting's (UI thread).</summary>
    public bool AskBeforeSending { get; set; } = true;

    /// <summary>The user said yes to not being asked any more (<see cref="AskToStopAsking"/>).</summary>
    public event Action? StopsAsking;

    /// <summary>
    /// Raven's brain wants <see cref="AskBeforeSending"/> off, as the user said: that takes a lock away, so the app asks for a yes itself. Returns what the brain is told. UI thread.
    /// </summary>
    /// <exception cref="YardActionException">No turn of the brain's runs.</exception>
    public string AskToStopAsking()
    {
        TurnOf(YardMcp.RavenChat, " Nothing was changed.").Placed.Add(new StopAskingOrder());
        return "Not changed yet. " + OnACardReply;
    }

    /// <summary>
    /// The brain's turn is over, and what it placed is put on a card and read to the user. A card its question had answered with other words than a yes goes: this one is instead of it.
    /// Never faults. UI thread.
    /// </summary>
    private async Task AskToSendAsync(BrainTurn turn, CancellationToken floor)
    {
        try
        {
            var open = turn.Again.FindAll(c => c.IsOpen);
            if (turn.Placed.Count == 0 && open.Count < 2)
            {
                if (open is [var again])
                {
                    if (!Log.Any(e => ReferenceEquals(e.Order, again)))
                    {
                        AppendCard(again); // the log had let it go: the user clicks on what they see
                    }

                    await ReadOnceItMayAsync(again);
                }

                return;
            }

            var source = turn.Source;
            foreach (var also in Enumerable.Reverse(open))
            {
                // "Yes, and the lamp too": one yes is for all of it. What the brain has placed anew all the same is there once.
                turn.Placed.InsertRange(0, also.Orders.Where(o => !turn.Placed.Exists(p => IsSame(o, p))));
                source = source with { Lines = [.. also.Source.Lines.Except(source.Lines), .. source.Lines] };
                _orders.Close(also, Replaced);
            }

            var card = _orders.Add(turn.Placed, source);
            AppendCard(card);
            turn.IsOnACard = true;
            await ReadOnceItMayAsync(card);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Raven could not read back what it is to send; its card waits for a click");
        }

        // One yes at a time: an allow that stands has the next one, and the card is read behind it.
        async Task ReadOnceItMayAsync(OrderCard card)
        {
            if (_asks?.Proposed is not null)
            {
                _readAfterAllow = card;
                return;
            }

            await ReadCardAsync(card, turn.Source.Aloud, floor);
        }
    }

    private const string Replaced = "Replaced by the next one.";

    /// <summary>
    /// The card the turn's question had answered goes, where the brain has put something else on a card: that is instead of it. So it is of what went out at once to a chat that is on it; what went
    /// to another chat has nothing to do with it, and it would go without a word. An offer to close a chat goes only for what is for that chat too: the user has asked for something else, and not
    /// instead. Not one that is to be read again.
    /// </summary>
    private void ReplaceAnswered(BrainTurn turn)
    {
        if (turn.Question?.AnswersCard is { IsOpen: true } before && !turn.Again.Contains(before)
            && (before.IsOffer ? turn.Placed.Concat(turn.Sent).Any(IsForOneOnIt) : turn.Placed.Count > 0 || turn.Sent.Exists(IsForOneOnIt)))
        {
            _orders.Close(before, Replaced);
        }

        bool IsForOneOnIt(RavenOrder order) => turn.Question!.AnswersCard!.Orders.Any(o => IsForTheSame(order, o));
    }

    private static bool IsForTheSame(RavenOrder one, RavenOrder other) => (one, other) switch
    {
        (NewChatOrder a, NewChatOrder b) => a.Workspace.Id == b.Workspace.Id,
        _ => ChatIdOf(one) is { } id && id == ChatIdOf(other),
    };

    private static string? ChatIdOf(RavenOrder order) => order switch { MessageOrder m => m.Chat.Id, AnswerOrder a => a.Chat.Id, CloseChatOrder c => c.Chat.Id, _ => null };

    private static bool IsSame(RavenOrder one, RavenOrder other) => (one, other) switch
    {
        (MessageOrder a, MessageOrder b) => a.Chat.Id == b.Chat.Id && a.Message == b.Message,
        (NewChatOrder a, NewChatOrder b) => a.Workspace.Id == b.Workspace.Id && a.Message == b.Message,
        (AnswerOrder a, AnswerOrder b) => a.AskId == b.AskId,
        (CloseChatOrder a, CloseChatOrder b) => a.Chat.Id == b.Chat.Id,
        (StopAskingOrder, StopAskingOrder) => true,
        _ => false,
    };

    private void AppendCard(OrderCard card) =>
        Append(new RavenLogEntry(RavenLogKind.Send, OrderWords.ReadBack(card.Orders, [.. card.Orders.Select(_ => (string?)null)]), _time.GetUtcNow()) { Order = card }, ProjectOf(card));

    /// <summary>The project all of its orders are for; the Yard for several, or none.</summary>
    private RavenChat ProjectOf(OrderCard card) => card.Orders.Select(o => o switch
    {
        MessageOrder m => m.Chat.WorkspaceId,
        AnswerOrder a => a.Chat.WorkspaceId,
        CloseChatOrder c => c.Chat.WorkspaceId,
        NewChatOrder n => n.Workspace.Id,
        _ => (Guid?)null,
    }).Distinct().ToList() is [{ } one] ? ChatOf(one) : YardChat;

    /// <summary>Reads the card to the user, and waits for their yes from when they have heard it.</summary>
    /// <param name="aloud">What it answers was said aloud: muted, it is read all the same (#242).</param>
    private async Task ReadCardAsync(OrderCard card, bool aloud, CancellationToken floor)
    {
        var said = _floor.Token;
        var summedUp = new List<string?>();
        foreach (var order in card.Orders)
        {
            var message = order switch { MessageOrder m => m.Message, NewChatOrder n => n.Message, _ => "" };
            summedUp.Add(!_isLocked && MaySpeak(aloud) && TtsReady && OrderWords.IsLong(message) ? await SummedUpAsync(message, floor) : null);
        }

        if (floor.IsCancellationRequested || !card.IsOpen)
        {
            return;
        }

        var line = OrderWords.ReadBack(card.Orders, summedUp);
        _orders.Ask(card);
        // Their next words go on from it: "no, the other one" says nothing by itself.
        (_brainAsked, _questionStands) = (true, null); // the card holds the floor itself
        _exchange = ([.. card.Source.Lines.Select(l => new ExchangeLine(l.Text, Answers: l.Answers))], line);
        if (!_isLocked && (!MaySpeak(aloud) || !TtsReady)) // locked, the card is not read either (#538)
        {
            _cardReading = null;
            HeardCard(card); // Raven only writes: the card is what the user reads
            return;
        }

        var sounded = false;
        var spoken = BeginReply(new ReplyOptions { Silent = _openSpeech, Whole = true, EvenMuted = aloud, OnFirstAudio = _ => Volatile.Write(ref sounded, true) });
        if (card.IsOffer)
        {
            (_newsProject, _newsReply) = (ProjectOf(card), spoken); // its project muted, it stops
        }

        _cardReading = _openSpeech || _isLocked ? null : (card, spoken.Played);
        spoken.Add(line);
        spoken.Complete();
        _followUpWaits.Add(CardHeardAsync(card, spoken.Played, () => Volatile.Read(ref sounded), said));
    }

    private void HeardCard(OrderCard card)
    {
        NoteOffered(card);
        if (_orders.MarkHeard(card))
        {
            _followUpFrom = _time.GetUtcNow(); // a bare yes may answer it (#217)
        }

        if (card.IsOffer && _untold.Count > 0)
        {
            GiveWay(card); // a chat asked something while it was read (#539)
        }

        UpdateState();
    }

    /// <summary>One not heard to its end asked for a yes that cannot answer it: it waits for a click, and the user is told. Not where they went on with other words: those let it go.</summary>
    /// <param name="floor">Cancelled once the user talks over it.</param>
    private async Task CardHeardAsync(OrderCard card, Task<bool> played, Func<bool> hasSounded, CancellationToken floor)
    {
        var heard = await played.ConfigureAwait(false);
        await OnUiAsync(() =>
        {
            if (heard && !_isLocked)
            {
                HeardCard(card);
                return;
            }

            if (hasSounded())
            {
                NoteOffered(card);
            }
            else if (TakeOfferBack(card, floor.IsCancellationRequested))
            {
                return;
            }

            if (ReferenceEquals(_orders.Standing, card) && !_orders.IsHeard)
            {
                LetGo(card);
                AddEntry(RavenLogKind.Note, card.IsOffer ? "That was not read out to its end, so a yes cannot close it. Click if it is to be closed."
                    : "That was not read out to its end, so a yes cannot send it. Ask for it again, or click.", ProjectOf(card));
            }
        }).ConfigureAwait(false);
    }

    /// <summary>No yes is for the card any more; it stays open.</summary>
    private void LetGo(OrderCard card)
    {
        _orders.Release(card);
        ScheduleNews(); // what was held while it stood
        UpdateState();
    }

    /// <summary>What a long message comes to, in the teller's words; null when it gives none. Never faults.</summary>
    private Task<string?> SummedUpAsync(string message, CancellationToken floor) => _teller is null ? Task.FromResult<string?>(null)
        : TellerSaysAsync(OrderWords.TellerQuestion(message), "a message that is to be sent", OrderWords.FromTeller, floor);

    /// <summary>
    /// The user's words answer the card that was read to them: a yes sends it, a no takes it away, and neither goes to a brain. Any other let it go, and are the brain's to understand. Judged by
    /// when they were said, as for an allow.
    /// </summary>
    /// <returns>The card they answer with other words than a yes or a no; null for none.</returns>
    private OrderCard? AnswerCard(string text, DateTimeOffset ended, bool aloud, out bool settled)
    {
        settled = false;
        var spokenInto = _cutShort is { } before && ended - before.At <= ChatAsks.ProposalLifetime && before.Card.IsOpen ? before.Card : null;
        _cutShort = null;
        if (_orders.For(ended) is not { } card)
        {
            var cut = _orders.Standing ?? spokenInto; // said into the read-back: they take the floor from it
            if (cut is not null)
            {
                LetGo(cut);
            }

            return cut;
        }

        if (IsYesTo(card, text) && !(card.Orders.Count == 1 && _orders.Open.Count(c => c.IsOffer == card.IsOffer) > 1 && IsForSeveral(text)))
        {
            settled = true;
            TakeFloorForApp(ended);
            _ = SendAsync(card, text, ended, aloud, bySaying: true);
        }
        else if (IsNoTo(card, text))
        {
            settled = true;
            TakeFloorForApp(ended);
            Drop(card);
            SayOfCard(card.IsOffer ? "Fine, it stays open." : NotSent, card, aloud);
        }
        else
        {
            LetGo(card);
        }

        return settled ? null : card;
    }

    private static bool IsYesTo(OrderCard card, string text) => card.IsOffer ? SpokenYes.IsYesToClose(text) : SpokenYes.IsYesToSend(text);

    private static bool IsNoTo(OrderCard card, string text) => card.IsOffer ? SpokenNo.IsNoToClose(text) : SpokenNo.IsNo(text);

    /// <summary>"Send both", with another card open beside the one that was read: which they mean is the brain's to find out, and it has them read together.</summary>
    private static bool IsForSeveral(string text) =>
        text.Split([' ', '.', ',', '!', '?'], StringSplitOptions.RemoveEmptyEntries).Any(w => w.ToLowerInvariant() is "both" or "all" or "them" or "everything" or "beide" or "beides" or "alle" or "alles");

    /// <summary>A word on its own that answers the card the user has heard: a short no, or "send it".</summary>
    private bool AnswersCardInShort(string text, DateTimeOffset ended) => _orders.For(ended) is { } card && (IsYesTo(card, text) || IsNoTo(card, text));

    /// <summary>What the brain is told in front of words that answer a card with neither yes nor no.</summary>
    internal static string GoesOnFrom(OrderCard card) => card.IsOffer
        ? $"[You had offered on card {card.Number}: {ForBrain(card)} What the user says now is no plain yes: nothing was closed. Do they want it closed after all: send_card. Do they want it kept: "
        + "send_card with drop. Is it about something else, leave the card be, and say nothing of it.]\n"
        : $"[You had put on card {card.Number}: {ForBrain(card)} The user was read it, and what they say now is no plain yes: nothing was sent. Do they change what is to be sent, call tell_chat anew "
        + "with all that is still to go out: that takes the card's place. Do they call it off: send_card with drop. Otherwise the card stays open.]\n";

    /// <summary>The cards that wait, for the brain; "" for none.</summary>
    private string OpenCardsForBrain() => OpenCards(_orders.Open);

    internal static string OpenCards(IReadOnlyCollection<OrderCard> open) => open.Count == 0 ? ""
        : $"[Cards not sent yet, each waiting for the user's yes: {string.Join(" ", open.Select(c => $"card {c.Number}, {ForBrain(c)}"))}]\n";

    /// <summary>What is being sent right now, which takes seconds: the brain may be asked meanwhile, and would order it once more. "" for nothing.</summary>
    private string UnderWayForBrain() => _underWay.Count == 0 ? "" : $"[Being sent by the app right now, so do not have it sent again: {ForBrain(_underWay)}]\n";

    private static string ForBrain(OrderCard card) => ForBrain(card.Orders);

    /// <summary>"to Docs pass in Harbor: "Publish the pages."", in one line and with no square bracket, which only the app's blocks have.</summary>
    private static string ForBrain(IEnumerable<RavenOrder> orders) => string.Join(" ", orders.Select(o => o switch
    {
        MessageOrder m => $"to {Briefing.TitleOf(m.Chat)} in {m.Chat.Workspace}: \"{m.Message}\"",
        NewChatOrder n => $"a new chat in {n.Workspace.Name}: \"{n.Message}\"",
        AnswerOrder a => $"the answer to {Briefing.TitleOf(a.Chat)} in {a.Chat.Workspace}: \"{string.Join("; ", a.Answers)}\"",
        CloseChatOrder c => $"closing {Briefing.TitleOf(c.Chat)} in {c.Chat.Workspace}, as all it worked on is merged.",
        _ => "to send at once from now on, without asking first",
    }).Select(line => TextCut.OneLine(line).Replace('[', '(').Replace(']', ')')));

    /// <summary>The user takes the floor with words that go to no brain. A question that had not gone to it yet is asked again rather than lost.</summary>
    private void TakeFloorForApp(DateTimeOffset ended)
    {
        if (Unsent() is [.., var waiting])
        {
            // Their own turns end at once; their words go again, with the news of this.
            waiting.Merged = true;
            AskBrain(waiting.Text, ended, waiting.Aloud, waiting.Earlier, asked: waiting.Entries.FirstOrDefault(), openMic: waiting.OpenMic, before: waiting.Before,
                answers: waiting.Answers, answersCard: waiting.AnswersCard).ToSend.AddRange(waiting.ToSend);
        }
        else
        {
            TakeFloor();
        }
    }

    [RelayCommand]
    private void SendOrders(OrderCard? card)
    {
        if (card is { IsOpen: true })
        {
            HushCard(card);
            _ = SendAsync(card, "Yes, send it.", _time.GetUtcNow(), aloud: false, bySaying: false);
        }
    }

    [RelayCommand]
    private void DropOrders(OrderCard? card)
    {
        if (card is { IsOpen: true })
        {
            HushCard(card);
            Drop(card);
        }
    }

    /// <summary>It is not read on once it was clicked.</summary>
    private void HushCard(OrderCard card)
    {
        if (ReferenceEquals(_cardReading?.Card, card) && _cardReading is { Played.IsCompleted: false })
        {
            HushVoice();
        }
    }

    private void Drop(OrderCard card)
    {
        _orders.Close(card, card.IsOffer ? KeptOpen : NotSent);
        NoteOffered(card);
        Tell($"the user said no to card {card.Number} ({Whom(card)}): nothing was {(card.IsOffer ? "closed" : "sent")}");
        ScheduleNews();
        UpdateState();
    }

    private static string Whom(OrderCard card) => string.Join("; ", card.Orders.Select(OrderWords.Whom));

    /// <summary>Sends what the card says, and says what became of it. What a chat in a VS Code tab is to get, the brain sends, in a turn that is the user's. Never faults. UI thread.</summary>
    /// <param name="yes">The words that said yes.</param>
    /// <param name="bySaying">The user said or typed the yes; false for a click, which is answered on the card alone.</param>
    private async Task SendAsync(OrderCard card, string yes, DateTimeOffset ended, bool aloud, bool bySaying)
    {
        try
        {
            _orders.Close(card, card.IsOffer ? "Closing…" : "Sending…");
            UpdateState();
            var sending = DeliverAsync(card.Orders, card.Source);
            if (bySaying && await Task.WhenAny(sending, Task.Delay(SilentWhileSending, _time)) != sending)
            {
                SayOfCard(card.IsOffer ? "I am closing it." : "I am sending it.", card, aloud);
            }

            var sent = await sending;
            var byBrain = sent.Where(d => d.SendTo is not null).ToList();
            List<Delivery> byApp = [.. sent.Where(d => d.SendTo is null)];
            var said = byApp.Count == 0 ? "" : OrderWords.Sent(byApp);
            card.Outcome = said.StartsWith("Done. ", StringComparison.Ordinal) && byApp.TrueForAll(d => d.Failure is null) ? byApp.Count == 1 ? byApp[0].Order switch { StopAskingOrder => "Done.", CloseChatOrder => "Closed.", _ => "Sent." } : said["Done. ".Length..]
                : said.Length > 0 ? said : "Sent by Raven.";
            Tell($"the user said yes to card {card.Number} ({Whom(card)}): {(said.Length > 0 ? said : "you were given it to send").TrimEnd('.')}");
            if (byBrain.Count > 0)
            {
                var question = new Question(yes, HandsOver(byBrain, byApp, said))
                {
                    Aloud = aloud, Mutes = card.Source.Mutes ?? _mutes, Before = [.. card.Source.Lines.Select(l => new ExchangeLine(l.Text, Answers: l.Answers))], Answers = card.Asks,
                };
                NoteSteps(question, byBrain);
                Enqueue(question, ended, _floor.Token); // behind what is being asked by now, and not instead of it
                return;
            }

            if (bySaying)
            {
                SayOfCard(said, card, aloud);
            }
            else if (byApp.Exists(d => d.Failure is not null))
            {
                AddEntry(RavenLogKind.Warning, said, ProjectOf(card));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "What became of the orders on a card could not be told");
        }
        finally
        {
            ScheduleNews();
            UpdateState();
        }
    }

    private void SayOfCard(string line, OrderCard card, bool aloud)
    {
        var spoken = BeginReply(new ReplyOptions { Silent = _openSpeech || _capturing, EvenMuted = aloud }); // the user may be at their next words
        AddSaid(line, ProjectOf(card), spoken);
        spoken.Add(line);
        spoken.Complete();
    }

    /// <summary>What the brain is told in front of the user's yes, where it is to send some of it.</summary>
    internal static string HandsOver(IReadOnlyList<Delivery> byBrain, IReadOnlyList<Delivery> byApp, string said) =>
        "[The user has said yes to what the app read to them. Still to be sent, by you, now: " + ToBeSentByBrain(byBrain)
            + (byApp.All(d => d.Order is StopAskingOrder) ? "" : byApp.All(d => d.Failure is null)
                ? $" Sent by the app: {string.Join("; ", byApp.Where(d => d.Order is not StopAskingOrder).Select(d => OrderWords.Whom(d.Order)))}." : $" Of the rest the app says: {said}")
            + " Then say in one short sentence that it is sent."
            + (byApp.Any(d => d.Order is StopAskingOrder) ? " The app asks for no yes any more, as they wanted: say as well that you send at once from now on." : "") + "]\n";

    /// <summary>"to "docs-1a" with SendMessage, letter for letter …": what the brain is asked to send.</summary>
    private static string ToBeSentByBrain(IReadOnlyList<Delivery> of) => string.Join(" And ", of.Select(d =>
        $"to \"{d.SendTo}\" with SendMessage, letter for letter and with nothing added: <<{MessageOf(d.Order)}>>."));

    private static string MessageOf(RavenOrder order) => order switch { MessageOrder m => m.Message, NewChatOrder n => n.Message, _ => "" };

    /// <summary>What a turn of the brain's is to send for the app, to a chat in a VS Code tab.</summary>
    /// <param name="Whom">"In Harbor, Docs pass".</param>
    /// <param name="Then">What that chat is to do after it (<see cref="Missions.Mission.Then"/>).</param>
    /// <param name="Chat">The chat, as it was when the user said yes; null when it was not to be found then.</param>
    private sealed record Owed(string SendTo, string Whom, string Message, IReadOnlyList<string> Then, YardChat? Chat)
    {
        public bool WentOut { get; set; }

        /// <summary>The brain has called for it: a second call to that chat is for the next one.</summary>
        public bool IsCalled { get; set; }
    }

    /// <summary>Which of them a call of the brain's sends: two may go to one chat, it may not have kept to the letter, and one that was refused is called for again.</summary>
    private static Owed? OwedBy(IReadOnlyList<Owed> toSend, Addressee to, string? message)
    {
        List<Owed> open = [.. toSend.Where(o => !o.WentOut && (o.SendTo == to.Whole || o.SendTo == to.Name)).OrderByDescending(o => o.SendTo == to.Whole).ThenBy(o => o.IsCalled)];
        return open.Find(o => message is not null && TextCut.OneLine(o.Message) == TextCut.OneLine(message)) ?? open.FirstOrDefault();
    }

    /// <summary>The user said yes to it, and the brain's turn is over without its having gone out: they would wait for nothing.</summary>
    private void TellNotSent(IEnumerable<Owed> toSend)
    {
        foreach (var owed in toSend.Where(o => !o.WentOut))
        {
            var line = $"{owed.Whom} did not get \"{TextCut.CutAtWord(TextCut.OneLine(owed.Message), LongestInANote)}\"";
            AddEntry(RavenLogKind.Warning, $"{line}: Raven was to send it, and did not. Ask for it again.");
            Tell(char.ToLowerInvariant(line[0]) + line[1..] + ": you were to send it, and did not");
        }
    }

    /// <summary>
    /// What the user had ordered for after a turn was not sent, and no report tells them so: the user talked before a word of it came, its brain failed, or the chat is gone. They read it, and the
    /// brain knows of it.
    /// </summary>
    private void TellStepNotSent(Missions.Mission mission, IReadOnlyList<YardChat>? chats)
    {
        var steps = mission.Taken is { } taken ? [taken.Message, .. taken.Then] : mission.Then;
        var why = mission.Taken is null ? "it is not on the Yard any more" : mission.Taken.NotSentAs ?? mission.Taken.Failure; // null for one that went out, or was the brain's to send
        if (steps.Count > 0 && why is not null)
        {
            var line = $"{WorkNames.In(mission.Workspace, TitleNow(mission, chats))} did not get \"{TextCut.CutAtWord(TextCut.OneLine(steps[0]), LongestInANote)}\"{(steps.Count > 1 ? ", nor what was to come after it" : "")}: "
                + why.TrimEnd('.');
            AddEntry(RavenLogKind.Warning, $"{line}. Ask for it again if it is still to go out.", ChatOf(mission.WorkspaceId));
            Tell(char.ToLowerInvariant(line[0]) + line[1..]);
        }
    }

    private const int LongestInANote = 80;

    /// <summary>
    /// The chat's turn has ended, and what the user had ordered for after it goes out now, unless that turn did not end as they had in mind (<see cref="Missions.WhyNotSent"/>). What became of
    /// that is in the report. Never faults.
    /// </summary>
    private async Task TakeStepAsync(Missions.Mission mission, ChatLedgerEntry ended, YardChat? chat, bool begunSince)
    {
        var why = Missions.WhyNotSent(mission, ended, begunSince) ?? (chat is null ? "it is not on the Yard now" : null);
        var steps = _missions.TakeSteps(mission);
        IReadOnlyList<string> then = [.. steps.Skip(1)];
        if (why is not null)
        {
            mission.Taken = new Missions.StepTaken(steps[0], then, NotSentAs: why);
            return;
        }

        var sent = await DeliverAsync(new MessageOrder(chat!, steps[0], then), new OrderSource(mission.UserLines, mission.Aloud, Mutes: null), after: mission);
        mission.Taken = new Missions.StepTaken(steps[0], then, Failure: sent.Failure, SendTo: sent.SendTo);
        _logger.LogInformation("The step the user had ordered for after it: {What}", sent.Failure ?? (sent.SendTo is null ? "sent" : "Raven's to send"));
    }

    private static IReadOnlyList<string> ThenOf(RavenOrder order) => order switch { MessageOrder m => m.Then, NewChatOrder n => n.Then, _ => [] };

    /// <summary>What a chat the brain writes to is to do after that: noted with the follow-up, once its message goes out.</summary>
    private static void NoteSteps(Question question, IEnumerable<Delivery> of)
    {
        foreach (var delivery in of)
        {
            question.ToSend.Add(new Owed(delivery.SendTo!, WorkNames.Of(delivery.Chat!), MessageOf(delivery.Order), ThenOf(delivery.Order), delivery.Chat));
        }
    }

    /// <summary>
    /// Sends the orders: those to one chat one after the other, those to several side by side, as starting one takes seconds. What went out is followed up on, with the lines the user said for
    /// it. Never faults. UI thread.
    /// </summary>
    private async Task<IReadOnlyList<Delivery>> DeliverAsync(IReadOnlyList<RavenOrder> orders, OrderSource source)
    {
        var sent = new Delivery[orders.Count];
        await Task.WhenAll(orders.Select((order, i) => (order, i)).GroupBy(o => o.order is AnswerOrder ? $"{o.i}" : ChatIdOf(o.order) ?? $"{o.i}").Select(async group =>
        {
            foreach (var (order, i) in group)
            {
                sent[i] = await DeliverAsync(order, source);
            }
        }));
        return sent;
    }

    /// <param name="after">The mission it was ordered for after; null for what the user has just said yes to.</param>
    private async Task<Delivery> DeliverAsync(RavenOrder order, OrderSource source, Missions.Mission? after = null)
    {
        _underWay.Add(order);
        try
        {
            return await SendOneAsync(order, source, after);
        }
        finally
        {
            _underWay.Remove(order);
        }
    }

    private async Task<Delivery> SendOneAsync(RavenOrder order, OrderSource source, Missions.Mission? after)
    {
        try
        {
            switch (order)
            {
                case AnswerOrder answer:
                    return new Delivery(order, answer.Chat, _asks?.Answer(answer.AskId, answer.Answers) == true ? null : "It no longer waits for that.");
                case StopAskingOrder:
                    StopsAsking?.Invoke();
                    return new Delivery(order, null);
                case CloseChatOrder close:
                    return await CloseDoneAsync(close);
            }

            // From before it goes out: a chat may be through with it before the sending is back.
            var at = _time.GetUtcNow();
            var working = false;
            if (order is MessageOrder message)
            {
                var chat = await ChatNowAsync(message.Chat); // it may have another send name by now, or none
                working = chat.NeedsYou || chat.State is SessionState.Working or SessionState.Waiting;
                order = message with { Chat = chat };
            }

            var delivery = _delivery is null ? new Delivery(order, null, "Nothing can be sent from here.") : await _delivery.DeliverAsync(order, CancellationToken.None);
            if (delivery is { Failure: null, SendTo: null, Chat: { } reached })
            {
                FollowSent(order, reached, source, at, working, after);
            }

            return delivery;
        }
        catch (YardActionException ex)
        {
            return new Delivery(order, null, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Something Raven was to send could not be sent");
            return new Delivery(order, null, "It could not be sent.");
        }
    }

    /// <summary>The chat as the Yard shows it now; as it was given when it does not.</summary>
    private async Task<YardChat> ChatNowAsync(YardChat chat) => (_yard is null ? null : (await _yard.ChatsAsync(CancellationToken.None)).FirstOrDefault(c => c.Id == chat.Id)) ?? chat;

    /// <summary>What went out to a chat, for the record of the day (#536): word for word, whatever comes of it.</summary>
    private void RecordSent(YardChat chat, string message, DateTimeOffset at) =>
        _day?.Add(new DayLine(at, DayLineKind.Sent, chat.WorkspaceId, chat.Workspace, chat.Id, message) { About = AboutOf(chat) ?? chat.Title });

    private void FollowSent(RavenOrder order, YardChat chat, OrderSource source, DateTimeOffset at, bool working, Missions.Mission? after)
    {
        var message = MessageOf(order);
        RecordSent(chat, message, at);
        TellIssueChats([chat], IssueChats.IsJob(message), asked: true);
        if (_ledger is not { } ledger)
        {
            return;
        }

        var mission = after?.Next(chat, callId: null, message, at, working)
            ?? new Missions.Mission(CallId: null, chat.Id, chat.WorkspaceId, chat.Title, chat.Workspace, source.Lines, message, at, Step: 1, source.Aloud, working);
        mission.Then = ThenOf(order);
        SayFollowed(Note(mission, question: null, source.Mutes ?? _mutes), question: null);
        if (ledger.Of(chat.Id) is { } ended && _missions.Offer(ended) is not null)
        {
            ScheduleNews();
        }
    }
}
