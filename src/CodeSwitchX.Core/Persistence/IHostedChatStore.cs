namespace CodeSwitchX.Core.Persistence;

/// <summary>Where the list of the chats that run in CodeSwitchX is kept (#530).</summary>
public interface IHostedChatStore
{
    Task<IReadOnlyList<HostedChatRecord>> LoadAsync(CancellationToken ct = default);

    /// <summary>Puts the chat on the list, or replaces what the list says of it, but for its draft.</summary>
    Task SaveAsync(HostedChatRecord chat, CancellationToken ct = default);

    /// <summary>Does nothing for a chat that is not on the list any more.</summary>
    Task SaveDraftAsync(string sessionId, string? draft, CancellationToken ct = default);

    Task RemoveAsync(string sessionId, CancellationToken ct = default);
}
