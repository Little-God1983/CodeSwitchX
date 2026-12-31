using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
using LittleGod.Speech.Speaking;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// Raven offers to close a chat that has nothing left to do (#539): after an answer, never out of the blue, one at a time, and each chat once. It goes on a card as what is to be sent does, and
/// the app itself finds the yes and closes it.
/// </summary>
public sealed partial class RavenPanelViewModel
{
    /// <summary>The least time from one offer to the next: Raven is not to be a nag.</summary>
    internal static readonly TimeSpan BetweenOffers = TimeSpan.FromMinutes(10);

    /// <summary>Null when nothing is offered.</summary>
    private readonly IDoneWork? _doneWork;

    /// <summary>Which chats were offered before.</summary>
    private readonly OffersFile? _offers;

    private readonly PendingTasks _offerLooks = new();

    /// <summary>Completes once every look for a chat that is done is over.</summary>
    internal Task PendingOfferLooks => _offerLooks.All;

    /// <summary>How long after the answer a chat that is done may be offered: later it would come out of the blue.</summary>
    internal static readonly TimeSpan OfferHolds = TimeSpan.FromMinutes(1);

    /// <summary>The chat found done after the last answer, when its last turn ended, and when that answer was at its end; looked at again as it is offered.</summary>
    private (string Id, DateTimeOffset DoneAt, DateTimeOffset AnsweredAt)? _offerToClose;

    private DateTimeOffset? _offeredAt;

    /// <summary>The chat GitHub took too long for to be offered: the others have their turn before it.</summary>
    private string? _tookTooLong;

    /// <summary>Raven offers to close what is done ("Offer to close what is done" in Settings).</summary>
    public bool OffersToClose
    {
        get;
        set
        {
            field = value;
            _offerToClose = null; // on again later, what was found before would come out of the blue
        }
    } = true;

    private bool HasOfferToClose => _offerToClose is { } offer && _time.GetUtcNow() - offer.AnsweredAt <= OfferHolds;

    /// <summary>
    /// Something waits for a yes, a no or an answer of the user's: an offer beside it, and their words could be for either. A card of a muted project counts too, as they see it.
    /// </summary>
    private bool WaitsForTheUser => _askCards.Values.Any(c => c.IsOpen) || _orders.Open.Any(c => !c.IsOffer);

    /// <summary>Raven has answered, and asked nothing with it: looks whether a chat is done. Takes seconds, as GitHub is asked; the user's next words end it. Never faults.</summary>
    /// <param name="answer">The answer it comes after: it is offered once that is said.</param>
    private async Task LookForOfferAsync(ISpokenReply? answer, CancellationToken floor)
    {
        if (_doneWork is not { } doneWork || _offers is null || _ledger is not { } ledger)
        {
            return;
        }

        using var ends = CancellationTokenSource.CreateLinkedTokenSource(floor, _closing.Token);
        var answered = AnsweredAtAsync(answer);
        try
        {
            if (await ChatsNowAsync() is not { } chats)
            {
                return;
            }

            foreach (var card in _orders.Open.Where(c => c.IsOffer && c.Orders.All(o => !chats.Any(chat => chat.Id == ChatIdOf(o)))).ToList())
            {
                _orders.Close(card, NoLongerOpen); // the user closed it, or had it closed
            }

            if (!OffersToClose || IsMuted || _isAway || WaitsForTheUser || _time.GetUtcNow() - _offeredAt < BetweenOffers)
            {
                return;
            }

            foreach (var (chat, at) in chats.Where(MayBeOffered).Select(c => (c, ledger.Of(c.Id)?.At ?? default)).OrderBy(c => c.c.Id == _tookTooLong).ThenBy(c => c.Item2).ToList())
            {
                if (answered.IsCompleted && _time.GetUtcNow() - await answered > OfferHolds)
                {
                    return; // the no of those it has looked at holds for a while, so the next look comes further
                }

                if (!await doneWork.IsDoneAsync(chat, ends.Token))
                {
                    continue;
                }

                var answeredAt = await answered.WaitAsync(ends.Token); // however long it is, the offer comes after it
                _tookTooLong = _time.GetUtcNow() - answeredAt > OfferHolds ? chat.Id : null;
                if (!ends.IsCancellationRequested && !_isAway && !IsMuted && OffersToClose)
                {
                    _offerToClose = (chat.Id, at, answeredAt);
                    ScheduleNews();
                }

                return;
            }
        }
        catch (OperationCanceledException) when (ends.IsCancellationRequested)
        {
            // Looked at again after the next answer.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Looking which chat is done failed: it is looked at again after the next answer");
        }
    }

    /// <summary>When the answer was said to its end, or cut off; now without one.</summary>
    private async Task<DateTimeOffset> AnsweredAtAsync(ISpokenReply? answer)
    {
        if (answer is not null)
        {
            await answer.Played;
        }

        return _time.GetUtcNow();
    }

    private const string NoLongerOpen = "It is not open any more.";

    /// <summary>What came of its newest turn is still being made out: the ledger has the turn before.</summary>
    private bool IsInTheMaking(string sessionId) => _ledger?.InTheMaking.Any(e => e.SessionId == sessionId) == true;

