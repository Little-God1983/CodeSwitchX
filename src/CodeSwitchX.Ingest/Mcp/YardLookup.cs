using CodeSwitchX.Core.Yard;
using ModelContextProtocol;

namespace CodeSwitchX.Ingest.Mcp;

/// <summary>
/// How a tool finds what it is about: the workspace, by the name the user gave it or as the window of the Raven chat it is called from, and for one
/// that looks at a repository also the folder in it. What is not found is an error in words the brain can repeat.
/// </summary>
internal static class YardLookup
{
    /// <summary>What stands between a folder and its workspace, in the tools' answers too: "docs in Harbor".</summary>
    private const string PlainIn = " in ";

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
    /// What a name means to a tool that looks at a repository, or keeps a note about one: a workspace, or a folder of one. The lines of its tile count
    /// as its folders, matched and ranked like those it lists: a repository below a plain folder has a line and is not listed (#398), so
    /// <see cref="OneWorkspaceAsync"/> does not find it, or takes a workspace for it that only looks like it (review of #488). More than one equally
    /// good is a question back here too, none an error.
    /// </summary>
    /// <param name="folderApart">The folder is named apart, or does not matter, so only the workspace is asked for.</param>
    /// <returns>
    /// Folder is what the tile or the workspace calls the folder that is meant, or what "Lighthouse in Marina" says it is, which may be none it has;
    /// null for the workspace itself, and always when the folder is named apart.
    /// </returns>
    public static async Task<(YardWorkspace Workspace, string? Folder)> OnePlaceAsync(IYardDirectory yard, string name, bool folderApart, CancellationToken ct)
    {
        var workspaces = await yard.WorkspacesAsync(ct).ConfigureAwait(false);

        // "Lighthouse in Marina" is what the tools call a repository on a tile with several, in their answers and in the question "which one?": given
        // back as the workspace, it is the folder and then the workspace.
        var places = SaidAsPlace(name);

        // It is that before anything else when what follows the "in" is one workspace's full name, also after an article: a long name makes up most of such a
        // place, which as a whole looked like that name alone. "docs in LighthouseKeeper" was the workspace, without a word about docs, and a folder that two
        // have was asked back each time (review of #490); "docs in the LighthouseKeeper" still was (#498). Not when the "in" is a part of another name.
        foreach (var said in places)
        {
            // An article that workspaces have in their own name belongs to it.
            var its = CalledInFull(said.Its).Count == 0 ? WithoutArticle(said.Its) ?? said.Its : said.Its;
            if (CalledInFull(its) is [var called] && !IsInAName(said, its, called.Workspace))
            {
                return (workspaces.First(w => w.Id == called.Workspace.Id), folderApart ? null : said.Folder);
            }
        }

        // Else the whole is one name, a workspace's or a folder's, maybe misheard ("tied in port"). A workspace found by it is meant without a folder.
        if (Place(workspaces, name, folderApart) is { } place)
        {
            return place;
        }

        // Else it is the folder and then the workspace all the same, said in any way that finds one: by a part of its name, or its number.
        foreach (var said in places)
        {
            if (Place(workspaces, said.Its, folderApart: true) is { } found)
            {
                return (found.Workspace, folderApart ? null : said.Folder);
            }
        }

        throw NoneFits(places is [var first, ..] ? first.Its : name);

        // The "in" belongs to something's full name, and does not stand between a folder and a workspace: "boats in the marina" and "boats im marina" are the
        // workspace Boats in Marina. Behind other words too, as in "the Boats in the Harbor" and "docs im Haus im Wald": these were found before an article
        // and an "im" counted, and are found still (#498). A plain "docs in Harbor" counted then as well, and is taken as it was: for a name only when all of
        // it is one.
        bool IsInAName(SaidPlace said, string its, YardWorkspace workspace)
        {
            if (said.In == PlainIn && its == said.Its)
            {
                return IsCalled(name);
            }

            var words = said.Folder.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return Enumerable.Range(0, words.Length).Select(first => string.Join(' ', words[first..]))
                .Any(start => IsCalled(start + said.In + said.Its) || IsCalled(start + PlainIn + its))
                // Nor when the whole found only others, by a part of their name or with a little word said otherwise ("Haus in dem Wald" is Haus im Wald), and the
                // workspace has no folder like the one said. Where it found this one as well, which is said by its full name, it is this one: a repository can be on
                // another one's tile too, and asked back which is meant, the user could only say the name again. What follows an "in" that stands before this one is
                // looked at like the whole: "docs in Hans im Wald" is a folder of Haus im Wald.
                || (Fitting(workspace, said.Folder).Count == 0 && places.Where(p => p.Folder.Length < said.Folder.Length).Select(p => p.Its).Prepend(name)
                    .Any(whole => Best(workspaces, whole) is { Count: > 0 } found && found.All(m => m.Workspace.Id != workspace.Id)));
        }

        // A workspace or a folder has this for its full name.
        bool IsCalled(string whole) => Best(workspaces, whole).Any(InFull);

        // The workspaces with this for their own full name. Not for their number: "all in one" is no folder of the first.
        List<WorkspaceMatch> CalledInFull(string workspace) => [.. Best(workspaces.Select(w => w with { Number = 0 }), workspace).Where(IsOwnInFull)];
    }

