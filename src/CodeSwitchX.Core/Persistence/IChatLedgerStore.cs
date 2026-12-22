using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Core.Persistence;

/// <summary>Where the chat ledger's entries are kept through a restart (#486), one per chat.</summary>
public interface IChatLedgerStore
{
    Task<IReadOnlyList<ChatLedgerEntry>> LoadAsync(CancellationToken ct = default);

    /// <summary>The chat's entry is this one now. One caller saves, one entry after another.</summary>
    Task SaveAsync(ChatLedgerEntry entry, CancellationToken ct = default);

    /// <summary>Drops the entries of turns that ended before <paramref name="olderThan"/>.</summary>
    Task PruneAsync(DateTimeOffset olderThan, CancellationToken ct = default);
}
