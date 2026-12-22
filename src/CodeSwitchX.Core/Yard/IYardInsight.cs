using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Usage;
using CodeSwitchX.Core.Workspaces;

namespace CodeSwitchX.Core.Yard;

/// <summary>
/// What the Yard shows beyond the board itself, read for Raven's brain (#488): repositories, GitHub, limits. Read-only. Apart from
/// <see cref="IYardDirectory"/>, the board, because some of it costs a process: what the tiles hold in memory is given as they show it, so
/// an answer never contradicts the screen, and the rest is read when it is asked for.
/// </summary>
public interface IYardInsight
{
    /// <summary>The repositories of a workspace as its tile shows them now, the root's first; empty when the workspace is not on the Yard, or its folders have not been looked at yet.</summary>
    Task<IReadOnlyList<YardRepository>> RepositoriesAsync(Guid workspaceId, CancellationToken ct);

    /// <summary>
    /// The one of a workspace's <paramref name="repositories"/> that a folder without a line of its own is in: a tile shows a checkout once,
    /// under the first of its folders. Null for a folder in none of them.
    /// </summary>
    Task<YardRepository?> RepositoryOfAsync(string folder, IReadOnlyList<YardRepository> repositories, CancellationToken ct);

    /// <summary>A repository's latest commits on its checked-out branch, newest first (one git process); null when git gave no answer.</summary>
    Task<IReadOnlyList<RecentCommit>?> CommitsAsync(string path, int count, CancellationToken ct);

    /// <summary>Every open issue or pull request of a repository, read from GitHub now; null when it could not be read.</summary>
    Task<GitHubList?> OpenItemsAsync(RepoActivity repository, GitHubItemKind kind, CancellationToken ct);

    /// <summary>One pull request as GitHub has it now; null when it could not be read or is not there.</summary>
    Task<PullRequestState?> PullRequestAsync(RepoActivity repository, int number, CancellationToken ct);

    /// <summary>The plan limits as last read, and the tokens used today. Starts no reading of the limits.</summary>
    Task<YardUsage> UsageAsync(CancellationToken ct);
}

/// <summary>A line of a workspace's tile, whole: <see cref="YardGitLine"/> is the short of it the board gives.</summary>
/// <param name="Folder">The folder's name on a tile with several repositories; null on a tile with one.</param>
/// <param name="Path">The folder git is run in.</param>
/// <param name="IsRepository">False for a folder that is in no repository: its tile shows "no git".</param>
/// <param name="Branch">Null when the folder is no repository, or its branch cannot be read.</param>
/// <param name="State">"clean", "3 changed", "3 changed, 12 behind"; null when git could not tell or has not been asked yet.</param>
/// <param name="ChangedFiles">Null when git could not tell.</param>
/// <param name="GitHub">Null when the folder is not on GitHub, or GitHub has not been read yet.</param>
/// <param name="Stable">Null when the repository installs no stable build.</param>
public sealed record YardRepository(string? Folder, string Path, bool IsRepository, string? Branch, string? State,
    IReadOnlyList<ChangedFile>? ChangedFiles, RepoActivity? GitHub, YardStableBuild? Stable);

/// <summary>The installed stable build of a repository's app, as the tile's row shows it.</summary>
/// <param name="Name">What the tile calls the app.</param>
/// <param name="Version">The installed version; null for no build.</param>
/// <param name="State">"up to date", "outdated" or "no stable build", as the row's pill says it; "not compared with GitHub yet" where it has none.</param>
/// <param name="BuildBlocked">Why a build cannot run now; null when it can.</param>
public sealed record YardStableBuild(string Name, string? Version, string State, string? BuildBlocked);

/// <param name="Limits">Null when the limits were never read, or the last reading had none.</param>
/// <param name="LimitsReadAt">When <paramref name="Limits"/> were read; null with them.</param>
public sealed record YardUsage(PlanLimits? Limits, DateTimeOffset? LimitsReadAt, TokenUsage TokensToday, TokenUsage TokensLastFiveHours);