    /// <summary>It may be done, and nobody is at it: not the user, who has it muted or is asked something in it, nor Raven, that follows it or has something for it.</summary>
    private bool MayBeOffered(YardChat chat) => DoneWork.MayBeDone(chat, _ledger?.Of(chat.Id)) && !IsInTheMaking(chat.Id) && !ChatOf(chat.WorkspaceId).IsMuted && _offers?.Has(chat.Id) == false
        && !_missions.Open.Any(m => m.SessionId == chat.Id)
        && !_underWay.Concat(_orders.Open.SelectMany(c => c.Orders)).Any(o => ChatIdOf(o) == chat.Id);

    /// <summary>Offers to close the chat that was found done, if it still is. Never faults.</summary>
    private async Task TellOfferAsync(Task previous, CancellationToken floor)
    {
        try
        {
            await previous;
            if (floor.IsCancellationRequested || _offerToClose is not { } offer)
            {
                return;
            }

            _offerToClose = null;
            var chat = (await ChatsNowAsync())?.FirstOrDefault(c => c.Id == offer.Id);
            if (floor.IsCancellationRequested || chat is null || !OffersToClose || IsMuted || WaitsForTheUser || !MayBeOffered(chat) || _ledger?.Of(chat.Id)?.At != offer.DoneAt)
            {
                return;
            }

            _offeredAt = _time.GetUtcNow();
            var card = _orders.Add([WithWhatItIsAbout(new CloseChatOrder(chat, offer.DoneAt))], new OrderSource([], Aloud: false, Mutes: null));
            AppendCard(card);
            await ReadCardAsync(card, aloud: false, floor);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Offering to close a chat that is done failed");
        }
        finally
        {
            _telling = false;
            UpdateState();
        }
    }

    /// <summary>A chat asks something, and its question goes before the offer: that stays open for a click.</summary>
    private void GiveWay(OrderCard offer)
    {
        _orders.GiveWay(offer);
        NoLongerAskedOf(offer);
        ScheduleNews();
        UpdateState();
    }

    /// <summary>The user's next words are for nothing Raven asked, unless something else was asked since.</summary>
    private void NoLongerAskedOf(OrderCard offer)
    {
        if (_exchange.Asked == OfferLine(offer))
        {
            NoLongerAsked();
        }
    }

    /// <summary>As <see cref="ReadCardAsync"/> says it.</summary>
    private static string OfferLine(OrderCard offer) => OrderWords.ReadBack(offer.Orders, [.. offer.Orders.Select(_ => (string?)null)]);

    /// <summary>The user has heard of the offer, or read it: that chat is not offered again.</summary>
    private void NoteOffered(OrderCard card)
    {
        foreach (var order in card.Orders.OfType<CloseChatOrder>())
        {
            _offers?.Add(order.Chat.Id);
        }
    }

    /// <summary>An offer that was cut off before a sound of it came was none: the chat is offered later. Not one the user has heard before, and has read again.</summary>
    /// <param name="byTheirWords">They talked over it. Otherwise the voice failed, and would again.</param>
    private bool TakeOfferBack(OrderCard card, bool byTheirWords)
    {
        if (!card.IsOffer || !card.IsOpen || card.Orders.All(o => _offers?.Has(ChatIdOf(o)!) == true))
        {
            return false;
        }

        NoLongerAskedOf(card);
        _orders.Close(card, KeptOpen);
        if (Log.FirstOrDefault(e => ReferenceEquals(e.Order, card)) is { } entry)
        {
            Drop(entry);
        }

        _offeredAt = null;
        if (byTheirWords && _asking == 0 && !_brainAsked)
        {
            _offerLooks.Add(LookForOfferAsync(answer: null, _floor.Token)); // what the user said over it is answered already, and this offer stood in the way of the look after that
        }

        ScheduleNews();
        UpdateState();
        return true;
    }

    /// <summary>Closes a chat the user said yes to, if it is still as it was offered: the card may have stood there for hours.</summary>
    private async Task<Delivery> CloseDoneAsync(CloseChatOrder order)
    {
        if (_yard is null || _delivery is null)
        {
            return new Delivery(order, null, "Nothing can be closed from here.");
        }

        var chat = (await _yard.ChatsAsync(CancellationToken.None)).FirstOrDefault(c => c.Id == order.Chat.Id);
        var why = chat is null || chat.State == SessionState.Ended && !chat.RunsHere ? NoLongerOpen
            : chat.NeedsYou || chat.IsBusyHere || chat.WaitsOnJobs || chat.State is SessionState.Working or SessionState.Waiting ? "It is at work again."
            : !chat.RunsHere ? "It is open in VS Code now."
            : chat.ClosingCosts is not null ? "A message written in it was not sent yet."
            : _ledger?.Of(chat.Id) is not { } entry || entry.At != order.DoneAt || IsInTheMaking(chat.Id)
                || !DoneWork.MayBeDone(chat with { OnScreen = false }, entry) ? "It has worked on since I offered it." : null; // on screen, it is there for the yes
        return why is null ? await _delivery.DeliverAsync(order with { Chat = chat! }, CancellationToken.None) : new Delivery(order, chat, why);
    }
}
