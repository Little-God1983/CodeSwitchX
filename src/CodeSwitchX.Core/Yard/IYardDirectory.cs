using CodeSwitchX.Core.Sessions;

namespace CodeSwitchX.Core.Yard;

/// <summary>
/// What the Yard shows, read for someone who cannot see it: Raven's brain, through the MCP tools. It reports the board as
/// it stands, the same chats and git lines, so an answer never contradicts the screen. Read-only.
/// </summary>
public interface IYardDirectory
{
    /// <summary>Every workspace on the board, in the order it shows them.</summary>
    Task<IReadOnlyList<YardWorkspace>> WorkspacesAsync(CancellationToken ct);

    /// <summary>Every chat the board shows a row for, each once.</summary>
    Task<IReadOnlyList<YardChat>> ChatsAsync(CancellationToken ct);

    /// <summary>The conversations that have no row any more and can be opened again (#548), the latest used first: a workspace's, or for null every one's.</summary>
    Task<IReadOnlyList<EarlierChat>> EarlierChatsAsync(Guid? workspaceId, CancellationToken ct);

    /// <summary>The chat the user has in front of them when the board has no row for it: an earlier one that they only read (#548), or one it hides. Null when there is none.</summary>
    Task<ChatRead?> EarlierOnScreenAsync(CancellationToken ct);
}

/// <summary>A chat that is read and has no row on the board (#548).</summary>
/// <param name="Hidden">It is no earlier chat, and is not opened again as one: it is idle, and the Yard hides those after a while.</param>
public sealed record ChatRead(string Id, string Title, bool Hidden = false);

/// <param name="Folders">The folders a .code-workspace file lists, the root first; just the root for a folder workspace.</param>
/// <param name="Git">One line per repository, as the tile shows them; the root's first.</param>
/// <param name="Number">The workspace's number, shown on its tile (<see cref="Workspaces.Workspace.Number"/>).</param>
/// <param name="OpensIn">Where it opens, "VS Code" or "CodeSwitchX", when the user gave it a place of its own (#520); null when it opens as Settings say.</param>
/// <param name="OnScreen">The user has it in front of them now (#534), in its VS Code or on the app's own page. At most one is.</param>
public sealed record YardWorkspace(Guid Id, string Name, string Track, string RootPath, IReadOnlyList<YardFolder> Folders,
    IReadOnlyList<YardGitLine> Git, int Number = 0, string? OpensIn = null, bool OnScreen = false);

/// <param name="Name">What the workspace file calls the folder, else its own name.</param>
public sealed record YardFolder(string Name, string Path);

/// <param name="Folder">The folder's name on a tile with several repositories; null on a tile with one.</param>
/// <param name="Branch">Null when the folder is no repository, or before the first git check.</param>
/// <param name="Changes">"clean", "3 changed", "12 behind" (GitHub has commits the checkout lacks, #426) or "3 changed, 12 behind"; null when git could not tell.</param>
public sealed record YardGitLine(string? Folder, string? Branch, string? Changes);

/// <param name="Workspace">The name of the workspace whose tile shows the chat.</param>
/// <param name="StateFor">How long it has been in its state, as the row shows it ("5m", "1h 02m").</param>
/// <param name="ContextFill">How full its context window is, 0 to 1.</param>
/// <param name="Voice">Raven started it while the app runs.</param>
/// <param name="SendName">
/// The name another Claude session messages it by while its VS Code tab is open; null when it is not open in one (closed,
/// or run in a terminal or by <c>claude -p</c>), nor for one that runs in CodeSwitchX (<paramref name="RunsHere"/>).
/// </param>
/// <param name="WorkspaceNumber">The number of the workspace whose tile shows the chat.</param>
/// <param name="HasTab">
/// VS Code lists a tab of it in the workspace's window (#297), running or not; false for one closed and kept greyed, one run
/// elsewhere, and one whose tab VS Code has not written down yet.
/// </param>
/// <param name="WaitsOnJobs">Its turn is over and only a background job keeps it Working (#332): it sits at its input prompt.</param>
/// <param name="KeepAliveTurn">Its current or last turn is the app's keep-alive ping (#386), not the user's.</param>
/// <param name="LastUsedAt">
/// When it was last used (#487), as its hooks told it, or its transcript of a turn no hook told of (the app was closed), whichever is
/// later; not by the app's keep-alive ping. Null when no use is known. A chat used after what is known of its last turn has had another.
/// </param>
/// <param name="TurnFailed">Its last turn ended on an API error (<see cref="SessionSnapshot.TurnFailed"/>), though it is idle like any that is done.</param>
/// <param name="ForIssues">
/// Raven keeps it for GitHub issues (#507): it started the chat, in this run of the app or an earlier one, and the chat was given jobs for issues and nothing else.
/// </param>
/// <param name="OnScreen">The user has it in front of them now, in the app's project view (#517): what they mean by "this chat". At most one is.</param>
/// <param name="RunsHere">It runs in CodeSwitchX (#530), at work or at rest: the app tells it something (<see cref="IYardActions.PlaceOrdersAsync"/>), not SendMessage.</param>
/// <param name="ClosingCosts">
/// What is lost when it is closed, which the user is to say yes to first: a message written in it and not sent. Null for nothing: it can be opened again (#548).
/// </param>
/// <param name="IsBusyHere">
/// It runs in CodeSwitchX, and has something at work or a message on its way, whatever its state on the Yard: that is told by its hooks, which come later, and
/// knows a command left running as idle.
/// </param>
/// <param name="AskedAt">When it was last asked something, by its hooks (#534): the work was in the user's hands then, however long the turn has run since. Null when that is not known.</param>
public sealed record YardChat(string Id, string Title, Guid WorkspaceId, string Workspace, SessionState State, bool NeedsYou, DateTimeOffset StateSince,
    string StateFor, string? Model, string? LastTool, double ContextFill, string? LastNotification, string? Cwd, bool Voice = false,
    string? SendName = null, int WorkspaceNumber = 0, bool HasTab = false, bool WaitsOnJobs = false, bool KeepAliveTurn = false,
    DateTimeOffset? LastUsedAt = null, bool TurnFailed = false, bool ForIssues = false, bool OnScreen = false, bool RunsHere = false,
    string? ClosingCosts = null, bool IsBusyHere = false, DateTimeOffset? AskedAt = null);
