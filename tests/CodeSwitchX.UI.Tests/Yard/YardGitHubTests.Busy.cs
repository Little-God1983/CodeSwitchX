using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>What runs shows on the repository's line (#441): a pull or a merge of its checkout, a read of its repository on GitHub.</summary>
public partial class YardGitHubTests
{
    private static GitLineBusy BusyOf(YardViewModel yard, Workspace workspace) => yard.FindTile(workspace.Id)!.GitLines[0].Busy.ShouldNotBeNull();

    [Fact]
    public async Task A_merge_shows_on_the_line_while_it_runs_also_once_its_panel_is_closed()
    {
        var (yard, app) = await SettledYard();
        var lines = yard.FindTile(app.Id)!.GitLines;
        var busy = BusyOf(yard, app);
        busy.JobText.ShouldBeNull();
        yard.OpenGitHubLineCommand.Execute(lines[0]);
        var panel = yard.GitHubPanel.ShouldNotBeNull();
        _pullGit.Hold();

        panel.PullCommand.Execute(null);
        panel.CloseCommand.Execute(null);

        busy.JobText.ShouldBe("Pulling main…");
        busy.StatusText.ShouldBe("Pulling main…");
        yard.FindTile(app.Id)!.GitLines.ShouldBeSameAs(lines, "the line itself does not change, so the tile builds nothing anew");

        _pullGit.Release();
        await Eventually(() => busy.JobText is null);
    }

    [Fact]
    public async Task A_read_of_GitHub_shows_on_the_line_from_the_timers_round_to_its_result()
    {
        var (yard, app) = await SettledYard();
        var busy = BusyOf(yard, app);
        await Eventually(() => !busy.IsReadingGitHub);
        _gh.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gh.Issues = 7;

        _time.Advance(YardViewModel.GitHubRefreshInterval);

        await Eventually(() => busy.IsReadingGitHub);
        busy.StatusText.ShouldBe("Reading GitHub…");
        _gh.Gate.SetResult();
        await Eventually(() => !busy.IsReadingGitHub);
        yard.FindTile(app.Id)!.GitLines[0].Issues!.Count.ShouldBe(7, "the ring stops once the result is on the tile, not before");
    }

    [Fact]
    public async Task A_read_after_a_merge_shows_on_every_line_of_the_repository()
    {
        // Two clones of one repository: the merge's read goes for the one it ran in, and brings the pills of both.
        _originOf = _ => new OriginLookup("https://github.com/acme/app.git");
        var one = Add("One", Repo("one"));
        var two = Add("Two", Repo("two"));
        var yard = Yard(true, one, two);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(one.Id)!.GitLines[0].GitHub is not null && yard.FindTile(two.Id)!.GitLines[0].GitHub is not null);
        await Quiet();
        await Eventually(() => !BusyOf(yard, one).IsReadingGitHub);
        var line = yard.FindTile(one.Id)!.GitLines[0];
        _gh.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await yard.GitJobs.MergeAsync(line.Path!, "app", line.GitHub!.Repo, "me", 9, "main", pullBranch: null, () => false);

