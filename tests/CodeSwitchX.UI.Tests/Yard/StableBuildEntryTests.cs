using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Telemetry;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#423: a tile's Build new version / Run entries.</summary>
public class StableBuildEntryTests : IDisposable
{
    private readonly Launcher _launcher = new();
    private readonly Dialogs _dialogs = new();
    private readonly WorkspaceTileViewModel _tile;
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "csx-entry-" + Guid.NewGuid().ToString("N"));

    public StableBuildEntryTests()
    {
        _tile = Tile(@"c:\repo\app", (_, _, _) => Task.FromResult<string?>(null));
    }

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    private WorkspaceTileViewModel Tile(string root, Func<string, string, CancellationToken, Task<string?>> runGit)
    {
        var app = new Workspace { Name = "App", RootPath = root, TrackId = Guid.NewGuid() };
        var store = Substitute.For<IWorkspaceStore>();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var resolver = new WorkspaceResolver();
        var time = new FakeTimeProvider();
        var pricing = Substitute.For<IPricingProvider>();
        pricing.Pricing.Returns(PricingTable.Default);
        var yard = new YardViewModel(store, new WorkspaceRegistry(store, resolver, bus), new SessionEngine(bus, resolver, time, NullLogger<SessionEngine>.Instance),
            pricing, new GitInspector(runGit), bus, new ImmediateDispatcher(), time, NullLogger<YardViewModel>.Instance,
            stableBuilds: _launcher, dialogs: _dialogs);
        return new WorkspaceTileViewModel(app, yard);
    }

    /// <summary>A repository on <paramref name="branch"/> with the stable-build scripts, naming no release branch.</summary>
    private string RepoOn(string branch)
    {
        var root = Path.Combine(_temp, "app");
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "HEAD"), $"ref: refs/heads/{branch}\n");
        Directory.CreateDirectory(Path.Combine(root, "scripts"));
        File.WriteAllText(Path.Combine(root, "scripts", "build.ps1"), "# build");
        File.WriteAllText(Path.Combine(root, "scripts", "_common.ps1"), "$script:ShortcutName = 'app.lnk'\n");
        return root;
    }

    [Fact]
    public async Task Build_reads_git_again_and_says_why_when_the_branch_moved_since_the_menu_opened()
    {
        // The menu went by a round up to 30 s old; the press reads the tile's git first (#425).
        var root = RepoOn("feature/x");
        var tile = Tile(root, (_, _, _) => Task.FromResult<string?>(string.Empty));
        tile.ShowGit([Line(root)]); // main and clean, as the last round saw it
        var entry = tile.StableBuildEntries().ShouldHaveSingleItem();
        entry.CanBuild.ShouldBeTrue();

        await entry.BuildCommand.ExecuteAsync(null);

        _dialogs.Told.ShouldBe(["Not building app: On feature/x - a stable build runs from main or develop."]);
        _dialogs.Asked.ShouldBeEmpty("nothing to confirm");
        _launcher.Built.ShouldBeEmpty();
    }

    [Fact]
    public async Task Build_says_so_when_the_scripts_went_since_the_menu_opened()
    {
        var root = RepoOn("main");
        var tile = Tile(root, (_, _, _) => Task.FromResult<string?>(string.Empty));
        tile.ShowGit([Line(root)]);
        File.Delete(Path.Combine(root, "scripts", "build.ps1"));

        await tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _dialogs.Told.ShouldBe(["Not building app: its build scripts are not there any more."]);
        _launcher.Built.ShouldBeEmpty();
    }

    /// <summary>A repository on main whose scripts can keep the version (#478), at version 0.1.0.54.</summary>
    private string RepoThatCanKeepItsVersion()
    {
        var root = RepoOn("main");
        File.WriteAllText(Path.Combine(root, "scripts", "build.ps1"), "param([switch]$NoBump)");
        File.WriteAllText(Path.Combine(root, "Directory.Build.props"), "<Project><PropertyGroup><Version>0.1.0.54</Version></PropertyGroup></Project>");
        return root;
    }

    [Theory]
    [InlineData(StableBuildAnswer.BuildSameVersion, true)]
    [InlineData(StableBuildAnswer.BuildNewVersion, false)]
    public async Task Build_raises_the_version_only_when_the_user_says_so(StableBuildAnswer answer, bool keepsVersion)
    {
        // The entry was made before the scripts could keep the version; the press reads them again and goes by that (#478).
        var root = RepoThatCanKeepItsVersion();
        var tile = Tile(root, (_, _, _) => Task.FromResult<string?>(string.Empty));
        tile.ShowGit([Line(root)]);
        _dialogs.BuildAnswer = answer;

        await tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        var question = _dialogs.AskedToBuild.ShouldHaveSingleItem();
        question.Raise.ShouldBe("Also raise the version (0.1.0.54 → 0.1.0.55), commit and push it");
        question.Unticked.ShouldBe("Not ticked, the build keeps version 0.1.0.54, and nothing is committed or pushed.");
        _dialogs.Asked.ShouldBeEmpty("one question, not two");
        _launcher.Built.ShouldBe([root]);
        _launcher.BuiltSameVersion.ShouldBe(keepsVersion ? [root] : []);
    }

    [Fact]
    public async Task Build_starts_nothing_when_its_question_is_cancelled()
    {
        var root = RepoThatCanKeepItsVersion();
        var tile = Tile(root, (_, _, _) => Task.FromResult<string?>(string.Empty));
        tile.ShowGit([Line(root)]);
        _dialogs.BuildAnswer = StableBuildAnswer.Cancel;

        await tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _dialogs.AskedToBuild.ShouldHaveSingleItem();
        _launcher.Built.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true, "Build stable version")]
    [InlineData(false, "Build new version")]
    public void The_entry_says_new_only_where_the_build_always_makes_a_new_version(bool canKeepVersion, string header)
    {
        _tile.ShowGit([Line(@"c:\repo\app") with { StableBuild = new StableBuildRepo(@"c:\repo\app", "app.lnk", CanKeepVersion: canKeepVersion) }]);

        _tile.StableBuildEntries().ShouldHaveSingleItem().BuildHeader.ShouldBe(header);
    }

    [Fact]
    public async Task Build_of_a_script_that_always_raises_the_version_asks_as_before()
    {
        // An app whose script has no -NoBump yet would stop at the switch (#478).
        var root = RepoOn("main");
        var tile = Tile(root, (_, _, _) => Task.FromResult<string?>(string.Empty));
        tile.ShowGit([Line(root)]);

        await tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _dialogs.AskedToBuild.ShouldBeEmpty();
        _dialogs.Asked.ShouldHaveSingleItem().ShouldContain("bumps the version, commits and pushes it");
        _launcher.Built.ShouldBe([root]);
        _launcher.BuiltSameVersion.ShouldBeEmpty();
    }

    [Fact]
    public async Task Build_goes_by_the_menu_when_git_gives_no_state_at_the_press()
    {
        var root = RepoOn("main");
        var tile = Tile(root, (_, _, _) => Task.FromResult<string?>(null)); // git status fails
        tile.ShowGit([Line(root)]);

        await tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _dialogs.Asked.ShouldHaveSingleItem().ShouldStartWith("Build a new version of app?");
        _launcher.Built.ShouldBe([root]);
    }

    private static GitLine Line(string path, string? branch = "main", int? dirty = 0, bool scripts = true, string? folder = null) =>
        new(folder, branch, dirty, path, IsRepository: true, StableBuild: scripts ? new StableBuildRepo(path, Path.GetFileName(path) + ".lnk") : null);

    [Fact]
    public void A_tile_without_scripts_has_no_entries()
    {
        _tile.ShowGit([Line(@"c:\repo\app", scripts: false)]);

        _tile.StableBuildEntries().ShouldBeEmpty();
    }

    /// <summary>A line with the stable-build scripts of an app installed at <paramref name="marker"/>, and its build's status (#452).</summary>
    private static GitLine StableLine(string path, string marker, StableBuildStatus stable, string? folder = null) =>
        Line(path, folder: folder) with { StableBuild = new StableBuildRepo(path, Path.GetFileName(path) + ".lnk", MarkerPath: marker), Stable = stable };

    private static readonly StableBuildStatus UpToDate = new(StableFreshness.UpToDate, "1.0.0.5", 0, "main", "715bed9", new string('a', 40));

    [Fact]
    public void A_tile_without_scripts_has_no_stable_rows()
    {
        _tile.ShowGit([Line(@"c:\repo\app", scripts: false)]);

        _tile.StableRows.ShouldBeEmpty();
    }

    [Fact]
    public void One_app_gets_one_row_titled_by_its_version()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);

        var row = _tile.StableRows.ShouldHaveSingleItem();
        row.Title.ShouldBe("Stable 1.0.0.5");
        row.Status.ShouldBe(UpToDate);
    }

    [Fact]
    public void Lines_of_one_install_give_one_row()
    {
        // A checkout and its worktree: one app, one installed build.
        _tile.ShowGit(
        [
            StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate, "app"),
            StableLine(@"c:\repo\app-wt", @"e:\stable\app\APP-INSTALL.json", UpToDate, "app-wt"),
        ]);

        _tile.StableRows.ShouldHaveSingleItem().Title.ShouldBe("Stable 1.0.0.5");
    }

    [Fact]
    public void Several_apps_carry_their_names()
    {
        _tile.ShowGit(
        [
            StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate, "App"),
            StableLine(@"c:\repo\shop", @"E:\Stable\Shop\shop-install.json", UpToDate with { Version = "2.0.0.1" }, "Shop"),
            StableLine(@"c:\repo\cart", @"E:\Stable\Cart\cart-install.json", new StableBuildStatus(StableFreshness.NoBuild)),
        ]);

        _tile.StableRows.Select(r => r.Title).ShouldBe(["App · Stable 1.0.0.5", "Shop · Stable 2.0.0.1", "cart"]);
    }

    [Fact]
    public void A_lone_app_with_no_build_has_no_title()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", new StableBuildStatus(StableFreshness.NoBuild))]);

        var row = _tile.StableRows.ShouldHaveSingleItem();
        row.Title.ShouldBeNull();
        row.Status.Label.ShouldBe("no stable build");
    }

    [Fact]
    public void A_line_without_a_status_or_a_marker_path_has_no_row()
    {
        _tile.ShowGit(
        [
            Line(@"c:\repo\app"),
            StableLine(@"c:\repo\shop", @"E:\Stable\Shop\shop-install.json", UpToDate) with { StableBuild = new StableBuildRepo(@"c:\repo\shop", "shop.lnk") },
        ]);

        _tile.StableRows.ShouldBeEmpty();
    }

    [Fact]
    public void The_same_lines_again_keep_the_same_rows_list()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);
        var rows = _tile.StableRows;

        // An equal line in a new list, as every round makes; GitLines changes when anything else on the line does. The head moved, which
        // changes neither the status nor the buttons (#454).
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate) with { Head = new string('b', 40) }]);

        _tile.StableRows.ShouldBeSameAs(rows, "a new list would rebuild the row and close its tooltip");
        _tile.StableRows[0].Buttons.ShouldNotBeNull();
    }

    [Fact]
    public void A_clean_line_on_main_with_a_shortcut_gives_live_buttons()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);

        var row = _tile.StableRows.ShouldHaveSingleItem();
        var buttons = row.Buttons.ShouldNotBeNull();
        buttons.CanBuild.ShouldBeTrue();
        buttons.CanRun.ShouldBeTrue();
        buttons.BuildToolTip.ShouldBe("Build new version");
        buttons.RunToolTip.ShouldBe("Run");
        row.Lead.ShouldBe("Stable");
    }

    [Fact]
    public void A_dirty_line_greys_the_build_button_and_says_why()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);
        var rows = _tile.StableRows;

        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate) with { DirtyCount = 2 }]);

        _tile.StableRows.ShouldNotBeSameAs(rows, "the greying follows the round");
        var buttons = _tile.StableRows.ShouldHaveSingleItem().Buttons.ShouldNotBeNull();
        buttons.CanBuild.ShouldBeFalse();
        buttons.BuildToolTip.ShouldBe("2 uncommitted changes - commit or stash first");
        buttons.CanRun.ShouldBeTrue();
    }

    [Fact]
    public void A_missing_shortcut_greys_the_run_button_and_says_why()
    {
        _launcher.Shortcuts.Clear();

        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);

        var buttons = _tile.StableRows.ShouldHaveSingleItem().Buttons.ShouldNotBeNull();
        buttons.CanRun.ShouldBeFalse();
        buttons.RunToolTip.ShouldBe("No stable build yet");
    }

    [Fact]
    public void Two_apps_on_one_tile_name_their_buttons_and_leads()
    {
        _tile.ShowGit(
        [
            StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate, "App"),
            StableLine(@"c:\repo\shop", @"E:\Stable\Shop\shop-install.json", UpToDate with { Version = "2.0.0.1" }, "Shop"),
        ]);

        _tile.StableRows.Select(r => r.Buttons?.BuildName).ShouldBe(["Build App", "Build Shop"]);
        _tile.StableRows.Select(r => r.Lead).ShouldBe(["App · Stable", "Shop · Stable"]);
    }

    [Fact]
    public async Task On_a_tile_with_two_apps_a_rows_buttons_act_on_its_own_app()
    {
        _launcher.Shortcuts.Add(@"programs\shop.lnk");
        _tile.ShowGit(
        [
            StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate, "App"),
            StableLine(@"c:\repo\shop", @"E:\Stable\Shop\shop-install.json", UpToDate with { Version = "2.0.0.1" }, "Shop"),
        ]);

        await _tile.BuildStableCommand.ExecuteAsync(_tile.StableRows[1]);
        await _tile.RunStableCommand.ExecuteAsync(_tile.StableRows[1]);

        _launcher.Built.ShouldBe([@"c:\repo\shop"]);
        _launcher.Ran.ShouldBe([@"programs\shop.lnk"]);
    }

    [Fact]
    public void A_checkout_and_its_worktree_share_a_row_whose_buttons_are_the_checkouts()
    {
        // One app, one shortcut, one marker: the row's buttons act on the first line, and Run is there (#454).
        var checkout = StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate, "app");
        var worktree = StableLine(@"c:\repo\app-wt", @"E:\Stable\App\app-install.json", UpToDate, "app-wt");
        _tile.ShowGit([checkout, worktree with { StableBuild = worktree.StableBuild! with { ShortcutName = "app.lnk" } }]);

        var buttons = _tile.StableRows.ShouldHaveSingleItem().Buttons.ShouldNotBeNull();
        buttons.RepoPath.ShouldBe(@"c:\repo\app");
        buttons.HasRun.ShouldBeTrue();
        buttons.RunName.ShouldBe("Run");
    }

    [Fact]
    public async Task A_row_whose_apps_run_is_another_lines_shows_and_starts_it()
    {
        // The checkout's scripts name no install marker (no row), its worktree's do: the menu's Run is the checkout's entry (#454).
        var worktree = StableLine(@"c:\repo\app-wt", @"E:\Stable\App\app-install.json", UpToDate, "app-wt");
        _tile.ShowGit([Line(@"c:\repo\app"), worktree with { StableBuild = worktree.StableBuild! with { ShortcutName = "app.lnk" } }]);

        var row = _tile.StableRows.ShouldHaveSingleItem();
        await _tile.RunStableCommand.ExecuteAsync(row);

        var buttons = row.Buttons.ShouldNotBeNull();
        buttons.RepoPath.ShouldBe(@"c:\repo\app-wt");
        buttons.RunName.ShouldBe("Run");
        buttons.CanRun.ShouldBeTrue();
        _launcher.Ran.ShouldBe([@"programs\app.lnk"]);
        _dialogs.Told.ShouldBeEmpty();
    }

    [Fact]
    public void A_named_row_without_a_build_leads_with_the_name_and_a_lone_one_with_nothing()
    {
        _tile.ShowGit(
        [
            StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate, "App"),
            StableLine(@"c:\repo\cart", @"E:\Stable\Cart\cart-install.json", new StableBuildStatus(StableFreshness.NoBuild), "Cart"),
        ]);

        _tile.StableRows[1].Lead.ShouldBe("Cart");

        _tile.ShowGit([StableLine(@"c:\repo\cart", @"E:\Stable\Cart\cart-install.json", new StableBuildStatus(StableFreshness.NoBuild))]);

        _tile.StableRows.ShouldHaveSingleItem().Lead.ShouldBeNull();
    }

    [Fact]
    public async Task The_rows_build_button_asks_first_and_builds_the_repository()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);

        await _tile.BuildStableCommand.ExecuteAsync(_tile.StableRows[0]);

        _dialogs.Asked.ShouldHaveSingleItem().ShouldStartWith("Build a new version of app?");
        _launcher.Built.ShouldBe([@"c:\repo\app"]);
    }

    [Fact]
    public async Task The_rows_build_button_goes_by_the_lines_as_they_are_at_the_press()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);
        var row = _tile.StableRows[0];
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate) with { DirtyCount = 2 }]);

        await _tile.BuildStableCommand.ExecuteAsync(row);

        _dialogs.Told.ShouldBe(["Not building app: 2 uncommitted changes - commit or stash first."]);
        _dialogs.Asked.ShouldBeEmpty();
        _launcher.Built.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_rows_build_button_says_so_when_the_scripts_went_since_the_row_was_made()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);
        var row = _tile.StableRows[0];
        _tile.ShowGit([Line(@"c:\repo\app", scripts: false)]);

        await _tile.BuildStableCommand.ExecuteAsync(row);

        _dialogs.Told.ShouldBe(["Not building app: its build scripts are not there any more."]);
        _launcher.Built.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_rows_run_button_opens_the_shortcut()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);

        await _tile.RunStableCommand.ExecuteAsync(_tile.StableRows[0]);

        _launcher.Ran.ShouldBe([@"programs\app.lnk"]);
    }

    [Fact]
    public async Task The_rows_run_button_says_so_when_the_shortcut_went_since_the_row_was_made()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);
        var row = _tile.StableRows[0];
        _launcher.Shortcuts.Clear();

        await _tile.RunStableCommand.ExecuteAsync(row);

        _dialogs.Told.ShouldBe(["Not starting app: no stable build yet."]);
        _launcher.Ran.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_row_without_buttons_does_nothing()
    {
        _tile.ShowGit([StableLine(@"c:\repo\app", @"E:\Stable\App\app-install.json", UpToDate)]);
        var row = new StableBuildRow("Stable 1.0.0.5", UpToDate);

        await _tile.BuildStableCommand.ExecuteAsync(row);
        await _tile.RunStableCommand.ExecuteAsync(row);
        await _tile.BuildStableCommand.ExecuteAsync(null);

        _dialogs.Asked.ShouldBeEmpty();
        _dialogs.Told.ShouldBeEmpty();
        _launcher.Built.ShouldBeEmpty();
        _launcher.Ran.ShouldBeEmpty();
    }

    [Fact]
    public void One_repository_gets_the_plain_headers()
    {
        _tile.ShowGit([Line(@"c:\repo\app")]);

        var entry = _tile.StableBuildEntries().ShouldHaveSingleItem();

        entry.BuildHeader.ShouldBe("Build new version");
        entry.RunHeader.ShouldBe("Run");
    }

    [Fact]
    public void Several_repositories_carry_their_folder_names()
    {
        _tile.ShowGit([Line(@"c:\repo\app\Alpha", folder: "Alpha"), Line(@"c:\repo\app\Beta", folder: "Beta")]);

        var entries = _tile.StableBuildEntries();

        entries.Select(e => e.BuildHeader).ShouldBe(["Build Alpha", "Build Beta"]);
        entries.Select(e => e.RunHeader).ShouldBe(["Run Alpha", "Run Beta"]);
    }

    [Fact]
    public void Several_repositories_go_by_the_names_their_lines_show()
    {
        // Two checkouts in folders of one name tell apart by the labels the workspace file gives them.
        _tile.ShowGit([Line(@"c:\one\app", folder: "Client"), Line(@"c:\two\app", folder: "Server")]);

        _tile.StableBuildEntries().Select(e => e.BuildHeader).ShouldBe(["Build Client", "Build Server"]);
    }

    [Fact]
    public async Task Build_starts_the_window_off_the_calling_thread()
    {
        // The launcher looks along PATH for pwsh, and a folder on an offline share there blocks for about 20 s: never on the UI thread.
        _launcher.Gate = new ManualResetEventSlim();
        _tile.ShowGit([Line(@"c:\repo\app")]);

        var building = _tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        building.IsCompleted.ShouldBeFalse("the window is started on another thread, so the click returns at once");
        _launcher.Gate.Set();
        await building;
        _launcher.Built.ShouldBe([@"c:\repo\app"]);
    }

    [Fact]
    public void Two_lines_of_one_repository_give_one_entry()
    {
        _tile.ShowGit([Line(@"c:\repo\app", folder: "app"), Line(@"C:\Repo\App", folder: "again")]);

        _tile.StableBuildEntries().ShouldHaveSingleItem().BuildHeader.ShouldBe("Build new version");
    }

    [Fact]
    public void A_checkout_and_a_worktree_of_one_app_get_one_run()
    {
        // Both build apart, but the Start Menu holds the one shortcut the last build wrote (#425).
        _tile.ShowGit([Line(@"c:\repo\app", folder: "app"), Line(@"c:\repo\app-wt", folder: "app-wt") with { StableBuild = new StableBuildRepo(@"c:\repo\app-wt", "app.lnk") }]);

        var entries = _tile.StableBuildEntries();

        entries.Select(e => e.BuildHeader).ShouldBe(["Build app", "Build app-wt"]);
        entries.Select(e => e.RunHeader).ShouldBe(["Run", null], "one shortcut, so one Run, and nothing to tell apart");
        entries[1].CanRun.ShouldBeFalse();
    }

    [Fact]
    public void Runs_of_several_shortcuts_stay_named_when_one_is_shared()
    {
        _tile.ShowGit([Line(@"c:\repo\Alpha", folder: "Alpha"), Line(@"c:\repo\Alpha-wt", folder: "Alpha-wt") with { StableBuild = new StableBuildRepo(@"c:\repo\Alpha-wt", "ALPHA.lnk") },
            Line(@"c:\repo\Beta", folder: "Beta")]);

        _tile.StableBuildEntries().Select(e => e.RunHeader).ShouldBe(["Run Alpha", null, "Run Beta"], "shortcut names compare as Windows compares file names");
    }

    [Fact]
    public void A_feature_branch_greys_out_build_and_says_why()
    {
        _tile.ShowGit([Line(@"c:\repo\app", branch: "feature/x")]);

        var entry = _tile.StableBuildEntries().ShouldHaveSingleItem();

        entry.CanBuild.ShouldBeFalse();
        entry.BuildBlock.ShouldBe("On feature/x - a stable build runs from main or develop");
        entry.BuildCommand.CanExecute(null).ShouldBeFalse("the command itself holds the precheck, not only the menu item");
        entry.CanRun.ShouldBeTrue("Run starts what is installed, whatever the branch");
    }

    [Fact]
    public async Task A_repository_at_a_drive_root_is_named_after_the_drive()
    {
        _launcher.Shortcuts.Add(@"programs\Root.lnk");
        _tile.ShowGit([new GitLine(null, "main", 0, @"E:\", IsRepository: true, StableBuild: new StableBuildRepo(@"E:\", "Root.lnk"))]);

        await _tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _dialogs.Asked.ShouldHaveSingleItem().ShouldStartWith(@"Build a new version of E:\?");
    }

    [Fact]
    public void Run_is_greyed_out_without_a_shortcut()
    {
        _launcher.Shortcuts.Clear();
        _tile.ShowGit([Line(@"c:\repo\app")]);

        var entry = _tile.StableBuildEntries().ShouldHaveSingleItem();

        entry.CanRun.ShouldBeFalse();
        entry.RunBlock.ShouldBe("No stable build yet");
    }

    [Fact]
    public async Task Build_asks_first_and_starts_on_yes()
    {
        _tile.ShowGit([Line(@"c:\repo\app")]);

        await _tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _dialogs.Asked.ShouldHaveSingleItem().ShouldStartWith("Build a new version of app?");
        _launcher.Built.ShouldBe([@"c:\repo\app"]);
    }

    [Fact]
    public async Task Build_starts_nothing_on_no()
    {
        _dialogs.Answer = false;
        _tile.ShowGit([Line(@"c:\repo\app")]);

        await _tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _launcher.Built.ShouldBeEmpty();
    }

    [Fact]
    public async Task Build_tells_when_the_window_cannot_be_started()
    {
        _launcher.Starts = false;
        _tile.ShowGit([Line(@"c:\repo\app")]);

        await _tile.StableBuildEntries()[0].BuildCommand.ExecuteAsync(null);

        _dialogs.Told.ShouldBe(["Could not start the build of app."]);
    }

    [Fact]
    public async Task Run_opens_the_repositorys_shortcut()
    {
        _tile.ShowGit([Line(@"c:\repo\app")]);

        await _tile.StableBuildEntries()[0].RunCommand.ExecuteAsync(null);

        _launcher.Ran.ShouldBe([@"programs\app.lnk"]);
    }

    [Fact]
    public async Task Run_tells_when_the_shortcut_cannot_be_opened()
    {
        _launcher.Starts = false;
        _tile.ShowGit([Line(@"c:\repo\app")]);

        await _tile.StableBuildEntries()[0].RunCommand.ExecuteAsync(null);

        _dialogs.Told.ShouldBe(["Could not start app."]);
    }

    private sealed class Launcher : IStableBuildLauncher
    {
        public bool Starts { get; set; } = true;
        public HashSet<string> Shortcuts { get; } = new(StringComparer.OrdinalIgnoreCase) { @"programs\app.lnk", @"programs\Alpha.lnk", @"programs\Beta.lnk" };
        public List<string> Built { get; } = [];
        public List<string> Ran { get; } = [];

        public string ShortcutPath(string shortcutName) => @"programs\" + shortcutName;

        public bool ShortcutExists(string shortcutPath) => Shortcuts.Contains(shortcutPath);

        /// <summary>When set, a build waits for it (at most 2 s): a build started on the caller's thread would hold the caller that long.</summary>
        public ManualResetEventSlim? Gate { get; set; }

        /// <summary>The builds that were told to keep the version (#478).</summary>
        public List<string> BuiltSameVersion { get; } = [];

        public bool StartBuild(StableBuildRepo repo, bool keepVersion)
        {
            Gate?.Wait(TimeSpan.FromSeconds(2));
            Built.Add(repo.RepoPath);
            if (keepVersion)
            {
                BuiltSameVersion.Add(repo.RepoPath);
            }

            return Starts;
        }

        public bool Run(string shortcutPath)
        {
            Ran.Add(shortcutPath);
            return Starts;
        }
    }

    private sealed class Dialogs : IYardDialogs
    {
        public bool Answer { get; set; } = true;
        public List<string> Asked { get; } = [];
        public List<string> Told { get; } = [];

        public bool Confirm(string question)
        {
            Asked.Add(question);
            return Answer;
        }

        public StableBuildAnswer BuildAnswer { get; set; } = StableBuildAnswer.BuildSameVersion;
        public List<StableBuildQuestion> AskedToBuild { get; } = [];

        public StableBuildAnswer AskBuild(StableBuildQuestion question)
        {
            AskedToBuild.Add(question);
            return BuildAnswer;
        }

        public void Tell(string message) => Told.Add(message);
    }
}
