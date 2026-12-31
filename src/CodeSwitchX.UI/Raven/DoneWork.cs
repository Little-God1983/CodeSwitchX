using System.IO;
using CodeSwitchX.Chats;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Raven;

/// <summary>Which chats have nothing left to do (#539).</summary>
public interface IDoneWork
{
    /// <summary>Whether all the chat worked on is merged, and nothing of it left behind. Off the UI thread; takes seconds, as GitHub is asked.</summary>
    Task<bool> IsDoneAsync(YardChat chat, CancellationToken ct);
}

/// <param name="conversationOf">The file of a chat's conversation, by its id; null when it has none.</param>
/// <param name="repositoriesOf">The repositories of a workspace.</param>
/// <param name="areAllMerged"><see cref="MergedBranches.AreAllMergedAsync"/>.</param>
public sealed class DoneWork(Func<string, string?> conversationOf, Func<Guid, CancellationToken, Task<IReadOnlyList<RepositoryHere>>> repositoriesOf,
    Func<IReadOnlyList<(string? Folder, string Branch)>, IReadOnlyList<(string Repository, int Number)>, IReadOnlyList<RepositoryHere>, CancellationToken, Task<bool>> areAllMerged, TimeProvider time) : IDoneWork
{
    /// <summary>For how long a no holds while nothing was said in the chat: it is asked after every answer of Raven's, and GitHub by a process of its own each time. No
    /// shorter than from one offer to the next: a look takes the oldest first, and with many it would never come to the others.</summary>
    internal static readonly TimeSpan NoHolds = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, (long Length, DateTimeOffset At)> _no = new(StringComparer.Ordinal);

    /// <summary>
    /// By what is known of it here, without a look at its branches: it runs in CodeSwitchX and is at rest, its last turn finished and asked nothing, closing it loses nothing, and the user does
    /// not have it in front of them. Not one Raven keeps for GitHub issues.
    /// </summary>
    internal static bool MayBeDone(YardChat chat, ChatLedgerEntry? entry) =>
        chat is { RunsHere: true, IsBusyHere: false, NeedsYou: false, WaitsOnJobs: false, TurnFailed: false, ForIssues: false, OnScreen: false, ClosingCosts: null, State: SessionState.Idle or SessionState.Stale }
            && entry is { Kind: LedgerKind.Finished, Ask: null or "" } && Briefing.ToldByLastTurn(chat, entry);

    public Task<bool> IsDoneAsync(YardChat chat, CancellationToken ct) => Task.Run(async () =>
    {
        if (conversationOf(chat.Id) is not { } path || new FileInfo(path) is not { Exists: true, Length: var length })
        {
            return false;
        }

        lock (_gate)
        {
            if (_no.TryGetValue(chat.Id, out var no) && no.Length == length && time.GetUtcNow() - no.At < NoHolds)
            {
                return false;
            }
        }

        var done = ConversationBranches.Of(path, ct) is { Branches.Count: > 0 } work
            && await repositoriesOf(chat.WorkspaceId, ct).ConfigureAwait(false) is { Count: > 0 } repositories
            && await areAllMerged([.. work.Branches.Select(b => (b.Folder, b.Branch))], [.. work.PullRequests.Select(p => (p.Repository, p.Number))], repositories, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested(); // git and gh that were stopped gave no answer, which looks like a no here
        lock (_gate)
        {
            _no.Remove(chat.Id);
            if (!done)
            {
                _no[chat.Id] = (length, time.GetUtcNow());
            }
        }

        return done;
    }, ct);
}