    /// <summary>A name said as a place, "docs in the Harbor".</summary>
    /// <param name="Folder">What stands before the "in".</param>
    /// <param name="In">The "in", with a space on either side; in German it can have the article in it, "im" (in dem).</param>
    /// <param name="Its">What follows it: the workspace, as it is said.</param>
    private sealed record SaidPlace(string Folder, string In, string Its);

    /// <summary>
    /// The ways to take a name for a place, at its last "in" and at its last "im"; none for a name with neither. The "in" comes first, as the "im" may be
    /// a part of the workspace's own name: "docs in Haus im Wald".
    /// </summary>
    private static List<SaidPlace> SaidAsPlace(string name)
    {
        List<SaidPlace> places = [];
        foreach (var word in (string[])[PlainIn, " im "])
        {
            var at = name.LastIndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (at > 0)
            {
                places.Add(new SaidPlace(name[..at].Trim(), word, name[(at + word.Length)..].Trim()));
            }
        }

        return places;
    }

    /// <summary>A name without the article it is said with, in either of the user's two languages; null when none stands in front of it.</summary>
    private static string? WithoutArticle(string name) =>
        name.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var first, var rest]
            && first.ToLowerInvariant() is "the" or "a" or "an" or "der" or "die" or "das" or "dem" or "den" ? rest : null;

    /// <summary>The one place a name as a whole means; null when none fits, and more than one equally good is a question back.</summary>
    private static (YardWorkspace Workspace, string? Folder)? Place(IReadOnlyList<YardWorkspace> workspaces, string name, bool folderApart)
    {
        // In full, a workspace's own name is that workspace, whatever folder of another one is called so too: a repository can be on the Yard as a
        // workspace and on another one's tile, and asked back which is meant, the user could only say the name again.
        var best = Preferring(Best(workspaces, name), IsOwnInFull);
        var fits = best.SelectMany(FoldersMeant, (match, folder) => (match.Workspace, Folder: folder)).ToList();
        return fits switch
        {
            [var one] => (workspaces.First(w => w.Id == one.Workspace.Id), one.Folder),
            [] => null,
            _ => throw SeveralFit(name, fits.Select(f => f.Folder is null ? f.Workspace.Name : $"{f.Folder} in {f.Workspace.Name}")),
        };

        IEnumerable<string?> FoldersMeant(WorkspaceMatch match) => folderApart || IsOwn(match) ? [null] : Fitting(match.Workspace, name).Select(f => (string?)f.Name);
    }

    /// <summary>
    /// What the tile or the workspace calls the folder a name means, for a tool that needs only its name; one it does not have is an error that says
    /// which it has.
    /// </summary>
    public static string FolderName(YardWorkspace workspace, string name)
    {
        var folders = WithLines(workspace);
        return OneFolder(workspace with { Folders = folders }, name)?.Name
            ?? throw new McpException($"{workspace.Name} has no folder like '{name}'. Its folders: {string.Join(", ", folders.Select(f => f.Name))}.");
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

    /// <summary>The workspaces a name fits best, by their own names or their folders', the lines of their tiles among those.</summary>
    private static IReadOnlyList<WorkspaceMatch> Best(IEnumerable<YardWorkspace> workspaces, string name) =>
        WorkspaceMatcher.Best(WorkspaceMatcher.Find(name, workspaces.Select(w => w with { Folders = WithLines(w) })));

    /// <summary>What was said is the whole name, not one that only looks like it.</summary>
    private static bool InFull(WorkspaceMatch match) => match.Score >= 1;

    /// <summary>The match is by the workspace's own name or number, not by a folder's.</summary>
    private static bool IsOwn(WorkspaceMatch match) => match.MatchedName == match.Workspace.Name;

    private static bool IsOwnInFull(WorkspaceMatch match) => InFull(match) && IsOwn(match);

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

    private static McpException NoneFits(string? name) => new($"No workspace matches '{name}'. list_workspaces lists them all.");

    private static McpException SeveralFit(string? name, IEnumerable<string> which) => new($"'{name}' fits {string.Join(" and ", which)} equally. Ask the user which one.");
}
