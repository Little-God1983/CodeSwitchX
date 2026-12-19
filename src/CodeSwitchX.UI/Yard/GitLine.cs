using System.Diagnostics.CodeAnalysis;
using CodeSwitchX.Core.ComfyRegistry;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// One repository's line on a tile: its branch and the git state pill. A workspace file that lists folders in several
/// repositories gets a line per repository, each named after its folder; a tile with one repository leaves the name out.
/// </summary>
/// <param name="Folder">The folder's name, as the workspace file gives it or its own; null on a tile with a single line.</param>
/// <param name="DirtyCount">Files with uncommitted changes; null when git could not tell.</param>
/// <param name="Path">The folder, full path: the tooltip shows it, so two folders with the same name tell apart. Null before the first git round.</param>
/// <param name="Issues">The repository's open issues; null when there are none or nothing is known yet.</param>
/// <param name="PullRequests">The repository's open pull requests; null when there are none or nothing is known yet.</param>
/// <param name="IsRepository">The folder is in a repository of its own, whether or not its branch could be read; false before the first git round and when there is no repository. A repository whose branch cannot be read shows "no git" and keeps its pills.</param>
/// <param name="GitDir">The checkout's git directory, full path (#412): two lines with the same one are one checkout, whatever their folders. Null when git could not tell.</param>
/// <param name="GitHub">What was last read on GitHub for the line's repository, whatever its counts: with nothing open there are no pills, but the line still opens the panel (#406). Null when the repository is not on GitHub or has not been read.</param>
/// <param name="StableBuild">The repository's stable-build scripts (#423), which the tile's menu builds and runs; null when it has none.</param>
/// <param name="Head">The commit the checkout is at, the full hash (#426); null when git could not tell.</param>
/// <param name="BehindAgainst">The commit of the line's branch on GitHub (#426, #428) that <paramref name="Behind"/> was worked out against; null when the line was not compared. One that differs from what <paramref name="GitHub"/> has now says <paramref name="Behind"/> is out of date.</param>
/// <param name="Behind">The line lacks commits GitHub has on its branch (#426, #428), as of the last read of GitHub; null when it is not behind, its branch is not on GitHub, or nothing is known.</param>
/// <param name="TrackedChanges">Of <paramref name="DirtyCount"/>, the files git tracks: what a pull stops at (#429). Null when git could not tell.</param>
/// <param name="ChangedFiles">The files <paramref name="DirtyCount"/> counts, for the panel's Changes tab (#444). Null when git could not tell.</param>
/// <param name="Stable">The installed stable build of <paramref name="StableBuild"/>'s app and whether it is behind GitHub's default branch (#452); null without scripts or a marker path.</param>
/// <param name="Busy">What runs for the line right now (#441), kept up to date by the Yard; the same object for every line of the folder. Null outside a repository.</param>
/// <param name="Pack">The ComfyUI pack the repository publishes to the Comfy registry (#481); null when it is none.</param>
/// <param name="Registry">What the Comfy registry was last read to hold of <paramref name="Pack"/> (#481); null without a pack, or before the first read.</param>
public sealed record GitLine(string? Folder, string? Branch, int? DirtyCount, string? Path = null, GitHubPill? Issues = null, GitHubPill? PullRequests = null, bool IsRepository = false, RepoActivity? GitHub = null, string? GitDir = null,
    StableBuildRepo? StableBuild = null, string? Head = null, GitBehind? Behind = null, string? BehindAgainst = null, int? TrackedChanges = null, ChangedFileList? ChangedFiles = null,
    StableBuildStatus? Stable = null, GitLineBusy? Busy = null, ComfyPack? Pack = null, ComfyRegistryStatus? Registry = null)
{
    /// <summary>
    /// <see cref="Stable"/> was worked out against another head of GitHub's default branch than GitHub has now, or not at all (#452): git
    /// must be asked again. Only for a build whose commit is known, and with something read on GitHub. A build git gave no answer for was
    /// looked at against that head all the same: asking again for the same head would give none either.
    /// </summary>
    internal bool StableIsOutOfDate => Stable is { BuiltFrom: not null } s && GitHub?.DefaultHead?.Sha is { } head && head != s.LookedAt;

    /// <summary>The state pill opens the Changes tab (#444): it says "N changed", and the line has the repository panel the tab is in.</summary>
    public bool HasChangesToShow => GitHub is not null && DirtyCount > 0;

    /// <summary>Before the first git round: "no git" and no pill.</summary>
    public static readonly GitLine Unknown = new(null, null, null);

    public string BranchText => Branch ?? "no git";

    /// <summary>Between the folder's name and the branch; empty on a tile with a single line.</summary>
    public string Separator => Folder is null ? string.Empty : " · ";

    /// <summary>The whole line, untrimmed; what the tests read.</summary>
    public string Text => Folder + Separator + BranchText;

    /// <summary>The whole line, and the folder's path under it.</summary>
    public string ToolTipText => Path is null ? Text : $"{Text}\n{Path}";

    /// <summary>
    /// The commit this line is compared with (#426): where its branch stands on GitHub, the default one (#426) or another (#428), for a line
    /// that knows its own commit; null for any other line, and for a branch GitHub has not got or was not asked about, which is never behind.
    /// </summary>
    internal static GitHubHead? ComparedHead(GitLine line, RepoActivity? activity) =>
        line is { IsRepository: true, Path: not null, Branch: { } branch, Head: not null } ? activity?.HeadOf(branch) : null;

    /// <summary>
    /// <see cref="Behind"/> was worked out against another commit than GitHub has for the line now, or not at all: git must be asked
    /// again. Told by the line itself, not by comparing two reads of GitHub: a git round can show the new read beside the old answer.
    /// </summary>
    internal bool BehindIsOutOfDate => ComparedHead(this, GitHub)?.Sha != BehindAgainst;

    /// <summary>
    /// What <paramref name="before"/>, this folder's line as last shown, holds answers for this line too: the same commit here, the same
    /// commit on GitHub. Git is then not asked again, round after round: the same two commits give the same answer, and counting a
    /// large history every 30 s would hold up the round.
    /// </summary>
    internal bool IsAnsweredBy([NotNullWhen(true)] GitLine? before, string onGitHub) => SameCommitsAs(before, onGitHub);

    /// <summary>
    /// The line with git's answer against <paramref name="onGitHub"/>. An answer git did not give keeps what <paramref name="before"/>
    /// knew of the same two commits ("12 behind" does not turn "clean" because git ran out of time once). Where GitHub's commit moved on
    /// meanwhile, a checkout that was behind and has not moved still is, by a count nobody knows. Otherwise, and in that case too, the
    /// line is left not compared, to be asked again next round.
    /// </summary>
    internal GitLine WithBehind(BehindAnswer answer, GitLine? before, string onGitHub) =>
        answer.Known ? this with { Behind = answer.Behind, BehindAgainst = onGitHub }
        : SameCommitsAs(before, onGitHub) ? this with { Behind = before.Behind, BehindAgainst = onGitHub }
        : before is { Behind: not null } && before.Head == Head ? this with { Behind = new GitBehind(null), BehindAgainst = null }
        : this with { Behind = null, BehindAgainst = null };

    private bool SameCommitsAs([NotNullWhen(true)] GitLine? before, string onGitHub) => before is not null && before.Head == Head && before.BehindAgainst == onGitHub;

    /// <summary>
    /// The state pill: "clean" or "3 changed". A line that is behind GitHub is not clean (#426), so it has none for no changed files; nor
    /// has one that is still to be compared with GitHub's commit (#429): git gave no answer yet, and "clean" would be made up.
    /// </summary>
    public string? GitStateLabel => Label(DirtyCount, Behind is not null || BehindUnknown);

    /// <summary>
    /// The line is to be compared with a commit GitHub has, and is not yet (#429): git gave no answer, GitHub was read after git, or it moved
    /// on since git compared the line with the commit before. A
    /// line on a branch GitHub has not got, or with nothing read on GitHub, has nothing to be compared with, and this is false.
    /// </summary>
    internal bool BehindUnknown => Behind is null && ComparedHead(this, GitHub) is { } head && head.Sha != BehindAgainst;

    /// <summary>The second pill (#426): "12 behind", or "behind" where the count cannot be told; null when the line is not behind.</summary>
    public string? BehindLabel => Behind switch
    {
        null => null,
        { Commits: { } commits } => $"{commits} behind",
        _ => "behind",
    };

    /// <summary>The behind pill's tooltip: what it means and where the pull is. The same words in Raven's chat header, where the line is no button.</summary>
    public string? BehindToolTip => Behind is null ? null
        : $"GitHub's {BranchText} has {CommitsText(Behind.Commits)} this checkout lacks. "
            // The panel's Pull goes to the default branch (#407); another one is pulled where it is checked out (#428).
            + (GitHub is { DefaultBranch: { } main } && Branch != main
                // Beside commits of its own (#435): a fast-forward cannot bring them, a merge or a rebase does.
                ? (Behind.WentApart ? $"It has commits of its own too: pull {BranchText} with a merge or a rebase." : $"Pull {BranchText} to bring it up to date.")
                : $"In the Yard, click the line and press Pull {BranchText}.");

    /// <summary>Both pills in words, for Raven: "clean", "3 changed", "12 behind", "3 changed, 12 behind"; null when neither says anything.</summary>
    public string? GitStateText => (GitStateLabel, BehindLabel) switch
    {
        ({ } state, { } behind) => $"{state}, {behind}",
        var (state, behind) => state ?? behind,
    };

    /// <summary>"1 commit", "12 commits", or "commits" where the count is not known.</summary>
    internal static string CommitsText(int? commits) => commits switch
    {
        null => "commits",
        1 => "1 commit",
        var n => $"{n} commits",
    };

    /// <summary>What a click on the line does, for a screen reader; null when the line is not on GitHub.</summary>
    public string? OpenGitHubText => GitHub is not { } activity ? null
        : GitHubPanelViewModel.DefaultTab(activity) == PanelTab.Graph ? $"Open the commit graph of {activity.Repo.Name}"
        : $"Open issues and pull requests of {activity.Repo.Name}";

    /// <summary>
    /// "clean", or how many files have uncommitted changes (edited, staged or new). Null when git could not tell, so no
    /// pill: a made-up "clean" would hide changes. And null for no changed files on a branch that is <paramref name="behind"/>
    /// GitHub (#426): "clean" stands only where nothing is left to do.
    /// </summary>
    public static string? Label(int? dirtyCount, bool behind = false) => dirtyCount switch
    {
        null => null,
        0 => behind ? null : "clean",
        var n => $"{n} changed",
    };
}
