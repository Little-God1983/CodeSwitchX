namespace CodeSwitchX.Core.Yard;

/// <summary>How a chat's last turn ended (#486).</summary>
public enum LedgerKind
{
    Finished,

    /// <summary>It ended on an API error, or the chat's claude went in the middle of it.</summary>
    Failed,

    /// <summary>Raven stopped it.</summary>
    Stopped,

    /// <summary>
    /// Nobody saw it end, as the app was closed or no hook told of it (#503): the entry is of the chat's last words, at the time they were written. Whether its work ran to its end is not
    /// known.
    /// </summary>
    Unseen,
}

/// <summary>What a chat's last turn came to, as the app keeps it (#486).</summary>
/// <param name="WorkspaceId">Where the engine placed the chat when the turn ended; null for a chat on no workspace.</param>
/// <param name="At">When the turn ended; of one nobody saw end, when its last words were written.</param>
/// <param name="Asked">
/// What the user, or Raven for them, asked it, in short; null when the turn's prompt was no request in words, or its words were not found,
/// and when it was another chat's message (#487): that is no wish of the user's.
/// </param>
/// <param name="Outcome">What came of it, one headline; null when it could not be worded, or the turn was stopped.</param>
/// <param name="Ask">What it asks of the user ("it asks whether to merge"); null when it asks nothing.</param>
public sealed record ChatLedgerEntry(string SessionId, Guid? WorkspaceId, LedgerKind Kind, DateTimeOffset At, string? Asked, string? Outcome, string? Ask)
{
    /// <summary>What the chat's work is about, in a few words the user knows it by ("the lamp that flickers at dusk", #534): the same from turn to turn, as long as it is. Null when it could not be said yet.</summary>
    public string? Subject { get; init; }

    /// <summary>The user stopped the turn, with Esc or with Stop in its chat (#535). Not saved: it is for what follows on the turn, and nothing does by itself over a restart.</summary>
    public bool Interrupted { get; init; }

    /// <summary>The outcome and what it asks as one clause, as Raven says it after "Chat X finished:"; null with neither.</summary>
    public string? Said => Outcome is { Length: > 0 } && Ask is { Length: > 0 } ? $"{Outcome}; {Ask}" : Outcome ?? Ask;
}

/// <summary>What the ledger has of a chat's turns since some time, once it has looked (<see cref="IChatLedger.CatchUpAsync"/>, #503). With neither, nothing has ended since.</summary>
/// <param name="Entry">The last one that is over; null for none.</param>
/// <param name="NotYet">None is as far as is known by now, and one may be soon: the chat is in a turn, or the entry did not come to be. It is to be looked at again.</param>
public readonly record struct CaughtUp(ChatLedgerEntry? Entry, bool NotYet = false);

/// <summary>
/// The ledger (#486): what every chat's last turn came to, made once when the turn ends and kept, so whoever tells the user about a
/// chat has it at once. One entry per chat, its latest turn: where the chat stands, not its history, which its transcript has.
/// </summary>
public interface IChatLedger
{
    /// <summary>The chat's entry, its latest turn; null when it has none.</summary>
    ChatLedgerEntry? Of(string sessionId);

    /// <summary>Every entry kept, newest first.</summary>
    IReadOnlyList<ChatLedgerEntry> Entries { get; }

    /// <summary>
    /// The chats' latest turns whose entry is still in the making (#487), each as an entry with nothing yet of what was said in it: that it
    /// ended, how and when. Until such a chat's entry is made, <see cref="Of"/> and <see cref="Entries"/> have that of a turn before, if any.
    /// </summary>
    IReadOnlyList<ChatLedgerEntry> InTheMaking { get; }

    /// <summary>
    /// The entry of the turn that ended then. Waits while it is being made. Null when the ledger has none of it: no turn of the user's
    /// ended then (the chat's claude went while it sat idle), no hook told of the end, the ledger was made after it, or a later turn of
    /// the chat has taken its place. Never throws but for cancellation.
    /// </summary>
    Task<ChatLedgerEntry?> EntryAsync(string sessionId, DateTimeOffset turnEndedAt, CancellationToken ct);

    /// <summary>
    /// The entry of the chat's last turn that ended after that: the one the ledger has or is making, or one it makes now, from the chat's transcript, for a turn whose end no
    /// hook told of, as the app was closed then or its Stop was lost (<see cref="LedgerKind.Unseen"/>, #503). Returned once it is made, which is as any: kept, saved and announced. A chat that is in
    /// a turn is left to its hooks. There is none of a chat the engine does not know, one on no workspace or one that is no chat yet, nor when its transcript has no words from
    /// after that. Whether a tile shows the chat does not matter. Never throws but for cancellation.
    /// </summary>
    /// <param name="after">What the chat said until then is known, or of no interest.</param>
    Task<CaughtUp> CatchUpAsync(string sessionId, DateTimeOffset after, CancellationToken ct);

    /// <summary>An entry was made, or loaded at the start. Raised on any thread.</summary>
    event Action<ChatLedgerEntry>? Changed;

    /// <summary>
    /// A turn is over that gets no entry (#536), as its chat had ended a later one before anybody could say what came of it: told with what it was asked, and nothing more. Raised on any thread.
    /// </summary>
    event Action<ChatLedgerEntry>? Passed;
}
