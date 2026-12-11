using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Hosting;
using CodeSwitchX.Hosting.VsCode;
using CodeSwitchX.Hosting.Win32;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using NSubstitute.ClearExtensions;

namespace CodeSwitchX.Hosting.Tests;

public class HostManagerTests
{
    private readonly IWindowEnumerator _windows = Substitute.For<IWindowEnumerator>();
    private readonly IWindowDocker _docker = Substitute.For<IWindowDocker>();
    private readonly IVsCodeLauncher _launcher = Substitute.For<IVsCodeLauncher>();
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly List<HostStateChanged> _changes = [];
    private readonly Workspace _workspace = new() { Name = "App", RootPath = @"c:\repo\app" };
    private readonly HostManager _manager;

    public HostManagerTests()
    {
        _bus.Subscribe<HostStateChanged>(_changes.Add);
        _windows.ProcessName(30).Returns("Code");
        _docker.IsAlive(Arg.Any<nint>()).Returns(true);
        _manager = new HostManager(_windows, _docker, _launcher, _bus, TimeProvider.System, NullLogger<HostManager>.Instance,
            new HostManagerOptions { DiscoveryTimeout = TimeSpan.FromMilliseconds(500), PollInterval = TimeSpan.FromMilliseconds(5) });
    }

    private void WindowAppearsAfterLaunch()
    {
        var before = new List<WindowInfo>();
        var after = new List<WindowInfo> { new(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code") };
        _windows.TopLevelWindows().Returns(before, after);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));
    }

