using CodeSwitchX.Core.Paths;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// The Yard as the board shows it, for the MCP tools: the tiles, their git lines and chat rows are read on the UI thread,
/// which alone touches them, so an answer tells what the user sees. The engine adds what a row leaves out (the model,
/// the last notification, the folder). A .code-workspace file's folders are read off the UI thread: it reads the disk.
/// </summary>
public sealed class YardDirectory : IYardDirectory
{
    private readonly YardViewModel _yard;
    private readonly Func<string, SessionSnapshot?> _sessionOf;
    private readonly IUiDispatcher _ui;
    private readonly Func<string, IReadOnlyList<WorkspaceFolder>?> _foldersOf;
    private readonly Func<string, bool> _isVoice;
    private readonly Func<string, string?> _sendNameOf;
    private readonly Func<string, bool> _isForIssues;
    private readonly Func<string, bool> _runsHere;
    private readonly Func<string, string?> _closingCosts;
    private readonly Func<string, bool> _isBusyHere;
    private readonly EarlierChats? _earlier;

    /// <param name="sessionOf">The engine's snapshot of a chat (<see cref="SessionEngine.Get"/>).</param>
    /// <param name="isVoice">Whether Raven started the chat while the app runs; none did, without it.</param>
    /// <param name="sendNameOf">The name a chat open in a VS Code tab is messaged by, null when it is not open in one; none has one, without it.</param>
    /// <param name="isForIssues">Whether Raven keeps the chat for GitHub issues (<see cref="Raven.IssueChats.Has"/>); it keeps none, without it.</param>
    /// <param name="runsHere">Whether the chat runs in CodeSwitchX (<see cref="Chats.IHostedChats.Has"/>); none does, without it.</param>
    /// <param name="closingCosts">What closing the chat loses (<see cref="YardChat.ClosingCosts"/>); nothing, without it.</param>
    /// <param name="isBusyHere">Whether a chat that runs here is at something (<see cref="YardChat.IsBusyHere"/>); none is, without it.</param>
    /// <param name="earlier">The conversations that have no row any more (#548); there are none, without it.</param>
    public YardDirectory(YardViewModel yard, Func<string, SessionSnapshot?> sessionOf, IUiDispatcher ui, Func<string, IReadOnlyList<WorkspaceFolder>?> foldersOf,
        Func<string, bool>? isVoice = null, Func<string, string?>? sendNameOf = null, Func<string, bool>? isForIssues = null,
        Func<string, bool>? runsHere = null, Func<string, string?>? closingCosts = null, Func<string, bool>? isBusyHere = null, EarlierChats? earlier = null)
    {
        _earlier = earlier;
        _isVoice = isVoice ?? (_ => false);
        _sendNameOf = sendNameOf ?? (_ => null);
        _isForIssues = isForIssues ?? (_ => false);
        _runsHere = runsHere ?? (_ => false);
        _closingCosts = closingCosts ?? (_ => null);
        _isBusyHere = isBusyHere ?? (_ => false);
        _yard = yard;
        _sessionOf = sessionOf;
        _ui = ui;
        _foldersOf = foldersOf;
    }

    /// <summary>How long a read waits for the UI thread: a tool call must fail, not hang, when the window is stuck.</summary>
    internal TimeSpan UiTimeout { get; set; } = TimeSpan.FromSeconds(5);

    public async Task<IReadOnlyList<YardWorkspace>> WorkspacesAsync(CancellationToken ct)
    {
        var tiles = await _ui.InvokeAsync(() => _yard.Tiles
            .Select(tile => (Track: _yard.TrackNameOf(tile.Workspace.TrackId), tile.Workspace, Git: tile.GitLines.ToList(), Place: _yard.OwnPlaceOf(tile.Id), OnScreen: _yard.ShownProject == tile.Id))
            .ToList(), UiTimeout, ct).ConfigureAwait(false);

        // Off the UI thread from here: InvokeAsync resumes on the thread pool.
        return tiles.Select(t => new YardWorkspace(
                t.Workspace.Id,
                t.Workspace.Name,
                t.Track,
                t.Workspace.RootPath,
                FoldersOf(t.Workspace, _foldersOf),
                t.Git.Select(l => new YardGitLine(l.Folder, l.Branch, l.GitStateText)).ToList(),
                t.Workspace.Number,
                t.Place is { } place ? ProjectPlaceChoice.LabelOf(place) : null,
                t.OnScreen))
            .ToList();
    }

    public async Task<IReadOnlyList<EarlierChat>> EarlierChatsAsync(Guid? workspaceId, CancellationToken ct)
    {
        if (_earlier is null)
        {
            return [];
        }

        var (workspaces, shown) = await _ui.InvokeAsync(() => (
            _yard.Tiles.Select(t => t.Id).Where(id => workspaceId is null || id == workspaceId).ToList(),
            _yard.ListedChats), UiTimeout, ct).ConfigureAwait(false);
        List<EarlierChat> found = [];
        foreach (var workspace in workspaces)
        {
            found.AddRange(await _earlier.OfAsync(workspace, shown, ct).ConfigureAwait(false));
        }

        return [.. found.OrderByDescending(c => c.LastUsedAt)];
    }

