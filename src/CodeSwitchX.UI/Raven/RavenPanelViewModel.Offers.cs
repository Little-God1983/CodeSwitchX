using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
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

    /// <summary>The chat found done after the last answer, and when its last turn ended; looked at again as it is offered.</summary>
    private (string Id, DateTimeOffset DoneAt)? _offerToClose;

    private DateTimeOffset? _offeredAt;

    /// <summary>Raven offers to close what is done ("Offer to close what is done" in Settings).</summary>
    public bool OffersToClose { get; set; } = true;

    private bool HasOfferToClose => _offerToClose is not null && OffersToClose && !IsMuted;

    /// <summary>Raven has answered, and asked nothing with it: looks whether a chat is done. Takes seconds, as GitHub is asked; the user's next words end it. Never faults.</summary>
    private async Task LookForOfferAsync(CancellationToken floor)
    {
        if (_doneWork is not { } doneWork || _offers is null || _ledger is not { } ledger)
        {
            return;
        }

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

            if (!OffersToClose || IsMuted || _isAway || _time.GetUtcNow() - _offeredAt < BetweenOffers)
            {
                return;
            }

            foreach (var (chat, at) in chats.Where(MayBeOffered).Select(c => (c, ledger.Of(c.Id)?.At ?? default)).OrderBy(c => c.Item2).ToList())
            {
                if (await doneWork.IsDoneAsync(chat, floor) && !floor.IsCancellationRequested && !_isAway)
                {
                    _offerToClose = (chat.Id, at);
                    ScheduleNews();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (floor.IsCancellationRequested)
        {
            // Looked at again after the next answer.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Looking which chat is done failed: it is looked at again after the next answer");
        }
    }

    private const string NoLongerOpen = "It is not open any more.";

    /// <summary>It may be done, and nobody is at it: not the user, who has it muted or is asked something in it, nor Raven, that follows it or has something for it.</summary>
    private bool MayBeOffered(YardChat chat) => DoneWork.MayBeDone(chat, _ledger?.Of(chat.Id)) && !ChatOf(chat.WorkspaceId).IsMuted && _offers?.Has(chat.Id) == false
        && !_askCards.Values.Any(c => c.IsOpen && c.Ask.SessionId == chat.Id)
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
            if (floor.IsCancellationRequested || chat is null || !OffersToClose || IsMuted || !MayBeOffered(chat) || _ledger?.Of(chat.Id)?.At != offer.DoneAt)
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

    /// <summary>The user has heard of the offer, or read it: that chat is not offered again.</summary>
    private void NoteOffered(OrderCard card)
    {
        foreach (var order in card.Orders.OfType<CloseChatOrder>())
        {
            _offers?.Add(order.Chat.Id);
        }
    }

    /// <summary>An offer that was cut off before a sound of it came was none: the chat is offered later. Not one the user has heard before, and has read again.</summary>
    private bool TakeOfferBack(OrderCard card)
    {
        if (!card.IsOffer || !card.IsOpen || card.Orders.All(o => _offers?.Has(ChatIdOf(o)!) == true))
        {
            return false;
        }

        _orders.Close(card, KeptOpen);
        if (Log.FirstOrDefault(e => ReferenceEquals(e.Order, card)) is { } entry)
        {
            Drop(entry);
        }

        _offeredAt = null;
        if (_asking == 0 && !_brainAsked)
        {
            _offerLooks.Add(LookForOfferAsync(_floor.Token)); // what the user said over it is answered already, and this offer stood in the way of the look after that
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
            : chat.NeedsYou || chat.IsBusyHere || chat.State is SessionState.Working or SessionState.Waiting ? "It is at work again."
            : !chat.RunsHere ? "It is open in VS Code now."
            : chat.ClosingCosts is not null ? "A message written in it was not sent yet."
            : _ledger?.Of(chat.Id)?.At != order.DoneAt ? "It has worked on since I offered it." : null;
        return why is null ? await _delivery.DeliverAsync(order with { Chat = chat! }, CancellationToken.None) : new Delivery(order, chat, why);
    }
}
