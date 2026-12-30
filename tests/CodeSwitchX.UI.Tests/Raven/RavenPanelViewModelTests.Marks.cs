using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Yard;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// Marks in the project list (#122, #534): a project with a card that waits has an outline, which blinks for one that came while the panel was folded, and one whose chat failed is
/// marked until it is opened or the failure was heard.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    [WpfFact]
    public async Task A_card_that_came_while_folded_blinks_until_the_panel_opens_and_waits_until_answered()
    {
        var (vm, asks) = await ChatsVmAsync();
        vm.IsOpen = false;

        var held = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);

        var three = ChatNumbered(vm, 3);
        (three.IsWaiting, three.IsWaitingUnseen).ShouldBe((true, true));

        vm.IsOpen = true;
        (three.IsWaiting, three.IsWaitingUnseen).ShouldBe((true, false), "seen: the outline stays until the card is answered");

        vm.IsOpen = false;
        await SettleAsync();
        three.IsWaitingUnseen.ShouldBeFalse("seen once is seen: folding does not start the blinking again");

        vm.AllowCommand.Execute(vm.Log.Single(e => e.Ask is not null).Ask);
        await WithinAsync(held);
        three.IsWaiting.ShouldBeFalse("answered: the outline goes");
    }

    [WpfFact]
    public async Task A_card_that_comes_with_the_panel_open_waits_without_blinking_wherever_the_user_is()
    {
        var (vm, asks) = await ChatsVmAsync();
        vm.Shows(CodeSwitchX);

        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);

        await SettleAsync();
        (ChatNumbered(vm, 3).IsWaiting, ChatNumbered(vm, 3).IsWaitingUnseen).ShouldBe((true, false));
    }

    [WpfFact]
    public async Task A_card_answered_in_vs_code_before_the_user_opens_the_chat_leaves_no_mark()
    {
        var (vm, asks) = await ChatsVmAsync();
        vm.IsOpen = false;
        using var ask = new CancellationTokenSource();
        _ = asks.HoldAsync(PermittingIn("a", "p1"), ask.Token);
        var three = ChatNumbered(vm, 3);
        three.IsWaitingUnseen.ShouldBeTrue();

        await ask.CancelAsync(); // VS Code took the answer: the hook lets go

        await Until(() => !three.IsWaiting);
        three.IsWaitingUnseen.ShouldBeFalse("nothing waits any more, so nothing blinks");
    }

    // Review of #175: with the strip's amber total gone, a card whose log entry rolled out had no mark anywhere.
    [WpfFact]
    public async Task A_card_still_waiting_keeps_its_ring_after_the_log_drops_its_entry()
    {
        var (vm, asks) = await ChatsVmAsync();
        vm.Shows(ChatNumbered(vm, 1).WorkspaceId);
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);

        for (var i = 0; i < RavenPanelViewModel.MaximumLogEntries; i++)
        {
            vm.Note("A note.");
        }

        vm.Log.ShouldNotContain(e => e.Chat == ChatNumbered(vm, 3));
        await SettleAsync();
        ChatNumbered(vm, 3).IsWaiting.ShouldBeTrue("the card still waits for its answer");
    }

    /// <summary>A removed window's waiting card goes to VS Code (#135): no mark moves to chat 0.</summary>
    [WpfFact]
    public async Task A_waiting_card_of_a_removed_window_leaves_no_mark_in_chat_zero()
    {
        var (vm, asks) = await ChatsVmAsync();
        vm.Shows(ChatNumbered(vm, 1).WorkspaceId);
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);

        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX")]);

        await SettleAsync();
        vm.WaitingCards.ShouldBeEmpty();
        (vm.YardChat.IsWaiting, vm.YardChat.IsWaitingUnseen).ShouldBe((false, false));
    }

    [WpfFact]
    public async Task A_failed_chat_marks_its_project_until_it_is_opened()
    {
        _teller.Answer = _ => [new BrainText("It failed.")];
        var (vm, _) = await NewsVmAsync();
        vm.IsMuted = true; // only written, so not heard
        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX"), (ContentAutomatorX, 3, "ContentAutomatorX")]);

        Changes("a", SessionState.Working, SessionState.Errored);
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));

        var three = ChatNumbered(vm, 3);
        three.HasFailed.ShouldBeTrue();
        await SettleAsync();
        ChatNumbered(vm, 1).HasFailed.ShouldBeFalse();

        vm.Shows(three.WorkspaceId);
        three.HasFailed.ShouldBeFalse();
    }

    [WpfFact]
    public async Task A_failure_said_aloud_leaves_no_red_mark()
    {
        var (vm, _) = await TrafficVmAsync();
        _teller.Answer = _ => [new BrainText("Task a failed.")];
        vm.IsOpen = false;

        Changes("a", SessionState.Working, SessionState.Errored);
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Raven));
        await WithinAsync(_voice.WhenQuietAsync());
        await WithinAsync(vm.PendingHeardCheck);

        ChatNumbered(vm, 2).HasFailed.ShouldBeFalse();
    }

    [WpfFact]
    public void The_marks_are_said_in_words_for_the_tooltip_and_screen_readers()
    {
        var chat = RavenChat.Of(Guid.NewGuid(), 3, "ContentAutomatorX");

        chat.Tip.ShouldBe("3 ContentAutomatorX");
        chat.IsWaiting = true;
        chat.IsWaitingUnseen = true;
        chat.HasFailed = true;
        chat.IsMuted = true;
        chat.Status.ShouldBe("waits for you, not seen yet, failed, muted");
        chat.IsWaitingUnseen = false;
        chat.Tip.ShouldBe("3 ContentAutomatorX: waits for you, failed, muted");
    }

    [WpfFact]
    public void A_chat_works_while_its_tile_says_a_Claude_chat_does()
    {
        // #182: the tile sums its rows up; the chat follows the tile it has, and lets go of one it had.
        var yard = ShellTestHarness.CreateYardWithoutInit();
        var tile = new WorkspaceTileViewModel(new Workspace { Name = "A", RootPath = @"c:\a" }, yard);
        var chat = RavenChat.Of(Guid.NewGuid(), 3, "A");
        chat.Tile = tile;
        chat.IsWorking.ShouldBeFalse();

        tile.IsWorking = true;
        chat.IsWorking.ShouldBeTrue();
        chat.Status.ShouldBe("working");
        tile.IsWorking = false;
        chat.IsWorking.ShouldBeFalse();

        var other = new WorkspaceTileViewModel(new Workspace { Name = "B", RootPath = @"c:\b" }, yard) { IsWorking = true };
        chat.Tile = other;
        chat.IsWorking.ShouldBeTrue("the tile it has now");
        tile.IsWorking = true;
        other.IsWorking = false;
        chat.IsWorking.ShouldBeFalse("the tile it had says nothing to it");
        chat.Tile = null;
        other.IsWorking = true;
        chat.IsWorking.ShouldBeFalse("no tile, no work of a chat's");
    }

    [WpfFact]
    public async Task The_yards_number_works_while_Raven_answers_whatever_is_on_screen()
    {
        var (vm, _) = await ChatsVmAsync();
        _brain.Gate = new TaskCompletionSource();
        vm.Shows(ContentAutomatorX);

        Type(vm, "Is the retry test green?");

        vm.YardChat.Status.ShouldBe("working");
        await SettleAsync();
        vm.Chats.Where(c => c.IsWorking).ShouldBe([vm.YardChat], "Raven answers for all of them");
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        vm.YardChat.IsWorking.ShouldBeFalse();
    }

    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_question_that_fails_or_is_interrupted_leaves_Raven_at_rest(bool fails)
    {
        var (vm, _) = await ChatsVmAsync();
        _brain.FailsBeforeSent = fails;
        _brain.Gate = new TaskCompletionSource();

        Type(vm, "Is the retry test green?");
        if (!fails)
        {
            Type(vm, "What's the branch here?"); // takes the floor
        }

        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        vm.YardChat.IsWorking.ShouldBeFalse();
    }
}
