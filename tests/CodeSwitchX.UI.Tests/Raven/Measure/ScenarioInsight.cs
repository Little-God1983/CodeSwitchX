using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Usage;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;

namespace CodeSwitchX.UI.Tests.Raven.Measure;

/// <summary>
/// What the Yard of a case shows beyond the board (#502): each window has one repository, clean on main and on GitHub, with the same commits, issues and pull
/// request. A case that goes by them names what is in here.
/// </summary>
internal sealed class ScenarioInsight(ScenarioYard yard, TimeProvider time) : IYardInsight
{
    /// <summary>The subject of the newest commit.</summary>
    public const string LastCommit = "Put the pictures on the upload page";

    /// <summary>An open issue that is not among the newest five, which are all the tile has: of it only its number is known without a look at GitHub.</summary>
    public const int OldIssue = 12;

    public Task<IReadOnlyList<YardRepository>> RepositoriesAsync(Guid workspaceId, CancellationToken ct) => Task.FromResult<IReadOnlyList<YardRepository>>(
        [.. yard.Windows.Where(w => w.Id == workspaceId)
            .Select(w => new YardRepository(null, w.RootPath, IsRepository: true, "main", "clean", [], ActivityOf(w), Stable: null))]);

    public Task<YardRepository?> RepositoryOfAsync(string folder, IReadOnlyList<YardRepository> repositories, CancellationToken ct) =>
        Task.FromResult<YardRepository?>(null);

    public Task<IReadOnlyList<RecentCommit>?> CommitsAsync(string path, int count, CancellationToken ct) => Task.FromResult<IReadOnlyList<RecentCommit>?>([.. new[]
    {
        new RecentCommit("4be1c02", "Ada", Ago(hours: 2), LastCommit),
        new RecentCommit("9d07a3f", "Ada", Ago(hours: 26), "Fix a typo in the menu"),
        new RecentCommit("c55e810", "Ben", Ago(hours: 75), "Say how to change the port"),
    }.Take(count)]);

    public Task<GitHubList?> OpenItemsAsync(RepoActivity repository, GitHubItemKind kind, CancellationToken ct) =>
        Task.FromResult<GitHubList?>(new GitHubList(kind == GitHubItemKind.Issue ? Issues : PullRequests));

    public Task<PullRequestState?> PullRequestAsync(RepoActivity repository, int number, CancellationToken ct) => Task.FromResult(
        PullRequests.FirstOrDefault(p => p.Number == number) is { } found
            ? new PullRequestState(number, found.Title, "open", IsDraft: false, "mergeable", Review: null, [new PullRequestCheck("build", CheckOutcome.Passed)],
                found.Branch, found.BaseBranch, found.UpdatedAt)
            : null);

    public Task<YardUsage> UsageAsync(CancellationToken ct) => Task.FromResult(new YardUsage(
        new PlanLimits(new PlanLimit(40, time.GetUtcNow().AddMinutes(161)), new PlanLimit(62, time.GetUtcNow().AddDays(3))), Ago(hours: 0.1),
        new TokenUsage(1_200_000, 90_000, 400_000, 2_400_000, 0), new TokenUsage(700_000, 40_000, 200_000, 1_100_000, 0)));

    private IReadOnlyList<GitHubItem> Issues =>
    [
        Item(30, "The menu closes too early"), Item(28, "Let the port be changed in the app"), Item(27, "The search finds nothing with an umlaut"),
        Item(25, "Say which file is written"), Item(21, "The icons are blurred"), Item(OldIssue, "The export forgets the last page"),
    ];

    private IReadOnlyList<GitHubItem> PullRequests =>
        [Item(41, "Rewrite the upload pages") with { Branch = "feature/upload-pages", Author = "ada", BaseBranch = "main" }];

    private GitHubItem Item(int number, string title) => new(number, title, $"https://github.com/example/example/issues/{number}", Ago(hours: 60 - number), []);

    private RepoActivity ActivityOf(YardWorkspace window) => new(new GitHubRepo("example", window.Name.ToLowerInvariant()), "example", Issues.Count,
        PullRequests.Count, [.. Issues.Take(RepoActivity.PreviewCount)], PullRequests, "main");

    private DateTimeOffset Ago(double hours) => time.GetUtcNow().AddHours(-hours);
}
