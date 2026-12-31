using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Hosting.VsCode;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

public sealed class YardDirectoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 30, 12, 0, 0, TimeSpan.Zero);
    private const string DiffusionFile = @"E:\Repos\Diffusion-Full.code-workspace";
    private readonly FakeTimeProvider _time = new(Now);
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly IWorkspaceStore _store = Substitute.For<IWorkspaceStore>();
    private readonly Track _tools = new() { Name = "Tools", SortOrder = 0 };
    private readonly Track _apps = new() { Name = "Apps", SortOrder = 1 };
    private readonly Workspace _codeSwitchX;
    private readonly Workspace _diffusion;
    private readonly Dictionary<string, SessionSnapshot> _sessions = [];
    private readonly YardViewModel _yard;

    public YardDirectoryTests()
    {
        _codeSwitchX = new Workspace { Name = "CodeSwitchX", RootPath = @"E:\Repos\CodeSwitchX", TrackId = _tools.Id, Number = 1 };
        _diffusion = new Workspace
        {
            Name = "Diffusion-Full", RootPath = @"E:\Repos\DiffusionNexus.Installer.SDK", WorkspaceFile = DiffusionFile, TrackId = _apps.Id, Number = 2,
        };
        _store.GetTracksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Track>>([_tools, _apps]));
        _store.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_codeSwitchX, _diffusion]));
        var resolver = new WorkspaceResolver();
        var engine = new SessionEngine(_bus, resolver, _time, NullLogger<SessionEngine>.Instance);
        var pricing = Substitute.For<IPricingProvider>();
        pricing.Pricing.Returns(PricingTable.Default);
        _yard = new YardViewModel(_store, new WorkspaceRegistry(_store, resolver, _bus), engine, pricing,
            new GitInspector((_, _, _) => Task.FromResult<string?>(null)), _bus, new ImmediateDispatcher(), _time, NullLogger<YardViewModel>.Instance);
    }

    private YardDirectory Directory(IUiDispatcher? ui = null) => new(_yard, id => _sessions.GetValueOrDefault(id), ui ?? new ImmediateDispatcher(),
        file => file == DiffusionFile
            ? [new WorkspaceFolder(@"E:\Repos\DiffusionNexus.Installer.SDK", null), new WorkspaceFolder(@"E:\Repos\DiffusionNexus", "Nexus app")]
            : null);

    private void Chat(string id, Workspace workspace, SessionState state, string? title = "A chat", string? model = null)
    {
        var snapshot = new SessionSnapshot
        {
            SessionId = id,
            WorkspaceId = workspace.Id,
            Title = title,
            State = state,
            StartedAt = Now.AddMinutes(-30),
            LastEventAt = Now.AddMinutes(-5),
            StateSince = Now.AddMinutes(-5),
            Model = model,
            LastToolName = title is null ? null : "Edit",
            LastNotification = state == SessionState.Waiting ? "Claude needs your permission to use Bash" : null,
            Cwd = workspace.RootPath,
            LatestContext = title is null ? TokenUsage.Zero : new TokenUsage(50_000, 0, 0, 0, 0),
        };
        _sessions[id] = snapshot;
        _yard.Apply(snapshot);
    }

    [Fact]
    public async Task Every_tile_is_a_workspace_with_its_track_and_git_lines()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        await _yard.CurrentGitRefresh; // its "no git" lines would land over the ones shown here
        _yard.FindTile(_codeSwitchX.Id)!.ShowGit([new GitLine(null, "main", 0)]);
        _yard.FindTile(_diffusion.Id)!.ShowGit([new GitLine("DiffusionNexus.Installer.SDK", "develop", 3), new GitLine("Nexus app", "main", null)]);

        var workspaces = await Directory().WorkspacesAsync(CancellationToken.None);

        workspaces.Select(w => (w.Number, w.Name, w.Track)).ShouldBe([(1, "CodeSwitchX", "Tools"), (2, "Diffusion-Full", "Apps")]);
        workspaces[0].Git.ShouldBe([new YardGitLine(null, "main", "clean")]);
        workspaces[1].Git.ShouldBe([new YardGitLine("DiffusionNexus.Installer.SDK", "develop", "3 changed"), new YardGitLine("Nexus app", "main", null)]);
    }

    /// <summary>#522: whatever the tiles show at the moment, a chat is one chat, and the news of all of them is told.</summary>
    [Fact]
    public async Task A_chat_two_tiles_show_is_named_once_and_holds_up_no_news()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        using var news = new ChatNews(_bus, Directory(), _time, _ => null);
        foreach (var tile in _yard.Tiles.ToList())
        {
            tile.ShowTabs(new OpenChatTabs(Now, [new OpenChatTab("old", "An old chat")]), new Dictionary<string, TabConversation>());
        }

        Chat("b", _codeSwitchX, SessionState.Idle);
        _yard.Tiles.Count(t => t.Chats.Any(c => c.SessionId == "old")).ShouldBe(2, "what this is about");
        _bus.Publish(new SessionChanged(_sessions["b"] with { State = SessionState.Working, StateSince = Now }, _sessions["b"] with { StateSince = Now }));

        (await news.TakeAsync(CancellationToken.None)).ShouldHaveSingleItem().SessionId.ShouldBe("b");
        (await Directory().ChatsAsync(CancellationToken.None)).Select(c => c.Id).ShouldBe(["old", "b"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_line_behind_GitHub_says_so_in_place_of_clean()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        await _yard.CurrentGitRefresh;
        _yard.FindTile(_codeSwitchX.Id)!.ShowGit([new GitLine(null, "main", 0, Behind: new GitBehind(12))]);
        _yard.FindTile(_diffusion.Id)!.ShowGit([new GitLine("Nexus app", "main", 3, Behind: new GitBehind(null))]);

        var workspaces = await Directory().WorkspacesAsync(CancellationToken.None);

        workspaces[0].Git.ShouldBe([new YardGitLine(null, "main", "12 behind")]);
        workspaces[1].Git.ShouldBe([new YardGitLine("Nexus app", "main", "3 changed, behind")]);
    }

    [Fact]
    public async Task A_workspace_file_s_folders_are_named_as_the_file_names_them()
    {
        await _yard.InitializeAsync(CancellationToken.None);

        var workspaces = await Directory().WorkspacesAsync(CancellationToken.None);

        workspaces[0].Folders.ShouldBe([new YardFolder("CodeSwitchX", @"E:\Repos\CodeSwitchX")]);
        workspaces[1].Folders.ShouldBe([
            new YardFolder("DiffusionNexus.Installer.SDK", @"E:\Repos\DiffusionNexus.Installer.SDK"),
            new YardFolder("Nexus app", @"E:\Repos\DiffusionNexus"),
        ]);
    }

    [Fact]
    public async Task The_root_comes_first_even_when_the_workspace_file_lists_only_folders_below_it()
    {
        _diffusion.RootPath = @"E:\Repos\Diffusion";
        _diffusion.WorkspaceFile = DiffusionFile;
        await _yard.InitializeAsync(CancellationToken.None);
        var directory = new YardDirectory(_yard, _ => null, new ImmediateDispatcher(),
            _ => [new WorkspaceFolder(@"E:\Repos\Diffusion\src\App", null), new WorkspaceFolder(@"E:\Repos\Diffusion\src\Installer", null)]);

        var workspaces = await directory.WorkspacesAsync(CancellationToken.None);

        workspaces[1].Folders.ShouldBe([
            new YardFolder("Diffusion", @"E:\Repos\Diffusion"),
            new YardFolder("App", @"E:\Repos\Diffusion\src\App"),
            new YardFolder("Installer", @"E:\Repos\Diffusion\src\Installer"),
        ]);
    }

    [Fact]
    public async Task A_root_the_workspace_file_lists_later_comes_first_under_the_file_s_name_for_it()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        var directory = new YardDirectory(_yard, _ => null, new ImmediateDispatcher(),
            _ => [new WorkspaceFolder(@"E:\Repos\DiffusionNexus", null), new WorkspaceFolder(@"e:\repos\diffusionnexus.installer.sdk", "Installer")]);

        var workspaces = await directory.WorkspacesAsync(CancellationToken.None);

        workspaces[1].Folders.Select(f => f.Name).ShouldBe(["Installer", "DiffusionNexus"]);
    }

    [Fact]
    public async Task A_workspace_file_that_cannot_be_read_now_leaves_the_root_folder()
    {
        _diffusion.WorkspaceFile = @"E:\Repos\locked.code-workspace";
        await _yard.InitializeAsync(CancellationToken.None);

        var workspaces = await Directory().WorkspacesAsync(CancellationToken.None);

        workspaces[1].Folders.ShouldBe([new YardFolder("DiffusionNexus.Installer.SDK", @"E:\Repos\DiffusionNexus.Installer.SDK")]);
    }

    [Fact]
    public async Task The_chats_are_the_rows_the_tiles_show_with_what_the_engine_knows_of_them()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-wait", _codeSwitchX, SessionState.Waiting, "Raven brain", "claude-sonnet-5-5");
        Chat("s-work", _diffusion, SessionState.Working, "Installer icons");
        _yard.Tick(Now);

        var chats = await Directory().ChatsAsync(CancellationToken.None);

        var waiting = chats.Single(c => c.Id == "s-wait");
        waiting.Title.ShouldBe("Raven brain");
        waiting.WorkspaceId.ShouldBe(_codeSwitchX.Id);
        waiting.Workspace.ShouldBe("CodeSwitchX");
        waiting.State.ShouldBe(SessionState.Waiting);
        waiting.NeedsYou.ShouldBeTrue();
        waiting.StateFor.ShouldBe("5m");
        waiting.Model.ShouldBe("claude-sonnet-5-5");
        waiting.LastTool.ShouldBe("Edit");
        waiting.LastNotification.ShouldBe("Claude needs your permission to use Bash");
        waiting.Cwd.ShouldBe(@"E:\Repos\CodeSwitchX");
        waiting.ContextFill.ShouldBeGreaterThan(0);
        chats.Single(c => c.Id == "s-work").NeedsYou.ShouldBeFalse();
    }

    /// <summary>
    /// #487: its hooks tell a use; a turn taken while the app was closed only its transcript does, by its last request that was a use. Its very
    /// last is none when it was a keep-alive ping's (#386), and may be one in a chat stored before the last that was a use was (#499).
    /// </summary>
    /// <param name="hooks">How many minutes ago its hooks told the last use; null for none.</param>
    /// <param name="request">And when it sent the last request that was a use of it.</param>
    /// <param name="last">And its very last one.</param>
    /// <param name="ping">Its last turn is a ping's.</param>
    [Theory]
    [InlineData(10, 20, 20, false, 10)]
    [InlineData(20, 10, 10, false, 10)]
    [InlineData(null, 10, 10, false, 10)]
    [InlineData(10, null, null, false, 10)]
    [InlineData(20, null, 10, true, 20)]
    [InlineData(30, 20, 10, true, 20)]
    [InlineData(20, null, 10, false, 20)] // stored before #499
    [InlineData(null, null, 10, false, null)]
    [InlineData(null, null, null, false, null)]
    public async Task A_chat_was_last_used_when_its_hooks_or_its_last_request_that_was_a_use_say(int? hooks, int? request, int? last, bool ping, int? used)
    {
        static DateTimeOffset? Ago(int? minutes) => minutes is { } m ? Now.AddMinutes(-m) : null;
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s1", _codeSwitchX, SessionState.Idle);
        _sessions["s1"] = _sessions["s1"] with { LastUseAt = Ago(hooks), LastUseRequestAt = Ago(request), LastRequestAt = Ago(last), KeepAliveTurn = ping };

        var chat = (await Directory().ChatsAsync(CancellationToken.None)).ShouldHaveSingleItem();

        chat.LastUsedAt.ShouldBe(Ago(used));
        chat.KeepAliveTurn.ShouldBe(ping);
    }

    /// <summary>#487: a turn that ended on an API error leaves the chat idle, which alone would say that it is done.</summary>
    [Fact]
    public async Task A_chat_whose_turn_failed_says_so()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-done", _codeSwitchX, SessionState.Idle);
        Chat("s-failed", _codeSwitchX, SessionState.Idle);
        _sessions["s-failed"] = _sessions["s-failed"] with { TurnFailed = true };

        var chats = await Directory().ChatsAsync(CancellationToken.None);

        chats.Single(c => c.Id == "s-failed").TurnFailed.ShouldBeTrue();
        chats.Single(c => c.Id == "s-done").TurnFailed.ShouldBeFalse();
    }

    [Fact]
    public async Task A_session_that_is_no_chat_is_left_out_like_on_the_board()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-idle", _codeSwitchX, SessionState.Idle, title: null);

        (await Directory().ChatsAsync(CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_chat_open_in_VS_Code_has_its_send_name_whoever_started_it()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-code", _codeSwitchX, SessionState.Idle, "In VS Code");
        Chat("s-closed", _codeSwitchX, SessionState.Idle, "Tab closed");
        Chat("s-voice", _diffusion, SessionState.Working, "Raven's own");
        var directory = new YardDirectory(_yard, id => _sessions.GetValueOrDefault(id), new ImmediateDispatcher(), _ => null,
            isVoice: id => id == "s-voice",
            sendNameOf: id => id == "s-closed" ? null : "name-of-" + id);

        var chats = await directory.ChatsAsync(CancellationToken.None);

        chats.Single(c => c.Id == "s-code").SendName.ShouldBe("name-of-s-code");
        chats.Single(c => c.Id == "s-closed").SendName.ShouldBeNull();
        var voice = chats.Single(c => c.Id == "s-voice");
        voice.SendName.ShouldBe("name-of-s-voice", "Raven's chats are VS Code chats like any other");
        voice.Voice.ShouldBeTrue();
        chats.Single(c => c.Id == "s-code").Voice.ShouldBeFalse();
    }

    /// <summary>#531: whatever name its Claude Code goes by, the app tells it things itself.</summary>
    [Fact]
    public async Task A_chat_that_runs_in_CodeSwitchX_has_no_send_name()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-here", _codeSwitchX, SessionState.Idle, "Runs here");
        Chat("s-code", _codeSwitchX, SessionState.Idle, "In VS Code");
        var directory = new YardDirectory(_yard, id => _sessions.GetValueOrDefault(id), new ImmediateDispatcher(), _ => null,
            sendNameOf: id => "name-of-" + id, runsHere: id => id == "s-here", closingCosts: id => id == "s-here" ? "a message is lost" : null, isBusyHere: _ => true);

        (await directory.ChatsAsync(CancellationToken.None)).Select(c => (c.Id, c.RunsHere, c.SendName, c.ClosingCosts, c.IsBusyHere))
            .ShouldBe([("s-here", true, null, "a message is lost", true), ("s-code", false, "name-of-s-code", null, false)], ignoreOrder: true);
    }

    /// <summary>#548: of one project, or of all with the latest used first; not those that have a row, on whatever tile.</summary>
    [Fact]
    public async Task The_earlier_chats_are_those_without_a_row()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-row", _codeSwitchX, SessionState.Idle, "Has a row");
        var day = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        EarlierChat Of(string id, Workspace workspace, int day0) => new(id, id, workspace.Id, day.AddDays(day0), id + ".jsonl");
        var store = Substitute.For<ISessionStore>();
        store.GetConversationsOfAsync(_codeSwitchX.Id, Arg.Any<CancellationToken>()).Returns([Of("new", _codeSwitchX, 3), Of("old", _codeSwitchX, 1)]);
        store.GetConversationsOfAsync(_diffusion.Id, Arg.Any<CancellationToken>()).Returns([Of("s-row", _diffusion, 4), Of("between", _diffusion, 2)]);
        var directory = new YardDirectory(_yard, _ => null, new ImmediateDispatcher(), _ => null, earlier: new EarlierChats(store, new FakeHostedChats(), _ => true));

        (await directory.EarlierChatsAsync(_codeSwitchX.Id, CancellationToken.None)).Select(c => c.Id).ShouldBe(["new", "old"]);
        (await directory.EarlierChatsAsync(null, CancellationToken.None)).Select(c => c.Id).ShouldBe(["new", "between", "old"]);
        (await directory.EarlierChatsAsync(Guid.NewGuid(), CancellationToken.None)).ShouldBeEmpty("it left the Yard");
    }

    /// <summary>#548: "this chat" is that one then, and none of those on the board.</summary>
    [Fact]
    public async Task An_earlier_chat_that_is_being_read_is_told_by_its_title()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-row", _codeSwitchX, SessionState.Idle, "Release notes");
        var store = Substitute.For<ISessionStore>();
        store.GetConversationsOfAsync(_codeSwitchX.Id, Arg.Any<CancellationToken>()).Returns([new EarlierChat("old", "Fix the lamp", _codeSwitchX.Id, default, "old.jsonl")]);
        var directory = new YardDirectory(_yard, _ => null, new ImmediateDispatcher(), _ => null, earlier: new EarlierChats(store, new FakeHostedChats(), _ => true));
        (await directory.EarlierOnScreenAsync(CancellationToken.None)).ShouldBeNull("nothing is on screen");

        _yard.ChatShows(_codeSwitchX.Id, "s-row");
        (await directory.EarlierOnScreenAsync(CancellationToken.None)).ShouldBeNull("it has its row");

        _yard.ChatShows(_codeSwitchX.Id, "old");
        (await directory.EarlierOnScreenAsync(CancellationToken.None)).ShouldBe(new ChatRead("old", "Fix the lamp"));
        _yard.ChatShows(_codeSwitchX.Id, "unknown");
        (await directory.EarlierOnScreenAsync(CancellationToken.None)).ShouldBe(new ChatRead("unknown", "a closed chat"));
    }

    /// <summary>#548: it is no earlier chat, and none of those lists has it: its tab is open, and it only has no row while nothing goes on in it.</summary>
    [Fact]
    public async Task An_idle_chat_the_Yard_hides_is_told_as_that_while_it_is_being_read()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-row", _codeSwitchX, SessionState.Idle, "Release notes");
        _yard.FindTile(_codeSwitchX.Id)!.ShowTabs(new OpenChatTabs(Now, [new OpenChatTab("s-row", "Release notes")]), new Dictionary<string, TabConversation>());
        _yard.HideIdleAfter = TimeSpan.Zero;
        _yard.ChatShows(_codeSwitchX.Id, "s-row");

        (await Directory().EarlierOnScreenAsync(CancellationToken.None)).ShouldBe(new ChatRead("s-row", "Release notes", Hidden: true));
    }

    /// <summary>#507: also one nobody knows any more that Raven started, as after a restart of the app.</summary>
    [Fact]
    public async Task A_chat_Raven_keeps_for_GitHub_issues_is_told_as_that()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("s-issues", _codeSwitchX, SessionState.Idle, "Check the open issues");
        Chat("s-other", _codeSwitchX, SessionState.Idle, "Another");
        var directory = new YardDirectory(_yard, id => _sessions.GetValueOrDefault(id), new ImmediateDispatcher(), _ => null, isForIssues: id => id == "s-issues");

        (await directory.ChatsAsync(CancellationToken.None)).Select(c => (c.Id, c.ForIssues, c.Voice))
            .ShouldBe([("s-issues", true, false), ("s-other", false, false)], ignoreOrder: true);
        (await Directory().ChatsAsync(CancellationToken.None)).ShouldAllBe(c => !c.ForIssues, "nobody says so");
    }

    [Fact]
    public async Task A_UI_thread_that_never_answers_fails_the_read_instead_of_hanging_it()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        var directory = Directory(new NeverDispatcher());
        directory.UiTimeout = TimeSpan.FromMilliseconds(50);

        await Should.ThrowAsync<TimeoutException>(() => directory.ChatsAsync(CancellationToken.None));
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

    /// <summary>#517: the chat the user has in front of them in the project view, and no other.</summary>
    [Fact]
    public async Task The_chat_on_screen_is_told_apart()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Chat("one", _codeSwitchX, SessionState.Working);
        Chat("two", _codeSwitchX, SessionState.Working);
        async Task<IEnumerable<string>> OnScreenAsync() => (await Directory().ChatsAsync(CancellationToken.None)).Where(c => c.OnScreen).Select(c => c.Id);
        (await OnScreenAsync()).ShouldBeEmpty();

        _yard.ChatShows(_codeSwitchX.Id, "two");
        (await OnScreenAsync()).ShouldBe(["two"]);

        _yard.ChatShows(null, null);
        (await OnScreenAsync()).ShouldBeEmpty();
    }

    /// <summary>#520: "which projects have I moved over?"</summary>
    [Fact]
    public async Task A_workspace_with_a_place_of_its_own_says_where_it_opens()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        _yard.ShowPlaces(ProjectPlace.VsCode, new Dictionary<Guid, ProjectPlace> { [_diffusion.Id] = ProjectPlace.CodeSwitchX });

        (await Directory().WorkspacesAsync(CancellationToken.None)).Select(w => w.OpensIn).ShouldBe([null, "CodeSwitchX"]);
    }
}