    public async Task<ChatRead?> EarlierOnScreenAsync(CancellationToken ct)
    {
        var (read, listed) = await _ui.InvokeAsync(() => (_yard.ReadWithNoRow, _yard.ListedChats), UiTimeout, ct).ConfigureAwait(false);
        if (read is not { } shown)
        {
            return null;
        }

        var hidden = listed.Contains(shown.Chat, StringComparer.OrdinalIgnoreCase);
        if (_sessionOf(shown.Chat)?.Title is { Length: > 0 } title)
        {
            return new ChatRead(shown.Chat, title, hidden);
        }

        var earlier = _earlier is null ? [] : await _earlier.OfAsync(shown.Workspace, [], ct).ConfigureAwait(false);
        return new ChatRead(shown.Chat, earlier.FirstOrDefault(c => string.Equals(c.Id, shown.Chat, StringComparison.OrdinalIgnoreCase))?.Title ?? (hidden ? "a chat" : "a closed chat"), hidden);
    }

    public async Task<IReadOnlyList<YardChat>> ChatsAsync(CancellationToken ct)
    {
        var rows = await _ui.InvokeAsync(() => _yard.Tiles
            .SelectMany(tile => tile.Chats.Select(row => (tile.Workspace, Row: new Row(row.SessionId, row.Title, row.State, row.NeedsUser,
                row.StateSince, row.ElapsedText, row.LastToolName, row.ContextFill, row.HasTab,
                _yard.IsOnScreen(tile.Workspace.Id, row.SessionId)))))
            .DistinctBy(r => r.Row.Id, StringComparer.OrdinalIgnoreCase) // its readers look chats up by their id: one named twice held up all of Raven's news (#522)
            .ToList(), UiTimeout, ct).ConfigureAwait(false);

        return rows.Select(r =>
            {
                var snapshot = _sessionOf(r.Row.Id);
                var runsHere = _runsHere(r.Row.Id);
                return new YardChat(r.Row.Id, r.Row.Title, r.Workspace.Id, r.Workspace.Name, r.Row.State, r.Row.NeedsYou, r.Row.StateSince,
                    r.Row.StateFor, snapshot?.Model, r.Row.LastTool, r.Row.ContextFill, snapshot?.LastNotification, snapshot?.Cwd, _isVoice(r.Row.Id),
                    runsHere ? null : _sendNameOf(r.Row.Id), r.Workspace.Number, r.Row.HasTab, snapshot?.TurnOverAt is not null, snapshot?.KeepAliveTurn == true,
                    LastUsedAt(snapshot), snapshot?.TurnFailed == true, _isForIssues(r.Row.Id), r.Row.OnScreen, runsHere,
                    runsHere ? _closingCosts(r.Row.Id) : null, runsHere && _isBusyHere(r.Row.Id),
                    snapshot is { KeepAliveTurn: false } ? snapshot.TurnStartedAt : null);
            })
            .ToList();
    }

    /// <summary>
    /// The later of the chat's last use, as its hooks told it, and its last request that was a use, as its transcript did
    /// (<see cref="YardChat.LastUsedAt"/>): a turn taken while the app was closed is told by its transcript alone. Its very last request can be a
    /// keep-alive ping's (#386), which <see cref="SessionSnapshot.LastUseRequestAt"/> leaves out.
    /// </summary>
    private static DateTimeOffset? LastUsedAt(SessionSnapshot? chat)
    {
        var request = chat?.LastUseRequestAt;
        return request is null || chat!.LastUseAt > request ? chat?.LastUseAt : request;
    }

    /// <summary>
    /// The folders its .code-workspace file lists, the root first: the root is the tile's folder even when the file lists
    /// only folders below it. The root alone when there is no file or it cannot be read now.
    /// </summary>
    internal static IReadOnlyList<YardFolder> FoldersOf(Workspace workspace, Func<string, IReadOnlyList<WorkspaceFolder>?> foldersOf)
    {
        var root = new YardFolder(WorkspaceProbe.FolderName(workspace.RootPath), workspace.RootPath);
        if (workspace.WorkspaceFile is not { } file || foldersOf(file) is not { Count: > 0 } folders)
        {
            return [root];
        }

        var listed = folders.Select(f => new YardFolder(f.Label, f.Path)).ToList();
        var rootKey = PathNormalizer.Normalize(workspace.RootPath);
        var rootListed = listed.FindIndex(f => PathNormalizer.Normalize(f.Path) == rootKey);
        if (rootListed < 0)
        {
            return [root, .. listed];
        }

        // Named as the file names it, and first.
        return [listed[rootListed], .. listed.Where((_, i) => i != rootListed)];
    }

    private sealed record Row(string Id, string Title, SessionState State, bool NeedsYou, DateTimeOffset StateSince, string StateFor, string? LastTool,
        double ContextFill, bool HasTab, bool OnScreen);
}
