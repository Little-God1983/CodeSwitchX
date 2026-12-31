using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Persistence;

public interface ISessionStore
{
    Task<IReadOnlyList<SessionRecord>> GetActiveSinceAsync(DateTimeOffset lastEventAfter, CancellationToken ct = default);

    /// <summary>
    /// When a chat of each workspace was last used (#276): the latest <see cref="SessionRecord.LastUseAt"/> of its chats
    /// (#278), the same use the Yard sees live. Chats without one and sessions that never held a conversation tell none.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetLastUseByWorkspaceAsync(CancellationToken ct = default);

    /// <summary>The workspace each of these chats was in last, as stored (#522); a chat not stored, or on no workspace, is left out.</summary>
    Task<IReadOnlyDictionary<string, Guid>> GetWorkspacesOfAsync(IReadOnlyCollection<string> sessionIds, CancellationToken ct = default);

    /// <summary>What is stored of a chat, however long ago it was used; null for one never stored.</summary>
    Task<SessionRecord?> FindAsync(string sessionId, CancellationToken ct = default);

    /// <summary>
    /// The conversations of a workspace (#548), the latest used first: every chat stored of it that has a title and in which something was said, however long ago. Whether its transcript is
    /// still there is not looked at.
    /// </summary>
    Task<IReadOnlyList<EarlierChat>> GetConversationsOfAsync(Guid workspaceId, CancellationToken ct = default);

    Task UpsertAsync(IReadOnlyCollection<SessionRecord> records, CancellationToken ct = default);
    Task AppendEventsAsync(IReadOnlyCollection<SessionEventRecord> events, CancellationToken ct = default);
    Task<IReadOnlyList<SessionEventRecord>> GetEventsAsync(string sessionId, int limit, CancellationToken ct = default);
    Task<int> PruneEventsAsync(DateTimeOffset olderThan, CancellationToken ct = default);
}
