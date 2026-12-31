using CodeSwitchX.Chats;
using CodeSwitchX.Core;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Settings;
using CodeSwitchX.UI.Shell;
using CodeSwitchX.UI.Yard;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Shell;

/// <summary>Projects opened in the app's own view (#516): every way in leads there, and none of them starts a VS Code.</summary>
public sealed class ShellProjectTests
{
    private readonly ShellTestHarness _h = new();
    private readonly Workspace _shop = new() { Name = "Shop", RootPath = @"c:\repo\shop" };

    private ProjectViewModel Project => _h.Shell.Project;

    private async Task StartAsync(ProjectPlace place = ProjectPlace.CodeSwitchX)
    {
        (_h.App.Number, _shop.Number, _shop.TrackId) = (1, 2, _h.General.Id);
        _h.Workspaces.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_h.App, _shop]));
        await _h.Shell.InitializeAsync(CancellationToken.None);
        _h.Shell.Settings.YardOpenProjectsIn = place;
    }

    private long _version;

    private void Chat(string id, SessionState state = SessionState.Working, Workspace? of = null) =>
        _h.Bus.Publish(new SessionChanged(null, new SessionSnapshot
        {
            SessionId = id,
            WorkspaceId = (of ?? _h.App).Id,
            Cwd = (of ?? _h.App).RootPath,
            State = state,
            StateSince = _h.Time.GetUtcNow(),
            LastEventAt = _h.Time.GetUtcNow(),
            StartedAt = _h.Time.GetUtcNow(),
            Title = "Chat " + id,
            HookSeen = true,
            Version = ++_version,
        }));

    private void ShouldShowHere(Workspace workspace)
    {
        _h.Shell.Mode.ShouldBe(ShellMode.Project);
        Project.Tile.ShouldNotBeNull().Id.ShouldBe(workspace.Id);
        _h.Shell.ActiveWorkspaceId.ShouldBe(workspace.Id);
        _h.Launcher.DidNotReceive().Launch(Arg.Any<Workspace>());
        _h.VsCode.Shown.ShouldBeEmpty();
    }

    private void ClosedBefore(TimeSpan ago, string? chat = "a") => _h.Settings.GetAsync<LastVisit>(SettingKeys.ProjectLast, Arg.Any<CancellationToken>())
        .Returns(new LastVisit(_h.Time.GetUtcNow() - ago, _h.App.Id, chat));

    [Fact]
    public async Task A_start_soon_after_opens_the_same_chat()
    {
        ClosedBefore(TimeSpan.FromMinutes(10));

        await StartAsync(ProjectPlace.VsCode); // it was closed in the app's own view, whatever is set

        ShouldShowHere(_h.App);
        Project.ChatId.ShouldBe("a");
        await _h.Settings.Received().SetAsync<LastVisit?>(SettingKeys.ProjectLast, null, Arg.Any<CancellationToken>()); // a crash later must not bring it back
    }

    [Fact]
    public async Task A_start_soon_after_a_late_one_the_Yard()
    {
        ClosedBefore(TimeSpan.FromMinutes(11));

        await StartAsync();

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        Project.ChatId.ShouldBeNull();
    }

    [Fact]
    public async Task A_place_that_is_gone_or_cannot_be_read_is_the_Yard()
    {
        _h.Settings.GetAsync<LastVisit>(SettingKeys.ProjectLast, Arg.Any<CancellationToken>()).Returns(new LastVisit(_h.Time.GetUtcNow(), Guid.NewGuid(), "a"));
        await StartAsync();
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);

        var other = new ShellTestHarness();
        other.Settings.GetAsync<LastVisit>(SettingKeys.ProjectLast, Arg.Any<CancellationToken>()).Returns<LastVisit?>(_ => throw new InvalidOperationException("no table"));
        await other.Shell.InitializeAsync(CancellationToken.None);
        other.Shell.Mode.ShouldBe(ShellMode.Yard);
    }

    [Fact]
    public async Task Where_the_app_is_closed_is_kept()
    {
        await StartAsync();
        await _h.Shell.LeaveAsync(CancellationToken.None);
        await _h.Settings.Received().SetAsync<LastVisit?>(SettingKeys.ProjectLast, new LastVisit(_h.Time.GetUtcNow(), null, null), Arg.Any<CancellationToken>());

        await _h.Shell.OpenProjectAsync(_h.App.Id, "a");
        await _h.Shell.LeaveAsync(CancellationToken.None);
        await _h.Settings.Received().SetAsync<LastVisit?>(SettingKeys.ProjectLast, new LastVisit(_h.Time.GetUtcNow(), _h.App.Id, "a"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_app_that_never_got_to_start_keeps_what_was_kept()
    {
        await _h.Shell.LeaveAsync(CancellationToken.None);

        await _h.Settings.DidNotReceiveWithAnyArgs().SetAsync<LastVisit?>(default!, default, CancellationToken.None);
    }

    [Fact]
    public async Task What_came_while_closed_is_marked_once()
    {
        var path = Path.Combine(Path.GetTempPath(), "csx-away-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var closed = _h.Time.GetUtcNow() - TimeSpan.FromHours(2); // a late start: the Yard, and the mark all the same
            File.WriteAllLines(path, [Lines.Prompt("before", "u1", at: closed.AddMinutes(-1)), Lines.Prompt("while", "u2", at: closed.AddMinutes(1))]);
            _h.TranscriptOf = _ => path;
            ClosedBefore(TimeSpan.FromHours(2));
            await StartAsync();

            await _h.Shell.OpenProjectAsync(_h.App.Id, "a");
            await Patience.Shared.UntilAsync(() => Project.Chat is { Items: [{ IsFirstWhileClosed: false }, { IsFirstWhileClosed: true }] });

            _h.Shell.BackToYard();
            await _h.Shell.OpenProjectAsync(_h.App.Id, "a");
            await Patience.Shared.UntilAsync(() => Project.Chat is { Items.Count: 2, IsLoading: false });
            Project.Chat!.Items.ShouldAllBe(i => !i.IsFirstWhileClosed);
        }
        finally
        {
            _h.Shell.BackToYard();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task With_VS_Code_set_a_tile_opens_the_Cab_as_before()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.VsCodeWindowAppears();

        _h.Shell.Yard.RequestOpen(_h.App.Id);

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        ((IRavenShell)_h.Shell).OpensHere(_h.App.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task A_tile_opens_the_project_view()
    {
        await StartAsync();

        _h.Shell.Yard.RequestOpen(_shop.Id);

        ShouldShowHere(_shop);
    }

    [Fact]
    public async Task A_chat_that_runs_here_opens_here_also_in_a_project_set_to_VS_Code()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.Hosted.Put(new HostedChat("mine", _h.App.Id, _h.App.RootPath, _h.Time.GetUtcNow(), null));

        await _h.Shell.OpenProjectAsync(_h.App.Id, "mine");

        ShouldShowHere(_h.App);
        Project.ChatId.ShouldBe("mine");
    }

    [Fact]
    public async Task A_chat_that_runs_here_is_opened_here_by_Raven_too()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.Hosted.Put(new HostedChat("mine", _h.App.Id, _h.App.RootPath, _h.Time.GetUtcNow(), null));
        IRavenShell shell = _h.Shell;

        shell.OpensHere(_h.App.Id, "mine").ShouldBeTrue();
        shell.OpensHere(_h.App.Id, "another").ShouldBeFalse();
        (await shell.OpenProjectAsync(_h.App.Id, "mine")).ShouldBeNull();

        ShouldShowHere(_h.App);
        Project.ChatId.ShouldBe("mine");
    }

    [Fact]
    public async Task A_chat_that_runs_here_is_not_asked_for_in_VS_Code()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.VsCodeWindowAppears();
        _h.Hosted.Put(new HostedChat("mine", _h.App.Id, _h.App.RootPath, _h.Time.GetUtcNow(), null));

        await _h.Shell.EnterCabAsync(_h.App.Id, "mine");

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.VsCode.Shown.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_chat_row_opens_the_project_at_that_chat()
    {
        await StartAsync();
        Chat("one");
        Chat("two");

        _h.Shell.Yard.FindTile(_h.App.Id)!.Chats.First(c => c.SessionId == "two").OpenCommand.Execute(null);

        ShouldShowHere(_h.App);
        Project.ChatId.ShouldBe("two");
        Project.SelectedChat.ShouldNotBeNull().SessionId.ShouldBe("two");
    }

    [Fact]
    public async Task A_jump_hotkey_opens_the_project_view()
    {
        await StartAsync();

        await _h.Shell.JumpToAsync(2);

        ShouldShowHere(_shop);
    }

    [Fact]
    public async Task The_toggle_goes_back_to_the_Yard_and_into_the_project_shown_last()
    {
        await StartAsync();
        await _h.Shell.JumpToAsync(2);

        _h.Shell.ToggleMode();
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);

        _h.Shell.ToggleMode();
        ShouldShowHere(_shop);
    }

    [Fact]
    public async Task Ravens_numbers_lead_from_project_to_project()
    {
        await StartAsync();
        _h.Shell.Raven.OpenNumbered(_h.Shell.Raven.Chats.First(c => c.WorkspaceId == _h.App.Id).Number);
        ShouldShowHere(_h.App);

        _h.Shell.Raven.OpenNumbered(_h.Shell.Raven.Chats.First(c => c.WorkspaceId == _shop.Id).Number);
        ShouldShowHere(_shop);

        _h.Shell.Raven.OpenNumbered(0);
        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
    }

    [Fact]
    public async Task A_news_line_opens_the_project_at_its_chat()
    {
        await StartAsync();
        Chat("one");
        Chat("two");

        _h.Shell.Raven.OpenNewsChatCommand.Execute(new ChatNewsLine("one", _h.App.Id, _h.App.Name, "Lamp timer", ChatNewsKind.Finished, null, null, false));

        ShouldShowHere(_h.App);
        Project.ChatId.ShouldBe("one");
    }

    [Fact]
    public async Task Raven_opens_a_project_at_a_chat_and_the_window_comes_forward()
    {
        await StartAsync();
        Chat("one");
        Chat("two");
        var forwarded = 0;
        _h.Shell.ForwardRequested += () => forwarded++;
        IRavenShell shell = _h.Shell;

        shell.OpensHere(_h.App.Id).ShouldBeTrue();
        (await shell.OpenProjectAsync(_h.App.Id, "one")).ShouldBeNull();

        ShouldShowHere(_h.App);
        Project.ChatId.ShouldBe("one");
        forwarded.ShouldBe(1);
        (await shell.OpenProjectAsync(Guid.NewGuid(), null)).ShouldBe("it is not on the Yard any more.");
    }

    [Fact]
    public async Task Without_a_chat_the_one_that_waits_is_shown()
    {
        await StartAsync();
        Chat("one", SessionState.Waiting);
        Chat("two");

        await _h.Shell.JumpToAsync(1);

        Project.ChatId.ShouldBe("one");
    }

    [Fact]
    public async Task The_project_comes_back_at_the_chat_last_shown()
    {
        await StartAsync();
        Chat("one");
        Chat("two", SessionState.Waiting);
        await _h.Shell.OpenProjectAsync(_h.App.Id, "one");
        await _h.Shell.JumpToAsync(2);
        Project.ChatId.ShouldBeNull("Shop has no chat");

        await _h.Shell.JumpToAsync(1);

        Project.ChatId.ShouldBe("one");
    }

    [Fact]
    public async Task Raven_keeps_a_projects_questions_while_its_view_shows()
    {
        await StartAsync();

        await _h.Shell.JumpToAsync(1);

        _h.Shell.KeepsAsks(_h.App.Id).ShouldBeTrue("the view cannot answer them yet");
        _h.Shell.CabShows(_h.App.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task Raven_asks_for_a_chat_that_runs_here_unless_it_is_on_screen()
    {
        await StartAsync();
        Chat("one");
        Chat("two");
        var changes = 0;
        _h.Shell.AskRulesChanged += (_, _) => changes++;

        await _h.Shell.OpenProjectAsync(_h.App.Id, "one");

        _h.Shell.KeepsAsks(_h.App.Id, "one").ShouldBeFalse("its prompt is in front of the user");
        _h.Shell.ShowsChat("one").ShouldBeTrue();
        _h.Shell.KeepsAsks(_h.App.Id, "two").ShouldBeTrue("that one's is not");
        changes.ShouldBeGreaterThan(0);
        changes = 0;

        _h.Shell.SetShellMinimized(true);
        _h.Shell.KeepsAsks(_h.App.Id, "one").ShouldBeTrue();
        changes.ShouldBeGreaterThan(0);
    }

    [Fact]
    public async Task Raven_asks_for_a_chat_that_runs_here_while_its_VS_Code_shows()
    {
        await StartAsync(ProjectPlace.VsCode);

        await _h.Shell.JumpToAsync(1);

        _h.Shell.KeepsAsks(_h.App.Id).ShouldBeFalse();
        _h.Shell.KeepsAsks(_h.App.Id, "one").ShouldBeTrue("VS Code does not have it");
    }

    [Fact]
    public async Task With_Ravens_panel_opened_what_waits_is_offered_to_her()
    {
        await StartAsync();
        _h.Shell.Raven.IsOpen = false;
        var changes = 0;
        _h.Shell.AskRulesChanged += (_, _) => changes++;

        _h.Shell.Raven.IsOpen = true;

        changes.ShouldBe(1);
    }

    [Fact]
    public async Task Answer_in_the_chat_opens_it()
    {
        await StartAsync();
        Chat("one");

        _h.Shell.Raven.AnswerInVsCodeCommand.Execute(new ChatAskCard(new ChatAsk("ask-1",
            new HookEvent { SessionId = "one", EventName = "PermissionRequest", At = _h.Time.GetUtcNow() }, [], new ChatPermission("Bash", "run a command", "ls", null)) { RunsHere = true })
            { WorkspaceId = _h.App.Id });

        _h.Shell.Mode.ShouldBe(ShellMode.Project);
        Project.ChatId.ShouldBe("one");
    }

    [Fact]
    public async Task Only_the_chat_on_screen_counts_as_seen()
    {
        await StartAsync();
        Chat("one");
        Chat("two");
        var app = _h.Shell.Yard.FindTile(_h.App.Id)!;
        await _h.Shell.OpenProjectAsync(_h.App.Id, "one");

        Chat("one", SessionState.Idle);
        app.IsFinished.ShouldBeFalse("the user looks at it");

        Chat("two", SessionState.Idle);
        app.IsFinished.ShouldBeTrue("another one is on screen");

        Project.SelectedChat = app.Chats.First(c => c.SessionId == "two");
        app.IsFinished.ShouldBeFalse("now it is looked at");
    }

    [Fact]
    public async Task Minimised_or_on_the_Yard_no_chat_is_seen()
    {
        await StartAsync();
        Chat("one");
        var app = _h.Shell.Yard.FindTile(_h.App.Id)!;
        await _h.Shell.OpenProjectAsync(_h.App.Id, "one");

        _h.Shell.SetShellMinimized(true);
        Chat("one", SessionState.Idle);
        app.IsFinished.ShouldBeTrue();
        _h.Shell.SetShellMinimized(false);
        app.IsFinished.ShouldBeFalse("shown again");

        _h.Shell.BackToYard();
        Chat("one");
        Chat("one", SessionState.Idle);
        app.IsFinished.ShouldBeTrue();
    }

    [Fact]
    public async Task A_project_removed_while_shown_goes_back_to_the_Yard()
    {
        await StartAsync();
        await _h.Shell.JumpToAsync(1);

        _h.Bus.Publish(new WorkspaceUnregistered(_h.App.Id));

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
        _h.Shell.ActiveWorkspaceId.ShouldBeNull();
        Project.Tile.ShouldBeNull();
        Project.ChatId.ShouldBeNull();
    }

    [Fact]
    public async Task From_the_Cab_a_project_opened_here_hides_VS_Code_whose_late_start_brings_nothing_up()
    {
        await StartAsync(ProjectPlace.VsCode);
        var cab = _h.Shell.EnterCabAsync(_h.App.Id); // its window never appears
        _h.Shell.Settings.YardOpenProjectsIn = ProjectPlace.CodeSwitchX;

        await _h.Shell.JumpToAsync(2);
        await cab;

        _h.Shell.Mode.ShouldBe(ShellMode.Project);
        Project.Tile.ShouldNotBeNull().Id.ShouldBe(_shop.Id);
        _h.Shell.StatusMessage.ShouldBeNull("the open the user moved on from reports nowhere");
    }

    [Fact]
    public async Task On_a_narrow_window_Ravens_list_folds_as_in_the_Cab()
    {
        await StartAsync();
        _h.Shell.Raven.IsOpen = true;
        _h.Shell.SetWidth(1000);

        await _h.Shell.JumpToAsync(1);
        _h.Shell.Raven.IsListFolded.ShouldBeTrue();

        _h.Shell.BackToYard();
        _h.Shell.Raven.IsListFolded.ShouldBeFalse();
    }

    [Fact]
    public async Task Open_in_VS_Code_opens_the_Cab_at_this_chat()
    {
        await StartAsync();
        Chat("one");
        _h.VsCodeWindowAppears();
        await _h.Shell.OpenProjectAsync(_h.App.Id, "one");

        Project.OpenInVsCodeCommand.Execute(null);
        await CodeSwitchX.Tests.Patience.Shared.UntilAsync(() => _h.VsCode.Shown.Count > 0);

        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        _h.Shell.ActiveWorkspaceId.ShouldBe(_h.App.Id);
        _h.VsCode.Shown.ShouldBe([(_h.App.Name, "one")]);
        Project.Chat.ShouldNotBeNull().IsClosed.ShouldBeTrue("nothing is read while it is off the screen");
    }

    [Fact]
    public async Task Back_leads_to_the_Yard()
    {
        await StartAsync();
        await _h.Shell.JumpToAsync(1);

        Project.BackCommand.Execute(null);

        _h.Shell.Mode.ShouldBe(ShellMode.Yard);
    }

    [Fact]
    public async Task Answer_opens_Ravens_panel_on_this_window()
    {
        await StartAsync();
        Chat("one", SessionState.Waiting);
        await _h.Shell.OpenProjectAsync(_h.App.Id, "one");
        _h.Shell.Settings.RavenVoiceSetupShown = true; // offered once, as the panel opens for the first time
        _h.Shell.Raven.IsOpen = false;
        _h.Shell.Raven.Shows(_h.Shell.Raven.YardChat.WorkspaceId);

        Project.AnswerCommand.Execute(null);

        _h.Shell.Raven.IsOpen.ShouldBeTrue();
        _h.Shell.Mode.ShouldBe(ShellMode.Project);
    }

    /// <summary>#517: what Raven is told is on screen.</summary>
    [Fact]
    public async Task On_the_Yard_or_minimised_no_chat_is_on_screen()
    {
        await StartAsync();
        Chat("one");
        await _h.Shell.OpenProjectAsync(_h.App.Id, "one");
        _h.Shell.Yard.IsOnScreen(_h.App.Id, "one").ShouldBeTrue();
        _h.Shell.Yard.IsOnScreen(_shop.Id, "one").ShouldBeFalse();

        _h.Shell.SetShellMinimized(true);
        _h.Shell.Yard.IsOnScreen(_h.App.Id, "one").ShouldBeFalse();
        _h.Shell.SetShellMinimized(false);
        _h.Shell.Yard.IsOnScreen(_h.App.Id, "one").ShouldBeTrue();

        _h.Shell.BackToYard();
        _h.Shell.Yard.IsOnScreen(_h.App.Id, "one").ShouldBeFalse();
    }

    /// <summary>#517: no other view can show a place in a chat, so the project view does, whatever projects open in.</summary>
    [Fact]
    public async Task A_place_pointed_at_is_shown_here_even_with_VS_Code_set()
    {
        await StartAsync(ProjectPlace.VsCode);
        Chat("one", of: _shop);
        var forwarded = 0;
        _h.Shell.ForwardRequested += () => forwarded++;
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, [Lines.Prompt("Fix the lamp"), Lines.Bash("t1", "dotnet test")]);
            _h.TranscriptOf = _ => path;
            IRavenShell shell = _h.Shell;

            (await Patience.Shared.WithinAsync(shell.PointAtAsync(_shop.Id, "one", "t1", open: false, ct: TestContext.Current.CancellationToken))).ShouldBe("that chat is not on screen.");
            _h.Shell.Mode.ShouldBe(ShellMode.Yard);
            await Should.ThrowAsync<OperationCanceledException>(() => shell.PointAtAsync(_shop.Id, "one", "t1", ct: new CancellationToken(canceled: true)));
            _h.Shell.Mode.ShouldBe(ShellMode.Yard, "nobody waits for it any more: the user is not taken there");

            (await Patience.Shared.WithinAsync(shell.PointAtAsync(_shop.Id, "one", "t1", ct: TestContext.Current.CancellationToken))).ShouldBeNull();
            ShouldShowHere(_shop);
            (await Patience.Shared.WithinAsync(shell.PointAtAsync(_shop.Id, "one", "t1", open: false, ct: TestContext.Current.CancellationToken))).ShouldBeNull();
            forwarded.ShouldBe(1);
            Project.Chat!.Items.Single(i => i.IsPointedAt).Id.ShouldBe("t1");

            (await Patience.Shared.WithinAsync(shell.PointAtAsync(_shop.Id, "one", "gone", ct: TestContext.Current.CancellationToken))).ShouldBe("that place is not in the conversation any more.");
            (await Patience.Shared.WithinAsync(shell.PointAtAsync(Guid.NewGuid(), "one", "t1", ct: TestContext.Current.CancellationToken))).ShouldBe("it is not on the Yard any more.");
        }
        finally
        {
            Project.Clear();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Pointing_that_is_given_up_ends_while_the_conversation_is_still_read()
    {
        await StartAsync(ProjectPlace.VsCode);
        Chat("one", of: _shop);
        using var read = new ManualResetEventSlim();
        _h.TranscriptOf = _ =>
        {
            read.Wait(Patience.Gate, CancellationToken.None);
            return null;
        };
        using var given = new CancellationTokenSource();
        try
        {
            var pointing = ((IRavenShell)_h.Shell).PointAtAsync(_shop.Id, "one", "t1", ct: given.Token);

            await given.CancelAsync();

            await Should.ThrowAsync<OperationCanceledException>(() => Patience.Shared.WithinAsync(pointing));
        }
        finally
        {
            read.Set();
            Project.Clear();
        }
    }

    private YardMenu Menu(Workspace workspace)
    {
        var tile = _h.Shell.Yard.FindTile(workspace.Id)!;
        return new(tile.AsInSettingsHeader, tile.OpensAsInSettings, tile.OpensInVsCode, tile.OpensInCodeSwitchX);
    }

    private sealed record YardMenu(string Header, bool AsInSettings, bool VsCode, bool CodeSwitchX);

    /// <summary>#520: one project is moved over on its tile's menu, and every other goes on opening in VS Code.</summary>
    [Fact]
    public async Task One_project_moved_over_opens_here_and_the_others_in_VS_Code()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.VsCodeWindowAppears();
        Menu(_shop).ShouldBe(new("As in Settings (VS Code)", true, false, false));
        List<string?> told = [];
        _h.Shell.Yard.FindTile(_shop.Id)!.PropertyChanged += (_, e) => told.Add(e.PropertyName);

        _h.Shell.Yard.FindTile(_shop.Id)!.OpenInCommand.Execute(ProjectPlace.CodeSwitchX);

        Menu(_shop).ShouldBe(new("As in Settings (VS Code)", false, false, true));
        told.ShouldContain(nameof(WorkspaceTileViewModel.OpensInCodeSwitchX));
        Menu(_h.App).AsInSettings.ShouldBeTrue();
        _h.Shell.Yard.RequestOpen(_shop.Id);
        ShouldShowHere(_shop);

        await _h.Shell.JumpToAsync(1);
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);
        await _h.Shell.JumpToAsync(2);
        _h.Shell.Mode.ShouldBe(ShellMode.Project);
        ((IRavenShell)_h.Shell).OpensHere(_shop.Id).ShouldBeTrue();
        ((IRavenShell)_h.Shell).OpensHere(_h.App.Id).ShouldBeFalse();
    }

    /// <summary>#520: the setting moves the projects without a place of their own, and only those.</summary>
    [Fact]
    public async Task A_project_s_own_place_holds_when_the_setting_changes_until_it_is_taken_back()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.VsCodeWindowAppears();
        _h.Shell.Yard.FindTile(_shop.Id)!.OpenInCommand.Execute(ProjectPlace.VsCode);

        _h.Shell.Settings.YardOpenProjectsIn = ProjectPlace.CodeSwitchX;

        Menu(_shop).ShouldBe(new("As in Settings (CodeSwitchX)", false, true, false));
        await _h.Shell.JumpToAsync(1);
        _h.Shell.Mode.ShouldBe(ShellMode.Project);
        await _h.Shell.JumpToAsync(2);
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);

        _h.Shell.Yard.FindTile(_shop.Id)!.OpenInCommand.Execute(null);

        Menu(_shop).ShouldBe(new("As in Settings (CodeSwitchX)", true, false, false));
        _h.Shell.Settings.YardProjectPlaces.ShouldBeEmpty();
        await _h.Shell.JumpToAsync(2);
        _h.Shell.Mode.ShouldBe(ShellMode.Project);
    }

    /// <summary>#520: a place saved before the restart holds from the first click on, and goes with its workspace.</summary>
    [Fact]
    public async Task A_place_of_its_own_comes_back_after_a_restart_and_goes_with_its_workspace()
    {
        _h.Settings.GetAsync<Dictionary<Guid, string>>(SettingKeys.YardProjectPlaces, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<Dictionary<Guid, string>?>(new() { [_shop.Id] = "CodeSwitchX", [_h.App.Id] = "Emacs" }));
        await StartAsync(ProjectPlace.VsCode);

        Menu(_shop).CodeSwitchX.ShouldBeTrue();
        Menu(_h.App).AsInSettings.ShouldBeTrue("a place nobody knows is none");
        await _h.Shell.JumpToAsync(2);
        ShouldShowHere(_shop);

        _h.Bus.Publish(new WorkspaceUnregistered(_shop.Id));

        _h.Shell.Settings.YardProjectPlaces.ShouldBeEmpty();
    }

    /// <summary>#520: the Cab's strip leads to a project where that project opens.</summary>
    [Fact]
    public async Task A_pip_of_the_Cab_opens_a_moved_project_here()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.VsCodeWindowAppears();
        _h.Shell.Settings.SetPlaceOf(_shop.Id, ProjectPlace.CodeSwitchX);
        await _h.Shell.JumpToAsync(1);

        _h.Shell.Cab.SelectPipCommand.Execute(_h.Shell.Yard.FindTile(_shop.Id));

        _h.Shell.Mode.ShouldBe(ShellMode.Project);
        Project.Tile.ShouldNotBeNull().Id.ShouldBe(_shop.Id);
    }

    /// <summary>#520: Raven moves one over, says so, and says nothing of one that is gone.</summary>
    [Fact]
    public async Task Raven_moves_a_project_over_and_back()
    {
        await StartAsync(ProjectPlace.VsCode);
        IRavenShell shell = _h.Shell;

        shell.SetPlace(_shop.Id, ProjectPlace.CodeSwitchX).ShouldBe("Shop opens in CodeSwitchX from now on.");
        shell.OpensHere(_shop.Id).ShouldBeTrue();
        shell.SetPlace(_shop.Id, null).ShouldBe("Shop opens as Settings say again: in VS Code.");
        shell.OpensHere(_shop.Id).ShouldBeFalse();
        shell.SetPlace(Guid.NewGuid(), ProjectPlace.CodeSwitchX).ShouldBeNull();
        _h.Shell.Mode.ShouldBe(ShellMode.Yard, "it opens nothing");
    }

    /// <summary>#520: Raven opens each project where it opens, and in VS Code when asked for once, which changes no place.</summary>
    [Fact]
    public async Task Raven_opens_each_project_in_its_own_place_or_once_in_VS_Code()
    {
        await StartAsync(ProjectPlace.VsCode);
        _h.VsCodeWindowAppears();
        IRavenShell shell = _h.Shell;
        shell.SetPlace(_shop.Id, ProjectPlace.CodeSwitchX);

        await shell.OpenProjectAsync(_shop.Id, null);
        ShouldShowHere(_shop);
        await shell.OpenProjectAsync(_h.App.Id, null);
        _h.Shell.Mode.ShouldBe(ShellMode.Cab);

        await shell.OpenProjectAsync(_shop.Id, null, inVsCode: true);

        (_h.Shell.Mode, _h.Shell.ActiveWorkspaceId).ShouldBe((ShellMode.Cab, _shop.Id));
        shell.OpensHere(_shop.Id).ShouldBeTrue();
    }
}
