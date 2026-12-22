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
    /// What a name means to a tool that looks at a repository: a workspace, a folder it lists, or a line of its tile. A repository below a plain
    /// folder has a line and is no folder of the workspace's (#398): <see cref="OneWorkspaceAsync"/> does not find it, or takes a workspace for it
    /// that only looks like it (review of #488). All are matched and ranked alike, and as there more than one equally good is a question back, none
    /// an error.
    /// </summary>
    /// <param name="folderApart">The folder is named apart: of one workspace, which of its folders and lines the name fits does not matter then.</param>
    /// <returns>Folder is the name of the folder or line that is meant; null for the workspace itself.</returns>
    public static async Task<(YardWorkspace Workspace, string? Folder)> OnePlaceAsync(IYardDirectory yard, string name, bool folderApart, CancellationToken ct)
    {
        var places = (await yard.WorkspacesAsync(ct).ConfigureAwait(false)).SelectMany(PlacesOf).ToList();
        var best = WorkspaceMatcher.Best(WorkspaceMatcher.Find(name, places.Select(p => p.ToMatch)));
        var fits = best.Select(m => places.First(p => ReferenceEquals(p.ToMatch, m.Workspace))).ToList();

        // A workspace's own name is the workspace. In full it comes before whatever else is called so: a repository can be on the Yard as a workspace
        // and as a line of another one, and asked back which is meant, the user could only say the name again. In part, before what is in it.
        var own = fits.Where(p => p.Folder is null).ToList();
        if (own.Count > 0)
        {
            fits = best[0].Score >= 1 ? own : [.. fits.Where(p => p.Folder is null || own.All(o => o.Workspace.Id != p.Workspace.Id))];
        }

        if (folderApart)
        {
            fits = [.. fits.DistinctBy(p => p.Workspace.Id)];
        }

        return fits switch
        {
            [var one] => (one.Workspace, one.Folder),
            [] => throw NoneFits(name),
            _ => throw SeveralFit(name, fits.Select(p => p.Folder is null ? p.Workspace.Name : $"{p.Folder} in {p.Workspace.Name}")),
        };
    }

    /// <summary>
    /// The one of <paramref name="workspace"/>'s folders a name means, matched and ranked as <see cref="OnePlaceAsync"/> has it; null when none
    /// fits, and more than one equally good is a question back.
    /// </summary>
    public static YardFolder? OneFolder(YardWorkspace workspace, string name)
    {
        // Called exactly so, before one that is called so on the disk only: this is the name the tile shows and the tools give out.
        var fits = workspace.Folders.Where(f => f.Name == name).ToList();
        if (fits.Count == 0)
        {
            fits = [.. WorkspaceMatcher.Best(WorkspaceMatcher.Find(name, workspace.Folders.Select(f => AsWorkspace(workspace, f.Name, [f])))).Select(m => m.Workspace.Folders[0])];
        }

        return fits switch
        {
            [var one] => one,
            [] => null,
            _ => throw SeveralFit(name, fits.Select(f => $"{f.Name} in {workspace.Name}")),
        };
    }

    /// <summary>Something on the Yard a name can mean.</summary>
    /// <param name="Folder">The name of a folder or line of the workspace; null for the workspace itself.</param>
    /// <param name="ToMatch">It as the matcher takes it, which knows workspaces only: one that goes by its names and no others.</param>
    private sealed record Place(YardWorkspace Workspace, string? Folder, YardWorkspace ToMatch);

    /// <summary>
    /// The workspace, by its own name or its number; each line of its tile that has a name; and each folder it lists that no line is called as. A
    /// folder goes by the name the workspace file gives it, which its line has too, and by its own.
    /// </summary>
    private static IEnumerable<Place> PlacesOf(YardWorkspace workspace)
    {
        var lines = workspace.Git.Select(l => l.Folder).OfType<string>().ToList();
        return
        [
            new(workspace, null, workspace with { Folders = [] }),
            .. lines.Concat(workspace.Folders.Select(f => f.Name).Except(lines))
                .Select(name => new Place(workspace, name, AsWorkspace(workspace, name, [.. workspace.Folders.Where(f => f.Name == name)]))),
        ];
    }

    /// <summary>A folder or line for the matcher: a workspace of that name, without the number, which means the workspace it is in.</summary>
    private static YardWorkspace AsWorkspace(YardWorkspace workspace, string name, IReadOnlyList<YardFolder> folders) =>
        workspace with { Name = name, Folders = folders, Number = 0 };

    private static McpException NoneFits(string? name) => new($"No workspace matches '{name}'. list_workspaces lists them all.");

    private static McpException SeveralFit(string? name, IEnumerable<string> which) => new($"'{name}' fits {string.Join(" and ", which)} equally. Ask the user which one.");
}
