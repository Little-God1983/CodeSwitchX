using System.IO;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Transcripts;

namespace CodeSwitchX.UI.Raven;

public enum ChatNewsKind
{
    Finished,
    NeedsYou,
    Failed,
}

/// <summary>One chat's news, as the digest card lists it and Raven's brain is told it.</summary>
/// <param name="Detail">What it needs (its notification), for <see cref="ChatNewsKind.NeedsYou"/>; null otherwise.</param>
/// <param name="Turn">Its last turn, for a chat that finished or failed; null when unknown.</param>
/// <param name="Stale">Older than <see cref="ChatNews.MaximumAge"/>: shown, not spoken.</param>
public sealed record ChatNewsLine(string SessionId, Guid WorkspaceId, string Workspace, string Title, ChatNewsKind Kind, string? Detail,
    LastTurn? Turn, bool Stale)
{
    /// <summary>When the chat's turn ended, or it began to wait: by it the chat ledger finds the turn's entry (#486).</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>When the chat was last asked something (<see cref="YardChat.AskedAt"/>): by it the line says more or less of what the work is (<see cref="WorkNames"/>, #534).</summary>
    public DateTimeOffset? AskedAt { get; init; }

    /// <summary>Nobody saw the turn end (<see cref="Core.Yard.LedgerKind.Unseen"/>, #503): it is no more than that the chat was heard of last then.</summary>
    public bool Unseen { get; init; }

    /// <summary>What is said of a chat whose turn nobody saw end (<see cref="Unseen"/>). Not why: that comes to be with the app closed, and with a Stop that was lost while it is open.</summary>
    internal const string NotSeenToEnd = "was not seen to end its turn";

    /// <summary>What happened, as the card and Raven say it ("finished", "needs you").</summary>
    public string What => Unseen ? NotSeenToEnd : Kind switch
    {
        ChatNewsKind.Finished => "finished",
        ChatNewsKind.NeedsYou => "needs you",
        _ => "failed",
    };

    /// <summary>The card's line: "ContentAutomatorX · Fix the upload retry: finished".</summary>
    public string Text => $"{Workspace} · {Title}: {What}" + (Stale ? $" (older than {Span(ChatNews.MaximumAge)})" : "");

    /// <summary>"2 minutes", "1 minute", "90 seconds": whole minutes when it is some, else seconds.</summary>
    internal static string Span(TimeSpan span) => span.TotalSeconds % 60 == 0 && span.TotalMinutes >= 1
        ? Count((long)span.TotalMinutes, "minute")
        : Count((long)Math.Round(span.TotalSeconds), "second");

    private static string Count(long n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
}

/// <summary>
/// Another chat that waits for the user while Raven tells the news of the chat they are in (#308): the teller words a remark
/// about all of them after that chat's line.
/// </summary>
/// <param name="Workspace">The chat's workspace, as the teller names it.</param>
/// <param name="What">What it waits for, as the teller is told it: "finished", "needs you", "asks for permission".</param>
/// <param name="Item">What it is the news of: its news line or its card, mentioned once (by reference).</param>
public sealed record WaitingChat(string SessionId, string Workspace, string What, object Item);

/// <summary>
/// What the chats did since Raven last told it: one slot per chat, so a chat that changed twice before Raven got to it
/// is told once, with its latest news. A chat's news is: its turn ended (Working to Idle), it waits for the user, or it
/// failed (its claude went, or its turn ended on an API error). Only for the chats the Yard shows, and only for changes seen while the app runs: a chat restored at startup
/// brings no news. Thread-safe: the bus raises changes on any thread.
/// </summary>
public sealed class ChatNews : IDisposable
{
    /// <summary>News older than this is shown in the log, not spoken: the moment for it has passed.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(2);

    private readonly IYardDirectory _yard;
    private readonly TimeProvider _time;
    private readonly Func<string?, LastTurn?> _lastTurn;
    private readonly Func<string, bool> _stoppedOnPurpose;
    private readonly Func<string, DateTimeOffset, bool> _askedHere;
    private readonly IDisposable _subscription;
    private readonly DateTimeOffset _since;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    /// <param name="lastTurn">A chat's last turn from its transcript path (<see cref="TranscriptLastReply.ReadTurn"/>); called off the UI thread.</param>
    /// <param name="stoppedOnPurpose">Whether the chat's turn was just stopped by Raven (<c>TurnStops.StoppedLately</c>): Raven said so already.</param>
    /// <param name="askedHere">
    /// Whether the chat, waiting since then, waits on a question or permission prompt held in Raven's panel
    /// (<c>ChatAsks.Explains</c>): its card tells that it needs the user. Asked when the news comes and again when it is told.
    /// </param>
    public ChatNews(IEventBus bus, IYardDirectory yard, TimeProvider time, Func<string?, LastTurn?> lastTurn, Func<string, bool>? stoppedOnPurpose = null,
        Func<string, DateTimeOffset, bool>? askedHere = null)
    {
        _yard = yard;
        _time = time;
        _lastTurn = lastTurn;
        _stoppedOnPurpose = stoppedOnPurpose ?? (_ => false);
        _askedHere = askedHere ?? ((_, _) => false);
        _since = time.GetUtcNow();
        _subscription = bus.Subscribe<SessionChanged>(Offer);
    }

    /// <summary>Raised on any thread when a chat has news, with the workspace of the chat when it is known.</summary>
    public event EventHandler<Guid?>? Arrived;

    /// <summary>Raised with <see cref="Arrived"/>, saying what the news is and whose: the chats' sounds follow it (#306).</summary>
    public event EventHandler<(ChatNewsKind Kind, string SessionId, Guid? WorkspaceId)>? Noted;


    /// <summary>
    /// Whether news waits of a chat whose workspace, as the engine placed it when the news came, is one <paramref name="told"/>
    /// takes. A chat on no workspace is on no tile, and its news is not told: it never counts.
    /// </summary>
    public bool HasNewsFor(Func<Guid, bool> told)
    {
        List<Guid> waiting;
        lock (_lock)
        {
            waiting = [.. _slots.Values.Select(s => s.WorkspaceId).OfType<Guid>()];
        }

        return waiting.Any(told); // the caller's check, outside the lock the bus threads take
    }

    public bool HasNews
    {
        get
        {
            lock (_lock)
            {
                return _slots.Count > 0;
            }
        }
    }

    internal void Offer(SessionChanged change)
    {
        if (KindOf(change) is not { } kind || change.Current.StateSince < _since)
        {
            return;
        }

        // A turn Raven stopped ends as if it finished or failed; Raven has said it stopped.
        if (kind != ChatNewsKind.NeedsYou && _stoppedOnPurpose(change.Current.SessionId))
        {
            return;
        }

        // A question held in the panel is shown and read out as its own card.
        if (kind == ChatNewsKind.NeedsYou && _askedHere(change.Current.SessionId, change.Current.StateSince))
        {
            return;
        }

        var current = change.Current;
        lock (_lock)
        {
            _slots[current.SessionId] = new Slot(kind, kind == ChatNewsKind.NeedsYou ? current.LastNotification : null, current.StateSince,
                current.TranscriptPath, current.WorkspaceId);
        }

        Arrived?.Invoke(this, current.WorkspaceId);
        Noted?.Invoke(this, (kind, current.SessionId, current.WorkspaceId));
    }

    private static ChatNewsKind? KindOf(SessionChanged change)
    {
        if (change.Previous is not { } previous || !change.Current.ShowsAsChat || previous.State == change.Current.State)
        {
            return null;
        }

        // The app's own ping, which keeps the chat's cache warm (#386): the user asked the chat nothing, so its end is no news.
        // A chat that stops to ask during it, whose turn fails (the user asked for the chat to be kept warm, and it is not),
        // or that is gone, is.
        if (change.Current.KeepAliveTurn && change.Current.State == SessionState.Idle && !change.Current.TurnFailed)
        {
            return null;
        }

        return change.Current.State switch
        {
            // A turn that ended on an API error (a usage limit, an overload) stops as Idle too, but its work is not done.
            SessionState.Idle when previous.State == SessionState.Working => change.Current.TurnFailed ? ChatNewsKind.Failed : ChatNewsKind.Finished,
            SessionState.Waiting => ChatNewsKind.NeedsYou,
            SessionState.Errored => ChatNewsKind.Failed,
            _ => null,
        };
    }

    /// <summary>
    /// Empties the slots: their news is told now, or never. Each line names the chat as the Yard shows it; a chat gone
    /// from the board is left out, and so is news the chat has moved past since without new news (it needed the user
    /// and works again, it finished and works again). Oldest first. The chats' last turns are read together.
    /// </summary>
    /// <param name="which">Takes only the news of chats whose workspace (null for none) it takes; the rest waits (#256).
    /// Called on the caller's thread, outside the lock, before anything is awaited.</param>
    public async Task<IReadOnlyList<ChatNewsLine>> TakeAsync(CancellationToken ct, Func<Guid?, bool>? which = null)
    {
        List<KeyValuePair<string, Slot>> taken;
        lock (_lock)
        {
            taken = [.. _slots];
            if (which is null)
            {
                _slots.Clear();
            }
        }

        if (which is not null)
        {
            // The caller's choice is made out of the lock the bus threads take; news that came for a chat meanwhile is newer, and waits.
            taken = [.. taken.Where(s => which(s.Value.WorkspaceId))];
            lock (_lock)
            {
                taken = [.. taken.Where(s => _slots.TryGetValue(s.Key, out var now) && ReferenceEquals(now, s.Value))];
                foreach (var (id, _) in taken)
                {
                    _slots.Remove(id);
                }
            }
        }

        if (taken.Count == 0)
        {
            return [];
        }

        var chats = (await _yard.ChatsAsync(ct).ConfigureAwait(false)).ToDictionary(c => c.Id, StringComparer.Ordinal);
        var now = _time.GetUtcNow();
        var still = taken.OrderBy(t => t.Value.At)
            .Where(t => chats.TryGetValue(t.Key, out var chat) && StillHolds(t.Value.Kind, t.Value.At, chat))
            .Select(t => (Id: t.Key, Slot: t.Value, Chat: chats[t.Key]))
            .ToList();
        var lastTurns = await Task.WhenAll(still.Select(t => t.Slot.Kind == ChatNewsKind.NeedsYou
            ? Task.FromResult<LastTurn?>(null)
            : Task.Run(() => WordsOf(t.Slot.TranscriptPath), ct))).ConfigureAwait(false);
        return still.Select((t, i) => new ChatNewsLine(t.Id, t.Chat.WorkspaceId, t.Chat.Workspace, t.Chat.Title, t.Slot.Kind, t.Slot.Detail,
            lastTurns[i], now - t.Slot.At > MaximumAge) { At = t.Slot.At, AskedAt = t.Chat.AskedAt }).ToList();
    }

    /// <summary>What the chat said last, for the line on it; null when that has no words, or cannot be read now: the line goes without.</summary>
    private LastTurn? WordsOf(string? transcriptPath)
    {
        try
        {
            return _lastTurn(transcriptPath) is { HasWords: true } turn ? turn : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The line, taken before and not said, is still news.</summary>
    internal bool StillHolds(ChatNewsLine line, YardChat chat) => StillHolds(line.Kind, line.At, chat);

    /// <summary>
    /// The news still holds, and is told nowhere else: a permission prompt's own PermissionRequest can land before its hook holds it here, and held by now, it is told on its
    /// card, not twice. What a chat that runs here asks stands in front of the user while that chat is on screen (#531).
    /// </summary>
    private bool StillHolds(ChatNewsKind kind, DateTimeOffset at, YardChat chat) =>
        StillHolds(kind, chat) && !(kind == ChatNewsKind.NeedsYou && (_askedHere(chat.Id, at) || chat is { RunsHere: true, OnScreen: true }));

    /// <summary>
    /// Whether the chat, as the Yard shows it now, is still where its news left it. A keep-alive ping (#386) working for a
    /// moment is no work of the user's: what the chat finished before still holds.
    /// </summary>
    internal static bool StillHolds(ChatNewsKind kind, YardChat chat) => kind switch
    {
        ChatNewsKind.NeedsYou => chat.NeedsYou,
        _ => chat.State != SessionState.Working || chat.KeepAliveTurn, // finished or failed, until it works again
    };

    public void Dispose() => _subscription.Dispose();

    /// <param name="WorkspaceId">Where the engine placed the chat when the news came; null for a chat on no workspace.</param>
    private sealed record Slot(ChatNewsKind Kind, string? Detail, DateTimeOffset At, string? TranscriptPath, Guid? WorkspaceId);
}
