using CodeSwitchX.Conductor;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Telemetry;
using Microsoft.Extensions.Logging;

namespace CodeSwitchX.UI.Yard;

/// <summary>
/// What the tiles and the bottom bar show beyond the board, for the MCP tools (#488). As <see cref="YardDirectory"/> does, what the view
/// models hold is copied on the UI thread, which alone touches them, and put into words off it. Commits, whole lists and one pull request's
/// state are in no tile: git and gh are asked for them, as the account that reads the repository, off the UI thread too.
/// </summary>
public sealed class YardInsight : IYardInsight
{
    private readonly YardViewModel _yard;
    private readonly IUiDispatcher _ui;
    private readonly GitInspector _git;
    private readonly GitHubReader _github;
    private readonly PlanLimitsViewModel _limits;
    private readonly TelemetryService _telemetry;
    private readonly ILogger<YardInsight> _logger;

    public YardInsight(YardViewModel yard, IUiDispatcher ui, GitInspector git, GitHubReader github, PlanLimitsViewModel limits, TelemetryService telemetry,
        ILogger<YardInsight> logger)
    {
        _yard = yard;
        _ui = ui;
        _git = git;
        _github = github;
        _limits = limits;
        _telemetry = telemetry;
        _logger = logger;
    }

    /// <summary>How long a read waits for the UI thread: a tool call must fail, not hang, when the window is stuck.</summary>
    internal TimeSpan UiTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long a whole list may take: gh is given two minutes for the panel's, and this must stay well under the brain's patience with a
    /// tool (<see cref="ClaudeCliBrain.Silence"/>). The other reads of git and gh give up long before that by themselves.
    /// </summary>
    internal TimeSpan ListTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public async Task<IReadOnlyList<YardRepository>> RepositoriesAsync(Guid workspaceId, CancellationToken ct)
    {
        var lines = await _ui.InvokeAsync(() => _yard.FindTile(workspaceId)?.GitLines.ToList() ?? [], UiTimeout, ct).ConfigureAwait(false);

        // Off the UI thread from here: InvokeAsync resumes on the thread pool. A line without a folder is the one a tile starts with.
        return [.. lines.Where(l => l.Path is not null).Select(l => new YardRepository(l.Folder, l.Path!, l.IsRepository, l.Branch, l.GitStateText,
            l.ChangedFiles?.Files, l.GitHub, StableOf(l)))];
    }

    // By the git directory, as the tile tells two checkouts apart: a file or two read for each folder, off the caller's thread as below.
    public Task<YardRepository?> RepositoryOfAsync(string folder, IReadOnlyList<YardRepository> repositories, CancellationToken ct) => Task.Run(
        () => _git.GitDirOf(folder) is { } checkout
            ? repositories.FirstOrDefault(r => string.Equals(_git.GitDirOf(r.Path), checkout, StringComparison.OrdinalIgnoreCase))
            : null, ct);

    // Off the caller's thread: starting git in a folder on an offline share blocks for about 20 s.
    public Task<IReadOnlyList<RecentCommit>?> CommitsAsync(string path, int count, CancellationToken ct) =>
        Task.Run(() => _git.LatestCommitsAsync(path, count, ct), ct);

    public async Task<GitHubList?> OpenItemsAsync(RepoActivity repository, GitHubItemKind kind, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ListTimeout);
        var list = await _github.ListAsync(repository.Repo, repository.Account, kind, limit.Token).ConfigureAwait(false);
        if (list is null && limit.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // To the reader its caller cancelled the read, which is no failure and which it does not log. No names, as there.
            _logger.LogWarning("Reading a whole GitHub list for Raven was given up after {Seconds} s", ListTimeout.TotalSeconds);
        }

        return list;
    }

    public Task<PullRequestState?> PullRequestAsync(RepoActivity repository, int number, CancellationToken ct) =>
        _github.PullRequestAsync(repository.Repo, repository.Account, number, ct);

    public async Task<YardUsage> UsageAsync(CancellationToken ct)
    {
        var (limits, readAt) = await _ui.InvokeAsync(() => (_limits.Limits, _limits.LimitsReadAt), UiTimeout, ct).ConfigureAwait(false);
        var usage = _telemetry.Current; // any thread may read it
        return new YardUsage(limits, readAt, usage.Today.Tokens, usage.FiveHours.Tokens);
    }

    /// <summary>
    /// The line's stable build in its row's words (#452); null for a line that gives no row. Made of the line, not taken from the tile's
    /// rows: a checkout and its worktree share one row, and each has its own reason not to be built now.
    /// </summary>
    private static YardStableBuild? StableOf(GitLine line) => line is { Stable: { } stable, StableBuild.MarkerPath: not null }
        ? new YardStableBuild(StableBuildEntry.NameOf(line), stable.Version, stable.Label ?? "not compared with GitHub yet", StableBuildCheck.BuildBlock(line))
        : null;
}
