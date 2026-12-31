using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Infrastructure;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// The "Send?" cards nobody has answered (#535), and which of them the user's next yes is for: the one read to them last, from when they had heard it to its end, for as long as
/// an allow that was read back (<see cref="ChatAsks.ProposalLifetime"/>). A card outlives that: it takes a click for as long as it is open, and can be read again. Used on
/// the UI thread only.
/// </summary>
internal sealed class OrderCards
{
    private readonly TimeProvider _time;
    private readonly List<OrderCard> _open = [];
    private readonly ITimer _expiry;
    private int _last;
    private DateTimeOffset? _heardAt;

    /// <summary>The one whose time is over, for a yes that was said in time and is transcribed only now.</summary>
    private (OrderCard Card, DateTimeOffset HeardAt, DateTimeOffset Until)? _lapsed;

    public OrderCards(TimeProvider time, IUiDispatcher ui)
    {
        _time = time;
        _expiry = time.CreateTimer(_ => ui.Post(Expire), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>No yes came in time: the card stays open.</summary>
    public event Action<OrderCard>? Lapsed;

    /// <summary>The oldest first.</summary>
    public IReadOnlyList<OrderCard> Open => _open;

    /// <summary>The one that is read to the user, or was, and waits for their yes; null for none.</summary>
    public OrderCard? Standing { get; private set; }

    public bool IsHeard => Standing is not null && _heardAt is not null;

    public OrderCard Add(IReadOnlyList<Core.Yard.RavenOrder> orders, OrderSource? source = null)
    {
        var card = source is null ? new OrderCard(++_last, orders, _time.GetUtcNow()) : new OrderCard(++_last, orders, _time.GetUtcNow()) { Source = source };
        _open.Add(card);
        return card;
    }

    /// <summary>The card is read to the user from now on, and no other waits for a yes any more.</summary>
    public void Ask(OrderCard card)
    {
        LetGo();
        Standing = card;
        card.AwaitsYes = true;
    }

    /// <summary>The user has heard it to its end, now: what they say from here on answers it.</summary>
    /// <returns>False when it does not wait for a yes any more.</returns>
    public bool MarkHeard(OrderCard card)
    {
        if (!ReferenceEquals(Standing, card))
        {
            return false;
        }

        _heardAt = _time.GetUtcNow();
        _expiry.Change(ChatAsks.ProposalLifetime, Timeout.InfiniteTimeSpan);
        return true;
    }

    /// <summary>The card that words said then answer; null for none.</summary>
    public OrderCard? For(DateTimeOffset said) =>
        Standing is { } card && _heardAt is { } heard && IsInTime(said, heard) ? card
        : _lapsed is { } lapsed && IsInTime(said, lapsed.HeardAt) && said <= lapsed.Until ? lapsed.Card : null;

    /// <summary>Something else comes before it now: only a yes that is being said just then is still for it. It stays open.</summary>
    public void GiveWay(OrderCard card)
    {
        if (ReferenceEquals(Standing, card) && _heardAt is { } heard)
        {
            LetGo();
            _lapsed = (card, heard, _time.GetUtcNow() + BeingSaid);
        }
    }

    /// <summary>How long a yes takes to be said.</summary>
    private static readonly TimeSpan BeingSaid = TimeSpan.FromSeconds(2);

    /// <summary>No yes is for it any more; it stays open.</summary>
    public void Release(OrderCard card)
    {
        if (ReferenceEquals(Standing, card) || ReferenceEquals(_lapsed?.Card, card))
        {
            LetGo();
        }
    }

    public void Close(OrderCard card, string outcome)
    {
        Release(card);
        _open.Remove(card);
        card.Outcome = outcome;
        card.IsOpen = false;
    }

    private void Expire()
    {
        // The timer may have gone off as the card was let go, or read again.
        if (Standing is not { } card || _heardAt is not { } heard || _time.GetUtcNow() - heard < ChatAsks.ProposalLifetime)
        {
            return;
        }

        LetGo();
        _lapsed = (card, heard, heard + ChatAsks.ProposalLifetime);
        Lapsed?.Invoke(card);
    }

    private void LetGo()
    {
        _expiry.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        if (Standing is { } card)
        {
            card.AwaitsYes = false;
        }

        (Standing, _heardAt, _lapsed) = (null, null, null);
    }

    private static bool IsInTime(DateTimeOffset said, DateTimeOffset heard) => said >= heard && said - heard <= ChatAsks.ProposalLifetime;
}
