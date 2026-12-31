using CodeSwitchX.Chats;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.UI.Project;

/// <summary>The conversations of a project that are on no list any more, and can be gone on with (#548).</summary>
/// <param name="exists">Whether a file is there: Claude Code deletes old transcripts.</param>
public sealed class EarlierChats(ISessionStore store, IHostedChats hosted, Func<string, bool> exists)
{
    /// <summary>The latest used first. Looks at the disk, so not for the UI thread.</summary>
    /// <param name="shown">The chats that have a row on the project's tile.</param>
    public async Task<IReadOnlyList<EarlierChat>> OfAsync(Guid workspaceId, IReadOnlyCollection<string> shown, CancellationToken ct)
    {
        var rows = shown.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. (await store.GetConversationsOfAsync(workspaceId, ct).ConfigureAwait(false)).Where(c => !rows.Contains(c.Id) && !hosted.Has(c.Id) && exists(c.TranscriptPath))];
    }

    /// <summary>Every word is in its title, in any order; no words fit every chat.</summary>
    public static bool Fits(EarlierChat chat, string? words) =>
        (words ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(w => chat.Title.Contains(w, StringComparison.CurrentCultureIgnoreCase));
}
