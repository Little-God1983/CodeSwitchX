using CodeSwitchX.Core.Yard;
using ModelContextProtocol;

namespace CodeSwitchX.Ingest.Mcp;

/// <summary>
/// How a tool finds what it is about: the workspace, by the name the user gave it or as the window of the Raven chat it is called from, and for one
/// that looks at a repository also the folder in it. What is not found is an error in words the brain can repeat.
/// </summary>
internal static class YardLookup
{
    /// <summary>The window of the Raven chat the call comes from; null in chat 0, the Yard. One gone from the Yard is an error that says so.</summary>
    public static async Task<YardWorkspace?> WindowAsync(IYardDirectory yard, ChatScope? scope, CancellationToken ct) => scope?.WorkspaceId is { } id
        ? (await yard.WorkspacesAsync(ct).ConfigureAwait(false)).FirstOrDefault(w => w.Id == id)
            ?? throw new McpException("The window of the chat the user is in is not on the Yard any more. Ask which workspace they mean.")
        : null;

    /// <summary>The one workspace a name means; more than one equally good is a question back, none an error.</summary>
    public static async Task<WorkspaceMatch> OneWorkspaceAsync(IYardDirectory yard, string? name, CancellationToken ct)
    {
        var workspaces = await yard.WorkspacesAsync(ct).ConfigureAwait(false);
        var best = WorkspaceMatcher.Best(WorkspaceMatcher.Find(name ?? "", workspaces));
        return best switch
        {
            [var one] => one,
            [] => throw NoneFits(name),
            _ => throw SeveralFit(name, best.Select(m => m.Workspace.Name)),
        };
    }

    /// <summary>
    /// What a name means to a tool that looks at a repository: a workspace, or a folder of one. The lines of its tile count as its folders, matched
    /// and ranked like those it lists: a repository below a plain folder has a line and is not listed (#398), so <see cref="OneWorkspaceAsync"/>
    /// does not find it, or takes a workspace for it that only looks like it (review of #488). More than one equally good is a question back here
    /// too, none an error.
    /// </summary>
    /// <param name="folderApart">The folder is named apart, so only the workspace is asked for.</param>
    /// <returns>Folder is what the tile or the workspace calls the folder that is meant; null for the workspace itself, and always when the folder is named apart.</returns>
    public static async Task<(YardWorkspace Workspace, string? Folder)> OnePlaceAsync(IYardDirectory yard, string name, bool folderApart, CancellationToken ct)
    {
        var workspaces = await yard.WorkspacesAsync(ct).ConfigureAwait(false);
        var best = WorkspaceMatcher.Best(WorkspaceMatcher.Find(name, workspaces.Select(w => w with { Folders = WithLines(w) })));

        // In full, a workspace's own name is that workspace, whatever folder of another one is called so too: a repository can be on the Yard as a
        // workspace and on another one's tile, and asked back which is meant, the user could only say the name again.
        best = Preferring(best, m => m.Score >= 1 && IsOwn(m));
        var fits = best.SelectMany(FoldersMeant, (match, folder) => (match.Workspace, Folder: folder)).ToList();
        return fits switch
        {
            [var one] => (workspaces.First(w => w.Id == one.Workspace.Id), one.Folder),
            [] => throw NoneFits(name),
            _ => throw SeveralFit(name, fits.Select(f => f.Folder is null ? f.Workspace.Name : $"{f.Folder} in {f.Workspace.Name}")),
        };

        IEnumerable<string?> FoldersMeant(WorkspaceMatch match) => folderApart || IsOwn(match) ? [null] : Fitting(match.Workspace, name).Select(f => (string?)f.Name);
    }

    /// <summary>The one folder of a workspace a name means; null when none fits, and more than one equally good is a question back.</summary>
    public static YardFolder? OneFolder(YardWorkspace workspace, string name) => Fitting(workspace, name) switch
    {
        [var one] => one,
        [] => null,
        var several => throw SeveralFit(name, several.Select(f => $"{f.Name} in {workspace.Name}")),
    };

    /// <summary>
    /// The folders of a workspace a name fits best, matched and ranked as workspaces are. One called exactly so stands alone, so a name the tools
    /// gave out, in a question too, leads back to its folder. Of those that fit alike, the ones shown by that name come before the ones that only
    /// have it on the disk.
    /// </summary>
    private static IReadOnlyList<YardFolder> Fitting(YardWorkspace workspace, string name)
    {
        var exact = workspace.Folders.Where(f => f.Name == name).ToList();
        if (exact.Count > 0)
        {
            return exact;
        }

        // To the matcher each is a workspace that has the folder's name for its own; the number is not the folder's.
        var best = WorkspaceMatcher.Best(WorkspaceMatcher.Find(name, workspace.Folders.Select(f => workspace with { Name = f.Name, Folders = [f], Number = 0 })));
        return [.. Preferring(best, IsOwn).Select(m => m.Workspace.Folders[0])];
    }

    /// <summary>The match is by the workspace's own name or number, not by a folder's.</summary>
    private static bool IsOwn(WorkspaceMatch match) => match.MatchedName == match.Workspace.Name;

    /// <summary>The matches that come first by <paramref name="first"/>, or all of them when none does.</summary>
    private static IReadOnlyList<WorkspaceMatch> Preferring(IReadOnlyList<WorkspaceMatch> matches, Func<WorkspaceMatch, bool> first) =>
        matches.Where(first).ToList() is { Count: > 0 } preferred ? preferred : matches;

    /// <summary>
    /// A workspace's folders with the lines of its tile among them, to match a name with: each line that has a name, as the folder listed by that
    /// name where there is one (it may have another on the disk), and each folder listed that no line is called as. The board does not say where a
    /// line that is not listed is, so that one has no path.
    /// </summary>
    private static IReadOnlyList<YardFolder> WithLines(YardWorkspace workspace)
    {
        var lines = workspace.Git.Select(l => l.Folder).OfType<string>().ToList();
        return
        [
            .. lines.Select(line => workspace.Folders.FirstOrDefault(f => f.Name == line) ?? new YardFolder(line, "")),
            .. workspace.Folders.ExceptBy(lines, f => f.Name),
        ];
    }

    private const string NoneFitsStart = "No workspace matches '";

    private static McpException NoneFits(string? name) => new($"{NoneFitsStart}{name}'. list_workspaces lists them all.");

    /// <summary>The error is that a name fits no workspace, not that it fits several: a caller with another reading of the name may try that.</summary>
    public static bool SaysNoneFits(McpException error) => error.Message.StartsWith(NoneFitsStart, StringComparison.Ordinal);

    private static McpException SeveralFit(string? name, IEnumerable<string> which) => new($"'{name}' fits {string.Join(" and ", which)} equally. Ask the user which one.");
}
