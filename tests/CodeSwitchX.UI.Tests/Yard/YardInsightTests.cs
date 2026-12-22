using CodeSwitchX.Conductor;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Usage;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Mcp;
using CodeSwitchX.Telemetry;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Telemetry;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>What the tiles show beyond the board, read for Raven (#488).</summary>
public sealed class YardInsightTests : IDisposable
{
    private const string Root = @"C:\repo\harbor";
    private const string Pier = @"C:\repo\pier";
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly GitHubRepo Repo = new("acme", "harbor");
    private static readonly RepoActivity Activity = new(Repo, "amy", 1, 0, [new GitHubItem(7, "Fix the retry", "u", Now, [])], []);

    private readonly string _disk = Path.Combine(Path.GetTempPath(), "csx-insight-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(Now);
    private readonly Workspace _harbor = new() { Name = "Harbor", RootPath = Root, TrackId = Guid.NewGuid(), Number = 1 };
    private readonly List<(string Folder, string Arguments)> _ranGit = [];
    private readonly FakeGh _gh = new();
    private readonly IUsageStore _usage = Substitute.For<IUsageStore>();
    private readonly IPlanUsageReader _plan = Substitute.For<IPlanUsageReader>();
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly ListLogger<YardInsight> _log = new();
    private readonly ListLogger<GitHubReader> _readerLog = new();
    private readonly GitInspector _git;
    private readonly YardViewModel _yard;
    private readonly PlanLimitsViewModel _limits;
    private readonly TelemetryService _telemetry;
    private string? _gitAnswer;

    public YardInsightTests()
    {
        var store = Substitute.For<IWorkspaceStore>();
        store.GetTracksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Track>>([]));
        store.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_harbor]));
        var resolver = new WorkspaceResolver();
        var pricing = Substitute.For<IPricingProvider>();
        pricing.Pricing.Returns(PricingTable.Default);
        _git = new GitInspector((folder, arguments, _) =>
        {
            _ranGit.Add((folder, arguments));
            return Task.FromResult(_gitAnswer);
        });
        _yard = new YardViewModel(store, new WorkspaceRegistry(store, resolver, _bus), new SessionEngine(_bus, resolver, _time, NullLogger<SessionEngine>.Instance),
            pricing, _git, _bus, new ImmediateDispatcher(), _time, NullLogger<YardViewModel>.Instance);
        _limits = new PlanLimitsViewModel(_plan, new ImmediateDispatcher(), _time, NullLogger<PlanLimitsViewModel>.Instance);
        var settings = Substitute.For<ISettingsStore>();
        settings.GetPricingAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<PricingRule>>([]));
        _usage.GetBucketsAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<UsageBucket>>([]));
        _telemetry = new TelemetryService(_usage, settings, _bus, _time, NullLogger<TelemetryService>.Instance);
    }

    public void Dispose()
    {
        _telemetry.Dispose();
        _limits.Dispose();
        _yard.Dispose();
        if (Directory.Exists(_disk))
        {
            Directory.Delete(_disk, recursive: true);
        }
    }

    /// <summary>A folder on the disk, made with all above it.</summary>
    private string OnDisk(params string[] names) => Directory.CreateDirectory(Path.Combine([_disk, .. names])).FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private YardInsight Insight(IUiDispatcher? ui = null) => new(_yard, ui ?? new ImmediateDispatcher(), _git, new GitHubReader(_gh, _readerLog), _limits, _telemetry, _log);

    /// <summary>The tile with these lines, as a git round leaves them.</summary>
    private async Task ShowAsync(params GitLine[] lines)
    {
        await _yard.InitializeAsync(Ct);
        await _yard.CurrentGitRefresh; // its "no git" line would land over the ones shown here
        _yard.FindTile(_harbor.Id)!.ShowGit(lines);
    }

    private static GitLine Line(string path = Root, string? folder = null, int? dirty = 0) => new(folder, "main", dirty, path, IsRepository: true);

    private static GitLine StableLine(StableBuildStatus stable, int dirty = 0) =>
        Line(dirty: dirty) with { StableBuild = new StableBuildRepo(Root, "Harbor.lnk", MarkerPath: @"E:\Stable\Harbor\harbor-install.json"), Stable = stable };

    [Fact]
    public async Task A_tile_with_one_repository_gives_all_its_line_and_its_stable_row_show()
    {
        ChangedFile[] files = [new("docs/a.md", Root + @"\docs\a.md", ChangeKind.New), new("src/App.cs", Root + @"\src\App.cs", ChangeKind.Edited)];
        await ShowAsync(StableLine(new StableBuildStatus(StableFreshness.UpToDate, "1.0.0.5", 0, "main"), dirty: 2) with
        {
            Behind = new GitBehind(12), ChangedFiles = new ChangedFileList(files), GitHub = Activity,
        });

        var repository = (await Insight().RepositoriesAsync(_harbor.Id, Ct)).ShouldHaveSingleItem();

        repository.Folder.ShouldBeNull("a lone repository needs no name");
        repository.Path.ShouldBe(Root);
        repository.IsRepository.ShouldBeTrue();
        repository.Branch.ShouldBe("main");
        repository.State.ShouldBe("2 changed, 12 behind");
        repository.ChangedFiles.ShouldBe(files);
        repository.GitHub.ShouldBeSameAs(Activity);
        repository.Stable.ShouldBe(new YardStableBuild("harbor", "1.0.0.5", "up to date", "2 uncommitted changes - commit or stash first"));
    }

    [Fact]
    public async Task A_tile_with_two_repositories_gives_both_the_root_s_first_by_their_folders()
    {
        await ShowAsync(Line(folder: "Harbor", dirty: 3), Line(Pier, "Pier app") with { Branch = "develop" });

        var repositories = await Insight().RepositoriesAsync(_harbor.Id, Ct);

        repositories.Select(r => (r.Folder, r.Path, r.Branch, r.State)).ShouldBe([("Harbor", Root, "main", "3 changed"), ("Pier app", Pier, "develop", "clean")]);
        repositories.ShouldAllBe(r => r.GitHub == null && r.Stable == null);
    }

    [Fact]
    public async Task A_workspace_that_is_not_on_the_Yard_or_not_looked_at_yet_has_no_repositories()
    {
        await ShowAsync(GitLine.Unknown);

        (await Insight().RepositoriesAsync(_harbor.Id, Ct)).ShouldBeEmpty("no git round has looked at its folder yet");
        (await Insight().RepositoriesAsync(Guid.NewGuid(), Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task What_git_could_not_tell_is_not_made_up()
    {
        await ShowAsync(Line(dirty: null), new GitLine("Assets", null, null, @"C:\repo\assets"));

        var repositories = await Insight().RepositoriesAsync(_harbor.Id, Ct);

        repositories[0].IsRepository.ShouldBeTrue();
        repositories[0].State.ShouldBeNull();
        repositories[0].ChangedFiles.ShouldBeNull();
        (repositories[1].IsRepository, repositories[1].Branch, repositories[1].State).ShouldBe((false, null, null), "a folder in no repository");
    }

    [Fact]
    public async Task A_folder_without_a_line_is_in_the_repository_whose_checkout_it_shares()
    {
        // The tile shows a checkout once, under the first of its folders (web); a repository within it (lib) has a line of its own.
        OnDisk("harbor", ".git");
        OnDisk("harbor", "lib", ".git");
        YardRepository[] lines =
        [
            new("web", OnDisk("harbor", "web"), true, "main", "clean", [], null, null),
            new("lib", OnDisk("harbor", "lib"), true, "main", "clean", [], null, null),
            new("notes", OnDisk("notes"), false, null, null, null, null, null),
        ];

        (await Insight().RepositoryOfAsync(OnDisk("harbor", "api"), lines, Ct)).ShouldBeSameAs(lines[0]);
        (await Insight().RepositoryOfAsync(OnDisk("harbor", "lib", "src"), lines, Ct)).ShouldBeSameAs(lines[1]);
        (await Insight().RepositoryOfAsync(OnDisk("assets"), lines, Ct)).ShouldBeNull("a plain folder, though the tile has another one");
        _ranGit.ShouldBeEmpty("a file or two read, no process");
    }

    [Fact]
    public async Task The_tools_answer_for_the_folder_named_on_a_tile_made_from_its_workspace_file()
    {
        // The whole way (review of #488): App is a repository, Assets a plain folder, and web and api are two folders of one checkout.
        OnDisk("app", ".git");
        OnDisk("assets");
        OnDisk("shop", ".git");
        OnDisk("shop", "web");
        OnDisk("shop", "api");
        _harbor.RootPath = Path.Combine(_disk, "app");
        _harbor.WorkspaceFile = Path.Combine(_disk, "Harbor.code-workspace");
        File.WriteAllText(_harbor.WorkspaceFile, """{ "folders": [ { "path": "app", "name": "App" }, { "path": "assets", "name": "Assets" }, { "path": "shop/web" }, { "path": "shop/api" } ] }""");
        await _yard.InitializeAsync(Ct);
        await _yard.CurrentGitRefresh;

        (await CommitsToldOfAsync("App")).ShouldBe("App in Harbor");
        (await CommitsToldOfAsync("api")).ShouldBe("web in Harbor", "one checkout, one line: that of its first folder");
        (await CommitsToldOfAsync("Assets")).ShouldBe("Assets in Harbor is no repository.");
        (await CommitsToldOfAsync("Harbor")).ShouldBe("Harbor has 2 repositories: App, web. Say which one.");
        LogsRun().ShouldBe([Path.Combine(_disk, "app"), Path.Combine(_disk, "shop", "web")]);
    }

    [Fact]
    public async Task The_tools_answer_for_a_repository_below_a_plain_folder_by_the_name_its_tile_gives_it()
    {
        // The whole way (second review of #488): the git round finds the two, and no workspace has their names.
        OnDisk("packages", "Tide.Rope", ".git");
        OnDisk("packages", "Tide.Sail", ".git");
        _harbor.RootPath = Path.Combine(_disk, "packages");
        await _yard.InitializeAsync(Ct);
        await _yard.CurrentGitRefresh;

        (await CommitsToldOfAsync("Tide Rope")).ShouldBe("Tide.Rope in Harbor");
        (await CommitsToldOfAsync("Tide")).ShouldBe("'Tide' fits Tide.Rope in Harbor and Tide.Sail in Harbor equally. Ask the user which one.");
        (await CommitsToldOfAsync("Harbor")).ShouldBe("Harbor has 2 repositories: Tide.Rope, Tide.Sail. Say which one.");
        LogsRun().ShouldBe([Path.Combine(_disk, "packages", "Tide.Rope")]);
    }

    /// <summary>Which repository Raven's tool tells the commits of when asked for that name, or what it says instead, with the board and the tiles as they are.</summary>
    private async Task<string> CommitsToldOfAsync(string workspace)
    {
        _gitAnswer = ""; // a log without commits: which repository is told is what this is about
        var tools = new YardInsightTools(Insight(), new YardDirectory(_yard, _ => null, new ImmediateDispatcher(), WorkspaceProbe.FoldersOf));
        try
        {
            return (await tools.GetCommits(workspace, cancellationToken: Ct)).Repository;
        }
        catch (McpException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>The folders git was asked for a log in, in order.</summary>
    private IEnumerable<string> LogsRun() => _ranGit.Where(g => g.Arguments.StartsWith("log ", StringComparison.Ordinal)).Select(g => g.Folder);

    [Theory]
    [InlineData(StableFreshness.UpToDate, "1.0.0.5", "up to date")]
    [InlineData(StableFreshness.Outdated, "1.0.0.5", "outdated")]
    [InlineData(StableFreshness.NoBuild, null, "no stable build")]
    [InlineData(StableFreshness.Unknown, "1.0.0.5", "not compared with GitHub yet")]
    public async Task A_stable_build_is_said_as_its_row_says_it(StableFreshness freshness, string? version, string state)
    {
        await ShowAsync(StableLine(new StableBuildStatus(freshness, version)));

        var repository = (await Insight().RepositoriesAsync(_harbor.Id, Ct)).ShouldHaveSingleItem();

        repository.Stable.ShouldBe(new YardStableBuild("harbor", version, state, BuildBlocked: null));
    }

    [Fact]
    public async Task The_commits_are_git_s_own_for_that_folder_and_no_answer_is_none()
    {
        _gitAnswer = "c3c3c3c\x1f" + "Amy\x1f" + "2026-11-03T10:00:00Z\x1f" + "Fix the retry\n";

        var commits = await Insight().CommitsAsync(Pier, 5, Ct);

        commits.ShouldBe([new RecentCommit("c3c3c3c", "Amy", new DateTimeOffset(2026, 11, 3, 10, 0, 0, TimeSpan.Zero), "Fix the retry")]);
        var (folder, arguments) = _ranGit.ShouldHaveSingleItem();
        folder.ShouldBe(Pier);
        arguments.ShouldStartWith("log -n 5 ");

        _gitAnswer = null;
        (await Insight().CommitsAsync(Pier, 5, Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task GitHub_is_asked_as_the_account_that_reads_the_repository()
    {
        _gh.Answer = """[{"number":9,"title":"Add a dock","url":"u","updatedAt":"2026-11-01T10:00:00Z","labels":[]}]""";
        (await Insight().OpenItemsAsync(Activity, GitHubItemKind.Issue, Ct)).ShouldNotBeNull().Items.ShouldHaveSingleItem().Number.ShouldBe(9);

        _gh.Answer = """{"number":9,"title":"Add a dock","state":"OPEN"}""";
        (await Insight().PullRequestAsync(Activity, 9, Ct)).ShouldNotBeNull().Title.ShouldBe("Add a dock");

        _gh.Answer = null;
        (await Insight().OpenItemsAsync(Activity, GitHubItemKind.PullRequest, Ct)).ShouldBeNull();
        (await Insight().PullRequestAsync(Activity, 9, Ct)).ShouldBeNull();

        _gh.Ran.ShouldBe(["amy: issue list acme/harbor", "amy: pr view acme/harbor", "amy: pr checks acme/harbor", "amy: pr list acme/harbor", "amy: pr view acme/harbor",
            "amy: pr checks acme/harbor"]);
    }

    [Fact]
    public async Task A_list_that_takes_longer_than_the_brain_waits_for_a_tool_is_given_up_and_that_is_logged()
    {
        // gh gives a large repository's list two minutes; a brain whose tool is silent that long is stopped, and the user hears that instead.
        var insight = Insight();
        insight.ListTimeout.ShouldBeLessThan(ClaudeCliBrain.Silence - TimeSpan.FromSeconds(20));
        insight.ListTimeout = TimeSpan.FromMilliseconds(50);
        _gh.ListHangs = true;

        (await insight.OpenItemsAsync(Activity, GitHubItemKind.Issue, Ct)).ShouldBeNull();

        // Second review of #488: to the reader its caller cancelled the read, so it logs nothing, and no line anywhere said why there was no list.
        _readerLog.Entries.ShouldBeEmpty();
        _log.Entries.ShouldBe([(LogLevel.Warning, "Reading a whole GitHub list for Raven was given up after 0.05 s")], "without the repository's name, as the reader's lines are");
    }

    [Fact]
    public async Task A_list_that_came_or_failed_or_whose_caller_left_is_not_logged_as_given_up()
    {
        _gh.Answer = "[]";
        (await Insight().OpenItemsAsync(Activity, GitHubItemKind.Issue, Ct)).ShouldNotBeNull();

        _gh.ListHangs = true; // and comes in just as its time runs out
        var insight = Insight();
        insight.ListTimeout = TimeSpan.FromMilliseconds(50);
        (await insight.OpenItemsAsync(Activity, GitHubItemKind.Issue, Ct)).ShouldNotBeNull();

        _gh.Answer = null;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var asked = Insight().OpenItemsAsync(Activity, GitHubItemKind.Issue, caller.Token);
        await caller.CancelAsync();
        (await asked).ShouldBeNull();
        _readerLog.Entries.ShouldBeEmpty();

        _gh.ListHangs = false;
        (await Insight().OpenItemsAsync(Activity, GitHubItemKind.Issue, Ct)).ShouldBeNull();
        _readerLog.Entries.ShouldHaveSingleItem("a read that failed is the reader's to log, once");

        _log.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_usage_is_the_limits_as_last_read_and_the_tokens_as_last_summed()
    {
        _usage.GetBucketsAsync(Arg.Any<DateTimeOffset>(), Arg.Any<DateTimeOffset>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<UsageBucket>>(
        [
            new UsageBucket { SessionId = "a", Model = "claude-sonnet-5", MinuteUtc = Now.AddHours(-1), Input = 1000, CacheRead = 200 },
            new UsageBucket { SessionId = "a", Model = "claude-sonnet-5", MinuteUtc = Now.AddHours(-8), Output = 30 },
        ]));
        _time.SetLocalTimeZone(TimeZoneInfo.Utc);
        await _telemetry.StartAsync(Ct);

        var before = await Insight().UsageAsync(Ct);

        before.Limits.ShouldBeNull();
        before.LimitsReadAt.ShouldBeNull();
        before.TokensToday.ShouldBe(new TokenUsage(1000, 30, 0, 200, 0));
        before.TokensLastFiveHours.ShouldBe(new TokenUsage(1000, 0, 0, 200, 0));
        await _plan.DidNotReceive().ReadAsync(Arg.Any<CancellationToken>()); // being asked starts no reading

        var limits = new PlanLimits(new PlanLimit(54, Now.AddHours(2)), new PlanLimit(38, Now.AddDays(3)));
        _plan.ReadAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(new PlanReading(PlanReadingKind.Read, limits)));
        _limits.Start();
        await _limits.PendingRead;
        _time.Advance(TimeSpan.FromMinutes(1));

        var after = await Insight().UsageAsync(Ct);

        after.Limits.ShouldBe(limits);
        after.LimitsReadAt.ShouldBe(Now);
    }

    [Fact]
    public async Task A_UI_thread_that_never_answers_fails_what_is_read_from_the_tiles_and_nothing_else()
    {
        await _yard.InitializeAsync(Ct);
        _gitAnswer = "";
        _gh.Answer = "[]";
        var insight = Insight(new NeverDispatcher());
        insight.UiTimeout = TimeSpan.FromMilliseconds(50);

        await Should.ThrowAsync<TimeoutException>(() => insight.RepositoriesAsync(_harbor.Id, Ct));
        await Should.ThrowAsync<TimeoutException>(() => insight.UsageAsync(Ct));
        (await insight.CommitsAsync(Root, 5, Ct)).ShouldNotBeNull().ShouldBeEmpty();
        (await insight.OpenItemsAsync(Activity, GitHubItemKind.Issue, Ct)).ShouldNotBeNull();
    }

    private sealed class NeverDispatcher : IUiDispatcher
    {
        public void Post(Action action)
        {
        }

        public void Post<T>(Action<T> action, T state)
        {
        }
    }

    /// <summary>gh that gives one answer to everything, and keeps who asked what of which repository.</summary>
    private sealed class FakeGh : IGhCli
    {
        public string? Answer { get; set; }

        public List<string> Ran { get; } = [];

        /// <summary>A list's run ends only when it is cancelled: with no answer, as the real one's does, unless <see cref="Answer"/> came in at that very moment.</summary>
        public bool ListHangs { get; set; }

        public Task<GhAccounts> AccountsAsync(CancellationToken ct) => Task.FromResult(GhAccounts.Of(["amy"]));

        public async Task<GhAnswer> ListAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            if (ListHangs)
            {
                var cancelled = new TaskCompletionSource();
                await using var registration = ct.Register(cancelled.SetResult);
                await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
                return new GhAnswer(Answer);
            }

            return await AnswerAsAsync(login, arguments, ct);
        }

        public Task<GhAnswer> AnswerAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Ran.Add($"{login}: {arguments[0]} {arguments[1]} {arguments.Single(a => a.Contains('/'))}");
            return Task.FromResult(new GhAnswer(Answer));
        }
    }
}
