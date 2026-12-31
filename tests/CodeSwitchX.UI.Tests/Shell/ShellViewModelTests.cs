using CodeSwitchX.Core;
using CodeSwitchX.Core.GitHub;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Hosting;
using CodeSwitchX.Hosting.Browsers;
using CodeSwitchX.Hosting.VsCode;
using CodeSwitchX.Hosting.Win32;
using CodeSwitchX.Ingest.Hooks;
using CodeSwitchX.UI.GitHub;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Shell;
using LittleGod.Speech.Listening;
using LittleGod.Speech.Speaking;
using LittleGod.Speech.Whisper;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Shell;

public class ShellViewModelTests
{
    private const nint ShopHwnd = 700;
    private readonly ShellTestHarness _h = new();

    /// <summary>A second workspace whose VS Code window is open already, so opening it adopts that window. App's window never appears: its open ends Stopped.</summary>
    private Workspace AddShopWithItsWindowOpen()
    {
        var shop = new Workspace { Name = "Shop", RootPath = @"c:\repo\shop", TrackId = _h.General.Id };
        _h.Workspaces.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_h.App, shop]));
        _h.Windows.TopLevelWindows().Returns([new WindowInfo(ShopHwnd, 31, "Chrome_WidgetWin_1", "Program.cs - Shop - Visual Studio Code")]);
        _h.Launcher.Launch(Arg.Any<Workspace>()).Returns(new LaunchResult(true, 1, null));
        return shop;
    }

    private static (ShellTestHarness Harness, CodeSwitchX.UI.Yard.GitHubPill Pill) HarnessWithGitHub()
    {
        var gh = Substitute.For<IGhCli>();
        var source = Substitute.For<IBrowserSource>();
        source.Installed().Returns([]);
        var browsers = new GitHubBrowsers(new BrowserCatalog(source), Substitute.For<CodeSwitchX.Core.Persistence.ISettingsStore>(), _ => true, NullLogger<GitHubBrowsers>.Instance);
        var reader = new GitHubReader(gh);
        var h = new ShellTestHarness(new GitHubActivity(gh, reader, (_, _) => Task.FromResult(OriginLookup.NoOrigin), NullLogger<GitHubActivity>.Instance), reader, browsers);
        var pill = new CodeSwitchX.UI.Yard.GitHubPill(new RepoActivity(new GitHubRepo("acme", "app"), "me", 1, 0, [], []), GitHubItemKind.Issue);
        return (h, pill);
    }

    [Fact]
    public void Opening_Settings_closes_the_GitHub_list_so_a_new_browser_choice_is_not_shown_stale()
    {
        var (h, pill) = HarnessWithGitHub();

        h.Shell.Yard.OpenGitHubListCommand.Execute(pill);
        h.Shell.Yard.GitHubPanel.ShouldNotBeNull();
        h.Shell.OpenSettings();
        h.Shell.Yard.GitHubPanel.ShouldBeNull();

        h.Shell.CloseSettings();
        h.Shell.Yard.OpenGitHubListCommand.Execute(pill);
        h.Shell.Yard.GitHubPanel.ShouldNotBeNull();
        h.Shell.OpenSettingsAt(SettingsPage.GitHub);
        h.Shell.Yard.GitHubPanel.ShouldBeNull();
    }

    [Fact]
    public async Task Entering_the_Cab_closes_the_GitHub_list_so_the_Yard_does_not_come_back_with_old_rows()
    {
        var (h, pill) = HarnessWithGitHub();
        await h.Shell.InitializeAsync(CancellationToken.None);
        h.Shell.Yard.OpenGitHubListCommand.Execute(pill);
        h.Shell.Yard.GitHubPanel.ShouldNotBeNull();
        h.VsCodeWindowAppears();
        h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);

        await h.Shell.EnterCabAsync(h.App.Id);

        h.Shell.Mode.ShouldBe(ShellMode.Cab);
        h.Shell.Yard.GitHubPanel.ShouldBeNull();
    }

    [Fact]
    public async Task The_yard_starts_at_the_stored_tile_size_and_a_change_is_stored_without_one_at_startup()
    {
        _h.Settings.GetAsync<double?>(SettingKeys.TileScale, Arg.Any<CancellationToken>()).Returns(Task.FromResult<double?>(1.25));

        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.Yard.TileScale.ShouldBe(1.25);
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.TileScale, Arg.Any<double>(), Arg.Any<CancellationToken>());

        _h.Shell.Yard.TileScale = 0.9000000000000001;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _h.Shell.Settings.FlushSavesAsync(timeout.Token);

        await _h.Settings.Received(1).SetAsync(SettingKeys.TileScale, 0.9, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_yard_starts_at_the_stored_font_size_and_a_change_is_stored()
    {
        _h.Settings.GetAsync<double?>(SettingKeys.FontScale, Arg.Any<CancellationToken>()).Returns(Task.FromResult<double?>(1.25));

        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.Yard.FontScale.ShouldBe(1.25);
        _h.Shell.Yard.TileScale.ShouldBe(1, "the font size is not the tile size (#295)");

        _h.Shell.Yard.FontScale = 0.9000000000000001;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _h.Shell.Settings.FlushSavesAsync(timeout.Token);

        await _h.Settings.Received(1).SetAsync(SettingKeys.FontScale, 0.9, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_yard_shows_the_most_chats_the_settings_say()
    {
        _h.Settings.GetAsync<int?>(SettingKeys.YardMaxChats, Arg.Any<CancellationToken>()).Returns(Task.FromResult<int?>(8));

        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Yard.MaxChats.ShouldBe(8);

        _h.Shell.Settings.YardMaxChats = 4;

        _h.Shell.Yard.MaxChats.ShouldBe(4);
    }

    [Fact]
    public async Task The_raven_panel_starts_in_its_stored_state()
    {
        _h.Settings.GetAsync<bool?>(SettingKeys.RavenPanelOpen, Arg.Any<CancellationToken>()).Returns(Task.FromResult<bool?>(false));

        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.Raven.IsOpen.ShouldBeFalse();
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.RavenPanelOpen, Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Collapsing_raven_is_saved()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.IsOpen.ShouldBeTrue("a panel never collapsed starts open");

        _h.Shell.Raven.TogglePanelCommand.Execute(null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _h.Shell.Settings.FlushSavesAsync(timeout.Token);

        _h.Shell.Settings.RavenPanelOpen.ShouldBeFalse();
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenPanelOpen, false, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// #507: such a chat stays open in VS Code over a restart, and by its mark alone the next issue finds it. With the marks not read, each question about one started another
    /// chat again, and nothing said so.
    /// </summary>
    [Fact]
    public async Task The_chats_kept_for_GitHub_issues_are_known_again_before_the_window_shows()
    {
        _h.Settings.GetAsync<string[]>(SettingKeys.RavenIssueChats, Arg.Any<CancellationToken>()).Returns(["s1"]);

        await _h.Shell.InitializeAsync(CancellationToken.None);

        (_h.IssueChats.Has("s1"), _h.IssueChats.Has("s2")).ShouldBe((true, false));
    }

    // A slow Bluetooth or USB endpoint makes the enumeration take seconds: the shell comes up without waiting for it.
    [Fact]
    public async Task Startup_does_not_wait_for_the_microphones_to_be_listed()
    {
        var headset = new MicrophoneDevice("id-headset", "Headset");
        using var hold = new ManualResetEventSlim();
        _h.Microphones.List().Returns(_ =>
        {
            hold.Wait(TimeSpan.FromSeconds(10));
            return [headset];
        });
        _h.Microphones.Default().Returns(headset);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        await _h.Shell.InitializeAsync(CancellationToken.None);

        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2));
        _h.Shell.Raven.SelectedMicrophone.ShouldBeNull();
        hold.Set();
        await _h.Shell.Raven.PendingRefresh.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _h.Shell.Raven.SelectedMicrophone.ShouldBe(headset);
    }

    [Fact]
    public async Task A_stored_microphone_that_is_still_plugged_in_is_selected_at_startup()
    {
        var headset = new MicrophoneDevice("id-headset", "Headset");
        var desk = new MicrophoneDevice("id-desk", "Desk mic");
        _h.Microphones.List().Returns([headset, desk]);
        _h.Microphones.Default().Returns(headset);
        _h.Settings.GetAsync<MicrophoneDevice>(SettingKeys.RavenMicrophone, Arg.Any<CancellationToken>()).Returns(Task.FromResult<MicrophoneDevice?>(desk));

        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingRefresh; // the microphones are listed off the UI thread

        _h.Shell.Raven.Microphones.ShouldBe([headset, desk]);
        _h.Shell.Raven.SelectedMicrophone.ShouldBe(desk);
        _h.Shell.Raven.Log.ShouldBeEmpty("nothing fell back");
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.RavenMicrophone, Arg.Any<MicrophoneDevice?>(), Arg.Any<CancellationToken>());
    }

    // #172: a mic tried on Raven's panel is not saved, the default picked in Settings is; a restart starts on the default.
    [Fact]
    public async Task A_microphone_tried_on_the_panel_is_not_saved_and_one_picked_in_settings_is()
    {
        var headset = new MicrophoneDevice("id-headset", "Headset");
        var desk = new MicrophoneDevice("id-desk", "Desk mic");
        _h.Microphones.List().Returns([headset, desk]);
        _h.Microphones.Default().Returns(headset);
        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingRefresh;

        _h.Shell.Raven.SelectedMicrophone = desk;
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.RavenMicrophone, Arg.Any<MicrophoneDevice?>(), Arg.Any<CancellationToken>());

        _h.Shell.Raven.DefaultMicrophone = desk;
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received().SetAsync(SettingKeys.RavenMicrophone, desk, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_stored_speaker_is_heard_at_startup_a_trial_is_not_saved_and_a_settings_pick_is()
    {
        var speakers = new SpeakerDevice("id-speakers", "Speakers");
        var headphones = new SpeakerDevice("id-headphones", "Headphones");
        _h.Speakers.List().Returns([speakers, headphones]);
        _h.Speakers.Default().Returns(speakers);
        _h.Settings.GetAsync<SpeakerDevice>(SettingKeys.RavenSpeaker, Arg.Any<CancellationToken>()).Returns(Task.FromResult<SpeakerDevice?>(headphones));
        await _h.Shell.InitializeAsync(CancellationToken.None);
        var choice = _h.Shell.Raven.Speakers!;
        await choice.PendingRefresh;
        choice.SelectedSpeaker.ShouldBe(headphones);
        _h.AudioOutput.DeviceId.ShouldBe(headphones.Id);

        choice.SelectedSpeaker = speakers;
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.RavenSpeaker, Arg.Any<SpeakerDevice?>(), Arg.Any<CancellationToken>());

        choice.DefaultSpeaker = speakers;
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received().SetAsync(SettingKeys.RavenSpeaker, speakers, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_stored_microphone_that_appears_after_startup_is_selected_and_never_saved_over()
    {
        // CodeSwitchX started before RØDE Connect: the virtual input is missing at first.
        var headset = new MicrophoneDevice("id-headset", "Headset");
        var rode = new MicrophoneDevice("id-rode", "RØDE Connect Virtual Input");
        _h.Microphones.List().Returns([headset]);
        _h.Microphones.Default().Returns(headset);
        _h.Settings.GetAsync<MicrophoneDevice>(SettingKeys.RavenMicrophone, Arg.Any<CancellationToken>()).Returns(Task.FromResult<MicrophoneDevice?>(rode));
        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingRefresh; // the microphones are listed off the UI thread
        _h.Shell.Raven.SelectedMicrophone.ShouldBe(headset);

        _h.Microphones.DevicesChanged += Raise.Event<EventHandler>(_h.Microphones, EventArgs.Empty); // something else changed
        _h.Time.Advance(RavenPanelViewModel.DeviceChangeSettle);
        _h.Microphones.List().Returns([headset, rode]);
        _h.Microphones.DevicesChanged += Raise.Event<EventHandler>(_h.Microphones, EventArgs.Empty);
        _h.Time.Advance(RavenPanelViewModel.DeviceChangeSettle);

        _h.Shell.Raven.SelectedMicrophone.ShouldBe(rode);
        _h.Shell.Settings.RavenMicrophone.ShouldBe(rode);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _h.Shell.Settings.FlushSavesAsync(timeout.Token);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.RavenMicrophone, Arg.Any<MicrophoneDevice?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Unplugging_the_chosen_microphone_uses_the_default_without_saving_it()
    {
        var headset = new MicrophoneDevice("id-headset", "Headset");
        var desk = new MicrophoneDevice("id-desk", "Desk mic");
        _h.Microphones.List().Returns([headset, desk]);
        _h.Microphones.Default().Returns(headset);
        _h.Settings.GetAsync<MicrophoneDevice>(SettingKeys.RavenMicrophone, Arg.Any<CancellationToken>()).Returns(Task.FromResult<MicrophoneDevice?>(desk));
        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingRefresh; // the microphones are listed off the UI thread

        _h.Microphones.List().Returns([headset]);
        _h.Microphones.DevicesChanged += Raise.Event<EventHandler>(_h.Microphones, EventArgs.Empty);
        _h.Time.Advance(RavenPanelViewModel.DeviceChangeSettle);

        _h.Shell.Raven.SelectedMicrophone.ShouldBe(headset);
        _h.Shell.Settings.RavenMicrophone.ShouldBe(desk);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _h.Shell.Settings.FlushSavesAsync(timeout.Token);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.RavenMicrophone, Arg.Any<MicrophoneDevice?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Choosing_another_default_microphone_is_saved()
    {
        var headset = new MicrophoneDevice("id-headset", "Headset");
        var desk = new MicrophoneDevice("id-desk", "Desk mic");
        _h.Microphones.List().Returns([headset, desk]);
        _h.Microphones.Default().Returns(headset);
        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingRefresh; // the microphones are listed off the UI thread
        _h.Shell.Raven.SelectedMicrophone.ShouldBe(headset, "nothing stored: the Windows default");

        _h.Shell.Raven.DefaultMicrophone = desk; // picked in Settings
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _h.Shell.Settings.FlushSavesAsync(timeout.Token);

        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenMicrophone, desk, Arg.Any<CancellationToken>());
    }

    // The first clip after launch pays for loading the model unless something loads it first. Five seconds leave the
    // startup itself alone.
    [Fact]
    public async Task The_speech_model_is_warmed_up_a_few_seconds_after_startup()
    {
        _h.Models.IsPresentOf(Arg.Any<WhisperModel>()).Returns(true);
        var warmed = new TaskCompletionSource();
        _h.Dictation.WarmUpAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            warmed.TrySetResult();
            return Task.CompletedTask;
        });
        await _h.Shell.InitializeAsync(CancellationToken.None);
        warmed.Task.IsCompleted.ShouldBeFalse();

        _h.Time.Advance(TimeSpan.FromSeconds(5));

        await warmed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public void The_window_title_names_the_build()
    {
        // The only place that tells a stable build from a Debug build on screen; what the version reads is AppVersionTests' business.
        _h.Shell.Title.ShouldStartWith("CodeSwitchX ");
        _h.Shell.Title.Length.ShouldBeGreaterThan("CodeSwitchX ".Length, "the version follows");
    }

    /// <summary>App and Other, each with a Raven chat (a number); the shell set up.</summary>
    private async Task<Guid> TwoTilesAsync()
    {
        _h.App.Number = 1;
        var other = new Workspace { Id = Guid.NewGuid(), Name = "Other", RootPath = @"c:\repo\other", TrackId = _h.App.TrackId, Number = 2 };
        _h.Workspaces.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_h.App, other]));
        await _h.Shell.InitializeAsync(CancellationToken.None);
        return other.Id;
    }

    [Fact]
    public async Task Raven_takes_a_chat_s_question_while_its_panel_is_open_unless_the_Cab_shows_that_chat_s_VS_Code()
    {
        var other = await TwoTilesAsync();
        _h.Shell.TakesAsks(_h.App.Id).ShouldBeTrue();
        _h.Shell.TakesAsks(null).ShouldBeFalse("a chat on no tile is asked in its VS Code tab (#148)");
        _h.Shell.TakesAsks(Guid.NewGuid()).ShouldBeFalse("nor is a workspace with no tile");

        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Shell.TakesAsks(_h.App.Id).ShouldBeFalse("the user is looking at that chat's VS Code: its tab asks");
        _h.Shell.TakesAsks(other).ShouldBeTrue();

        _h.Shell.SetShellMinimized(true);
        _h.Shell.TakesAsks(_h.App.Id).ShouldBeTrue("minimised, the Cab shows nothing");
        _h.Shell.SetShellMinimized(false);

        _h.Shell.BackToYard();
        _h.Shell.TakesAsks(_h.App.Id).ShouldBeTrue();

        _h.Shell.Raven.TogglePanelCommand.Execute(null);
        _h.Shell.TakesAsks(other).ShouldBeFalse("with the panel collapsed every question goes to VS Code");
    }

    /// <summary>A chat of the workspace works, then finishes its turn (#287).</summary>
    private void ChatFinishes(Guid workspaceId, string sessionId)
    {
        var at = DateTimeOffset.UtcNow;
        SessionSnapshot Turn(SessionState state, long version) => new()
        {
            SessionId = sessionId, WorkspaceId = workspaceId, State = state, StartedAt = at, LastEventAt = at, StateSince = at, Title = "T", Version = version,
            HookSeen = true,
        };
        _h.Bus.Publish(new SessionChanged(null, Turn(SessionState.Working, 1)));
        _h.Bus.Publish(new SessionChanged(null, Turn(SessionState.Idle, 2)));
    }

    [Fact]
    public async Task What_finishes_in_a_workspace_is_seen_once_the_Cab_shows_it_and_while_it_does()
    {
        await TwoTilesAsync();
        var app = _h.Shell.Yard.FindTile(_h.App.Id)!;
        ChatFinishes(_h.App.Id, "s1");
        app.IsFinished.ShouldBeTrue();

        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        app.IsFinished.ShouldBeFalse("opened");

        ChatFinishes(_h.App.Id, "s2");
        app.IsFinished.ShouldBeFalse("the user looks at it");

        _h.Shell.SetShellMinimized(true);
        ChatFinishes(_h.App.Id, "s3");
        app.IsFinished.ShouldBeTrue("minimised, the Cab shows nothing");

        _h.Shell.SetShellMinimized(false);
        app.IsFinished.ShouldBeFalse("shown again");

        _h.Shell.BackToYard();
        ChatFinishes(_h.App.Id, "s4");
        app.IsFinished.ShouldBeTrue("on the Yard");
    }

    /// <summary>#115: a click on a tile's chat row shows the workspace's VS Code, then that chat's tab in it.</summary>
    [Fact]
    public async Task A_chat_row_s_click_opens_the_workspace_and_shows_that_chat()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();

        _h.Shell.Yard.RequestOpenChat(_h.App.Id, "s1");
        for (var i = 0; i < 200 && _h.VsCode.Shown.Count == 0; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.ActiveWorkspaceId.ShouldBe(_h.App.Id);
        _h.VsCode.Shown.ShouldBe([(_h.App.Name, "s1")]);
        _h.Shell.StatusMessage.ShouldBeNull();
    }

    [Fact]
    public async Task A_tile_s_own_click_shows_no_chat()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();

        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.VsCode.Shown.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_chat_VS_Code_does_not_show_is_said_on_the_strip_with_the_workspace_open()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.VsCode.Failure = "VS Code did not show the chat: no.";

        await _h.Shell.EnterCabAsync(_h.App.Id, "s1");

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.StatusMessage.ShouldBe("VS Code did not show the chat: no.");
    }

    /// <summary>Back on the Yard before a slow VS Code has shown the chat: it is not opened behind the user's back, and nothing is said.</summary>
    [Fact]
    public async Task A_chat_still_being_shown_is_let_go_when_the_user_goes_back_to_the_Yard()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.VsCode.Hangs = true;

        var enter = _h.Shell.EnterCabAsync(_h.App.Id, "s1");
        for (var i = 0; i < 200 && _h.VsCode.Shown.Count == 0; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        _h.Shell.BackToYard();
        await enter;

        _h.VsCode.Ended.ShouldBe(1);
        _h.Shell.StatusMessage.ShouldBeNull();
    }

    [Fact]
    public async Task A_workspace_whose_VS_Code_does_not_start_is_asked_for_no_chat()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Launcher.Launch(Arg.Any<Workspace>()).Returns(new LaunchResult(false, null, "Code.exe was not found."));

        await _h.Shell.EnterCabAsync(_h.App.Id, "s1");

        _h.VsCode.Shown.ShouldBeEmpty();
        _h.Shell.StatusMessage.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_question_held_lets_go_once_the_Cab_shows_its_chat_s_VS_Code_and_a_collapsed_panel_keeps_it()
    {
        var other = await TwoTilesAsync();
        var changes = 0;
        _h.Shell.AskRulesChanged += (_, _) => changes++;
        _h.Shell.Raven.TogglePanelCommand.Execute(null);
        _h.Shell.KeepsAsks(_h.App.Id).ShouldBeTrue("the rail counts it");
        _h.Shell.CabShows(_h.App.Id).ShouldBeFalse();

        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);

        changes.ShouldBeGreaterThan(0);
        _h.Shell.KeepsAsks(_h.App.Id).ShouldBeFalse("the user is looking at that chat's tab");
        _h.Shell.CabShows(_h.App.Id).ShouldBeTrue("the card says the user opened it there (#298)");
        _h.Shell.KeepsAsks(other).ShouldBeTrue();
        _h.Shell.CabShows(other).ShouldBeFalse();
        _h.Shell.KeepsAsks(null).ShouldBeFalse("a chat on no tile is asked in its VS Code tab (#148)");
        _h.Shell.CabShows(null).ShouldBeFalse();

        var seen = changes;
        _h.Shell.SetShellMinimized(true);
        _h.Shell.KeepsAsks(_h.App.Id).ShouldBeTrue("push-to-talk answers what Raven reads out");
        _h.Shell.CabShows(_h.App.Id).ShouldBeFalse();
        changes.ShouldBe(seen + 1);
    }

    /// <summary>
    /// #148: once its workspace is removed, a chat in its folder is on no tile: what it asks a minute later is not taken but
    /// asked in its VS Code tab, and what it held then goes there too.
    /// </summary>
    [Fact]
    public async Task A_removed_workspace_s_chats_are_asked_in_vs_code()
    {
        var other = await TwoTilesAsync();
        var changes = 0;
        _h.Shell.AskRulesChanged += (_, _) => changes++;
        // As the app asks it (App.xaml.cs): by the chat's workspace as the engine last had it, Other's.
        _h.Asks.Takes = _ => _h.Shell.TakesAsks(other);

        await _h.Shell.Yard.UnregisterAsync(other);
        changes.ShouldBe(1, "a tile went: the questions held are looked at again");
        _h.Time.Advance(TimeSpan.FromMinutes(1));
        _h.YardDirectory.Show("s1", "Other", "Fix the upload");
        var asked = await _h.Asks.HoldAsync(new ChatAsk("p1",
            new HookEvent { SessionId = "s1", EventName = "PermissionRequest", At = _h.Time.GetUtcNow(), ToolName = "Bash", ToolInputHash = "p1" },
            [], new ChatPermission("Bash", "run a command", "npm test", null)), CancellationToken.None);

        asked.ShouldBeNull("not taken: its VS Code tab asks it");
        _h.Shell.KeepsAsks(other).ShouldBeFalse();
        _h.Shell.Raven.Log.ShouldNotContain(e => e.Ask != null, "no card of it, in chat 0 or anywhere");
        _h.Shell.TakesAsks(_h.App.Id).ShouldBeTrue("App is still on the Yard");
    }

    /// <summary>#148: a question held for a chat of a workspace that is removed is let go to its VS Code tab with the tile.</summary>
    [Fact]
    public async Task A_question_held_lets_go_when_its_workspace_is_removed()
    {
        var other = await TwoTilesAsync();
        // As the app wires them (App.xaml.cs), the chat in Other as the engine has it; its card shown in App's chat, so the
        // remove asks nothing and only the rule lets it go.
        _h.Asks.Takes = _ => _h.Shell.TakesAsks(other);
        _h.Asks.Keeps = _ => _h.Shell.KeepsAsks(other);
        _h.Shell.AskRulesChanged += (_, _) => _h.Asks.Recheck();
        _h.YardDirectory.Show("s1", "App", "Fix the upload");
        var held = _h.Asks.HoldAsync(new ChatAsk("p1",
            new HookEvent { SessionId = "s1", EventName = "PermissionRequest", At = _h.Time.GetUtcNow(), ToolName = "Bash", ToolInputHash = "p1" },
            [], new ChatPermission("Bash", "run a command", "npm test", null)), CancellationToken.None);
        _h.Asks.IsHeld("p1").ShouldBeTrue();

        await _h.Shell.Yard.UnregisterAsync(other);

        (await held).ShouldNotBeNull().Outcome.ShouldBe(ChatAskOutcome.ToVsCode);
    }

    /// <summary>#153: the muted chats are remembered by window: set from what was stored, stored when one is muted or unmuted.</summary>
    [Fact]
    public async Task Muted_chats_are_remembered_by_window()
    {
        _h.Settings.GetAsync<List<Guid>>(SettingKeys.RavenMutedWindows, Arg.Any<CancellationToken>()).Returns(Task.FromResult<List<Guid>?>([_h.App.Id]));
        var other = await TwoTilesAsync();
        var app = _h.Shell.Raven.Chats.Single(c => c.WorkspaceId == _h.App.Id);
        var two = _h.Shell.Raven.Chats.Single(c => c.WorkspaceId == other);
        (app.IsMuted, two.IsMuted).ShouldBe((true, false));

        two.ToggleMuteCommand.Execute(null);
        app.ToggleMuteCommand.Execute(null);

        _h.Shell.Settings.RavenMutedWindows.ShouldBe([other]);
    }

    [Fact]
    public void Before_the_shell_is_set_up_it_takes_no_question()
    {
        _h.Shell.TakesAsks(_h.App.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task EnterCab_switches_mode_opens_vscode_and_docks_into_the_known_rect()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _h.Shell.Cab.LastHostRect = rect;

        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.ActiveWorkspaceId.ShouldBe(_h.App.Id);
        _h.Shell.Cab.ActiveTile!.Id.ShouldBe(_h.App.Id);
        _h.Host.Get(_h.App.Id)!.State.ShouldBe(HostState.Running);
        _h.Docker.Received(2).MoveTo(500, rect); // placed in the Cab as it appeared, then docked there
        _h.Docker.DidNotReceive().Cloak(500);
        _h.Shell.StatusMessage.ShouldBeNull();
    }

    /// <summary>
    /// Raven's list has a chat per tile; the Cab opening a window selects its chat and, on a narrow window, folds the list;
    /// the Yard unfolds it.
    /// </summary>
    [Fact]
    public async Task Opening_a_window_in_the_cab_selects_its_raven_chat_and_folds_the_list_on_a_narrow_window()
    {
        _h.App.Number = 2;
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.SetWidth(1366);
        _h.Shell.Raven.Chats.Select(c => c.Label).ShouldBe(["0 Yard", "2 App"]);
        _h.VsCodeWindowAppears();

        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Shell.Raven.IsListFolded.ShouldBeTrue();
        _h.Shell.BackToYardCommand.Execute(null);
        _h.Shell.Raven.IsListFolded.ShouldBeFalse();
    }

    /// <summary>
    /// A 1080p screen leaves VS Code room beside the whole panel: the Cab keeps the list, folds it as the window narrows
    /// and unfolds it as it widens; a panel opened again on a narrow window folds it.
    /// </summary>
    [Fact]
    public async Task On_a_1080p_window_the_cab_keeps_Raven_s_list()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.IsOpen.ShouldBeTrue();
        _h.Shell.SetWidth(1920);
        _h.VsCodeWindowAppears();

        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Shell.Raven.IsListFolded.ShouldBeFalse();

        _h.Shell.SetWidth(1366);
        _h.Shell.Raven.IsListFolded.ShouldBeTrue();
        _h.Shell.SetWidth(1920);
        _h.Shell.Raven.IsListFolded.ShouldBeFalse();

        _h.Shell.SetWidth(1366);
        _h.Shell.Settings.RavenVoiceSetupShown = true; // opening the panel stays in the Cab
        _h.Shell.Raven.TogglePanelCommand.Execute(null);
        _h.Shell.Raven.IsListFolded.ShouldBeFalse("a closed panel shows no list");
        _h.Shell.Raven.TogglePanelCommand.Execute(null);
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.Raven.IsListFolded.ShouldBeTrue();
    }

    /// <summary>
    /// #162: in Settings on a narrow window Raven's list and then the sidebar fold; on the Yard nothing does, and they
    /// follow the width and the panel as they change.
    /// </summary>
    [Fact]
    public async Task On_a_narrow_window_Settings_folds_Raven_s_list_and_then_its_sidebar()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.ScrollBar = 17;
        _h.Shell.SetWidth(900);
        (_h.Shell.Raven.IsListFolded, _h.Shell.Settings.IsSidebarFolded).ShouldBe((false, false), "the Yard keeps both");

        _h.Shell.OpenSettings();
        (_h.Shell.Raven.IsListFolded, _h.Shell.Settings.IsSidebarFolded).ShouldBe((true, true));

        _h.Shell.SetWidth(1200);
        (_h.Shell.Raven.IsListFolded, _h.Shell.Settings.IsSidebarFolded).ShouldBe((true, false));

        _h.Shell.SetWidth(1400);
        (_h.Shell.Raven.IsListFolded, _h.Shell.Settings.IsSidebarFolded).ShouldBe((false, false));

        _h.Shell.SetWidth(900);
        _h.Shell.Raven.TogglePanelCommand.Execute(null);
        _h.Shell.Settings.IsSidebarFolded.ShouldBeFalse("a closed panel leaves the page room");

        _h.Shell.Raven.TogglePanelCommand.Execute(null);
        _h.Shell.CloseSettings();
        (_h.Shell.Raven.IsListFolded, _h.Shell.Settings.IsSidebarFolded).ShouldBe((false, false));
    }

    // #224: forward first, the shell's activation raised the Cab's old VS Code before the one asked for; after the wait for
    // VS Code, nothing showed meanwhile. With a UI synchronization context, as in the app, so the open goes on on the
    // test's thread once VS Code is found: with none it went on on the pool, and could show VS Code before the forward
    // when the test's thread was slow (#468). The harness's dispatcher still runs a post on the thread that makes it.
    [WpfFact]
    public async Task A_workspace_opened_by_voice_comes_forward_once_the_Cab_has_switched_to_it()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        (ShellMode Mode, Guid? Workspace, bool VsCodeShown)? atForward = null;
        _h.Shell.ForwardRequested += () => atForward = (_h.Shell.Mode, _h.Shell.ActiveWorkspaceId,
            _h.Docker.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IWindowDocker.BringToFront)));

        (await ((IRavenShell)_h.Shell).OpenProjectAsync(_h.App.Id, null)).ShouldBeNull();

        // Forwarded while VS Code still started: forwarded after the wait, it would have been shown already.
        atForward.ShouldBe((ShellMode.Cab, _h.App.Id, false));
        _h.Docker.Received(1).BringToFront(500);
    }

    /// <summary>"Chat two" opens that project (#534): in VS Code where the user has it so. A number no project has is said so.</summary>
    [Fact]
    public async Task Chat_two_opens_that_project()
    {
        _h.App.Number = 2;
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        var forwarded = false;
        _h.Shell.ForwardRequested += () => forwarded = true;

        _h.Shell.Raven.OpenNumbered(2).ShouldNotBeNull().Name.ShouldBe("App");
        _h.Shell.Mode.ShouldBe(ShellMode.Cab); // set before the Cab waits for VS Code

        _h.Shell.ActiveWorkspaceId.ShouldBe(_h.App.Id);
        forwarded.ShouldBeTrue("the window comes forward, as when the brain opens a workspace");
        _h.Shell.Raven.OpenNumbered(9).ShouldBeNull();
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.Raven.OpenNumbered(0);
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
    }

    /// <summary>#489: "tell me when it is done" is the panel's to note, which knows whether a question of the user's is being answered.</summary>
    [Fact]
    public void A_chat_to_watch_is_noted_by_the_panel()
    {
        var chat = new CodeSwitchX.Core.Yard.YardChat("docs", "Docs pass", _h.App.Id, "Harbor", SessionState.Working, false, DateTimeOffset.UnixEpoch, "1m", null, null, 0, null, null);

        ((IRavenShell)_h.Shell).Watch(CodeSwitchX.Core.Yard.YardMcp.RavenChat, chat)
            .ShouldBe("Nothing was noted: no question of the user's is being answered here.");
    }

    /// <summary>
    /// #503: what Raven followed as the app was last closed is followed again once each window has its Raven chat. Before that there is nobody to tell of it, and it was dropped,
    /// and gone from the file with that.
    /// </summary>
    [Fact]
    public async Task What_Raven_followed_before_the_app_was_closed_is_followed_again_once_the_windows_are_there()
    {
        var folder = Directory.CreateTempSubdirectory("csx-shell-").FullName;
        try
        {
            var app = _h.App.Id; // the same in every harness
            var followUps = new FollowUpsFile(Path.Combine(folder, "follow-ups.json"));
            followUps.Save([new FollowUpRecord("t1", "docs", app, "Docs pass", "App", app, app, ["publish them"], "Publish the pages.", _h.Time.GetUtcNow(), 1, true, false, false, null, null)]);
            await followUps.FlushAsync();
            var h = new ShellTestHarness(ledger: Substitute.For<CodeSwitchX.Core.Yard.IChatLedger>(), followUps: followUps) { App = { Number = 2 } };

            await h.Shell.InitializeAsync(CancellationToken.None);

            (await h.Shell.Raven.ChangeFollowUpAsync(null, null, drop: true)).ShouldStartWith("No longer followed: \"Docs pass\".");
            await followUps.FlushAsync();
            followUps.Load().ShouldBeEmpty("it is saved as it changes");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>#503: so is what the user says later of it. This panel has no ledger, and follows nothing.</summary>
    [Fact]
    public async Task A_follow_up_is_changed_by_the_panel() =>
        (await ((IRavenShell)_h.Shell).ChangeFollowUpAsync(CodeSwitchX.Core.Yard.YardMcp.RavenChat, null, drop: true)).ShouldNotBeNull().ShouldStartWith("Nothing is followed now. ");

    [Fact]
    public async Task Choosing_a_raven_chat_does_not_open_its_window()
    {
        _h.App.Number = 2;
        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.Raven.Shows(_h.Shell.Raven.Chats[1].WorkspaceId);

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.Launcher.ReceivedCalls().ShouldBeEmpty();
    }

    /// <summary>A click on a window's chat in Raven's list opens that window; a click on chat 0 goes back to the Yard (#311).</summary>
    [Fact]
    public async Task Clicking_a_raven_chat_opens_its_window_and_chat_0_goes_back_to_the_yard()
    {
        _h.App.Number = 2;
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();

        _h.Shell.Raven.OpenChatCommand.Execute(_h.Shell.Raven.Chats[1]);

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.ActiveWorkspaceId.ShouldBe(_h.App.Id);
        _h.Shell.Raven.OpenChatCommand.Execute(_h.Shell.Raven.YardChat);
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
    }

    [Fact]
    public async Task Going_back_to_the_yard_while_a_new_window_waits_in_the_cab_puts_it_back_and_hides_it_once_known()
    {
        // The window stood in the Cab's area over the Yard, and once its title came it was adopted as shown and stayed there.
        await _h.Shell.InitializeAsync(CancellationToken.None);
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        var whereVsCodePutIt = ScreenRect.FromSize(-2000, 100, 1800, 1100);
        _h.Shell.Cab.LastHostRect = rect;
        IReadOnlyList<WindowInfo> listing = [];
        _h.Windows.TopLevelWindows().Returns(_ => listing);
        _h.Windows.Describe(500).Returns(new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Visual Studio Code"));
        _h.Docker.GetRect(500).Returns(whereVsCodePutIt);
        var launched = new TaskCompletionSource();
        _h.Launcher.Launch(Arg.Any<Workspace>()).Returns(_ => { launched.TrySetResult(); return new LaunchResult(true, 1, null); });

        var enter = _h.Shell.EnterCabAsync(_h.App.Id);
        await launched.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _h.Host.WindowAppeared(500);
        _h.Docker.Received(1).MoveTo(500, rect);

        _h.Shell.BackToYard();
        listing = [new WindowInfo(500, 30, "Chrome_WidgetWin_1", "Program.cs - app - Visual Studio Code")];
        await enter;

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.Host.Get(_h.App.Id)!.State.ShouldBe(HostState.Running);
        _h.Docker.Received(1).MoveTo(500, whereVsCodePutIt);
        _h.Docker.Received(1).Cloak(500);
        _h.Host.Get(_h.App.Id)!.Visible.ShouldBeFalse();
        _h.Docker.Received(1).MoveTo(500, rect);
    }

    [Fact]
    public async Task EnterCab_reports_launch_problems_in_the_status_message()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Windows.TopLevelWindows().Returns([]);
        _h.Launcher.Launch(Arg.Any<CodeSwitchX.Core.Workspaces.Workspace>()).Returns(new CodeSwitchX.Hosting.VsCode.LaunchResult(false, null, "code not found"));

        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.StatusMessage.ShouldBe("code not found");
    }

    [Fact]
    public async Task BackToYard_hides_windows_and_ToggleMode_round_trips()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 0, 100, 100);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Docker.ClearReceivedCalls(); // discovery cloaks once; only the Back cloak counts below

        _h.Shell.BackToYard();
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.Docker.Received(1).Cloak(500);

        _h.Shell.ToggleMode();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
    }

    [Fact]
    public async Task UpdateCabRect_redocks_only_while_in_cab_mode()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        await _h.Shell.EnterCabAsync(_h.App.Id);
        var rect = ScreenRect.FromSize(10, 40, 800, 600);

        _h.Shell.UpdateCabRect(rect);
        _h.Docker.Received(1).MoveTo(500, rect);

        _h.Shell.BackToYard();
        _h.Shell.UpdateCabRect(ScreenRect.FromSize(0, 0, 50, 50));
        _h.Docker.DidNotReceive().MoveTo(500, ScreenRect.FromSize(0, 0, 50, 50));
    }

    /// <summary>Ctrl+Shift+Alt+N opens workspace number N, not the N-th tile: the numbers stay put when tiles move.</summary>
    [Fact]
    public async Task JumpTo_opens_the_workspace_with_that_number_and_ignores_a_number_none_has()
    {
        _h.App.Number = 3;
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();

        await _h.Shell.JumpToAsync(1);
        _h.Shell.Mode.ShouldBe(ShellMode.Yard, "the first tile has number 3, and no workspace has 1");

        await _h.Shell.JumpToAsync(3);
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.Cab.ActiveTile!.Id.ShouldBe(_h.App.Id);
    }

    [Fact]
    public async Task Settings_mode_hides_vscode_windows()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 0, 100, 100);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Docker.ClearReceivedCalls(); // discovery cloaks once; only the Settings cloak counts below

        _h.Shell.OpenSettings();

        _h.Shell.Mode.ShouldBe(ShellMode.Settings);
        _h.Docker.Received(1).Cloak(500);
    }

    [Fact]
    public async Task Workspaces_marked_AutoStart_are_launched_and_kept_hidden_at_startup()
    {
        _h.App.AutoStart = true;
        _h.VsCodeWindowAppears();

        await _h.Shell.InitializeAsync(CancellationToken.None);
        for (var i = 0; i < 100 && _h.Host.Get(_h.App.Id)?.State != HostState.Running; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        _h.Launcher.Received(1).Launch(_h.App);
        _h.Host.Get(_h.App.Id)!.State.ShouldBe(HostState.Running);
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.Docker.Received().Cloak(500);
        _h.Docker.DidNotReceive().Uncloak(500);
    }

    [Fact]
    public async Task Minimising_the_shell_in_cab_mode_hides_vscode_and_restoring_redocks_it()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _h.Shell.Cab.LastHostRect = rect;
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Docker.ClearReceivedCalls();

        _h.Shell.SetShellMinimized(true);
        _h.Docker.Received(1).Cloak(500);

        _h.Shell.SetShellMinimized(false);
        _h.Docker.Received(1).Uncloak(500);
        _h.Docker.Received(1).MoveTo(500, rect);
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
    }

    /// <summary>
    /// #462: the window says it is back while its restore is still running. VS Code given the foreground there, the
    /// restore's end left the shell active without it, and the next time it came forward the keyboard stayed in the shell.
    /// The window hands the foreground over once the restore is done: that part is checked on screen only.
    /// </summary>
    [Fact]
    public async Task Restoring_the_shell_shows_VS_Code_without_the_foreground()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Shell.SetShellMinimized(true);
        _h.Docker.ClearReceivedCalls();

        _h.Shell.SetShellMinimized(false);

        _h.Docker.Received(1).PlaceOnTop(500);
        _h.Docker.DidNotReceive().BringToFront(500);

        _h.Shell.RaiseHostedWindow();
        _h.Docker.Received(1).BringToFront(500);
    }

    /// <summary>#462: on the way back the window's place is told before its state is, and the restore showed VS Code at the old one.</summary>
    [Fact]
    public async Task The_Cab_s_place_told_while_the_shell_still_counts_as_minimised_is_where_restoring_shows_VS_Code()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Shell.SetShellMinimized(true);
        _h.Docker.ClearReceivedCalls();

        var back = ScreenRect.FromSize(200, 128, 1200, 700);
        _h.Shell.UpdateCabRect(back);
        _h.Docker.DidNotReceiveWithAnyArgs().MoveTo(default, default); // hidden still: nothing to move

        _h.Shell.SetShellMinimized(false);
        _h.Docker.Received(1).MoveTo(500, back);
        _h.Docker.Received(1).Uncloak(500);
    }

    /// <summary>
    /// #464: the Cab was entered while the shell was minimised, and its VS Code could not be shown when the window said it
    /// was back (no place for the Cab yet, or VS Code not there yet). The place that comes next can come while the restore
    /// is still under way, and VS Code given the foreground there is the second fault of #462 again.
    /// </summary>
    [Fact]
    public async Task The_Cab_s_place_told_inside_the_shell_s_restore_shows_VS_Code_for_the_first_time_without_the_foreground()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.SetShellMinimized(true);
        await _h.Shell.EnterCabAsync(_h.App.Id); // by its jump hotkey: the Cab has no place yet
        _h.Docker.ClearReceivedCalls();

        _h.Shell.SetShellMinimized(false);
        _h.Shell.UpdateCabRect(ScreenRect.FromSize(0, 28, 1600, 900));

        _h.Docker.Received(1).PlaceOnTop(500);
        _h.Docker.DidNotReceive().BringToFront(500);

        _h.Shell.RaiseHostedWindow(); // the window's hand-over, once its restore is done
        _h.Docker.Received(1).BringToFront(500);
    }

    /// <summary>
    /// #464: the window's hand-over ends the restore, also when it had nothing to raise (the Cab still without a place): the
    /// place that comes after it shows VS Code with the foreground, as ever.
    /// </summary>
    [Fact]
    public async Task After_the_restore_s_hand_over_the_Cab_s_first_place_shows_VS_Code_with_the_foreground_again()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.SetShellMinimized(true);
        await _h.Shell.EnterCabAsync(_h.App.Id); // by its jump hotkey: the Cab has no place yet
        _h.Shell.SetShellMinimized(false);
        _h.Docker.ClearReceivedCalls();

        _h.Shell.RaiseHostedWindow(); // the window's hand-over: with no place there is nothing to raise
        _h.Docker.DidNotReceive().BringToFront(500);
        _h.Shell.UpdateCabRect(ScreenRect.FromSize(0, 28, 1600, 900));

        _h.Docker.Received(1).BringToFront(500);
        _h.Docker.DidNotReceive().PlaceOnTop(500);
    }

    [Fact]
    public async Task Opening_a_tile_while_its_autostart_discovery_is_still_running_docks_it_when_discovery_finishes()
    {
        _h.App.AutoStart = true;
        _h.VsCodeWindowAppears();
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _h.Shell.Cab.LastHostRect = rect;

        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Shell.StatusMessage.ShouldBeNull("an in-flight start is not a failure");
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Launcher.Received(1).Launch(_h.App);
        _h.Docker.Received().MoveTo(500, rect);
    }

    [Fact]
    public async Task Resizing_the_cab_repositions_vscode_without_raising_it_and_activation_raises_it()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _h.Shell.Cab.LastHostRect = rect;
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Docker.ClearReceivedCalls();
        var resized = ScreenRect.FromSize(0, 28, 1200, 700);

        _h.Shell.UpdateCabRect(resized);

        _h.Docker.Received(1).MoveTo(500, resized);
        _h.Docker.DidNotReceive().BringToFront(Arg.Any<nint>());

        _h.Shell.RaiseHostedWindow();

        _h.Docker.Received(1).BringToFront(500);
    }

    [Fact]
    public async Task A_raise_without_focus_puts_vscode_on_top_and_leaves_the_foreground_to_the_shell()
    {
        // Taking the foreground while the click that activated the shell was still down took the mouse from the shell's
        // button, which then never clicked: the ← Yard button did nothing while VS Code had the focus.
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Docker.ClearReceivedCalls();

        _h.Shell.RaiseHostedWindow(focus: false);

        _h.Docker.Received(1).PlaceOnTop(500);
        _h.Docker.DidNotReceive().BringToFront(Arg.Any<nint>());
    }

    // #215: a workspace opened while Add workspace was up hid the dialog under VS Code
    [Fact]
    public async Task With_a_dialog_of_the_shell_up_VS_Code_comes_in_right_under_it_without_the_foreground()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        var window = Substitute.For<IShellWindow>();
        window.Dialog.Returns((nint)77);
        _h.Shell.Window = window;
        _h.Docker.ClearReceivedCalls();

        _h.Shell.RaiseHostedWindow();

        _h.Docker.Received(1).PlaceUnder(500, 77);
        _h.Docker.DidNotReceive().BringToFront(Arg.Any<nint>());
        _h.Docker.DidNotReceive().PlaceOnTop(Arg.Any<nint>());
    }

    [Fact]
    public async Task Without_a_dialog_a_raise_brings_VS_Code_to_the_front_as_before()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        var window = Substitute.For<IShellWindow>();
        _h.Shell.Window = window;
        _h.Docker.ClearReceivedCalls();

        _h.Shell.RaiseHostedWindow();

        _h.Docker.Received(1).BringToFront(500);
        _h.Docker.DidNotReceive().PlaceUnder(Arg.Any<nint>(), Arg.Any<nint>());
    }

    [Fact]
    public async Task Switching_inside_the_cab_to_a_workspace_that_still_has_to_start_hides_the_one_shown_so_far()
    {
        var shop = AddShopWithItsWindowOpen();
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(shop.Id);
        _h.Host.Get(shop.Id)!.Visible.ShouldBeTrue();
        _h.Docker.ClearReceivedCalls(); // discovery cloaks once; only the switch counts below

        var openApp = _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Docker.Received(1).Cloak(ShopHwnd);
        await openApp;
        _h.Host.Get(_h.App.Id)!.State.ShouldBe(HostState.Stopped);
        _h.Host.Get(shop.Id)!.Visible.ShouldBeFalse("the strip names App, so Shop's VS Code must not stay in the Cab under that name");
    }

    [Fact]
    public async Task An_open_that_fails_after_the_user_moved_on_leaves_the_status_of_the_workspace_now_shown_alone()
    {
        var shop = AddShopWithItsWindowOpen();
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);

        var openApp = _h.Shell.EnterCabAsync(_h.App.Id);
        await _h.Shell.EnterCabAsync(shop.Id);
        await openApp;

        _h.Host.Get(_h.App.Id)!.State.ShouldBe(HostState.Stopped);
        _h.Shell.ActiveWorkspaceId.ShouldBe(shop.Id);
        _h.Shell.StatusMessage.ShouldBeNull("App's error does not belong in Shop's strip");
    }

    [Fact]
    public async Task Unregistering_the_active_workspace_clears_the_cab_and_returns_to_the_yard()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Bus.Publish(new WorkspaceUnregistered(_h.App.Id));

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.Shell.ActiveWorkspaceId.ShouldBeNull("Ctrl+Alt+Y would otherwise bring the shell forward and do nothing");
        _h.Shell.Cab.ActiveTile.ShouldBeNull();
        _h.Shell.Cab.Pips.ShouldBeEmpty();
    }

    [Fact]
    public async Task Closing_the_vscode_window_shown_in_the_cab_returns_to_the_yard()
    {
        // Closed by its X button, VS Code left an empty Cab behind, and the user had to find the way back themselves.
        _h.App.Number = 2; // a window with a Raven chat
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);

        _h.Host.WindowDestroyed(500);

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
    }

    [Fact]
    public async Task A_vscode_window_that_closes_while_the_cab_shows_another_workspace_leaves_the_cab_alone()
    {
        var shop = new Workspace { Name = "Shop", RootPath = @"c:\repo\shop", TrackId = _h.General.Id };
        _h.Workspaces.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_h.App, shop]));
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Windows.TopLevelWindows().Returns([new WindowInfo(ShopHwnd, 31, "Chrome_WidgetWin_1", "Program.cs - Shop - Visual Studio Code")]);
        await _h.Shell.EnterCabAsync(shop.Id);

        _h.Host.WindowDestroyed(500);

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.ActiveWorkspaceId.ShouldBe(shop.Id);
    }

    [Fact]
    public async Task Unregistering_the_workspace_being_opened_makes_that_open_stale()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Windows.TopLevelWindows().Returns([]);
        using var launchMayEnd = new ManualResetEventSlim();
        _h.Launcher.Launch(Arg.Any<Workspace>()).Returns(_ =>
        {
            launchMayEnd.Wait(TimeSpan.FromSeconds(10));
            return new LaunchResult(false, null, "code not found");
        });

        var open = _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Bus.Publish(new WorkspaceUnregistered(_h.App.Id)); // the shell is back on the Yard
        launchMayEnd.Set();
        await open;

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.Shell.StatusMessage.ShouldBeNull("the error belongs to a workspace that is gone");
    }

    [Fact]
    public async Task Unregistering_a_workspace_that_is_not_active_removes_its_pip()
    {
        var shop = AddShopWithItsWindowOpen();
        var cli = new Workspace { Name = "Cli", RootPath = @"c:\repo\cli", TrackId = _h.General.Id };
        _h.Workspaces.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_h.App, shop, cli]));
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(shop.Id);
        _h.Shell.Cab.Pips.Select(p => p.Name).ShouldBe(["App", "Cli"]);

        _h.Bus.Publish(new WorkspaceUnregistered(cli.Id));

        _h.Shell.Cab.Pips.Select(p => p.Name).ShouldBe(["App"], "a pip for a gone workspace switches to nothing");
        _h.Shell.ActiveWorkspaceId.ShouldBe(shop.Id);
    }

    [Fact]
    public async Task A_failed_open_that_ends_as_the_user_retries_does_not_write_its_error_over_the_retry()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Windows.TopLevelWindows().Returns([]);
        _h.Launcher.Launch(Arg.Any<Workspace>()).Returns(new LaunchResult(false, null, "code not found"));
        var ui = new QueuedSynchronizationContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            var first = _h.Shell.EnterCabAsync(_h.App.Id);
            SpinWait.SpinUntil(() => ui.Pending > 0, TimeSpan.FromSeconds(5)).ShouldBeTrue("the open has failed and its report waits for the UI thread");
            var retry = _h.Shell.EnterCabAsync(_h.App.Id); // the click lands first: a new open is running
            _h.Shell.StatusMessage.ShouldBeNull();

            ui.RunOne(TimeSpan.FromSeconds(5)); // now the first open's continuation reports "code not found"

            _h.Shell.StatusMessage.ShouldBeNull("the retry is running; the error of the open before it is stale");
            ui.RunUntil(() => first.IsCompleted && retry.IsCompleted, TimeSpan.FromSeconds(5));
            await first;
            await retry;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task The_yard_learns_from_the_installer_whether_the_hooks_are_installed()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Yard.HooksInstalled.ShouldBeFalse();
        _h.Shell.Settings.RelayExecutable = Path.Combine(AppContext.BaseDirectory, "relay", "csx-hook.exe");

        await _h.Shell.Settings.InstallHooksCommand.ExecuteAsync(null);

        _h.Shell.Settings.HookState.ShouldBe(HookInstallState.Installed, _h.Shell.Settings.LastMessage);
        _h.Shell.Yard.HooksInstalled.ShouldBeTrue("the banner must go when Install hooks is clicked, not when a chat happens to send a hook");
    }

    [Fact]
    public async Task An_open_that_finishes_while_the_shell_is_minimised_shows_vscode_only_once_the_shell_is_restored()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        var rect = ScreenRect.FromSize(0, 28, 1600, 900);
        _h.Shell.Cab.LastHostRect = rect;
        _h.VsCodeWindowAppears();
        using var launchMayEnd = new ManualResetEventSlim();
        _h.Launcher.Launch(Arg.Any<Workspace>()).Returns(_ =>
        {
            launchMayEnd.Wait(TimeSpan.FromSeconds(10));
            return new LaunchResult(true, 1, null);
        });

        var open = _h.Shell.EnterCabAsync(_h.App.Id);
        _h.Shell.SetShellMinimized(true);
        launchMayEnd.Set();
        await open;

        _h.Host.Get(_h.App.Id)!.State.ShouldBe(HostState.Running);
        _h.Docker.DidNotReceive().Uncloak(500);
        _h.Docker.DidNotReceive().BringToFront(500);

        _h.Shell.SetShellMinimized(false);

        _h.Docker.Received(1).Uncloak(500);
        _h.Docker.Received(1).MoveTo(500, rect);
    }

    [Fact]
    public async Task The_panel_s_chips_show_what_new_chats_run_with_as_Settings_changes()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        (_h.Shell.Raven.ChatModelChip, _h.Shell.Raven.ChatEffortChip).ShouldBe(("Default model", "Default effort"));

        _h.Shell.Settings.RavenChatModel = "Fable";
        _h.Shell.Settings.RavenChatEffort = "high";
        (_h.Shell.Raven.ChatModelChip, _h.Shell.Raven.ChatEffortChip).ShouldBe(("Fable 5.1", "high effort"));

        _h.Shell.Settings.RavenModelAliases = "Fable = claude-fable-6-0";
        _h.Shell.Raven.ChatModelChip.ShouldBe("Fable 6.0");

        _h.Shell.Settings.RavenChatModel = "claude-custom-1";
        _h.Shell.Raven.ChatModelChip.ShouldBe("Custom 1");

        // A name the table no longer has starts Claude Code's default, and the chip says so.
        _h.Shell.Settings.RavenChatModel = "Fable";
        _h.Shell.Settings.RavenModelAliases = "Opus = claude-opus-5-5";
        _h.Shell.Raven.ChatModelChip.ShouldBe("Default model");
    }

    /// <summary>#275: a line of Raven's digest card opens the chat it tells of, as a tile's chat row does (#115).</summary>
    [Fact]
    public async Task A_line_of_Ravens_digest_card_opens_its_workspace_and_shows_that_chat()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.VsCodeWindowAppears();

        _h.Shell.Raven.OpenNewsChatCommand.Execute(new ChatNewsLine("s1", _h.App.Id, _h.App.Name, "Release notes", ChatNewsKind.Finished, null, null, false));
        for (var i = 0; i < 200 && _h.VsCode.Shown.Count == 0; i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.ActiveWorkspaceId.ShouldBe(_h.App.Id);
        _h.VsCode.Shown.ShouldBe([(_h.App.Name, "s1")]);
        _h.Shell.StatusMessage.ShouldBeNull();
    }

    /// <summary>A window removed while its card is still on screen: its line opens nothing, and Raven says so rather than nothing.</summary>
    [Fact]
    public async Task A_line_of_Ravens_digest_card_of_a_window_gone_from_the_Yard_says_so()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.Raven.OpenNewsChatCommand.Execute(new ChatNewsLine("z", Guid.NewGuid(), "OldProject", "Tidy up", ChatNewsKind.Finished, null, null, false));

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.VsCode.Shown.ShouldBeEmpty();
        _h.Shell.Raven.Log.Last().Text.ShouldBe("OldProject is not on the Yard any more: its chat \"Tidy up\" cannot be opened from here.");
    }

    [Fact]
    public async Task Asking_before_sending_follows_the_setting_and_is_on_by_default()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.AskBeforeSending.ShouldBeTrue();
        _h.Shell.Settings.RavenAskBeforeSending.ShouldBeTrue();

        _h.Shell.Settings.RavenAskBeforeSending = false;

        _h.Shell.Raven.AskBeforeSending.ShouldBeFalse();
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenAskBeforeSending, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Asking_before_sending_is_restored()
    {
        _h.Settings.GetAsync<bool?>(SettingKeys.RavenAskBeforeSending, Arg.Any<CancellationToken>()).Returns(Task.FromResult<bool?>(false));

        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.Raven.AskBeforeSending.ShouldBeFalse();
    }

    [Fact]
    public async Task Speaking_chat_news_follows_the_setting()
    {
        _h.Settings.GetAsync<bool?>(SettingKeys.RavenSpeakNews, Arg.Any<CancellationToken>()).Returns(Task.FromResult<bool?>(false));

        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.SpeakNews.ShouldBeFalse();

        _h.Shell.Settings.RavenSpeakNews = true;

        _h.Shell.Raven.SpeakNews.ShouldBeTrue();
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenSpeakNews, true, Arg.Any<CancellationToken>());
    }

    /// <summary>#540: nothing goes to a phone until the user has set one up, and by itself it says only how much waits.</summary>
    [Fact]
    public async Task The_other_ways_to_reach_the_user_follow_the_settings()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        var (raven, settings) = (_h.Shell.Raven, _h.Shell.Settings);
        (raven.ShowsSign, raven.PhoneAddress, raven.PhoneNames).ShouldBe((true, "", false));

        (settings.RavenShowsSign, settings.RavenPhoneAddress, settings.RavenPhoneNames) = (false, "https://push.example/harbor-9f2c", true);

        (raven.ShowsSign, raven.PhoneAddress, raven.PhoneNames).ShouldBe((false, "https://push.example/harbor-9f2c", true));
        await settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenShowsSign, false, Arg.Any<CancellationToken>());
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenPhoneAddress, "https://push.example/harbor-9f2c", Arg.Any<CancellationToken>());
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenPhoneNames, true, Arg.Any<CancellationToken>());
    }

    /// <summary>#539.</summary>
    [Fact]
    public async Task Offering_to_close_what_is_done_follows_the_setting_and_is_on_until_it_is_turned_off()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.OffersToClose.ShouldBeTrue();

        _h.Shell.Settings.RavenOffersToClose = false;

        _h.Shell.Raven.OffersToClose.ShouldBeFalse();
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenOffersToClose, false, Arg.Any<CancellationToken>());
    }

    /// <summary>#538.</summary>
    [Fact]
    public async Task Reminding_of_what_waits_follows_the_setting_and_is_on_until_it_is_turned_off()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.Reminds.ShouldBeTrue();

        _h.Shell.Settings.RavenReminds = false;

        _h.Shell.Raven.Reminds.ShouldBeFalse();
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenReminds, false, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_mic_mode_is_restored_and_stored()
    {
        _h.Settings.GetAsync<string?>(SettingKeys.RavenMicMode, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("OpenMic"));

        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.MicMode.ShouldBe(MicMode.OpenMic);

        _h.Shell.Raven.ChooseMicModeCommand.Execute(MicMode.PushToTalk); // the user's switch

        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenMicMode, "PushToTalk", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_fall_back_to_push_to_talk_after_a_failed_download_leaves_the_stored_Open_mic_alone()
    {
        _h.Settings.GetAsync<string?>(SettingKeys.RavenMicMode, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("OpenMic"));
        _h.OpenMic.ModelsPresent = false;
        _h.OpenMic.DownloadFails = new System.Net.Http.HttpRequestException("offline");

        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingOpenMic.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        _h.Shell.Raven.MicMode.ShouldBe(MicMode.PushToTalk);
        _h.Shell.Raven.PreferredMicMode.ShouldBe(MicMode.OpenMic);
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.DidNotReceive().SetAsync(SettingKeys.RavenMicMode, "PushToTalk", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task After_a_fall_back_the_user_choosing_push_to_talk_is_stored()
    {
        _h.Settings.GetAsync<string?>(SettingKeys.RavenMicMode, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("OpenMic"));
        _h.OpenMic.ModelsPresent = false;
        _h.OpenMic.DownloadFails = new System.Net.Http.HttpRequestException("offline");
        await _h.Shell.InitializeAsync(CancellationToken.None);
        await _h.Shell.Raven.PendingOpenMic.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        _h.Shell.Raven.MicMode.ShouldBe(MicMode.PushToTalk);

        _h.Shell.Raven.ChooseMicModeCommand.Execute(MicMode.PushToTalk); // the half already checked

        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenMicMode, "PushToTalk", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_unknown_stored_mic_mode_reads_as_push_to_talk()
    {
        _h.Settings.GetAsync<string?>(SettingKeys.RavenMicMode, Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("Shout"));

        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.Raven.MicMode.ShouldBe(MicMode.PushToTalk);
    }

    [Fact]
    public async Task The_traffic_watcher_follows_the_voice_settings()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.Traffic.Pause.ShouldBe(TrafficWatcher.DefaultPause);

        _h.Shell.Settings.RavenPauseSeconds = 10;

        _h.Shell.Raven.Traffic.Pause.ShouldBe(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Barge_in_follows_the_setting()
    {
        _h.Settings.GetAsync<bool?>(SettingKeys.RavenBargeIn, Arg.Any<CancellationToken>()).Returns(Task.FromResult<bool?>(false));

        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.BargeIn.ShouldBeFalse();

        _h.Shell.Settings.RavenBargeIn = true;

        _h.Shell.Raven.BargeIn.ShouldBeTrue();
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenBargeIn, true, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(0, 0)]
    [InlineData(7, RavenPanelViewModel.DefaultFollowUpSeconds)] // no choice Settings offers
    public async Task Open_mics_follow_up_follows_the_setting(int stored, int taken)
    {
        _h.Settings.GetAsync<int?>(SettingKeys.RavenFollowUpSeconds, Arg.Any<CancellationToken>()).Returns(Task.FromResult<int?>(stored));

        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Raven.FollowUpSeconds.ShouldBe(taken);

        _h.Shell.Settings.RavenFollowUpSeconds = 15;

        _h.Shell.Raven.FollowUpSeconds.ShouldBe(15);
        await _h.Shell.Settings.FlushSavesAsync(CancellationToken.None);
        await _h.Settings.Received(1).SetAsync(SettingKeys.RavenFollowUpSeconds, 15, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Settings_Voice_opens_by_itself_once_with_a_welcome_when_the_Raven_panel_is_first_used_with_no_engine()
    {
        _h.Settings.GetAsync<bool?>(SettingKeys.RavenPanelOpen, Arg.Any<CancellationToken>()).Returns(Task.FromResult<bool?>(false));
        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.OfferVoiceSetup(); // the window shows, the panel folded
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);

        _h.Shell.Raven.IsOpen = true;
        (_h.Shell.Mode, _h.Shell.Settings.Page, _h.Shell.Settings.VoicePage.ShowWelcome).ShouldBe((ShellMode.Settings, SettingsPage.Voice, true));
        _h.Shell.Settings.RavenVoiceSetupShown.ShouldBeTrue();

        _h.Shell.CloseSettings();
        _h.Shell.Settings.VoicePage.ShowWelcome.ShouldBeFalse();
        _h.Shell.Raven.IsOpen = false;
        _h.Shell.Raven.IsOpen = true;
        _h.Shell.OfferVoiceSetup();
        _h.Shell.Mode.ShouldBe(ShellMode.Yard, "skipped once, it opens from Settings only");
    }

    [Fact]
    public async Task With_an_engine_picked_Settings_does_not_open_by_itself()
    {
        _h.Qwen.IsInstalled = true;
        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.OfferVoiceSetup();

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
    }

    [Fact]
    public async Task Leaving_Settings_for_the_Cab_closes_it_as_Back_to_Yard_does()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.OpenSettingsAt(SettingsPage.Voice);
        _h.Shell.Settings.VoicePage.ShowWelcome = true;

        _h.VsCodeWindowAppears();
        _h.Shell.Cab.LastHostRect = ScreenRect.FromSize(0, 28, 1600, 900);
        await _h.Shell.EnterCabAsync(_h.App.Id); // Raven opens a workspace, or a jump hotkey

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.Settings.VoicePage.ShowWelcome.ShouldBeFalse("the first-run line has had its turn");
    }

    [Fact]
    public async Task A_dot_on_the_bottom_bar_or_the_chips_open_their_page_of_Settings()
    {
        await _h.Shell.InitializeAsync(CancellationToken.None);

        _h.Shell.OpenSettingsAtCommand.Execute(SettingsPage.Listening);
        (_h.Shell.Mode, _h.Shell.Settings.Page).ShouldBe((ShellMode.Settings, SettingsPage.Listening));

        _h.Shell.OpenSettingsAtCommand.Execute(SettingsPage.Brain);
        _h.Shell.Settings.Page.ShouldBe(SettingsPage.Brain);
        _h.Shell.Settings.VoicePage.ShowWelcome.ShouldBeFalse("only the first run says welcome");
    }
}
