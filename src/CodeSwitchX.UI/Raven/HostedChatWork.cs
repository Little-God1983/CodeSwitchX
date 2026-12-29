using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Paths;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Raven;

/// <summary>
/// What <see cref="RavenActions"/> does with a chat that runs in CodeSwitchX (#531), and says of it; VS Code's go through <see cref="IVsCodeChats"/>. What goes
/// wrong is a <see cref="YardActionException"/> made for the user.
/// </summary>
/// <param name="conversationOf">The file of a chat's conversation, by its id; null when it has none.</param>
internal sealed class HostedChatWork(IHostedChats hosted, TurnStops stops, Func<string, string?> conversationOf, TimeProvider time)
{
    /// <summary>How long a compaction that is over may take to be in the chat's conversation, which tells whether there was one.</summary>
    internal static readonly TimeSpan WrittenWait = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan BetweenLooks = TimeSpan.FromMilliseconds(250);

    private enum Stop
    {
        WasDone,
        Stopped,
        StillAtIt,
    }

    /// <param name="folder">Null for the workspace's first. The others go along.</param>
    /// <returns>The chat's id, and the folder it runs in.</returns>
    public async Task<(string Id, string Folder)> StartAsync(YardWorkspace workspace, YardFolder? folder, string? model, string? effort, CancellationToken ct)
    {
        var path = folder?.Path ?? workspace.Folders.FirstOrDefault()?.Path ?? workspace.RootPath;
        var others = workspace.Folders.Select(f => f.Path).Where(p => PathNormalizer.Normalize(p) != PathNormalizer.Normalize(path)).ToList();
        var id = await hosted.NewAsync(workspace.Id, path, others, model, effort, ct).ConfigureAwait(false);
        try
        {
            await hosted.WakeAsync(id, ct).ConfigureAwait(false);
        }
        catch
        {
            await hosted.CloseUnusedAsync(id).ConfigureAwait(false); // nobody asked for a chat that does not run
            throw;
        }

        return (id, path);
    }

    public async Task<string> StopAsync(YardChat chat, CancellationToken ct) => await StopTurnAsync(chat.Id, ct).ConfigureAwait(false) switch
    {
        Stop.Stopped => $"The {chat.Title} chat is stopped. It keeps all it did; telling it to continue carries on.",
        Stop.StillAtIt => $"The {chat.Title} chat was told to stop, and is still at it.",
        _ => $"The {chat.Title} chat finished its turn before the stop came.",
    };

    /// <summary>A turn is cut off for it, as the user was asked.</summary>
    /// <param name="keep">What the summary is to keep; null for nothing in particular.</param>
    public async Task<string> CompactAsync(YardChat chat, string? keep, CancellationToken ct)
    {
        if (await StopTurnAsync(chat.Id, ct).ConfigureAwait(false) == Stop.StillAtIt)
        {
            throw new YardActionException($"The {chat.Title} chat was told to stop, and is still at it. It was not compacted.");
        }

        var before = LastCompaction(chat.Id);
        var message = Guid.NewGuid().ToString();
        await hosted.SendAsync(chat.Id, message, keep is null ? "/compact" : $"/compact {keep}", ct).ConfigureAwait(false);
        await UntilAsync(chat.Id, c => IsIdle(c) && c?.Status?.Waiting.Any(m => m.Id == message) != true, Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);

        var over = time.GetUtcNow();
        while (LastCompaction(chat.Id) is var last && (last is null || last == before))
        {
            if (time.GetUtcNow() - over >= WrittenWait)
            {
                throw new YardActionException($"The {chat.Title} chat was not compacted. The chat itself says why.");
            }

            await Task.Delay(BetweenLooks, time, ct).ConfigureAwait(false);
        }

        return $"The {chat.Title} chat is compacted.";
    }

    private async Task<Stop> StopTurnAsync(string id, CancellationToken ct)
    {
        if (IsIdle(hosted.Get(id)))
        {
            return Stop.WasDone;
        }

        stops.CutOff(id); // before: the end of the turn is heard of on another thread
        var stopped = false;
        try
        {
            await hosted.StopTurnAsync(id, ct).ConfigureAwait(false);
            stopped = await UntilAsync(id, IsIdle, RavenActions.StopWait, ct).ConfigureAwait(false);
        }
        finally
        {
            if (!stopped)
            {
                stops.Uncut(id);
            }
        }

        return stopped ? Stop.Stopped : Stop.StillAtIt;
    }

    private static bool IsIdle(HostedChat? chat) => chat?.Status is null or { State: HostedState.Idle };

    /// <returns>False when it did not come to that in time.</returns>
    private async Task<bool> UntilAsync(string id, Func<HostedChat?, bool> there, TimeSpan within, CancellationToken ct)
    {
        var come = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hosted.Changed += Look;
        try
        {
            Look(id);
            await come.Task.WaitAsync(within, time, ct).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            hosted.Changed -= Look;
        }

        void Look(string changed)
        {
            if (string.Equals(changed, id, StringComparison.OrdinalIgnoreCase) && there(hosted.Get(id)))
            {
                come.TrySetResult();
            }
        }
    }

    private string? LastCompaction(string id) => conversationOf(id) is { } path
        ? new ConversationFile(path).ReadNewest().Items.OfType<NoteItem>().LastOrDefault(n => n.Kind == NoteKind.Compacted)?.Id
        : null;
}
