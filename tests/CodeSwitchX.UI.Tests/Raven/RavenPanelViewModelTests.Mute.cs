using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Raven;
using Shouldly;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// A muted chat (#153): its news, the sound it makes while the user is elsewhere and its catch-up are only written; its
/// cards are still read out (a chat waits on them), and Raven still answers aloud in it. Remembered by the window.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    [WpfFact]
    public async Task A_muted_chat_s_own_news_is_only_written()
    {
        var (vm, _) = await TrafficVmAsync();
        vm.MuteChat(1, true).ShouldNotBeNull();

        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's, where the user is
        await GraceAsync(vm);

        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.News && e.Chat.Number == 1);
        _teller.Asked.ShouldBeEmpty();
        _speech.Spoken.ShouldBeEmpty();
        _teller.WarmUps.ShouldBe(0, "nothing of it is told aloud");
    }

    [WpfFact]
    public async Task Another_muted_chat_s_news_makes_no_sound_but_an_unmuted_one_s_does()
    {
        var (vm, _) = await TrafficVmAsync();
        vm.MuteChat(2, true);

        Changes("a", SessionState.Working, SessionState.Idle); // chat 2's
        await GraceAsync(vm);
        _sounds.Plays.ShouldBe(0);
        ChatNumbered(vm, 2).Unread.ShouldBeGreaterThan(0, "it is still marked in the list");

        _time.Advance(TimeSpan.FromSeconds(10));
        Changes("c", SessionState.Working, SessionState.Idle); // chat 3's
        await GraceAsync(vm);
        await SoundGraceAsync(vm);
        _sounds.Plays.ShouldBe(1);
    }

    /// <summary>Review round 1 of #306: a chat muted while its sound waits makes it no more: muted is "no sound".</summary>
    [WpfFact]
    public async Task A_chat_muted_while_its_sound_waits_makes_none()
    {
        var (vm, _) = await TrafficVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle); // chat 2's

        vm.MuteChat(2, true);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);

        await SettleAsync();
        _sounds.Plays.ShouldBe(0);
    }

    [WpfFact]
    public async Task A_muted_chat_s_cards_are_still_read_out_but_make_no_sound()
    {
        var (vm, asks) = await TrafficVmAsync();
        vm.MuteChat(1, true);
        vm.MuteChat(2, true);

        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None); // chat 1's, where the user is
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());
        _speech.Spoken.ShouldHaveSingleItem().ShouldContain("npm test");
        _sounds.Plays.ShouldBe(0, "a muted chat puts nothing in the queue, nor before its line (#306)");

        _time.Advance(TimeSpan.FromSeconds(10));
        _ = asks.HoldAsync(PermittingIn("a", "p2"), CancellationToken.None); // chat 2's: the chat waits on it
        await Until(() => vm.OpenQuestions == 2);
        await SoundGraceAsync(vm);
        await SettleAsync();
        _sounds.Plays.ShouldBe(0);
    }

    [WpfFact]
    public async Task Raven_still_answers_aloud_in_a_muted_chat()
    {
        _brain.Answer = _ => [new BrainText("Okay.")];
        var (vm, _) = await TrafficVmAsync();
        vm.MuteChat(1, true);

        Type(vm, "how far is it");
        await WithinAsync(vm.PendingAnswers);
        await WithinAsync(_voice.WhenQuietAsync());

        string.Join(" ", _speech.Spoken).ShouldContain("Okay.");
    }

    [WpfFact]
    public async Task A_muted_chat_is_not_caught_up()
    {
        var vm = await AwayFromChatTwoAsync();
        vm.MuteChat(2, true);

        vm.SelectedChat = ChatNumbered(vm, 2);
        await GraceAsync(vm);

        await SettleVoiceAsync();
        _teller.Asked.ShouldBeEmpty();
        _speech.Spoken.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task Muting_the_chat_while_its_catch_up_waits_stops_it()
    {
        var vm = await AwayFromChatTwoAsync();
        vm.SelectedChat = ChatNumbered(vm, 2);

        ChatNumbered(vm, 2).ToggleMuteCommand.Execute(null);
        await GraceAsync(vm);

        await SettleAsync();
        _teller.Asked.ShouldBeEmpty();
    }

    /// <summary>Muted while its news is being told, the chat stops telling it: muted means quiet now.</summary>
    [WpfFact]
    public async Task Muting_the_chat_while_its_news_is_told_stops_it()
    {
        var (vm, _) = await TrafficVmAsync();
        _teller.Gate = new TaskCompletionSource();
        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's, where the user is
        await PassGraceAsync(vm);
        await Until(() => _teller.Asked.Count == 1);

        ChatNumbered(vm, 1).ToggleMuteCommand.Execute(null);
        _teller.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await WithinAsync(_voice.WhenQuietAsync());

        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
    }

    /// <summary>Muted while its news, worded already, is still being heard: the words stop too.</summary>
    [WpfFact]
    public async Task Muting_the_chat_while_its_news_is_heard_hushes_it()
    {
        var (vm, _) = await TrafficVmAsync();
        _speech.Gate = new TaskCompletionSource(); // the audio waits: the news is worded, and being heard
        Changes("b", SessionState.Working, SessionState.Idle);
        await PassGraceAsync(vm);
        await Until(() => _speech.Spoken.Count > 0);

        ChatNumbered(vm, 1).ToggleMuteCommand.Execute(null);

        await WithinAsync(_voice.WhenQuietAsync());
    }

    /// <summary>It is the chat the news is told in that is quieted, wherever the user is now; muting another one leaves it.</summary>
    [WpfFact]
    public async Task Muting_stops_the_news_of_the_chat_it_is_told_in_not_of_the_one_the_user_is_in()
    {
        var (vm, _) = await TrafficVmAsync();
        _speech.Gate = new TaskCompletionSource();
        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's
        await PassGraceAsync(vm);
        await Until(() => _speech.Spoken.Count > 0);
        vm.SelectedChat = ChatNumbered(vm, 2);

        ChatNumbered(vm, 2).ToggleMuteCommand.Execute(null);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        _voice.WhenQuietAsync().IsCompleted.ShouldBeFalse("chat 1's news goes on");

        ChatNumbered(vm, 1).ToggleMuteCommand.Execute(null);
        await WithinAsync(_voice.WhenQuietAsync());
    }

    /// <summary>A removed window's mute is not kept: the stored list holds windows that are there.</summary>
    [WpfFact]
    public async Task A_removed_window_s_mute_is_forgotten()
    {
        var (vm, _) = await TrafficVmAsync();
        vm.MuteChat(2, true);
        var told = 0;
        vm.MutedWindowsChanged += (_, _) => told++;

        vm.SetWorkspaces([.. vm.Chats.Where(c => c.WorkspaceId is not null && c.Number != 2).Select(c => (c.WorkspaceId!.Value, c.Number, c.Name))]);

        vm.MutedWindows.ShouldBeEmpty();
        told.ShouldBe(1);
    }

    [WpfFact]
    public async Task Unmuted_its_news_is_spoken_again()
    {
        var (vm, _) = await TrafficVmAsync();
        vm.MuteChat(1, true);
        vm.MuteChat(1, false).ShouldNotBeNull().IsMuted.ShouldBeFalse();

        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());

        _teller.Asked.ShouldHaveSingleItem();
        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Raven && e.Text.StartsWith("Chat CodeSwitchX finished:"));
    }

    [WpfFact]
    public async Task Chat_zero_and_activity_have_no_mute_of_their_own()
    {
        var (vm, _) = await TrafficVmAsync();

        vm.MuteChat(0, true).ShouldBeNull();
        vm.MuteChat(9, true).ShouldBeNull();
        (vm.YardChat.CanMute, vm.ActivityChat.CanMute).ShouldBe((false, false));
        vm.YardChat.ToggleMuteCommand.CanExecute(null).ShouldBeFalse();
        ChatNumbered(vm, 1).CanMute.ShouldBeTrue();
    }

    [WpfFact]
    public async Task The_windows_muted_before_are_muted_when_listed_and_only_a_change_is_told()
    {
        var (vm, _) = await TrafficVmAsync();
        var told = 0;
        vm.MutedWindowsChanged += (_, _) => told++;
        var later = Guid.NewGuid();

        vm.SetMutedWindows([FakeYardDirectory.WorkspaceOf("DiffusionNexus"), later]);
        ChatNumbered(vm, 3).IsMuted.ShouldBeTrue();
        vm.SetWorkspaces([.. vm.Chats.Where(c => c.WorkspaceId is not null).Select(c => (c.WorkspaceId!.Value, c.Number, c.Name)), (later, 9, "Later")]);
        ChatNumbered(vm, 9).IsMuted.ShouldBeTrue("a window listed after the load gets its mute too");
        await SettleAsync();
        told.ShouldBe(0, "what was stored is not stored again");

        vm.MuteChat(3, false);

        told.ShouldBe(1);
        vm.MutedWindows.ShouldBe([later]);
        ChatNumbered(vm, 3).Status.ShouldNotContain("muted");
        ChatNumbered(vm, 9).Tip.ShouldContain("muted");
    }

    [WpfFact]
    public void What_Raven_says_of_a_mute_names_the_chat_and_what_is_still_read()
    {
        var chat = RavenChat.Of(Guid.NewGuid(), 3, "ContentAutomatorX");
        chat.IsMuted = true;
        RavenPanelViewModel.MuteLine(chat).ShouldBe("Chat 3, ContentAutomatorX, is muted: its news and its catch-up are only written, with no "
            + "sound; its questions are still read out.");
        chat.IsMuted = false;
        RavenPanelViewModel.MuteLine(chat).ShouldBe("Chat 3, ContentAutomatorX, speaks again.");
        RavenPanelViewModel.MuteLine(chat, ravenMuted: true).ShouldBe("Chat 3, ContentAutomatorX, speaks again once Raven itself is unmuted.");
    }

    /// <summary>#493: one button over the list mutes every window's chat, each as its own speaker does, and unmutes them all again.</summary>
    [WpfFact]
    public async Task One_button_mutes_every_window_s_chat_and_unmutes_them_all()
    {
        var (vm, _) = await TrafficVmAsync();
        var told = 0;
        vm.MutedWindowsChanged += (_, _) => told++;
        (vm.CanMuteChats, vm.AllChatsMuted, vm.MuteAllText).ShouldBe((true, false, "Mute all chats"));

        vm.ToggleAllChatsMutedCommand.Execute(null);

        vm.Chats.Where(c => c.CanMute).ShouldAllBe(c => c.IsMuted);
        (vm.YardChat.IsMuted, vm.ActivityChat.IsMuted).ShouldBe((false, false), "chat 0 and Activity have no mute of their own");
        (vm.AllChatsMuted, vm.MuteAllText).ShouldBe((true, "Unmute all chats"));
        vm.MutedWindows.Count.ShouldBe(5);
        told.ShouldBe(5, "each is remembered, as after a click on its own speaker");

        vm.ToggleAllChatsMutedCommand.Execute(null);

        vm.Chats.ShouldAllBe(c => !c.IsMuted);
        (vm.AllChatsMuted, vm.MuteAllText).ShouldBe((false, "Mute all chats"));
        vm.MutedWindows.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task With_some_chats_muted_the_button_mutes_the_rest()
    {
        var (vm, _) = await TrafficVmAsync();
        vm.MuteChat(2, true);
        vm.MuteChat(4, true);
        vm.AllChatsMuted.ShouldBeFalse("three still speak");

        vm.ToggleAllChatsMutedCommand.Execute(null);

        vm.Chats.Where(c => c.CanMute).ShouldAllBe(c => c.IsMuted);
        vm.MutedWindows.Count.ShouldBe(5);
    }

    [WpfFact]
    public async Task The_button_follows_a_chat_s_own_speaker_and_the_list()
    {
        var (vm, _) = await TrafficVmAsync();
        List<string?> changed = [];
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.ToggleAllChatsMutedCommand.Execute(null);
        changed.ShouldContain(nameof(RavenPanelViewModel.AllChatsMuted));
        changed.ShouldContain(nameof(RavenPanelViewModel.MuteAllText));

        ChatNumbered(vm, 3).ToggleMuteCommand.Execute(null);
        vm.AllChatsMuted.ShouldBeFalse("one speaks again: the button offers to mute them all");
        ChatNumbered(vm, 3).ToggleMuteCommand.Execute(null);
        vm.AllChatsMuted.ShouldBeTrue();

        changed.Clear();
        vm.SetWorkspaces([.. vm.Chats.Where(c => c.WorkspaceId is not null).Select(c => (c.WorkspaceId!.Value, c.Number, c.Name)), (Guid.NewGuid(), 9, "Later")]);
        vm.AllChatsMuted.ShouldBeFalse("a window that came later speaks");
        changed.ShouldContain(nameof(RavenPanelViewModel.AllChatsMuted));

        vm.SetWorkspaces([.. vm.Chats.Where(c => c.WorkspaceId is not null && c.Number != 9).Select(c => (c.WorkspaceId!.Value, c.Number, c.Name))]);
        vm.AllChatsMuted.ShouldBeTrue("it left: all that are there are muted");
    }

    /// <summary>What was stored is shown by the button too, and stored again by nothing.</summary>
    [WpfFact]
    public async Task The_button_shows_the_mutes_that_were_stored()
    {
        var (vm, _) = await TrafficVmAsync();
        var told = 0;
        vm.MutedWindowsChanged += (_, _) => told++;

        vm.SetMutedWindows([.. vm.Chats.Where(c => c.WorkspaceId is not null).Select(c => c.WorkspaceId!.Value)]);

        vm.AllChatsMuted.ShouldBeTrue();
        told.ShouldBe(0);
    }

    /// <summary>The strip shows, and its button can be clicked, as soon as the first window is listed: both are told, not only true.</summary>
    [WpfFact]
    public async Task With_no_window_s_chat_there_is_nothing_to_mute_until_one_is_listed()
    {
        var vm = await NewVmAsync();
        List<string?> changed = [];
        var canExecuteChanged = 0;
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.ToggleAllChatsMutedCommand.CanExecuteChanged += (_, _) => canExecuteChanged++;

        (vm.CanMuteChats, vm.AllChatsMuted, vm.MuteAllText).ShouldBe((false, false, "Mute all chats"));
        vm.ToggleAllChatsMutedCommand.CanExecute(null).ShouldBeFalse();

        vm.SetWorkspaces([(Guid.NewGuid(), 1, "Harbor")]);

        vm.ToggleAllChatsMutedCommand.CanExecute(null).ShouldBeTrue();
        changed.ShouldContain(nameof(RavenPanelViewModel.CanMuteChats), "the view shows the strip on this");
        canExecuteChanged.ShouldBeGreaterThan(0, "the button is enabled on this");
    }

    /// <summary>Muting them all is muting each: the news being told of the chat the user is in stops, as after its own speaker's click.</summary>
    [WpfFact]
    public async Task Muting_all_chats_while_news_is_told_stops_it()
    {
        var (vm, _) = await TrafficVmAsync();
        _teller.Gate = new TaskCompletionSource();
        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's, where the user is
        await PassGraceAsync(vm);
        await Until(() => _teller.Asked.Count == 1);

        vm.ToggleAllChatsMutedCommand.Execute(null);
        _teller.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await WithinAsync(_voice.WhenQuietAsync());

        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
    }

    /// <summary>News that comes while all are muted is only written; unmuted with the rest, the chat is told aloud again.</summary>
    [WpfFact]
    public async Task With_all_chats_muted_news_is_only_written_and_spoken_again_once_they_are_unmuted()
    {
        var (vm, _) = await TrafficVmAsync();

        vm.ToggleAllChatsMutedCommand.Execute(null);
        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's, where the user is
        await GraceAsync(vm);

        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.News && e.Chat.Number == 1);
        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();

        vm.ToggleAllChatsMutedCommand.Execute(null);
        _time.Advance(TimeSpan.FromSeconds(10));
        Changes("b", SessionState.Idle, SessionState.Working);
        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());

        await SettleVoiceAsync();
        _speech.Spoken.ShouldNotBeEmpty("unmuted with the rest, it is told aloud again");
    }
}