    [Fact]
    public async Task Open_launches_and_finds_the_new_window()
    {
        WindowAppearsAfterLaunch();

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Running);
        hosted.Hwnd.ShouldBe((nint)500);
        hosted.ProcessId.ShouldBe(30u);
        _changes.Select(c => c.State).ShouldBe([HostState.Starting, HostState.Running]);
        _manager.Get(_workspace.Id).ShouldBeSameAs(hosted);
    }

    [Fact]
    public async Task Open_is_a_no_op_while_the_window_is_alive()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);

        await _manager.OpenAsync(_workspace, CancellationToken.None);

        _launcher.Received(1).Launch(_workspace);
    }

    [Fact]
    public async Task Launch_failure_and_discovery_timeout_end_in_Stopped()
    {
        _windows.TopLevelWindows().Returns([]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(false, null, "code not found"));
        (await _manager.OpenAsync(_workspace, CancellationToken.None)).State.ShouldBe(HostState.Stopped);
        _changes[^1].Error.ShouldBe("code not found");

        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1, null));
        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Stopped);
        hosted.Error.ShouldNotBeNull().ShouldContain("window");
    }

    // #215: shown on top, VS Code hid a dialog of the shell's until the next click
    [Fact]
    public async Task ShowInCab_under_a_dialog_puts_the_window_right_under_it_without_the_foreground()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        _docker.ClearReceivedCalls();

        _manager.ShowInCab(_workspace.Id, ScreenRect.FromSize(0, 28, 1600, 900), under: 77);

        _docker.Received(1).PlaceUnder(500, 77);
        _docker.DidNotReceive().BringToFront(Arg.Any<nint>());
        _docker.DidNotReceive().PlaceOnTop(Arg.Any<nint>());
    }

    // Review of #215: the Cab's first dock shows the window too
    [Fact]
    public async Task A_first_dock_under_a_dialog_shows_the_window_right_under_it_and_a_later_one_only_moves_it()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        _docker.ClearReceivedCalls();
        var resized = ScreenRect.FromSize(0, 28, 1500, 900);

        _manager.Dock(_workspace.Id, ScreenRect.FromSize(0, 28, 1600, 900), under: 77);
        _manager.Dock(_workspace.Id, resized, under: 77);

        _docker.Received(1).PlaceUnder(500, 77);
        _docker.Received(1).MoveTo(500, resized);
        _docker.DidNotReceive().BringToFront(Arg.Any<nint>());
    }

    [Fact]
    public async Task ShowInCab_uncloaks_moves_and_hides_the_others()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var other = new Workspace { Name = "Other", RootPath = @"c:\repo\other" };
        _windows.TopLevelWindows().Returns([], [new WindowInfo(600, 30, "Chrome_WidgetWin_1", "other - Visual Studio Code")]);
        _launcher.Launch(other).Returns(new LaunchResult(true, 2, null));
        await _manager.OpenAsync(other, CancellationToken.None);
        _docker.ClearReceivedCalls();
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);

        _manager.ShowInCab(other.Id, rect);
        _manager.ShowInCab(_workspace.Id, rect);

        _docker.Received(1).Uncloak(500);
        _docker.Received(1).MoveTo(500, rect);
        _docker.Received(1).BringToFront(500);
        _docker.Received(1).Cloak(600);
        _manager.Get(_workspace.Id)!.Visible.ShouldBeTrue();
        _manager.Get(other.Id)!.Visible.ShouldBeFalse();
    }

    [Fact]
    public async Task HideAll_cloaks_visible_windows_and_SnapBack_restores_the_target_rect()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _manager.ShowInCab(_workspace.Id, rect);
        _docker.ClearReceivedCalls();

        _docker.GetRect(500).Returns(ScreenRect.FromSize(50, 60, 1600, 900));
        _manager.SnapBack(500);
        _docker.Received(1).MoveTo(500, rect);

        _docker.GetRect(500).Returns(rect);
        _manager.SnapBack(500);
        _docker.Received(1).MoveTo(500, rect);

        _manager.HideAll();
        _docker.Received(1).Cloak(500);
        _manager.Get(_workspace.Id)!.Visible.ShouldBeFalse();
    }

    [Fact]
    public async Task Liveness_poll_marks_closed_windows_stopped()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        _docker.IsAlive(500).Returns(false);

        _manager.PollLiveness();

        _manager.Get(_workspace.Id)!.State.ShouldBe(HostState.Stopped);
        _changes[^1].State.ShouldBe(HostState.Stopped);
    }

    [Fact]
    public async Task A_hosted_window_that_Windows_reports_destroyed_stops_its_workspace_at_once()
    {
        // The liveness poll comes every 2 s; closed by its X button, the Cab stayed empty that long before the shell could react.
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);

        _manager.WindowDestroyed(999);
        _manager.Get(_workspace.Id)!.State.ShouldBe(HostState.Running, "another window was destroyed");

        // Windows reports the destruction while it is still under way, when IsWindow may still say yes.
        _manager.WindowDestroyed(500);

        _manager.Get(_workspace.Id)!.State.ShouldBe(HostState.Stopped);
        _changes[^1].Error.ShouldBe("VS Code window closed");
    }

    [Fact]
    public async Task Only_the_window_shown_in_the_cab_counts_as_shown_there()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        _manager.IsShownInCab(500).ShouldBeFalse("discovered, but not shown yet");

        _manager.ShowInCab(_workspace.Id, ScreenRect.FromSize(0, 28, 1600, 900));
        _manager.IsShownInCab(500).ShouldBeTrue();
        _manager.IsShownInCab(999).ShouldBeFalse();

        _manager.HideAll();
        _manager.IsShownInCab(500).ShouldBeFalse();
    }

    private static readonly ScreenRect Cab = ScreenRect.FromSize(0, 28, 1600, 900);

    /// <summary>VS Code shows a new window at once, untitled, where it last had one; the folder's name reaches the title about a second later.</summary>
    private void UntitledWindowAppearsThenNamesTheFolder(string folder = "app")
    {
        _windows.TopLevelWindows().Returns(
            [],
            [new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Visual Studio Code")],
            [new WindowInfo(500, 30, "Chrome_WidgetWin_1", $"{folder} - Visual Studio Code")]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));
        _docker.GetRect(500).Returns(ScreenRect.FromSize(-2000, 100, 1800, 1100));
    }

    [Fact]
    public async Task A_new_window_opened_for_the_cab_goes_there_as_it_appears_and_stays_shown()
    {
        // Left where VS Code put it until its title named the folder, the window stood on the desktop, often on another
        // monitor, for a second before it jumped into the Cab.
        UntitledWindowAppearsThenNamesTheFolder();

        _manager.WaitInCab((_workspace.Id, Cab));
        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Running);
        _docker.Received().MoveTo(500, Cab);
        _docker.DidNotReceive().Cloak(500);
        hosted.Visible.ShouldBeTrue();
    }

    [Fact]
    public async Task A_new_window_opened_in_the_background_is_left_alone_until_it_is_known_and_then_hidden()
    {
        UntitledWindowAppearsThenNamesTheFolder();

        await _manager.OpenAsync(_workspace, CancellationToken.None);

        _docker.DidNotReceive().MoveTo(Arg.Any<nint>(), Arg.Any<ScreenRect>());
        _docker.Received(1).Cloak(500);
    }

    [Fact]
    public async Task A_new_window_is_not_placed_once_the_cab_no_longer_waits_for_it()
    {
        // Back on the Yard, a window placed in the Cab's area would stand over the tiles.
        UntitledWindowAppearsThenNamesTheFolder();

        _manager.WaitInCab((Guid.NewGuid(), Cab)); // the Cab waits for another workspace's window
        await _manager.OpenAsync(_workspace, CancellationToken.None);

        _docker.DidNotReceive().MoveTo(Arg.Any<nint>(), Arg.Any<ScreenRect>());
        _docker.Received(1).Cloak(500);
    }

    [Fact]
    public async Task A_window_placed_in_the_cab_that_shows_another_folder_goes_back_where_it_was()
    {
        // The user opened another VS Code window by hand while this one was starting.
        UntitledWindowAppearsThenNamesTheFolder(folder: "notes");

        _manager.WaitInCab((_workspace.Id, Cab));
        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Stopped);
        Received.InOrder(() =>
        {
            _docker.MoveTo(500, Cab);
            _docker.MoveTo(500, ScreenRect.FromSize(-2000, 100, 1800, 1100));
        });
    }

    [Fact]
    public async Task A_window_that_was_there_before_the_launch_is_never_placed()
    {
        var mine = new WindowInfo(600, 30, "Chrome_WidgetWin_1", "Visual Studio Code");
        _windows.TopLevelWindows().Returns([mine], [mine, new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code")]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));

        _manager.WaitInCab((_workspace.Id, Cab));
        await _manager.OpenAsync(_workspace, CancellationToken.None);

        _docker.DidNotReceive().MoveTo(600, Arg.Any<ScreenRect>());
    }

    /// <summary>A discovery that goes on until the test cancels it, so what Windows reports meanwhile is never raced by its timeout.</summary>
    private (HostManager Manager, CancellationTokenSource Cancel) ManagerThatWaitsForTheWindow() =>
        (new HostManager(_windows, _docker, _launcher, _bus, TimeProvider.System, NullLogger<HostManager>.Instance,
            new HostManagerOptions { DiscoveryTimeout = TimeSpan.FromMinutes(1), PollInterval = TimeSpan.FromMilliseconds(5) }), new CancellationTokenSource());

    [Fact]
    public async Task A_new_window_is_placed_the_moment_Windows_reports_it()
    {
        // The poll comes every 250 ms; Windows reports the new window within a few.
        _windows.TopLevelWindows().Returns([]);
        _windows.Describe(500).Returns(new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Visual Studio Code"));
        var launched = new TaskCompletionSource();
        _launcher.Launch(_workspace).Returns(_ => { launched.SetResult(); return new LaunchResult(true, 1234, null); });

        var (manager, cts) = ManagerThatWaitsForTheWindow();
        manager.WaitInCab((_workspace.Id, Cab));
        var open = manager.OpenAsync(_workspace, cts.Token);
        await launched.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        manager.WindowAppeared(500);

        _docker.Received(1).MoveTo(500, Cab);
        manager.WindowAppeared(500);
        _docker.Received(1).MoveTo(500, Cab); // placed once; the Cab docks it from then on
        await cts.CancelAsync();
        await open;
    }

    [Fact]
    public async Task A_placed_window_that_rescales_itself_on_arrival_is_put_to_the_cab_size_again()
    {
        // Moved onto a monitor with another scale, VS Code resizes itself for it (WM_DPICHANGED), and spilled over the shell.
        _windows.TopLevelWindows().Returns([]);
        _windows.Describe(500).Returns(new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Visual Studio Code"));
        var launched = new TaskCompletionSource();
        _launcher.Launch(_workspace).Returns(_ => { launched.SetResult(); return new LaunchResult(true, 1234, null); });
        var (manager, cts) = ManagerThatWaitsForTheWindow();
        manager.WaitInCab((_workspace.Id, Cab));
        var open = manager.OpenAsync(_workspace, cts.Token);
        await launched.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        manager.WindowAppeared(500);
        _docker.ClearReceivedCalls();

        _docker.GetRect(500).Returns(ScreenRect.FromSize(0, 28, 2000, 1125));
        manager.SnapBack(500);
        _docker.Received(1).MoveTo(500, Cab);

        _docker.GetRect(500).Returns(Cab);
        manager.SnapBack(500);
        _docker.Received(1).MoveTo(500, Cab);
        await cts.CancelAsync();
        await open;
    }

    private static readonly ScreenRect WhereVsCodePutIt = ScreenRect.FromSize(-2000, 100, 1800, 1100);

    /// <summary>
    /// Launches and waits in the Cab until the test says what Windows reports; the listing stays empty until
    /// <paramref name="titled"/> is set, so only <see cref="HostManager.WindowAppeared"/> places windows.
    /// </summary>
    private async Task<(HostManager Manager, CancellationTokenSource Cancel, Task<HostedWorkspace> Open)> OpenWaitingInTheCab(
        Func<IReadOnlyList<WindowInfo>> listing, bool waitInCab = true)
    {
        _windows.TopLevelWindows().Returns(_ => listing());
        _docker.GetRect(Arg.Any<nint>()).Returns(WhereVsCodePutIt);
        var launched = new TaskCompletionSource();
        _launcher.Launch(_workspace).Returns(_ => { launched.TrySetResult(); return new LaunchResult(true, 1234, null); });
        var (manager, cts) = ManagerThatWaitsForTheWindow();
        if (waitInCab)
        {
            manager.WaitInCab((_workspace.Id, Cab));
        }

        var open = manager.OpenAsync(_workspace, cts.Token);
        await launched.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        return (manager, cts, open);
    }

    private void Untitled(nint hwnd) => _windows.Describe(hwnd).Returns(new WindowInfo(hwnd, 30, "Chrome_WidgetWin_1", "Visual Studio Code"));

    [Fact]
    public async Task A_placed_window_goes_back_when_the_user_leaves_the_cab_and_is_hidden_once_it_is_known()
    {
        // Left at the Cab's rect, it stood over the Yard; adopted as shown, it stayed there uncloaked.
        IReadOnlyList<WindowInfo> listing = [];
        Untitled(500);
        var (manager, _, open) = await OpenWaitingInTheCab(() => listing);
        manager.WindowAppeared(500);
        _docker.Received(1).MoveTo(500, Cab);

        manager.HideAll(); // BackToYard
        _docker.Received(1).MoveTo(500, WhereVsCodePutIt);

        listing = [new WindowInfo(500, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")];
        var hosted = await open.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        hosted.State.ShouldBe(HostState.Running);
        _docker.Received(1).Cloak(500);
        hosted.Visible.ShouldBeFalse();
        _docker.Received(1).MoveTo(500, Cab);
    }

    [Fact]
    public async Task A_placed_window_goes_back_where_it_was_when_the_open_is_cancelled()
    {
        Untitled(500);
        var (manager, cts, open) = await OpenWaitingInTheCab(() => []);
        manager.WindowAppeared(500);

        await cts.CancelAsync();
        (await open).State.ShouldBe(HostState.Stopped);

        Received.InOrder(() =>
        {
            _docker.MoveTo(500, Cab);
            _docker.MoveTo(500, WhereVsCodePutIt);
        });
    }

    [Fact]
    public async Task When_two_new_windows_come_none_stays_in_the_cab_until_a_title_tells_them_apart()
    {
        // VS Code restoring the windows of its last session: the one created last need not be the workspace's.
        Untitled(500);
        Untitled(501);
        Untitled(502);
        var (manager, cts, open) = await OpenWaitingInTheCab(() => []);

        manager.WindowAppeared(500);
        manager.WindowAppeared(501);
        manager.WindowAppeared(502);
        manager.WindowAppeared(500);

        Received.InOrder(() =>
        {
            _docker.MoveTo(500, Cab);
            _docker.MoveTo(500, WhereVsCodePutIt);
        });
        _docker.DidNotReceive().MoveTo(501, Arg.Any<ScreenRect>());
        _docker.DidNotReceive().MoveTo(502, Arg.Any<ScreenRect>());
        _docker.Received(1).MoveTo(500, Cab);
        await cts.CancelAsync();
        await open;
    }

    [Fact]
    public async Task A_window_that_is_no_vs_code_window_or_is_owned_by_one_is_not_placed()
    {
        _windows.Describe(500).Returns(new WindowInfo(500, 31, "Chrome_WidgetWin_1", "Slack"));
        _windows.ProcessName(31).Returns("slack");
        _windows.Describe(501).Returns((WindowInfo?)null); // an owned window, or one already gone
        var (manager, cts, open) = await OpenWaitingInTheCab(() => []);

        manager.WindowAppeared(500);
        manager.WindowAppeared(501);

        _docker.DidNotReceive().MoveTo(Arg.Any<nint>(), Arg.Any<ScreenRect>());
        await cts.CancelAsync();
        await open;
    }

    [Fact]
    public async Task No_window_is_placed_while_another_workspace_s_vs_code_is_on_its_way_too()
    {
        // An auto-start launched the other workspace a moment before the tile was clicked: the untitled window may be its.
        var other = new Workspace { Name = "Notes", RootPath = @"c:\repo\notes" };
        var otherLaunched = new TaskCompletionSource();
        _launcher.Launch(other).Returns(_ => { otherLaunched.TrySetResult(); return new LaunchResult(true, 1235, null); });
        Untitled(500);
        var (manager, cts, open) = await OpenWaitingInTheCab(() => [], waitInCab: false);
        var otherOpen = manager.OpenAsync(other, cts.Token);
        await otherLaunched.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        manager.WaitInCab((_workspace.Id, Cab));

        manager.WindowAppeared(500);

        _docker.DidNotReceive().MoveTo(Arg.Any<nint>(), Arg.Any<ScreenRect>());
        await cts.CancelAsync();
        await open;
        await otherOpen;
    }

    [Fact]
    public async Task A_placed_window_follows_the_cab_when_the_shell_moves_before_the_window_is_known()
    {
        Untitled(500);
        var (manager, cts, open) = await OpenWaitingInTheCab(() => []);
        manager.WindowAppeared(500);
        var moved = ScreenRect.FromSize(100, 128, 1400, 800);

        manager.WaitInCab((_workspace.Id, moved));

        _docker.Received(1).MoveTo(500, moved);
        await cts.CancelAsync();
        await open;
    }

    [Fact]
    public async Task Each_change_of_the_window_shown_in_the_cab_is_announced_once()
    {
        // The mouse back button hook is in place only while this says a window is shown.
        var announced = new List<nint>();
        _manager.ShownInCabChanged += announced.Add;
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);

        _manager.ShowInCab(_workspace.Id, ScreenRect.FromSize(0, 28, 1600, 900));
        _manager.Dock(_workspace.Id, ScreenRect.FromSize(0, 28, 1500, 900));
        _manager.HideAll();
        _manager.HideAll();
        _manager.ShowInCab(_workspace.Id, ScreenRect.FromSize(0, 28, 1600, 900));
        _manager.WindowDestroyed(500);

        announced.ShouldBe([500, 0, 500, 0]);
        _manager.IsShownInCab(500).ShouldBeFalse();
    }

    [Fact]
    public async Task Open_cloaks_the_discovered_window_until_it_is_shown_in_the_cab()
    {
        WindowAppearsAfterLaunch();

        await _manager.OpenAsync(_workspace, CancellationToken.None);

        _docker.Received(1).Cloak(500);
        _docker.DidNotReceive().Uncloak(500);
    }

    [Fact]
    public async Task ReleaseAll_and_Forget_uncloak_every_hosted_window_so_nothing_stays_invisible_after_exit()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var other = new Workspace { Name = "Other", RootPath = @"c:\repo\other" };
        _windows.TopLevelWindows().Returns([], [new WindowInfo(600, 30, "Chrome_WidgetWin_1", "other - Visual Studio Code")]);
        _launcher.Launch(other).Returns(new LaunchResult(true, 2, null));
        await _manager.OpenAsync(other, CancellationToken.None);
        _manager.ShowInCab(_workspace.Id, ScreenRect.FromSize(0, 0, 100, 100));
        _manager.HideAll();
        _docker.ClearReceivedCalls();

        _manager.ReleaseAll();

        _docker.Received(1).Uncloak(500);
        _docker.Received(1).Uncloak(600);
        _manager.All.ShouldAllBe(h => h.Visible);

        _docker.ClearReceivedCalls();
        _manager.HideAll();
        _manager.Forget(other.Id);

        _docker.Received(1).Uncloak(600);
        _manager.Get(other.Id).ShouldBeNull();
    }

    private async Task<Workspace> HostTwoWindowsAsync()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var other = new Workspace { Name = "Other", RootPath = @"c:\repo\other" };
        _windows.TopLevelWindows().Returns([], [new WindowInfo(600, 30, "Chrome_WidgetWin_1", "other - Visual Studio Code")]);
        _launcher.Launch(other).Returns(new LaunchResult(true, 2, null));
        await _manager.OpenAsync(other, CancellationToken.None);
        _manager.HideAll();
        _docker.ClearReceivedCalls();
        return other;
    }

    [Fact]
    public async Task CloseAll_shows_every_hosted_window_and_asks_it_to_close()
    {
        await HostTwoWindowsAsync();

        var closed = _manager.CloseAll();

        closed.ShouldBe(2);
        _docker.Received(1).Uncloak(500);
        _docker.Received(1).Uncloak(600);
        _docker.Received(1).Close(500);
        _docker.Received(1).Close(600);
    }

    [Fact]
    public async Task CloseAll_leaves_out_a_window_that_is_gone_already()
    {
        await HostTwoWindowsAsync();
        _docker.IsAlive(600).Returns(false);

        var closed = _manager.CloseAll();

        closed.ShouldBe(1);
        _docker.DidNotReceive().Close(600);
    }

    [Fact]
    public async Task OpenWorkspaces_leaves_out_a_window_that_is_gone_already()
    {
        var other = await HostTwoWindowsAsync();
        _docker.IsAlive(500).Returns(false);

        _manager.OpenWorkspaces().ShouldBe([other.Id]);
    }

    [Fact]
    public async Task After_CloseAll_no_vs_code_is_launched_any_more()
    {
        await HostTwoWindowsAsync();
        _manager.CloseAll();
        var late = new Workspace { Name = "Late", RootPath = @"c:\repo\late" };
        _windows.TopLevelWindows().Returns([]);

        var hosted = await _manager.OpenAsync(late, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Stopped);
        _launcher.DidNotReceive().Launch(late);
    }

    [Fact]
    public async Task Open_adopts_a_vscode_window_that_already_shows_the_workspace_instead_of_launching()
    {
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code")]);

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Running);
        hosted.Hwnd.ShouldBe((nint)700);
        _launcher.DidNotReceive().Launch(Arg.Any<Workspace>());
    }

    [Fact]
    public async Task A_failure_during_discovery_ends_in_Stopped_and_the_workspace_can_be_opened_again()
    {
        _windows.TopLevelWindows().Returns(_ => [], _ => throw new InvalidOperationException("EnumWindows failed"));
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1, null));

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Stopped);
        hosted.Error.ShouldNotBeNull().ShouldContain("EnumWindows failed");

        _windows.ClearSubstitute(ClearOptions.ReturnValues); // NSubstitute would otherwise run the configured throw while re-specifying
        _windows.ProcessName(30).Returns("Code");
        WindowAppearsAfterLaunch();
        (await _manager.OpenAsync(_workspace, CancellationToken.None)).State.ShouldBe(HostState.Running);
    }

    [Fact]
    public async Task Forgetting_a_workspace_during_discovery_leaves_the_late_window_uncloaked_and_untracked()
    {
        var window = new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code");
        _windows.TopLevelWindows().Returns(_ => [], _ =>
        {
            _manager.Forget(_workspace.Id);
            return [window];
        });
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1, null));

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Stopped);
        _docker.DidNotReceive().Cloak(500);
        _manager.Get(_workspace.Id).ShouldBeNull();
    }

    [Fact]
    public async Task Concurrent_open_calls_share_one_discovery_and_both_end_running()
    {
        WindowAppearsAfterLaunch();

        var first = _manager.OpenAsync(_workspace, CancellationToken.None);
        var second = _manager.OpenAsync(_workspace, CancellationToken.None);
        second.IsCompleted.ShouldBeFalse("the second caller must wait for the discovery in flight instead of getting the Starting record back");
        var results = await Task.WhenAll(first, second);

        results[0].State.ShouldBe(HostState.Running);
        results[1].State.ShouldBe(HostState.Running, "a second caller must wait for the discovery in flight, not be told it failed");
        _launcher.Received(1).Launch(_workspace);
    }

    [Fact]
    public async Task Unregistering_a_workspace_uncloaks_and_forgets_its_window()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        _docker.ClearReceivedCalls();

        _bus.Publish(new WorkspaceUnregistered(_workspace.Id));

        _docker.Received(1).Uncloak(500);
        _manager.Get(_workspace.Id).ShouldBeNull();
    }

    [Fact]
    public async Task A_window_hosted_by_another_workspace_is_never_adopted_even_when_the_folders_share_a_name()
    {
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")]);
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var twin = new Workspace { Name = "App (fork)", RootPath = @"c:\forks\app" };
        var before = new List<WindowInfo> { new(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code") };
        var after = new List<WindowInfo> { before[0], new(800, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code") };
        _windows.TopLevelWindows().Returns(before, after);
        _launcher.Launch(twin).Returns(new LaunchResult(true, 2, null));

        var hosted = await _manager.OpenAsync(twin, CancellationToken.None);

        _launcher.Received(1).Launch(twin);
        hosted.Hwnd.ShouldBe((nint)800);
        _manager.Get(_workspace.Id)!.Hwnd.ShouldBe((nint)700);
    }

    [Fact]
    public async Task Dock_repositions_a_visible_window_without_raising_it_again()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var first = ScreenRect.FromSize(0, 28, 1600, 900);
        var second = ScreenRect.FromSize(0, 28, 1200, 700);
        _manager.ShowInCab(_workspace.Id, first);
        _docker.ClearReceivedCalls();

        _manager.Dock(_workspace.Id, second);

        _docker.Received(1).MoveTo(500, second);
        _docker.DidNotReceive().BringToFront(Arg.Any<nint>());
        _docker.DidNotReceive().Uncloak(Arg.Any<nint>());
        _manager.Get(_workspace.Id)!.TargetRect.ShouldBe(second);
    }

    [Fact]
    public async Task Two_folders_with_the_same_name_opened_at_once_each_get_the_window_launched_for_them()
    {
        var windows = new List<WindowInfo>();
        var launchedFor = new Dictionary<Guid, nint>();
        _windows.TopLevelWindows().Returns(_ =>
        {
            lock (windows)
            {
                return windows.ToList();
            }
        });
        _launcher.Launch(Arg.Any<Workspace>()).Returns(call =>
        {
            lock (windows)
            {
                var hwnd = (nint)(800 + windows.Count);
                windows.Add(new WindowInfo(hwnd, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"));
                launchedFor[call.Arg<Workspace>().Id] = hwnd;
            }

            return new LaunchResult(true, 1, null);
        });
        var fork = new Workspace { Name = "App (fork)", RootPath = @"c:\forks\app" };

        var results = await Task.WhenAll(_manager.OpenAsync(_workspace, CancellationToken.None), _manager.OpenAsync(fork, CancellationToken.None));

        launchedFor.Count.ShouldBe(2, "the second folder must not take the first one's window while it is still being found");
        results[0].Hwnd.ShouldBe(launchedFor[_workspace.Id]);
        results[1].Hwnd.ShouldBe(launchedFor[fork.Id]);
    }

    [Fact]
    public async Task When_two_unhosted_windows_name_the_workspace_the_one_vs_code_brings_forward_is_adopted()
    {
        // The same folder name in two places, or a floating editor window of this workspace: the title cannot say
        // which window shows c:\repo\app, but VS Code, asked to open it, brings that window forward.
        nint foreground = 42;
        _windows.ForegroundWindow().Returns(_ => foreground);
        _windows.TopLevelWindows().Returns([
            new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"),
            new WindowInfo(701, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code"),
        ]);
        _launcher.Launch(_workspace).Returns(_ =>
        {
            foreground = 701;
            return new LaunchResult(true, 1234, null);
        });
        _windows.ProcessName(1234).Returns((string?)null);

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        _launcher.Received(1).Launch(_workspace);
        hosted.State.ShouldBe(HostState.Running);
        hosted.Hwnd.ShouldBe((nint)701);
        _docker.DidNotReceive().Cloak(Arg.Any<nint>());
    }

    [Fact]
    public async Task When_two_unhosted_windows_name_the_workspace_and_vs_code_brings_neither_forward_neither_is_adopted()
    {
        _windows.ForegroundWindow().Returns((nint)42);
        _windows.TopLevelWindows().Returns([
            new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"),
            new WindowInfo(701, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"),
        ]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1, null));

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Stopped);
        hosted.Error.ShouldNotBeNull().ShouldContain("2 VS Code windows");
    }

    [Fact]
    public async Task When_the_window_that_shows_the_folder_already_has_the_foreground_it_is_adopted_once_vs_code_has_answered()
    {
        // A jump hotkey pressed while typing in that very window: VS Code focuses it again, so nothing changes. Once
        // the Code.exe that was launched has handed the folder over and exited, the window in front is the answer.
        _windows.ForegroundWindow().Returns((nint)700);
        _windows.TopLevelWindows().Returns([
            new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"),
            new WindowInfo(701, 30, "Chrome_WidgetWin_1", "Other.cs - app - Visual Studio Code"),
        ]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));
        _windows.ProcessName(1234).Returns((string?)null);

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Running);
        hosted.Hwnd.ShouldBe((nint)700);
    }

    [Fact]
    public async Task A_foreground_that_did_not_change_is_no_answer_while_vs_code_opens_a_new_window()
    {
        // The user types in c:\repo\app's window and jumps to c:\forks\app, which is not open: VS Code creates its
        // window (hidden, untitled at first) before the launched Code.exe exits, and that window is the answer.
        _windows.ForegroundWindow().Returns((nint)700);
        WindowInfo[] open = [new(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"), new(701, 30, "Chrome_WidgetWin_1", "Other.cs - app - Visual Studio Code")];
        _windows.TopLevelWindows().Returns(
            open,
            [.. open, new WindowInfo(900, 30, "Chrome_WidgetWin_1", string.Empty) { IsVisible = false }],
            [.. open, new WindowInfo(900, 30, "Chrome_WidgetWin_1", string.Empty) { IsVisible = false }],
            [.. open, new WindowInfo(900, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));
        _windows.ProcessName(1234).Returns((string?)null);

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.Hwnd.ShouldBe((nint)900);
    }

    [Fact]
    public async Task A_window_that_names_the_workspace_only_in_passing_is_not_taken_without_asking_vs_code()
    {
        // "App - Copy" (Explorer's name for a copied folder) is open; tile "app" is not. Its title has "app" as a
        // segment, but not where VS Code writes the folder name, so VS Code is launched and its new window adopted.
        _windows.TopLevelWindows().Returns(
            [new WindowInfo(700, 30, "Chrome_WidgetWin_1", "Program.cs - App - Copy - Visual Studio Code")],
            [new WindowInfo(700, 30, "Chrome_WidgetWin_1", "Program.cs - App - Copy - Visual Studio Code"), new WindowInfo(800, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        _launcher.Received(1).Launch(_workspace);
        hosted.Hwnd.ShouldBe((nint)800);
    }

    [Fact]
    public async Task Opening_returns_to_the_caller_before_the_launch_runs()
    {
        // OpenAsync is called on the UI thread. Launch checks the folder, and on a network share that is offline that
        // alone took 21 s: the shell must not freeze meanwhile.
        using var release = new ManualResetEventSlim();
        _windows.TopLevelWindows().Returns([]);
        _launcher.Launch(_workspace).Returns(_ =>
        {
            release.Wait(TimeSpan.FromSeconds(5));
            return new LaunchResult(false, null, @"\\nas\projects\app was not found");
        });

        var open = _manager.OpenAsync(_workspace, CancellationToken.None);

        open.IsCompleted.ShouldBeFalse();
        release.Set();
        (await open).State.ShouldBe(HostState.Stopped);
    }

    [Fact]
    public async Task A_floating_editor_window_of_a_tile_with_the_same_folder_name_is_not_taken_without_asking_vs_code()
    {
        // c:\repo\app is docked, and one of its editors floats in window 510. That title names "app" where VS Code
        // writes the folder name, like any window of c:\repo\app, so for c:\forks\app it proves nothing.
        _windows.TopLevelWindows().Returns([new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code")]);
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var fork = new Workspace { Name = "App (fork)", RootPath = @"c:\forks\app" };
        WindowInfo[] open = [new(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code"), new(510, 30, "Chrome_WidgetWin_1", "Other.cs - app - Visual Studio Code")];
        _windows.TopLevelWindows().Returns(open, [.. open, new WindowInfo(800, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")]);
        _launcher.Launch(fork).Returns(new LaunchResult(true, 1234, null));

        var hosted = await _manager.OpenAsync(fork, CancellationToken.None);

        _launcher.Received(1).Launch(fork);
        hosted.Hwnd.ShouldBe((nint)800);
    }

    [Fact]
    public async Task A_window_switched_to_a_folder_whose_name_contains_its_tiles_name_goes_to_that_folders_tile()
    {
        var app = new Workspace { Name = "App", RootPath = @"c:\repo\App" };
        var copy = new Workspace { Name = "App - Copy", RootPath = @"c:\repo\App - Copy" };
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "App - Visual Studio Code")]);
        await _manager.OpenAsync(app, CancellationToken.None);
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "Program.cs - App - Copy - Visual Studio Code")]);

        var hosted = await _manager.OpenAsync(copy, CancellationToken.None);

        _launcher.DidNotReceive().Launch(copy);
        hosted.Hwnd.ShouldBe((nint)700);
        _manager.Get(app.Id)!.State.ShouldBe(HostState.Stopped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_discovery_that_waited_behind_a_namesake_does_not_launch_once_its_tile_is_gone_or_CodeSwitchX_closes(bool closing)
    {
        _windows.TopLevelWindows().Returns([]);
        _launcher.Launch(Arg.Any<Workspace>()).Returns(new LaunchResult(true, 1234, null));
        var fork = new Workspace { Name = "App (fork)", RootPath = @"c:\forks\app" };

        var first = _manager.OpenAsync(_workspace, CancellationToken.None);
        var second = _manager.OpenAsync(fork, CancellationToken.None);
        if (closing)
        {
            _manager.ReleaseAll();
        }
        else
        {
            _manager.Forget(fork.Id);
        }

        await Task.WhenAll(first, second);

        _launcher.DidNotReceive().Launch(fork);
        (await second).State.ShouldBe(HostState.Stopped);
    }

    [Fact]
    public async Task A_window_the_user_switches_to_before_vs_code_has_answered_is_not_taken_for_its_answer()
    {
        // c:\repo\app is not open. While VS Code builds its window, the user Alt+Tabs to the other "app" window.
        nint foreground = 42;
        _windows.ForegroundWindow().Returns(_ => foreground);
        WindowInfo[] open = [new(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"), new(701, 30, "Chrome_WidgetWin_1", "Other.cs - app - Visual Studio Code")];
        _windows.TopLevelWindows().Returns(open, open, open, [.. open, new WindowInfo(900, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")]);
        _launcher.Launch(_workspace).Returns(_ =>
        {
            foreground = 701;
            return new LaunchResult(true, 1234, null);
        });
        _windows.ProcessName(1234).Returns("Code");

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.Hwnd.ShouldBe((nint)900);
    }

    [Fact]
    public async Task A_window_in_front_for_a_single_poll_is_no_answer()
    {
        // The user is in 701 as the launched Code.exe exits, and VS Code's focus on 700 lands a moment later.
        _windows.ForegroundWindow().Returns((nint)701, (nint)700);
        _windows.TopLevelWindows().Returns([
            new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"),
            new WindowInfo(701, 30, "Chrome_WidgetWin_1", "Other.cs - app - Visual Studio Code"),
        ]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));
        _windows.ProcessName(1234).Returns((string?)null);

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.Hwnd.ShouldBe((nint)700);
    }

    [Fact]
    public async Task A_new_window_that_shows_another_folder_does_not_hide_vs_codes_answer()
    {
        // The jump hotkey is pressed while typing in 700; meanwhile another tile's window, or a floating editor, opens.
        _windows.ForegroundWindow().Returns((nint)700);
        WindowInfo[] open = [new(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"), new(701, 30, "Chrome_WidgetWin_1", "Other.cs - app - Visual Studio Code")];
        _windows.TopLevelWindows().Returns(open, [.. open, new WindowInfo(902, 30, "Chrome_WidgetWin_1", "Other.cs - beta - Visual Studio Code")]);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));
        _windows.ProcessName(1234).Returns((string?)null);

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Running);
        hosted.Hwnd.ShouldBe((nint)700);
    }

    [Fact]
    public async Task A_hosted_window_that_now_shows_another_folder_is_adopted_by_that_folder_and_its_first_tile_stops()
    {
        var window = new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code");
        _windows.TopLevelWindows().Returns([window]);
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var beta = new Workspace { Name = "Beta", RootPath = @"c:\repo\beta" };
        // File > Open Recent > beta in the docked window: VS Code opens it in that same window.
        _windows.TopLevelWindows().Returns([window with { Title = "beta - Visual Studio Code" }]);

        var hosted = await _manager.OpenAsync(beta, CancellationToken.None);

        _launcher.DidNotReceive().Launch(beta);
        hosted.State.ShouldBe(HostState.Running);
        hosted.Hwnd.ShouldBe((nint)700);
        _manager.Get(_workspace.Id)!.State.ShouldBe(HostState.Stopped);
        _changes[^2].ShouldBe(new HostStateChanged(_workspace.Id, HostState.Stopped, 700, "Its VS Code window now shows beta"));
    }

    [Fact]
    public void Hidden_vs_code_windows_left_by_an_earlier_run_are_shown_again()
    {
        _windows.ProcessName(40).Returns("chrome");
        _windows.TopLevelWindows().Returns([
            new WindowInfo(700, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code") { IsVisible = false },
            new WindowInfo(701, 30, "Chrome_WidgetWin_1", "beta - Visual Studio Code"),
            new WindowInfo(702, 30, "Chrome_WidgetWin_1", string.Empty) { IsVisible = false },
            new WindowInfo(703, 40, "Chrome_WidgetWin_1", "app - Visual Studio Code") { IsVisible = false },
            new WindowInfo(704, 30, "Chrome_WidgetWin_0", "app - Visual Studio Code") { IsVisible = false },
        ]);

        new HiddenWindowSweep(_manager, NullLogger<HiddenWindowSweep>.Instance, anotherInstanceRuns: () => false).StartAsync(CancellationToken.None);

        _docker.Received(1).Uncloak(700);
        _docker.DidNotReceive().Uncloak(Arg.Is<nint>(h => h != 700));
    }

    [Fact]
    public void The_sweep_leaves_the_windows_of_another_running_instance_alone()
    {
        // A start that went on without the single-instance claim must not show the windows the running instance hides.
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code") { IsVisible = false }]);

        new HiddenWindowSweep(_manager, NullLogger<HiddenWindowSweep>.Instance, anotherInstanceRuns: () => true).StartAsync(CancellationToken.None);

        _docker.DidNotReceive().Uncloak(Arg.Any<nint>());
    }

    [Fact]
    public async Task A_sweep_that_fails_does_not_stop_CodeSwitchX_from_starting()
    {
        _windows.TopLevelWindows().Returns(_ => throw new InvalidOperationException("EnumWindows failed"));

        await new HiddenWindowSweep(_manager, NullLogger<HiddenWindowSweep>.Instance, anotherInstanceRuns: () => false).StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_sweep_leaves_the_windows_this_run_hides_alone()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        _windows.TopLevelWindows().Returns([new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code") { IsVisible = false }]);

        _manager.ShowOrphanedWindows();

        _docker.DidNotReceive().Uncloak(500);
    }

    [Fact]
    public async Task A_window_that_appears_after_ReleaseAll_is_neither_hidden_nor_adopted()
    {
        // CodeSwitchX closes while VS Code is still starting: nothing may hide the window after it was released.
        var window = new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code");
        _windows.TopLevelWindows().Returns(_ => [], _ =>
        {
            _manager.ReleaseAll();
            return [window];
        });
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1, null));

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        _docker.DidNotReceive().Cloak(500);
        hosted.State.ShouldBe(HostState.Stopped);
    }

    [Fact]
    public async Task A_vs_code_window_that_runs_as_administrator_is_not_adopted_because_it_could_not_be_moved_or_hidden()
    {
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code [Administrator]")]);
        _docker.IsOutOfReach(700).Returns(true);

        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);

        hosted.State.ShouldBe(HostState.Stopped);
        hosted.Error.ShouldNotBeNull().ShouldContain("administrator");
        _launcher.DidNotReceive().Launch(Arg.Any<Workspace>());
    }

    [Fact]
    public async Task SnapBack_gives_up_on_a_window_that_something_else_keeps_moving_to_the_same_place()
    {
        // A tiling window manager, or a second CodeSwitchX, puts the window back in its own place after every snap.
        var (manager, _) = ManagerWithFakeTime();
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")]);
        await manager.OpenAsync(_workspace, CancellationToken.None);
        var cab = ScreenRect.FromSize(0, 28, 1600, 900);
        manager.ShowInCab(_workspace.Id, cab);
        _docker.GetRect(700).Returns(ScreenRect.FromSize(800, 0, 800, 1080));
        _docker.ClearReceivedCalls();

        for (var i = 0; i < 20; i++)
        {
            manager.SnapBack(700);
        }

        _docker.Received(HostManager.SnapBackLimit).MoveTo(700, cab);

        manager.Dock(_workspace.Id, cab);
        _docker.ClearReceivedCalls();
        manager.SnapBack(700);
        _docker.Received(1).MoveTo(700, cab);
    }

    [Fact]
    public async Task SnapBack_follows_a_window_moved_to_new_places_and_one_moved_away_now_and_then()
    {
        var (manager, time) = ManagerWithFakeTime();
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code")]);
        await manager.OpenAsync(_workspace, CancellationToken.None);
        var cab = ScreenRect.FromSize(0, 28, 1600, 900);
        manager.ShowInCab(_workspace.Id, cab);
        _docker.ClearReceivedCalls();

        for (var i = 1; i <= 20; i++)
        {
            _docker.GetRect(700).Returns(ScreenRect.FromSize(i * 10, 28, 1600, 900));
            manager.SnapBack(700);
        }

        _docker.GetRect(700).Returns(ScreenRect.FromSize(800, 0, 800, 1080));
        for (var i = 0; i < 20; i++)
        {
            time.Advance(TimeSpan.FromSeconds(5));
            manager.SnapBack(700);
        }

        _docker.Received(40).MoveTo(700, cab);
    }

    [Fact]
    public async Task A_drag_of_a_docked_window_by_its_frame_is_refused_before_it_moves()
    {
        // Snapping the window back after each step of a drag fought Windows' move loop: the window flipped between the
        // cursor and the Cab at every mouse move. The loop is ended as it starts instead, so the window never leaves.
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var cab = ScreenRect.FromSize(0, 28, 1600, 900);
        _manager.ShowInCab(_workspace.Id, cab);
        _docker.ClearReceivedCalls();

        _manager.RefuseMoveSize(500);

        _docker.Received(1).CancelMoveSize(500);
    }

    [Fact]
    public async Task A_drag_of_a_window_that_is_not_docked_is_left_alone()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var cab = ScreenRect.FromSize(0, 28, 1600, 900);
        _manager.ShowInCab(_workspace.Id, cab);

        _manager.RefuseMoveSize(999);
        _docker.DidNotReceive().CancelMoveSize(Arg.Any<nint>());

        _manager.HideAll();
        _manager.RefuseMoveSize(500);
        _docker.DidNotReceive().CancelMoveSize(Arg.Any<nint>());

        _manager.ShowInCab(_workspace.Id, cab);
        _manager.ReleaseAll();
        _manager.RefuseMoveSize(500);
        _docker.DidNotReceive().CancelMoveSize(Arg.Any<nint>());
    }

    private (HostManager Manager, FakeTimeProvider Time) ManagerWithFakeTime()
    {
        var time = new FakeTimeProvider();
        return (new HostManager(_windows, _docker, _launcher, _bus, time, NullLogger<HostManager>.Instance), time);
    }

    [Fact]
    public async Task An_adopted_window_that_is_on_the_desktop_is_hidden_when_the_cab_shows_another_tile()
    {
        // AutoStart adopting the windows the previous run released: they are visible, and HideAll left them on the desktop.
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code")]);
        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);
        hosted.Visible.ShouldBeTrue("the window was adopted as it was: on the desktop");

        _manager.HideAll();

        _docker.Received(1).Cloak(700);
        hosted.Visible.ShouldBeFalse();
    }

    [Fact]
    public async Task Dock_shows_a_window_adopted_from_the_desktop_in_the_cab_the_first_time()
    {
        // The Cab's rectangle arrives before the shell raises the window: the first dock must do what ShowInCab does, or the
        // window stays behind the shell with the other desktop windows still there.
        _windows.TopLevelWindows().Returns([new WindowInfo(700, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code")]);
        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);
        hosted.Visible.ShouldBeTrue();
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);

        _manager.Dock(_workspace.Id, rect);

        _docker.Received(1).MoveTo(700, rect);
        _docker.Received(1).BringToFront(700);
        hosted.TargetRect.ShouldBe(rect);
    }

    [Fact]
    public async Task A_hidden_window_that_vs_code_brought_forward_to_answer_counts_as_visible_when_adopted()
    {
        // The window was hidden when the windows were listed before the launch; VS Code showed it to answer. Adopted from the
        // old listing it would count as hidden, and HideAll would leave it on the desktop.
        _windows.ForegroundWindow().Returns((nint)700);
        WindowInfo[] before = [new(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code") { IsVisible = false }, new(701, 30, "Chrome_WidgetWin_1", "Other.cs - app - Visual Studio Code")];
        WindowInfo[] after = [new(700, 30, "Chrome_WidgetWin_1", "app - Visual Studio Code"), before[1]];
        _windows.TopLevelWindows().Returns(before, after);
        _launcher.Launch(_workspace).Returns(new LaunchResult(true, 1234, null));
        _windows.ProcessName(1234).Returns((string?)null);
        var hosted = await _manager.OpenAsync(_workspace, CancellationToken.None);
        hosted.Hwnd.ShouldBe((nint)700);
        hosted.Visible.ShouldBeTrue("VS Code brought it forward, so it is on the desktop now");

        _manager.HideAll();

        _docker.Received(1).Cloak(700);
    }

    [Fact]
    public async Task ShowInCab_moves_the_window_into_the_cab_before_it_shows_it()
    {
        // A fresh window is hidden where VS Code opened it, possibly on another monitor: shown first, it drew a frame there.
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _docker.ClearReceivedCalls();

        _manager.ShowInCab(_workspace.Id, rect);

        Received.InOrder(() =>
        {
            _docker.MoveTo(500, rect);
            _docker.Uncloak(500);
            _docker.BringToFront(500);
        });
    }

    [Fact]
    public async Task Dock_shows_a_hidden_window_the_same_way_ShowInCab_does()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _docker.ClearReceivedCalls();

        _manager.Dock(_workspace.Id, rect);

        _docker.Received(1).Uncloak(500);
        _docker.Received(1).BringToFront(500);
        _manager.Get(_workspace.Id)!.Visible.ShouldBeTrue();
    }

    /// <summary>#464: a first show that comes while the shell's restore is under way must leave the foreground alone.</summary>
    [Fact]
    public async Task Dock_told_to_leave_the_foreground_alone_shows_a_hidden_window_on_top_without_it()
    {
        WindowAppearsAfterLaunch();
        await _manager.OpenAsync(_workspace, CancellationToken.None);
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _docker.ClearReceivedCalls();

        _manager.Dock(_workspace.Id, rect, focus: false);

        _docker.Received(1).Uncloak(500);
        _docker.Received(1).PlaceOnTop(500);
        _docker.DidNotReceive().BringToFront(500);
        _manager.Get(_workspace.Id)!.Visible.ShouldBeTrue();
    }
}