        await Eventually(() => BusyOf(yard, one).IsReadingGitHub && BusyOf(yard, two).IsReadingGitHub);
        BusyOf(yard, two).JobText.ShouldBeNull("the merge was the other clone's");
        _gh.Gate.SetResult();
        await Eventually(() => !BusyOf(yard, one).IsReadingGitHub && !BusyOf(yard, two).IsReadingGitHub);
    }

    [Fact]
    public async Task A_read_that_fails_ends_the_ring_too()
    {
        var (yard, app) = await SettledYard();
        _gh.Fail = true;

        await yard.RefreshCommand.ExecuteAsync(null);

        yard.RefreshMessage.ShouldNotBeNull();
        BusyOf(yard, app).IsReadingGitHub.ShouldBeFalse();
    }

    [Fact]
    public async Task A_repository_no_read_has_succeeded_for_yet_shows_its_next_read()
    {
        // Started offline (review of #441): the folder's repository is known, but there is no result.
        _gh.Fail = true;
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => _gh.Reads > 0);
        await Quiet();
        var busy = BusyOf(yard, app);
        await Eventually(() => !busy.IsReadingGitHub);
        _gh.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var refresh = yard.RefreshCommand.ExecuteAsync(null);

        await Eventually(() => busy.IsReadingGitHub);
        _gh.Gate.SetResult();
        await refresh;
        busy.IsReadingGitHub.ShouldBeFalse();
    }

    [Fact]
    public async Task A_folder_whose_origin_git_never_tells_shows_its_first_read_only()
    {
        // Every git round asks about it again (review of #441): the ring would flash twice a minute.
        _originOf = _ => OriginLookup.Failure;
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await yard.RefreshGitAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Busy is { IsReadingGitHub: false });
        var changes = 0;
        BusyOf(yard, app).PropertyChanged += (_, _) => Interlocked.Increment(ref changes);

        for (var round = 0; round < 3; round++)
        {
            await yard.RefreshGitAsync(CancellationToken.None);
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        changes.ShouldBe(0);
    }

    [Fact]
    public async Task A_folder_that_left_the_tiles_shows_its_first_read_again_when_it_comes_back()
    {
        var root = Repo("app");
        var activity = new GitHubActivity(_gh, new GitHubReader(_gh), (_, _) => Task.FromResult(new OriginLookup("https://github.com/acme/app.git")), NullLogger<GitHubActivity>.Instance);
        var lines = new YardBusyLines(new YardGitJobs(new GitPuller(_pullGit.RunAsync), new ImmediateDispatcher(), _time, NullLogger.Instance), activity);
        var busy = lines.Of(root, null);
        async Task<bool> ShowsWhileRead()
        {
            var read = lines.Started([root]);
            var shown = busy.IsReadingGitHub;
            await activity.RefreshAsync([root], TestContext.Current.CancellationToken);
            lines.Ended(read);
            return shown;
        }

        (await ShowsWhileRead()).ShouldBeTrue();
        (await ShowsWhileRead()).ShouldBeTrue();
        activity.Retain([]);

        (await ShowsWhileRead()).ShouldBeTrue("review of #441");
        busy.IsReadingGitHub.ShouldBeFalse();
    }

    [Fact]
    public async Task A_folder_known_not_to_be_on_GitHub_shows_no_read()
    {
        _originOf = path => new OriginLookup(path.EndsWith("app", StringComparison.Ordinal) ? "https://github.com/acme/app.git" : "https://gitlab.com/acme/lab.git");
        var app = Add("App", Repo("app"));
        var lab = Add("Lab", Repo("lab"));
        var yard = Yard(true, app, lab);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].GitHub is not null);
        await Quiet();
        await Eventually(() => !BusyOf(yard, app).IsReadingGitHub);
        _gh.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _time.Advance(YardViewModel.GitHubRefreshInterval);

        await Eventually(() => BusyOf(yard, app).IsReadingGitHub);
        BusyOf(yard, lab).IsReadingGitHub.ShouldBeFalse();
        _gh.Gate.SetResult();
        await Eventually(() => !BusyOf(yard, app).IsReadingGitHub);
    }

    [Fact]
    public async Task A_git_round_shows_nothing_and_keeps_the_line_as_it_is()
    {
        var (yard, app) = await SettledYard();
        var lines = yard.FindTile(app.Id)!.GitLines;
        var changes = new List<string?>();
        BusyOf(yard, app).PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        await yard.RefreshGitAsync(CancellationToken.None);

        yard.FindTile(app.Id)!.GitLines.ShouldBeSameAs(lines);
        changes.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_line_with_nothing_open_opens_its_panel_on_the_graph()
    {
        _gh.Issues = 0;
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].GitHub is not null);

        yard.OpenGitHubLineCommand.Execute(yard.FindTile(app.Id)!.GitLines[0]);

        var panel = yard.GitHubPanel.ShouldNotBeNull();
        panel.IsGraphShown.ShouldBeTrue();
        await Eventually(() => panel.Graph!.EmptyText == "No commits yet.");
    }
}
