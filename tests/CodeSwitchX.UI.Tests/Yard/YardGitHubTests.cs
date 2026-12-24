using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Telemetry;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

public partial class YardGitHubTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "csx-yardgh-" + Guid.NewGuid().ToString("N"));
    private readonly HoldingTime _time = new(new DateTimeOffset(2026, 9, 23, 12, 0, 0, TimeSpan.Zero));
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly IWorkspaceStore _store = Substitute.For<IWorkspaceStore>();
    private readonly Track _general = new() { Name = "General", SortOrder = 0 };
    private readonly FakeGh _gh = new();
    private readonly OneAtATimeDispatcher _ui = new();
    private readonly List<YardViewModel> _yards = [];
    private GitHubActivity? _activity;
    private string? _profile;
    private Func<string, string?>? _gitRunner;

    /// <summary>What each folder's git says its origin is: github.com/acme/&lt;folder name&gt;.</summary>
    private Func<string, OriginLookup> _originOf = path => new OriginLookup($"https://github.com/acme/{Path.GetFileName(path)}.git");

    private sealed class FakeGh : IGhCli
    {
        public int Issues { get; set; } = 2;

        public int PullRequests { get; set; }

        /// <summary>The default branch's newest commit on GitHub (#426); none is an answer without one.</summary>
        public string? DefaultHead { get; set; }

        /// <summary>How many commits the default branch holds on GitHub.</summary>
        public int Commits { get; set; } = 1155;

        /// <summary>Where other branches stand on GitHub (#428), by name; a branch not in it is one GitHub has not got.</summary>
        public Dictionary<string, string> Branches { get; } = [];

        /// <summary>The branches each read asked about, in order.</summary>
        public List<string> BranchesAsked { get; } = [];

        public bool Hang { get; set; }

        /// <summary>Every read comes back with no answer, as when gh is logged out or offline.</summary>
        public bool Fail { get; set; }

        /// <summary>The one repository, as gh's <c>name=</c> argument, whose reads come back with no answer.</summary>
        public string? FailName { get; set; }

        /// <summary>When set, every read waits for it.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public List<string> Names { get; } = [];

        public int Reads
        {
            get
            {
                lock (Names)
                {
                    return Names.Count;
                }
            }
        }

        private int _running;

        /// <summary>How many reads have come in and not yet gone out again.</summary>
        public int Running => Volatile.Read(ref _running);

        public Task<GhAccounts> AccountsAsync(CancellationToken ct) => Task.FromResult(GhAccounts.Of(["me"]));

        public async Task<GhAnswer> AnswerAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct) =>
            new(await RunAsAsync(login, arguments, ct));

        public async Task<GhAnswer> ListAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct) =>
            new(await RunAsAsync(login, arguments, ct));

        public async Task<string?> RunAsAsync(string login, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Interlocked.Increment(ref _running); // before it is counted: a read seen in Reads is on its way
            try
            {
                return await AnswerOf(arguments, ct);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        private async Task<string?> AnswerOf(IReadOnlyList<string> arguments, CancellationToken ct)
        {
            lock (Names)
            {
                Names.Add(arguments.First(a => a.StartsWith("name=", StringComparison.Ordinal)));
            }

            if (Hang)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(ct);
            }

            if (Fail || arguments.Contains(FailName))
            {
                return null;
            }

            var head = DefaultHead is null ? string.Empty : ",\"target\":{\"oid\":\"" + DefaultHead + "\"},\"commits\":{\"history\":{\"totalCount\":" + Commits + "}}";
            var branches = new System.Text.StringBuilder();
            foreach (var (argument, i) in arguments.Where(a => a.StartsWith('b') && a.Contains("=refs/heads/", StringComparison.Ordinal)).Select((a, i) => (a, i)))
            {
                var name = argument[(argument.IndexOf("=refs/heads/", StringComparison.Ordinal) + "=refs/heads/".Length)..];
                lock (Names)
                {
                    BranchesAsked.Add(name);
                }

                branches.Append("\"branch" + i + "\":" + (Branches.TryGetValue(name, out var sha) ? "{\"target\":{\"oid\":\"" + sha + "\"}}" : "null") + ",");
            }

            return "{\"data\":{\"repository\":{" + branches + "\"viewerPermission\":\"ADMIN\",\"defaultBranchRef\":{\"name\":\"main\"" + head + "},"
                + "\"issues\":{\"totalCount\":" + Issues + ",\"nodes\":[]},"
                + "\"pullRequests\":{\"totalCount\":" + PullRequests + ",\"nodes\":[]}}}}";
        }
    }

    /// <summary>The fake time, which can hold up the thread that sets a timer.</summary>
    private sealed class HoldingTime(DateTimeOffset start) : FakeTimeProvider(start)
    {
        /// <summary>Called with a timer's period before it is set.</summary>
        public Action<TimeSpan>? Setting { get; set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Setting?.Invoke(period);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    /// <summary>
    /// The thread that starts the Yard gets no turn, once the first round of git has begun, until <paramref name="read"/> is set: a busy machine can
    /// hold it up for longer than the reads take that the round leads to (#500).
    /// </summary>
    private void TheYardStartsNoSoonerThan(ManualResetEventSlim read) => _time.Setting = period =>
    {
        if (period == YardViewModel.GitRefreshInterval)
        {
            Patience.Shared.Within(limit => read.Wait(limit, TestContext.Current.CancellationToken), "the read never ended");
        }
    };

    /// <summary>
    /// Runs the first post and holds the later ones until <see cref="Release"/>, which lets every one after it through as well (#500): the first is the
    /// round's read of the tiles, the later ones are the tiles' new lines, which the real UI thread runs some time after the background round posts them.
    /// </summary>
    private sealed class HoldingDispatcher(IUiDispatcher ui) : IUiDispatcher
    {
        private readonly List<Action> _held = [];
        private int _posts;
        private bool _released;

        public void Post(Action action)
        {
            lock (_held)
            {
                if (_posts++ > 0 && !_released)
                {
                    _held.Add(action);
                    return;
                }
            }

            ui.Post(action);
        }

        public void Post<T>(Action<T> action, T state) => Post(() => action(state));

        public void Release()
        {
            lock (_held)
            {
                _released = true;
                foreach (var action in _held)
                {
                    ui.Post(action);
                }

                _held.Clear();
            }
        }
    }

    /// <summary>Lets every post through at once but one: the Nth after <see cref="BlockNth"/> waits, on the posting thread, until <see cref="Release"/>, as a post that lands on the UI thread late.</summary>
    private sealed class LateDispatcher(IUiDispatcher ui) : IUiDispatcher
    {
        private readonly ManualResetEventSlim _release = new();
        private int _blockAt = -1;
        private int _posts;

        public bool Blocked { get; private set; }

        public void BlockNth(int n)
        {
            _release.Reset();
            _posts = 0;
            Blocked = false;
            Volatile.Write(ref _blockAt, n);
        }

        public void Release() => _release.Set();

        public void Post(Action action)
        {
            if (Volatile.Read(ref _blockAt) > 0 && Interlocked.Increment(ref _posts) == _blockAt)
            {
                Blocked = true;
                _release.Wait(Patience.Gate);
            }

            ui.Post(action);
        }

        public void Post<T>(Action<T> action, T state) => Post(() => action(state));
    }

    public YardGitHubTests()
    {
        _store.GetTracksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Track>>([_general]));
    }

    public void Dispose()
    {
        foreach (var yard in _yards)
        {
            _ui.Post(yard.Dispose); // as the app closes it, on the UI thread: beside a post that follows the open panel, it takes the panel away from under it
        }

        // A git round a pull's end started (#407) can still be reading a .git\HEAD here: the delete waits for it.
        Patience.Shared.Until(() => !Directory.Exists(_tempRoot), DeleteTempRoot, "a file in the test's folder is still open");
        _ui.Failure?.Throw();
    }

    private void DeleteTempRoot()
    {
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Thread.Sleep(100);
        }
    }

    /// <summary>A folder with a .git/HEAD on main, which is all GitInspector reads from disk.</summary>
    private string Repo(string name)
    {
        var root = Path.Combine(_tempRoot, name);
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/main\n");
        return root;
    }

    private Workspace Add(string name, string root, string? file = null)
    {
        var workspace = new Workspace { Name = name, RootPath = root, WorkspaceFile = file, TrackId = _general.Id };
        return workspace;
    }

    private YardViewModel Yard(bool withGitHub, params Workspace[] workspaces) => Yard(withGitHub, _ui, workspaces);

    private YardViewModel Yard(bool withGitHub, IUiDispatcher ui, params Workspace[] workspaces)
    {
        _store.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>(workspaces));
        var resolver = new WorkspaceResolver();
        var engine = new SessionEngine(_bus, resolver, _time, NullLogger<SessionEngine>.Instance);
        var pricing = Substitute.For<IPricingProvider>();
        pricing.Pricing.Returns(PricingTable.Default);
        var registry = new WorkspaceRegistry(_store, resolver, _bus);
        // Git answers "clean" to status.
        var git = new GitInspector((dir, args, _) => Task.FromResult(_gitRunner is { } run ? run(args) : string.Empty), _profile);
        _activity = withGitHub
            ? new GitHubActivity(_gh, new GitHubReader(_gh), (path, _) => Task.FromResult(_originOf(path)), NullLogger<GitHubActivity>.Instance)
            : null;
        var yard = new YardViewModel(_store, registry, engine, pricing, git, _bus, ui, _time, NullLogger<YardViewModel>.Instance, gitHub: _activity,
            gitHubReader: withGitHub ? new GitHubReader(_gh) : null, gitHubBrowsers: withGitHub ? Browsers() : null, puller: new GitPuller(_pullGit.RunAsync), merger: new GitHubMerger(_mergeGh), comfy: _comfy);
        // A post waits for its turn here, as in the app: on a busy machine that can last longer than the ten seconds a round of git and a pull give it (#500).
        yard.UiTimeout = Patience.Long;
        yard.GitJobs.CheckTimeout = Patience.Long;
        _yards.Add(yard);
        return yard;
    }

    private static Task Eventually(Func<bool> condition) => Patience.Shared.UntilAsync(condition);

    /// <summary>
    /// Waits until the Yard has read all it was about to, so what is counted or changed next is no race with a round still running. Told by the reads
    /// themselves and not by a while without one, which a busy machine can make as long as it likes (#500).
    /// </summary>
    private async Task Quiet(YardViewModel yard)
    {
        await Patience.Shared.UntilAsync(() => IsAtRestAsync(yard), "the Yard never came to rest");
        // The look's own turn can last a moment longer than its answer: a post made in it waits, and has not run when Post returns.
        await Patience.Shared.UntilAsync(() => !_ui.IsBusy, "the look's turn never ended");
    }

    /// <summary>
    /// Whether the Yard reads neither git nor GitHub for its tiles, nor is about to, and what the timer's last round of GitHub says of itself is said.
    /// Looked at in a post, so no other post runs meanwhile. The reads and the rounds go on beside the look, on threads of their own, and one can end just
    /// then; but what follows from it, a next read or a line of text, it has posted by then, and that post waits behind the look. So first whether one
    /// runs, and only then whether a post waits. A look that does not come back is for <see cref="Quiet"/> to give up.
    /// </summary>
    private Task<bool> IsAtRestAsync(YardViewModel yard) => _ui.InvokeAsync(() => yard.CurrentGitHubRefresh.IsCompleted && yard.CurrentGitRefresh.IsCompleted
        && yard.Tiles.All(t => t.MenuGitRead is not { IsCompleted: false } && !t.GitReadAgain)
        && !yard.IsReadingGitHub && _gh.Running == 0
        && !_ui.HasWaiting, Timeout.InfiniteTimeSpan);

    [Fact]
    public async Task A_line_gets_pills_only_for_counts_above_zero()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        _gh.Issues = 2;
        _gh.PullRequests = 0;
        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);

        var line = yard.FindTile(app.Id)!.GitLines[0];
        line.Issues!.Count.ShouldBe(2);
        line.PullRequests.ShouldBeNull();
    }

    [Fact]
    public async Task A_repository_with_nothing_open_keeps_its_activity_on_the_line()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        _gh.Issues = 0;
        _gh.PullRequests = 0;
        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].GitHub is not null);

        var line = yard.FindTile(app.Id)!.GitLines[0];
        line.GitHub!.Repo.Slug.ShouldBe("acme/app");
        line.Issues.ShouldBeNull();
        line.PullRequests.ShouldBeNull();
    }

    [Fact]
    public async Task A_line_without_a_github_origin_has_no_activity()
    {
        _originOf = _ => new OriginLookup("https://gitlab.com/acme/app.git");
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);

        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Text == "main");
        await Task.Delay(300, TestContext.Current.CancellationToken);

        yard.FindTile(app.Id)!.GitLines[0].GitHub.ShouldBeNull();
    }

    [Fact]
    public async Task A_folder_that_is_no_repository_gets_no_origin_lookup_and_no_pills()
    {
        // A git above the user profile would answer for it; GitInspector stops there, so the tile reads "no git".
        var plain = Path.Combine(_tempRoot, "plain");
        Directory.CreateDirectory(plain);
        var asked = new List<string>();
        _originOf = path =>
        {
            lock (asked)
            {
                asked.Add(path);
            }

            return new OriginLookup("https://github.com/acme/other.git");
        };
        var app = Add("Plain", plain);
        var yard = Yard(true, app);

        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Text == "no git");
        await Task.Delay(300, TestContext.Current.CancellationToken);

        lock (asked)
        {
            asked.ShouldBeEmpty();
        }

        yard.FindTile(app.Id)!.GitLines[0].Issues.ShouldBeNull();
    }

    [Fact]
    public async Task Each_repository_line_gets_its_own_pills()
    {
        var sdk = Repo("sdk");
        var nexus = Repo("nexus");
        var file = Path.Combine(_tempRoot, "Full.code-workspace");
        File.WriteAllText(file, """{ "folders": [ { "path": "sdk" }, { "path": "nexus" } ] }""");
        var full = Add("Full", sdk, file);
        var yard = Yard(true, full);
        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(full.Id)!.GitLines is [{ Issues: not null }, { Issues: not null }]);

        var lines = yard.FindTile(full.Id)!.GitLines;
        lines[0].Issues!.Activity.Repo.ShouldBe(new GitHubRepo("acme", "sdk"));
        lines[1].Issues!.Activity.Repo.ShouldBe(new GitHubRepo("acme", "nexus"));
    }

    [Fact]
    public async Task Repositories_below_a_folder_with_none_get_their_own_pills()
    {
        // A folder of package repositories showed "no git" and no pills at all.
        var nuget = Path.Combine(_tempRoot, "nuget");
        Directory.CreateDirectory(nuget);
        Repo(Path.Combine("nuget", "llm"));
        Repo(Path.Combine("nuget", "speech"));
        var file = Path.Combine(_tempRoot, "Nuget.code-workspace");
        File.WriteAllText(file, """{ "folders": [ { "path": "nuget" } ] }""");
        var listed = Add("Nuget", nuget, file);
        _gh.Issues = 2;
        _gh.PullRequests = 1;
        var yard = Yard(true, listed);
        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(listed.Id)!.GitLines is [{ Issues: not null, PullRequests: not null }, { Issues: not null, PullRequests: not null }]);

        var lines = yard.FindTile(listed.Id)!.GitLines;
        lines[0].Issues!.Activity.Repo.ShouldBe(new GitHubRepo("acme", "llm"));
        lines[1].PullRequests!.Activity.Repo.ShouldBe(new GitHubRepo("acme", "speech"));
    }

    [Fact]
    public async Task The_first_git_round_starts_the_first_github_round()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        _gh.Hang = true;
        await Patience.Shared.WithinAsync(yard.InitializeAsync(CancellationToken.None));

        await Eventually(() => _gh.Reads >= 1);

        _gh.Names.ShouldContain("name=app");
    }

    [Fact]
    public async Task The_first_github_round_does_not_wait_for_the_tiles_to_show_their_lines()
    {
        var app = Add("App", Repo("app"));
        var ui = new HoldingDispatcher(_ui);
        var yard = Yard(true, ui, app);

        await Patience.Shared.WithinAsync(yard.InitializeAsync(CancellationToken.None));

        await Eventually(() => _gh.Reads >= 1);
        await Patience.Shared.WithinAsync(Task.Run(ui.Release, TestContext.Current.CancellationToken)); // beside the test: these posts are the app's
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
    }

    [Fact]
    public async Task The_pills_show_however_soon_the_first_read_of_GitHub_is_over()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        using var read = new ManualResetEventSlim();
        _activity!.Changed += (_, _) => read.Set();
        TheYardStartsNoSoonerThan(read);

        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
    }

    [Fact]
    public async Task A_folder_seen_later_is_read_without_waiting_for_the_timer()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        var later = Add("Later", Repo("later"));

        _bus.Publish(new WorkspaceRegistered(later));

        await Eventually(() => yard.FindTile(later.Id)?.GitLines[0].Issues is not null);
    }

    /// <summary>A Yard whose one tile has its first pills and no read still running.</summary>
    private async Task<(YardViewModel Yard, Workspace App)> SettledYard(bool withGitHub = true)
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(withGitHub, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Branch is not null);
        if (withGitHub)
        {
            await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        }

        await Quiet(yard);
        return (yard, app);
    }

    private void GitSaysOneFileChanged() =>
        _gitRunner = args => args.StartsWith("status", StringComparison.Ordinal) ? " M a.txt\n" : string.Empty;

    [Fact]
    public async Task Refresh_reads_the_git_info_and_the_pills_without_waiting_for_the_timers()
    {
        var (yard, app) = await SettledYard();
        _gh.Issues = 5;
        GitSaysOneFileChanged();

        await yard.RefreshCommand.ExecuteAsync(null);

        var line = yard.FindTile(app.Id)!.GitLines[0];
        line.DirtyCount.ShouldBe(1);
        line.Issues!.Count.ShouldBe(5);
    }

    [Fact]
    public async Task Refresh_reads_the_git_info_when_there_is_no_github_side()
    {
        var (yard, app) = await SettledYard(withGitHub: false);
        GitSaysOneFileChanged();

        await yard.RefreshCommand.ExecuteAsync(null);

        yard.FindTile(app.Id)!.GitLines[0].DirtyCount.ShouldBe(1);
        yard.RefreshMessage.ShouldBeNull();
    }

    [Fact]
    public async Task While_a_refresh_runs_the_button_says_so_and_a_second_press_reads_nothing_more()
    {
        var (yard, _) = await SettledYard();
        var before = _gh.Reads;
        _gh.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        yard.RefreshButtonText.ShouldBe("Refresh");

        var running = yard.RefreshCommand.ExecuteAsync(null);
        await Eventually(() => _gh.Reads == before + 1);

        yard.RefreshButtonText.ShouldBe("Refreshing…");
        await Patience.Shared.WithinAsync(yard.RefreshCommand.ExecuteAsync(null)); // one that was not ignored would wait for the gate

        _gh.Gate.SetResult();
        await running;
        await Quiet(yard);

        _gh.Reads.ShouldBe(before + 1, "the second press was ignored");
        yard.RefreshButtonText.ShouldBe("Refresh");
    }

    [Fact]
    public async Task A_refresh_keeps_the_button_enabled_so_the_keyboard_stays_on_it()
    {
        var (yard, _) = await SettledYard();
        _gh.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var before = _gh.Reads;

        var running = yard.RefreshCommand.ExecuteAsync(null);
        await Eventually(() => _gh.Reads == before + 1);

        // A button WPF disables while it has the keyboard drops it to the window.
        yard.RefreshCommand.CanExecute(null).ShouldBeTrue();

        _gh.Gate.SetResult();
        await running;
    }

    [Fact]
    public async Task A_refresh_gh_cannot_answer_says_where_to_look_and_keeps_the_last_counts()
    {
        var (yard, app) = await SettledYard();
        _gh.Fail = true;

        await yard.RefreshCommand.ExecuteAsync(null);

        yard.RefreshMessage.ShouldBe("Couldn't read GitHub. Check gh in Settings, GitHub. Any pills show what was last read.");
        yard.FindTile(app.Id)!.GitLines[0].Issues!.Count.ShouldBe(2);
    }

    /// <summary>A Yard of two tiles with their first pills; the second repository's reads can be made to fail.</summary>
    private async Task<YardViewModel> SettledYardOfTwo()
    {
        var app = Add("App", Repo("app"));
        var lib = Add("Lib", Repo("lib"));
        var yard = Yard(true, app, lib);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null && yard.FindTile(lib.Id)!.GitLines[0].Issues is not null);
        await Quiet(yard);
        return yard;
    }

    [Fact]
    public async Task A_refresh_with_one_unread_repository_says_how_many_and_updates_the_others()
    {
        var yard = await SettledYardOfTwo();
        var app = yard.Tiles.Single(t => t.RootPath.EndsWith("app", StringComparison.Ordinal));
        _gh.FailName = "name=lib";
        _gh.Issues = 5;

        await yard.RefreshCommand.ExecuteAsync(null);

        yard.RefreshMessage.ShouldBe("Couldn't read 1 of 2 repositories. Any pills show what was last read.");
        app.GitLines[0].Issues!.Count.ShouldBe(5);
    }

    [Fact]
    public async Task A_line_put_away_stays_away_through_timed_rounds_that_fail()
    {
        var (yard, _) = await SettledYard();
        _gh.Fail = true;
        await yard.RefreshCommand.ExecuteAsync(null);
        yard.DismissRefreshMessageCommand.Execute(null);
        var before = _gh.Reads;

        _time.Advance(YardViewModel.GitHubRefreshInterval);
        await Eventually(() => _gh.Reads > before);
        await Quiet(yard);

        yard.RefreshMessage.ShouldBeNull();
    }

    [Fact]
    public async Task A_timed_round_brings_a_line_already_shown_up_to_date()
    {
        var yard = await SettledYardOfTwo();
        _gh.Fail = true;
        await yard.RefreshCommand.ExecuteAsync(null);
        yard.RefreshMessage.ShouldStartWith("Couldn't read GitHub.");
        _gh.Fail = false;
        _gh.FailName = "name=lib";

        _time.Advance(YardViewModel.GitHubRefreshInterval);

        await Eventually(() => yard.RefreshMessage == "Couldn't read 1 of 2 repositories. Any pills show what was last read.");
    }

    [Fact]
    public async Task A_refresh_that_reads_takes_the_failure_line_away()
    {
        var (yard, _) = await SettledYard();
        _gh.Fail = true;
        await yard.RefreshCommand.ExecuteAsync(null);
        yard.RefreshMessage.ShouldNotBeNull();
        _gh.Fail = false;

        await yard.RefreshCommand.ExecuteAsync(null);

        yard.RefreshMessage.ShouldBeNull();
    }

    [Fact]
    public async Task A_timed_round_that_fails_shows_no_failure_line()
    {
        var (yard, _) = await SettledYard();
        var before = _gh.Reads;
        _gh.Fail = true;

        _time.Advance(YardViewModel.GitHubRefreshInterval);
        await Eventually(() => _gh.Reads > before);
        await Quiet(yard);

        yard.RefreshMessage.ShouldBeNull("nobody pressed anything");
    }

    [Fact]
    public async Task A_timed_round_that_reads_takes_the_failure_line_away()
    {
        var (yard, _) = await SettledYard();
        _gh.Fail = true;
        await yard.RefreshCommand.ExecuteAsync(null);
        yard.RefreshMessage.ShouldNotBeNull();
        _gh.Fail = false;

        _time.Advance(YardViewModel.GitHubRefreshInterval);

        await Eventually(() => yard.RefreshMessage is null);
    }

    [Fact]
    public async Task Every_ten_minutes_all_folders_are_read_again()
    {
        var app = Add("App", Repo("app"));
        var lib = Add("Lib", Repo("lib"));
        var yard = Yard(true, app, lib);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null && yard.FindTile(lib.Id)!.GitLines[0].Issues is not null);
        await Quiet(yard);
        var before = _gh.Reads;

        _time.Advance(YardViewModel.GitHubRefreshInterval - TimeSpan.FromSeconds(1));
        await Quiet(yard);
        _gh.Reads.ShouldBe(before, "not before the ten minutes are up");
        _time.Advance(TimeSpan.FromSeconds(1));

        await Eventually(() => _gh.Reads >= before + 2);
        await Quiet(yard);
        _gh.Names.Count(n => n == "name=app").ShouldBeGreaterThan(1, "the first folder is read again");
        _gh.Names.Count(n => n == "name=lib").ShouldBeGreaterThan(1, "the second folder is read again");
        _gh.Issues = 5;
        _time.Advance(YardViewModel.GitHubRefreshInterval);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues!.Count == 5 && yard.FindTile(lib.Id)!.GitLines[0].Issues!.Count == 5);
    }

    [Fact]
    public async Task A_workspace_added_again_shows_no_old_counts()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        await Quiet(yard);
        _bus.Publish(new WorkspaceUnregistered(app.Id));
        yard.FindTile(app.Id).ShouldBeNull();
        _gh.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _bus.Publish(new WorkspaceRegistered(app));

        await Eventually(() => yard.FindTile(app.Id)?.GitLines[0].Branch == "main");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        yard.FindTile(app.Id)!.GitLines[0].Issues.ShouldBeNull("the counts of the removed tile are old; the new read has not come back");
        _gh.Gate.SetResult();
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
    }

    [Fact]
    public async Task A_workspace_added_again_is_read_fresh_when_a_round_wrote_back_after_it_was_removed()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        using var release = new ManualResetEventSlim();
        var lookups = 0;
        var origin = _originOf;
        _originOf = path =>
        {
            Interlocked.Increment(ref lookups);
            release.Wait(Patience.Gate, TestContext.Current.CancellationToken);
            return origin(path);
        };
        await Patience.Shared.WithinAsync(yard.InitializeAsync(CancellationToken.None));
        await Eventually(() => Volatile.Read(ref lookups) >= 1);
        _bus.Publish(new WorkspaceUnregistered(app.Id));
        await Patience.Shared.WithinAsync(yard.RefreshGitAsync(CancellationToken.None));
        release.Set();
        await Eventually(() => _activity!.Knows(app.RootPath)); // the round that was in flight wrote its mapping back
        await yard.RefreshGitAsync(CancellationToken.None); // the next pass sweeps it
        _activity!.Knows(app.RootPath).ShouldBeFalse();
        _gh.Issues = 7;

        _bus.Publish(new WorkspaceRegistered(app));

        await Eventually(() => yard.FindTile(app.Id)?.GitLines[0].Issues?.Count == 7);
    }

    [Fact]
    public async Task A_workspace_removed_and_added_again_during_a_held_round_is_asked_for_again()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        using var release = new ManualResetEventSlim();
        var lookups = 0;
        var origin = _originOf;
        _originOf = path =>
        {
            Interlocked.Increment(ref lookups);
            release.Wait(Patience.Gate, TestContext.Current.CancellationToken);
            return origin(path);
        };
        await Patience.Shared.WithinAsync(yard.InitializeAsync(CancellationToken.None));
        await Eventually(() => Volatile.Read(ref lookups) >= 1);
        _bus.Publish(new WorkspaceUnregistered(app.Id));
        _bus.Publish(new WorkspaceRegistered(app));
        await Eventually(() => yard.FindTile(app.Id)?.GitLines[0].Branch == "main");
        await Patience.Shared.WithinAsync(yard.RefreshGitAsync(CancellationToken.None));

        release.Set();

        await Eventually(() => Volatile.Read(ref lookups) >= 2);
    }

    [Fact]
    public async Task A_folder_that_left_the_workspace_file_is_dropped_by_the_next_git_round()
    {
        var sdk = Repo("sdk");
        var nexus = Repo("nexus");
        var file = Path.Combine(_tempRoot, "Full.code-workspace");
        File.WriteAllText(file, """{ "folders": [ { "path": "sdk" }, { "path": "nexus" } ] }""");
        var full = Add("Full", sdk, file);
        var yard = Yard(true, full);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(full.Id)!.GitLines is [{ Issues: not null }, { Issues: not null }]);
        await Quiet(yard);
        File.WriteAllText(file, """{ "folders": [ { "path": "sdk" } ] }""");

        await yard.RefreshGitAsync(CancellationToken.None);
        await yard.RefreshGitAsync(CancellationToken.None); // the line left the tile with the first; the folder goes with the second

        _activity!.Knows(nexus).ShouldBeFalse();
        _activity.Knows(sdk).ShouldBeTrue();
    }

    [Fact]
    public async Task A_folder_that_stops_resolving_for_a_pass_keeps_its_result_and_its_pills()
    {
        var sdk = Repo("sdk");
        var nexus = Repo("nexus");
        var file = Path.Combine(_tempRoot, "Full.code-workspace");
        File.WriteAllText(file, """{ "folders": [ { "path": "sdk" }, { "path": "nexus" } ] }""");
        var full = Add("Full", sdk, file);
        var yard = Yard(true, full);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(full.Id)!.GitLines is [{ Issues: not null }, { Issues: not null }]);
        await Quiet(yard);
        var reads = _gh.Reads;
        Directory.Delete(nexus, recursive: true); // an unplugged share, say

        await yard.RefreshGitAsync(CancellationToken.None);
        Repo("nexus");
        await yard.RefreshGitAsync(CancellationToken.None);
        await Quiet(yard);

        yard.FindTile(full.Id)!.GitLines.Count.ShouldBe(2);
        yard.FindTile(full.Id)!.GitLines[1].Issues.ShouldNotBeNull();
        _gh.Reads.ShouldBe(reads, "the result was kept, so nothing is asked again");
    }

    [Fact]
    public async Task A_git_pass_that_throws_after_computing_the_lines_still_asks_about_the_folder()
    {
        var root = Repo("app");
        Directory.CreateDirectory(Path.Combine(root, ".git", "worktrees", "wt")); // a linked worktree: the pass lists them
        _gitRunner = args => args.StartsWith("worktree", StringComparison.Ordinal) ? throw new InvalidOperationException("boom") : string.Empty;
        var app = Add("App", root);
        var yard = Yard(true, app);

        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
    }

    [Fact]
    public async Task Git_rounds_during_a_slow_origin_read_make_one_read()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        using var release = new ManualResetEventSlim();
        var lookups = 0;
        var origin = _originOf;
        _originOf = path =>
        {
            Interlocked.Increment(ref lookups);
            release.Wait(Patience.Gate, TestContext.Current.CancellationToken);
            return origin(path);
        };
        await Patience.Shared.WithinAsync(yard.InitializeAsync(CancellationToken.None));
        await Eventually(() => Volatile.Read(ref lookups) >= 1);

        for (var i = 0; i < 3; i++)
        {
            await Patience.Shared.WithinAsync(yard.RefreshGitAsync(CancellationToken.None));
        }

        release.Set();
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        await Quiet(yard);
        _gh.Reads.ShouldBe(1);
        Volatile.Read(ref lookups).ShouldBe(1);
    }

    [Fact]
    public async Task A_round_that_ended_in_failure_is_asked_for_again_by_the_next_git_round()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        var lookups = 0;
        var origin = _originOf;
        _originOf = path => Interlocked.Increment(ref lookups) == 1 ? OriginLookup.Failure : origin(path);

        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => Volatile.Read(ref lookups) >= 1);

        await Patience.Shared.UntilAsync(async () =>
        {
            await yard.RefreshGitAsync(CancellationToken.None);
            return yard.FindTile(app.Id)!.GitLines[0].Issues is not null;
        });
    }

    [Fact]
    public async Task A_change_that_lands_between_computing_the_lines_and_posting_them_still_shows_the_newer_pills()
    {
        var app = Add("App", Repo("app"));
        var late = new LateDispatcher(_ui);
        var yard = Yard(true, late, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        await Quiet(yard);
        late.BlockNth(2); // the pass reads the tiles, then posts its lines
        var pass = yard.RefreshGitAsync(CancellationToken.None);
        await Eventually(() => late.Blocked);
        _gh.Issues = 5;

        await Patience.Shared.WithinAsync(_activity!.RefreshAsync([app.RootPath], CancellationToken.None));
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues!.Count == 5);
        late.Release();
        await pass;

        yard.FindTile(app.Id)!.GitLines[0].Issues!.Count.ShouldBe(5);
    }

    [Fact]
    public async Task A_repository_whose_branch_cannot_be_read_keeps_its_pills()
    {
        // A reftable repository: HEAD holds a placeholder and only git can tell the branch, which it does not for a moment.
        var root = Path.Combine(_tempRoot, "headless");
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "ref: refs/heads/.invalid\n");
        var app = Add("Headless", root);
        var yard = Yard(true, app);

        await yard.InitializeAsync(CancellationToken.None);

        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        yard.FindTile(app.Id)!.GitLines[0].Branch.ShouldBeNull();
    }

    [Fact]
    public async Task A_folder_under_a_repository_at_the_user_profile_gets_no_origin_lookup_and_no_pills()
    {
        var home = Path.Combine(_tempRoot, "home");
        Directory.CreateDirectory(Path.Combine(home, ".git"));
        File.WriteAllText(Path.Combine(home, ".git", "HEAD"), "ref: refs/heads/main\n");
        var work = Path.Combine(home, "work");
        Directory.CreateDirectory(work);
        _profile = home;
        var asked = 0;
        _originOf = _ =>
        {
            Interlocked.Increment(ref asked);
            return new OriginLookup("https://github.com/acme/dotfiles.git");
        };
        var app = Add("Work", work);
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);

        await yard.RefreshGitAsync(CancellationToken.None);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Volatile.Read(ref asked).ShouldBe(0);
        yard.FindTile(app.Id)!.GitLines[0].Text.ShouldBe("no git");
        yard.FindTile(app.Id)!.GitLines[0].Issues.ShouldBeNull();
    }

    [Fact]
    public async Task A_github_round_that_never_ends_does_not_hold_up_git()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        _gh.Hang = true;
        await Patience.Shared.WithinAsync(yard.InitializeAsync(CancellationToken.None));
        await Eventually(() => _gh.Reads >= 1);

        await Patience.Shared.WithinAsync(yard.RefreshGitAsync(CancellationToken.None));

        var line = yard.FindTile(app.Id)!.GitLines.ShouldHaveSingleItem();
        line.Branch.ShouldBe("main");
        line.Issues.ShouldBeNull();
    }

    [Fact]
    public async Task The_ten_minute_round_runs_off_the_ui_thread_and_a_slow_origin_does_not_hold_it_up()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        await Quiet(yard);

        // From here git blocks as it does on a folder on an offline share. The timer posts to the UI thread: the time passes in a
        // post on a thread of its own, which a round that asks git right there would hold up, or else the posts after it.
        using var release = new ManualResetEventSlim();
        var lookup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var origin = _originOf;
        _originOf = path =>
        {
            lookup.TrySetResult(_ui.RunsHere);
            release.Wait(Patience.Gate, TestContext.Current.CancellationToken); // longer than the waits below for what it would hold up
            return origin(path);
        };
        var ui = new Thread(() => _ui.Post(() => _time.Advance(YardViewModel.GitHubRefreshInterval))) { IsBackground = true, Name = "test-ui" };

        try
        {
            ui.Start();
            Patience.Shared.Within(ui.Join, "a slow git held up the UI thread");
            (await Patience.Shared.WithinAsync(lookup.Task)).ShouldBeFalse("git is asked off the UI thread");
            await Patience.Shared.UntilAsync(() => _ui.InvokeAsync(() => true, Timeout.InfiniteTimeSpan), "a slow git held up the UI thread");
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task An_origin_that_is_gone_takes_the_pills_off_the_line()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        _originOf = _ => OriginLookup.NoOrigin;

        _time.Advance(YardViewModel.GitHubRefreshInterval);

        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is null);
    }

    [Fact]
    public async Task A_round_with_nothing_new_keeps_the_lines()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(true, app);
        await yard.InitializeAsync(CancellationToken.None);
        await Eventually(() => yard.FindTile(app.Id)!.GitLines[0].Issues is not null);
        await Quiet(yard);
        var lines = yard.FindTile(app.Id)!.GitLines;
        var before = _gh.Reads;

        _time.Advance(YardViewModel.GitHubRefreshInterval);
        await Eventually(() => _gh.Reads > before);
        await Quiet(yard);
        await yard.RefreshGitAsync(CancellationToken.None);

        yard.FindTile(app.Id)!.GitLines.ShouldBeSameAs(lines, "an open popup would close if the lines were swapped for equal ones");
    }

    [Fact]
    public async Task No_activity_service_means_no_pills()
    {
        var app = Add("App", Repo("app"));
        var yard = Yard(false, app);
        await yard.InitializeAsync(CancellationToken.None);

        await yard.RefreshGitAsync(CancellationToken.None);

        var line = yard.FindTile(app.Id)!.GitLines.ShouldHaveSingleItem();
        line.Issues.ShouldBeNull();
        line.PullRequests.ShouldBeNull();
        _gh.Reads.ShouldBe(0);
    }

    private static GitHubPill Pill(int count, GitHubItemKind kind = GitHubItemKind.Issue, IReadOnlyList<GitHubItem>? items = null) =>
        new(new RepoActivity(new GitHubRepo("acme", "SomeRepo"), "me", count, count, items ?? [], items ?? []), kind);

    [Fact]
    public void The_heading_names_the_repository_and_the_count()
    {
        Pill(19).Heading.ShouldBe("SomeRepo 19 open");
    }

    [Theory]
    [InlineData(19, 5, "+14 more. Click the pill for all of them")]
    [InlineData(5, 5, null)]
    [InlineData(12, 4, "+8 more. Click the pill for all of them")]
    [InlineData(5, 4, "+1 more. Click the pill for all of them")]
    [InlineData(4, 4, null)]
    public void More_text_counts_what_the_preview_leaves_out(int count, int shown, string? expected)
    {
        var items = Enumerable.Range(1, shown).Select(n => new GitHubItem(n, "t", "u", DateTimeOffset.UnixEpoch, [])).ToList();

        Pill(count, items: items).MoreText.ShouldBe(expected);
    }

    [Theory]
    [InlineData("someone", "me", "by someone")]
    [InlineData("Me", "me", null)]
    [InlineData(null, "me", null)]
    public void The_author_is_named_only_when_it_is_not_the_account(string? author, string account, string? expected)
    {
        var item = new GitHubItem(7, "t", "https://github.com/acme/SomeRepo/pull/7", DateTimeOffset.Now, [], "branch", author);

        var row = GitHubRow.From(item, account, DateTimeOffset.Now);

        row.ByText.ShouldBe(expected);
        row.NumberText.ShouldBe("#7");
    }

    [Theory]
    [InlineData(3 * 60, "updated today")]
    [InlineData(4 * 24 * 60, "updated 4d ago")]
    [InlineData(157 * 24 * 60, "updated 5 months ago")]
    public void The_age_is_told_roughly(int minutesAgo, string expected)
    {
        var now = new DateTimeOffset(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);
        var item = new GitHubItem(7, "t", "https://github.com/acme/SomeRepo/issues/7", now.AddMinutes(-minutesAgo), []);

        GitHubRow.From(item, "me", now).AgeText.ShouldBe(expected);
    }
}
