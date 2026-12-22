using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.Ingest.Tests.Mcp;

/// <summary>What the tiles show beyond the board, as a test sets it; it keeps what git and GitHub were asked for.</summary>
internal sealed class FakeYardInsight : IYardInsight
{
    /// <summary>The repositories each workspace's tile shows; a workspace without an entry shows none.</summary>
    public Dictionary<Guid, IReadOnlyList<YardRepository>> Repositories { get; } = [];

    /// <summary>Folders without a line of their own that are in a line's checkout: the folder, and that line's path.</summary>
    public Dictionary<string, string> Checkouts { get; } = [];

    public IReadOnlyList<RecentCommit>? Commits { get; set; }

    public GitHubList? OpenItems { get; set; }

    public PullRequestState? PullRequest { get; set; }

    public YardUsage Usage { get; set; } = new(null, null, TokenUsage.Zero, TokenUsage.Zero);

    /// <summary>What every read throws instead, when set.</summary>
    public Exception? Failure { get; set; }

    /// <summary>What git and GitHub were asked, in order; what the tiles hold in memory costs nothing and is not in it.</summary>
    public List<string> Asked { get; } = [];

    public Task<IReadOnlyList<YardRepository>> RepositoriesAsync(Guid workspaceId, CancellationToken ct) =>
        Read(Repositories.GetValueOrDefault(workspaceId, []));

    public Task<YardRepository?> RepositoryOfAsync(string folder, IReadOnlyList<YardRepository> repositories, CancellationToken ct) =>
        Read(repositories.FirstOrDefault(r => r.Path == Checkouts.GetValueOrDefault(folder)));

    public Task<IReadOnlyList<RecentCommit>?> CommitsAsync(string path, int count, CancellationToken ct) => Read(Commits, $"{count} commits of {path}");

    public Task<GitHubList?> OpenItemsAsync(RepoActivity repository, GitHubItemKind kind, CancellationToken ct) => Read(OpenItems, $"every {kind} of {repository.Repo.Slug}");

    public Task<PullRequestState?> PullRequestAsync(RepoActivity repository, int number, CancellationToken ct) => Read(PullRequest, $"{repository.Repo.Slug} #{number}");

    public Task<YardUsage> UsageAsync(CancellationToken ct) => Read(Usage);

    private Task<T> Read<T>(T answer, string? asked = null)
    {
        if (asked is not null)
        {
            Asked.Add(asked);
        }

        return Failure is { } failure ? Task.FromException<T>(failure) : Task.FromResult(answer);
    }
}
