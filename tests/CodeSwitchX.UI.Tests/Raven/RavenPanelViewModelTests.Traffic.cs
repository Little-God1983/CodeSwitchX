using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.Voice.Audio;
using LittleGod.Speech;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// The traffic watcher (#125): the chat the user is in speaks, other chats are never spoken. Every chat's sound plays
/// through one queue once the floor is free (#306); the chat the user is in plays its sound right before its line.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private readonly FakeSounds _sounds = new();
    private readonly SoundPicks _picks = new();

    /// <summary>Lets the queue's grace pass once the panel is idle, so a sound waiting for the floor plays (#306).</summary>
    private async Task SoundGraceAsync(RavenPanelViewModel vm)
    {
        await Until(() => vm.State is RavenState.Idle or RavenState.Attending);
        _time.Advance(TrafficWatcher.NewsGrace);
        await WithinAsync(vm.PendingAnswers);
    }

    /// <summary>Lets the gap pass to the next sound of the run.</summary>
    private void Gap() => _time.Advance(SoundQueue.Gap);

    /// <summary>Five windows, each with a chat; the user is in chat 1, CodeSwitchX's, where "b" runs.</summary>
    private async Task<(RavenPanelViewModel Vm, ChatAsks Asks)> TrafficVmAsync(IChatBrains? brains = null, IUiDispatcher? dispatcher = null)
    {
        string[] workspaces = ["CodeSwitchX", "ContentAutomatorX", "DiffusionNexus", "RawCutX", "VideoX"];
        string[] ids = ["b", "a", "c", "d", "e"];
        for (var i = 0; i < ids.Length; i++)
        {
            _yard.Show(ids[i], workspaces[i], $"Task {ids[i]}");
        }

        var news = new ChatNews(_bus, _yard, _time, _ => new LastTurn(null, "Done.", null));
        var asks = new ChatAsks(_bus, _time) { Takes = _ => true };
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, dispatcher ?? new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, news, _teller, asks: asks, yard: _yard, brains: brains, sounds: _sounds, picks: _picks,
            cues: new ChatSoundCues(_bus, news, _time));
        await WithinAsync(vm.RefreshMicrophonesAsync());
        _time.Advance(TimeSpan.FromSeconds(1)); // the chats' changes come after the app started
        vm.SetWorkspaces([.. workspaces.Select((w, i) => (FakeYardDirectory.WorkspaceOf(w), i + 1, w))]);
        vm.SelectedChat = ChatNumbered(vm, 1);
        _teller.Answer = q => [new BrainText($"Told: {q}")];
        return (vm, asks);
    }

    [WpfFact]
    public async Task Five_chats_returning_at_once_speak_only_the_chat_the_user_is_in()
    {
        var (vm, _) = await TrafficVmAsync();

        foreach (var id in new[] { "a", "b", "c", "d", "e" })
        {
            Changes(id, SessionState.Working, SessionState.Idle);
        }

        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Raven));
        await WithinAsync(_voice.WhenQuietAsync());

        var digest = _teller.Asked.ShouldHaveSingleItem();
        digest.ShouldContain("exactly 1 line", customMessage: "chat 1's news only");
        string.Join(" ", _speech.Spoken).ShouldStartWith("Chat CodeSwitchX finished:");
        string.Join(" ", _speech.Spoken).ShouldNotContain("ContentAutomatorX");
        _sounds.Ids.ShouldBe(["marimba-rise"], "chat 1's sound opened its line; the others' sounds wait for the floor after it");
        vm.Chats.Where(c => c.Number is >= 2 and <= 5).ShouldAllBe(c => c.Unread > 0);
        vm.Log.Single(e => e.Kind == RavenLogKind.Raven).Chat.Number.ShouldBe(1);
    }

    /// <summary>#139: another window's news is never spoken, so it starts no teller; the chat the user is in has it warm.</summary>
    [WpfFact]
    public async Task Only_news_of_the_chat_the_user_is_in_warms_the_teller()
    {
        await TrafficVmAsync();

        Changes("a", SessionState.Working, SessionState.Idle); // chat 2's: the dispatcher runs the arrival at once
        await SettleAsync();
        _teller.WarmUps.ShouldBe(0);

        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's, where the user is
        _teller.WarmUps.ShouldBe(1);
    }

    /// <summary>Switched away before the chat's news is told, the teller warmed for it rests: nothing waits for it there.</summary>
    [WpfFact]
    public async Task Switching_away_before_the_news_is_told_rests_the_teller()
    {
        var (vm, _) = await TrafficVmAsync();
        vm.PressMic(TalkInput.MicButton); // the floor is busy: the news waits
        Changes("b", SessionState.Working, SessionState.Idle);
        _teller.WarmUps.ShouldBe(1);

        vm.SelectedChat = ChatNumbered(vm, 3);

        _teller.Rests.ShouldBe(1);
    }

    /// <summary>Switched to the news's chat before it is told, the teller is warmed there: its first word is not slower.</summary>
    [WpfFact]
    public async Task Switching_to_the_chat_whose_news_waits_warms_the_teller()
    {
        var (vm, _) = await TrafficVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle); // chat 2's, not told yet
        await SettleAsync();
        _teller.WarmUps.ShouldBe(0);

        vm.SelectedChat = ChatNumbered(vm, 2);

        _teller.WarmUps.ShouldBe(1);
    }

    /// <summary>News of a chat on no workspace is on no tile, so never told: it warms the teller nowhere, chat 0 included.</summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task News_of_a_chat_on_no_workspace_warms_no_teller(bool inChatZero)
    {
        var (vm, _) = await TrafficVmAsync();
        if (inChatZero)
        {
            vm.SelectedChat = vm.YardChat;
        }

        _bus.Publish(new CodeSwitchX.Core.Messaging.SessionChanged(ChatNewsTests.Chat("loose", SessionState.Working, _time.GetUtcNow()),
            ChatNewsTests.Chat("loose", SessionState.Idle, _time.GetUtcNow())));

        await SettleAsync();
        _teller.WarmUps.ShouldBe(0);
    }

    /// <summary>Other windows' news, while the chat's own waits, warms the teller no more than the chat's own did.</summary>
    [WpfFact]
    public async Task Other_windows_news_does_not_warm_the_teller_again()
    {
        await TrafficVmAsync();
        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's
        var warm = _teller.WarmUps;

        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("c", SessionState.Working, SessionState.Idle);

        await SettleAsync();
        _teller.WarmUps.ShouldBe(warm);
    }

    [WpfFact]
    public async Task Other_chats_returning_while_the_user_s_chat_is_quiet_each_sound_in_turn()
    {
        var (vm, _) = await TrafficVmAsync();

        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("c", SessionState.Working, SessionState.Idle);
        Changes("d", SessionState.Working, SessionState.Errored);
        await GraceAsync(vm);
        await Until(() => vm.Log.Count(e => e.Kind == RavenLogKind.News) == 3);
        await SoundGraceAsync(vm);
        await SettleAsync();
        _sounds.Ids.ShouldBe(["marimba-rise"]);
        Gap();
        Gap();

        _sounds.Ids.ShouldBe(["marimba-rise", "marimba-rise", "marimba-fall"]);
        await SettleVoiceAsync();
        _teller.Asked.ShouldBeEmpty("other chats are never spoken");
        _speech.Spoken.ShouldBeEmpty();
        ChatNumbered(vm, 4).HasFailed.ShouldBeTrue("the list carries it");
    }

    /// <summary>#306: a sound holds what Raven says on its own for the pause, but the next sound follows after the gap.</summary>
    [WpfFact]
    public async Task A_sound_restarts_the_pause_for_raven_s_own_speech_but_not_for_the_next_sound()
    {
        var (vm, _) = await TrafficVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("c", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);

        await SettleAsync();
        _sounds.Plays.ShouldBe(1);
        vm.Traffic.PauseLeft.ShouldBe(TrafficWatcher.DefaultPause);
        Gap();
        _sounds.Plays.ShouldBe(2);
    }

    /// <summary>#292: an answer sent to the voice holds the floor before its first audio: no chime lands just before it.</summary>
    [WpfFact]
    public async Task Another_chat_s_news_waits_for_an_answer_sent_but_not_heard_yet()
    {
        _brain.Answer = _ => [new BrainText("Sure.")];
        var (vm, _) = await TrafficVmAsync();
        _speech.Gate = new TaskCompletionSource(); // the voice is still making the first audio
        Type(vm, "hello");
        await WithinAsync(vm.PendingAnswers);
        await Until(() => _speech.Spoken.Count == 1);

        Changes("a", SessionState.Working, SessionState.Idle);
        _time.Advance(vm.Traffic.WaitBeforeTelling);
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _sounds.Plays.ShouldBe(0);
        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.News, "told once the answer was heard");

        _speech.Gate.SetResult();
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));
    }

    /// <summary>#292: an answer that never got its first audio gives the floor back.</summary>
    [WpfFact]
    public async Task An_answer_the_voice_could_not_say_gives_the_floor_back()
    {
        _brain.Answer = _ => [new BrainText("Sure.")];
        var (vm, _) = await TrafficVmAsync();
        _speech.Gate = new TaskCompletionSource();
        _speech.Fails = new InvalidOperationException("the sidecar broke");
        Type(vm, "hello");
        await WithinAsync(vm.PendingAnswers);
        Changes("a", SessionState.Working, SessionState.Idle);

        _speech.Gate.SetResult();
        await GraceAsync(vm);

        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));
        await SoundGraceAsync(vm);
        _sounds.Plays.ShouldBe(1);
    }

    [WpfFact]
    public async Task A_slot_picked_none_plays_nothing_and_the_chat_is_still_marked()
    {
        var (vm, _) = await TrafficVmAsync();
        _picks.Set(SoundSlot.Finishes, null);

        Changes("a", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));
        await SoundGraceAsync(vm);

        await SettleAsync();
        _sounds.Plays.ShouldBe(0);
        ChatNumbered(vm, 2).Unread.ShouldBeGreaterThan(0);
    }

    [WpfFact]
    public async Task The_panel_mute_clears_the_queue_and_queues_nothing()
    {
        var (vm, _) = await TrafficVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("c", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);
        await SettleAsync();
        _sounds.Plays.ShouldBe(1);

        vm.IsMuted = true;
        _time.Advance(TimeSpan.FromSeconds(5));
        Changes("d", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);

        await SettleAsync();
        _sounds.Plays.ShouldBe(1, "chat 3's sound was dropped, chat 4's never queued");
    }

    /// <summary>Review of #306: a chat on no Yard workspace (a terminal claude, a script) is in no Raven chat: it makes no sound.</summary>
    [WpfFact]
    public async Task A_chat_on_no_workspace_makes_no_sound()
    {
        var (vm, _) = await TrafficVmAsync();
        var turn = _time.GetUtcNow();
        var idle = ChatNewsTests.Chat("x", SessionState.Idle, turn) with { TurnStartedAt = turn };
        var working = ChatNewsTests.Chat("x", SessionState.Working, turn) with { TurnStartedAt = turn };

        _bus.Publish(new SessionChanged(idle with { TurnStartedAt = null }, working));
        _bus.Publish(new SessionChanged(working, idle));
        await GraceAsync(vm);
        await SoundGraceAsync(vm);
        Gap();

        await SettleAsync();
        _sounds.Plays.ShouldBe(0);
    }

    /// <summary>Review round 4 of #306: switching away from a chat whose card waited to be read lets the sounds come a grace later.</summary>
    [WpfFact]
    public async Task Leaving_a_chat_whose_card_waited_lets_the_sounds_come_a_grace_later()
    {
        var (vm, asks) = await TrafficVmAsync();
        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None); // chat 1's card waits for the grace to be read
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        _time.Advance(TimeSpan.FromSeconds(1));

        vm.SelectedChat = ChatNumbered(vm, 3); // nothing unread there
        _time.Advance(TrafficWatcher.NewsGrace);

        _sounds.Ids.ShouldBe(["bell-pair"], "chat 1's card is another chat's now: it sounds");
    }

    /// <summary>Review round 3 of #306: a line stopped before its first audio gives its sound back, which then plays on its own.</summary>
    [WpfFact]
    public async Task A_line_hushed_before_its_audio_gives_its_sound_back()
    {
        _brain.Answer = _ => [new BrainText("Okay.")];
        var (vm, _) = await TrafficVmAsync();
        _speech.Gate = new TaskCompletionSource(); // the voice is still making the line's first audio
        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's, where the user is
        _time.Advance(vm.Traffic.WaitBeforeTelling);
        await Until(() => _speech.Spoken.Count == 1);

        vm.PressMic(TalkInput.MicButton); // the user talks over it
        _speech.Gate.SetResult();
        Speak();
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);
        await WithinAsync(_voice.WhenQuietAsync());
        _sounds.Plays.ShouldBe(0, "nothing of the line was heard");
        await SoundGraceAsync(vm);

        _sounds.Ids.ShouldBe(["marimba-rise"]);
    }

    /// <summary>Review round 2 of #306: a card put back because the floor was taken while its line was worded keeps its sound.</summary>
    [WpfFact]
    public async Task A_card_put_back_before_its_line_keeps_its_sound()
    {
        _brain.Answer = _ => [new BrainText("Okay.")];
        var (vm, asks) = await TrafficVmAsync();
        _teller.Gate = new TaskCompletionSource();
        _ = asks.HoldAsync(LongCommandIn("b", "p1"), CancellationToken.None); // chat 1's, worded by the teller
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        _time.Advance(vm.Traffic.WaitBeforeTelling);
        await Until(() => _teller.Sent.Count == 1);

        vm.PressMic(TalkInput.MicButton); // the floor is taken while the line is worded
        _teller.Gate.SetResult();
        Speak();
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);
        await WithinAsync(_voice.WhenQuietAsync());
        _sounds.Plays.ShouldBe(0, "the card was not read yet");
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());

        _sounds.Ids.ShouldBe(["bell-pair"], "played before the card's line, now read");
    }

    /// <summary>Review round 2 of #306: a card answered in VS Code before it was read frees the floor for other chats' sounds.</summary>
    [WpfFact]
    public async Task A_card_closed_before_it_is_read_lets_other_sounds_play()
    {
        var (vm, asks) = await TrafficVmAsync();
        using var hook = new CancellationTokenSource();
        _ = asks.HoldAsync(PermittingIn("b", "p1"), hook.Token); // chat 1's, waiting to be read
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        var turn = _time.GetUtcNow();
        var workspace = _yard.WorkspaceIdOf("a");
        _bus.Publish(new SessionChanged(ChatNewsTests.Chat("a", SessionState.Idle, turn) with { WorkspaceId = workspace },
            ChatNewsTests.Chat("a", SessionState.Working, turn) with { WorkspaceId = workspace, TurnStartedAt = turn })); // chat 2 starts

        await hook.CancelAsync(); // answered in VS Code
        await Until(() => vm.OpenQuestions == 0);
        _time.Advance(TrafficWatcher.NewsGrace);
        await WithinAsync(vm.PendingAnswers);
        await SoundGraceAsync(vm);

        await SettleAsync();
        _sounds.Ids.ShouldBe(["wood-knock"]);
    }

    /// <summary>Review round 2 of #306: what Raven says on its own waits the pause after a sound has ended, as after speech.</summary>
    [WpfFact]
    public async Task The_pause_runs_from_the_end_of_a_sound()
    {
        var (vm, _) = await TrafficVmAsync();
        _sounds.Hold = new TaskCompletionSource();
        Changes("a", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);
        _sounds.Plays.ShouldBe(1);

        _time.Advance(TimeSpan.FromSeconds(2)); // the sound plays on
        _sounds.Hold.SetResult(); // it ends, on the player's thread

        await Until(() => vm.Traffic.PauseLeft == TrafficWatcher.DefaultPause);
    }

    /// <summary>Review round 1 of #306: a window the list does not number is on the Yard all the same: its sounds play.</summary>
    [WpfFact]
    public async Task A_window_the_list_does_not_number_still_sounds()
    {
        var (vm, _) = await TrafficVmAsync();
        string[] workspaces = ["CodeSwitchX", "ContentAutomatorX", "DiffusionNexus", "RawCutX", "VideoX"];
        vm.SetWorkspaces([.. workspaces.Select((w, i) => (FakeYardDirectory.WorkspaceOf(w), w == "VideoX" ? 0 : i + 1, w))]);

        Changes("e", SessionState.Working, SessionState.Idle); // VideoX's, a window with no number
        await GraceAsync(vm);
        await SoundGraceAsync(vm);

        _sounds.Ids.ShouldBe(["marimba-rise"]);
    }

    /// <summary>#306: the sounds are how to follow chats without speech: chat news only written still plays them.</summary>
    [WpfFact]
    public async Task Speak_chat_news_off_still_plays_the_chat_s_sounds()
    {
        var (vm, _) = await TrafficVmAsync();
        vm.SpeakNews = false;

        Changes("b", SessionState.Working, SessionState.Idle); // chat 1's, where the user is
        await GraceAsync(vm);
        await SoundGraceAsync(vm);

        _sounds.Ids.ShouldBe(["marimba-rise"]);
        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
    }

    /// <summary>#306: the chat the user is in plays its sound as its line's prelude, never from the queue as well.</summary>
    [WpfFact]
    public async Task The_chat_i_am_in_plays_its_sound_right_before_its_news_line()
    {
        var (vm, _) = await TrafficVmAsync();

        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());
        await SoundGraceAsync(vm);

        _sounds.Ids.ShouldBe(["marimba-rise"]);
        string.Join(" ", _speech.Spoken).ShouldStartWith("Chat CodeSwitchX finished:");
    }

    /// <summary>#306 review focus: switched away before its line, the chat's sound plays as another chat's, once.</summary>
    [WpfFact]
    public async Task Switching_away_releases_a_sound_held_for_its_line()
    {
        var (vm, _) = await TrafficVmAsync();
        Changes("b", SessionState.Working, SessionState.Idle);

        vm.SelectedChat = ChatNumbered(vm, 2);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);
        Gap();

        await SettleAsync();
        _sounds.Ids.ShouldBe(["marimba-rise"]);
        _teller.Asked.ShouldBeEmpty("chat 1's news is another chat's now: only written");
    }

    /// <summary>#306 review focus: a question answered in VS Code before its sound's turn is not sounded late.</summary>
    [WpfFact]
    public async Task A_question_answered_in_vs_code_drops_its_waiting_sound()
    {
        var (vm, asks) = await TrafficVmAsync();
        using var hook = new CancellationTokenSource();
        _ = asks.HoldAsync(PermittingIn("a", "p1"), hook.Token);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));

        await hook.CancelAsync(); // answered in its tab: the hook gave up
        await Until(() => vm.OpenQuestions == 0);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);

        await SettleAsync();
        _sounds.Plays.ShouldBe(0);
    }

    [WpfFact]
    public async Task Another_chat_s_card_is_not_read_out_makes_the_sound_and_the_brain_knows_it()
    {
        _brain.Answer = _ => [new BrainText("Which one?")];
        var (vm, asks) = await TrafficVmAsync();

        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        await GraceAsync(vm);

        _sounds.Ids.ShouldBe(["bell-pair"]);
        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
        Type(vm, "allow it");
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldContain("(ask id p1)");
    }

    [WpfFact]
    public async Task The_chat_s_own_cards_are_read_out_one_at_a_time()
    {
        var (vm, asks) = await TrafficVmAsync();

        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None);
        _ = asks.HoldAsync(PermittingIn("b", "p2"), CancellationToken.None);
        await Until(() => vm.Log.Count(e => e.Kind == RavenLogKind.Permission) == 2);
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());
        _speech.Spoken.Count.ShouldBe(1, "one card, then the floor is free again");

        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());
        _speech.Spoken.Count.ShouldBe(2);
        _sounds.Ids.ShouldBe(["bell-pair"], "one sound for the chat's prompts, right before the first is read");
    }

    [WpfFact]
    public async Task A_card_that_comes_while_the_user_talks_sounds_once_the_floor_is_free()
    {
        _brain.Answer = _ => [new BrainText("Okay.")];
        var (vm, asks) = await TrafficVmAsync();

        vm.PressMic(TalkInput.MicButton);
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        Speak();
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);
        await GraceAsync(vm);
        await SoundGraceAsync(vm);

        _sounds.Ids.ShouldBe(["bell-pair"], "the queue keeps it while the floor is busy (#306)");
    }

    [WpfFact]
    public async Task The_chat_s_own_card_is_not_read_out_once_the_user_left_the_chat()
    {
        _brain.Answer = _ => [new BrainText("Okay.")];
        var (vm, asks) = await TrafficVmAsync();

        vm.PressMic(TalkInput.MicButton);
        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        vm.SelectedChat = ChatNumbered(vm, 2);
        Speak();
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());

        await SettleVoiceAsync();
        _speech.Spoken.ShouldBe(["Okay."]);
    }
}

public sealed partial class RavenPanelViewModelTests
{
    /// <summary>A long command, which the teller words.</summary>
    private ChatAsk LongCommandIn(string session, string id) => new(id,
        new HookEvent { SessionId = session, EventName = "PermissionRequest", At = _time.GetUtcNow(), ToolName = "Bash", ToolInputHash = id },
        [], new ChatPermission("Bash", "run a command",
            "for f in $(git ls-files '*.cs'); do dotnet format --include \"$f\" --verify-no-changes || echo \"$f\" >> unformatted.txt; done && sort -u unformatted.txt",
            null));

    [WpfFact]
    public async Task A_long_command_s_card_waiting_behind_another_rests_the_teller_when_it_ends_unread()
    {
        var (vm, asks) = await TrafficVmAsync();
        using var second = new CancellationTokenSource();
        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None);
        _ = asks.HoldAsync(LongCommandIn("b", "p2"), second.Token);
        await Until(() => vm.Log.Count(e => e.Kind == RavenLogKind.Permission) == 2);
        _teller.WarmUps.ShouldBeGreaterThan(0);
        await GraceAsync(vm);
        await WithinAsync(_voice.WhenQuietAsync());
        _teller.Rests.ShouldBe(0, "the long command is still to be read");

        await second.CancelAsync(); // answered in VS Code

        await Until(() => _teller.Rests == 1);
    }

    [WpfFact]
    public async Task Every_card_of_the_chat_reaches_the_brain_before_each_is_read()
    {
        _brain.Answer = _ => [new BrainText("Denied.")];
        var (vm, asks) = await TrafficVmAsync();
        vm.IsMuted = true;
        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None);
        _ = asks.HoldAsync(PermittingIn("b", "p2"), CancellationToken.None);
        await Until(() => vm.Log.Count(e => e.Kind == RavenLogKind.Permission) == 2);
        await GraceAsync(vm);

        Type(vm, "deny both");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        var asked = _brain.Asked.ShouldHaveSingleItem();
        asked.ShouldContain("(ask id p1)");
        asked.ShouldContain("(ask id p2)");
    }

    [WpfTheory]
    [InlineData(TextToSpeechState.NoEngine)]
    [InlineData(TextToSpeechState.Loading)]
    [InlineData(TextToSpeechState.Installing)]
    public async Task With_no_voice_the_chat_s_own_news_is_written_and_other_chats_still_make_their_sound(TextToSpeechState state)
    {
        var (vm, _) = await TrafficVmAsync();
        var none = new TextToSpeechStatus(state);
        _speech.Report(none);
        _speech.Fails = new TextToSpeechNotReadyException(none); // as the engines answer with none picked
        // The voice is quiet a moment before it raises BusyEnded for the line it could not say, and only that event frees
        // the floor for the sounds: the panel starts their grace then. This handler runs after the panel's, so once it has
        // run the grace has begun, and advancing the clock ends it (#468). The wait takes it that the line still goes to
        // the voice, which fails it: a panel that kept the line from a voice it knows is missing would time out here.
        var voiceEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _voice.BusyEnded += (_, _) => voiceEnded.TrySetResult();

        Changes("b", SessionState.Working, SessionState.Idle);
        Changes("a", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        // #256: the log is read once the telling and the voice are done with it; read while they wrote, it failed once.
        await WithinAsync(vm.PendingAnswers);
        await WithinAsync(_voice.WhenQuietAsync());
        await WithinAsync(voiceEnded.Task);
        await SoundGraceAsync(vm);
        Gap();
        _sounds.Ids.ShouldBe(["marimba-rise", "marimba-rise"], "chat 1's sound waits for no line that is never said");
        // Review round 2 of #308: no remark is worded with no voice to say it, and chat 2's sound is not held for one.
        _teller.Asked.ShouldAllBe(q => !q.Contains("\"R. \""));

        vm.Log.Single(e => e.Kind == RavenLogKind.Raven).Chat.Number.ShouldBe(1);
    }
}

public sealed partial class RavenPanelViewModelTests
{
    /// <summary>A card the user was not read out goes to its own window's brain only: chat 1's "allow it" is not about it.</summary>
    [WpfFact]
    public async Task Another_chat_s_card_is_told_only_to_its_own_window_s_brain()
    {
        var brains = new FakeChatBrains(_brain);
        var (vm, asks) = await TrafficVmAsync(brains);
        _ = asks.HoldAsync(PermittingIn("a", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));

        Type(vm, "allow it");
        await WithinAsync(vm.PendingAnswers);
        vm.SelectedChat = ChatNumbered(vm, 2);
        Type(vm, "allow it");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        brains.Windows[CodeSwitchX].Sent.ShouldHaveSingleItem().ShouldNotContain("(ask id p1)");
        brains.Windows[ContentAutomatorX].Sent.ShouldHaveSingleItem().ShouldContain("(ask id p1)");
    }

    /// <summary>Muted, nothing is read out: the cards waiting in the chat hold up the news no longer than one telling.</summary>
    [WpfFact]
    public async Task Muted_the_chat_s_cards_do_not_hold_up_its_news_one_by_one()
    {
        var (vm, asks) = await TrafficVmAsync();
        vm.IsMuted = true;
        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None);
        _ = asks.HoldAsync(PermittingIn("b", "p2"), CancellationToken.None);
        _ = asks.HoldAsync(PermittingIn("b", "p3"), CancellationToken.None);
        await Until(() => vm.Log.Count(e => e.Kind == RavenLogKind.Permission) == 3);
        _yard.Show("b2", "CodeSwitchX", "Task b2"); // another chat of the same window: b itself waits on its cards
        Changes("b2", SessionState.Working, SessionState.Errored);

        await GraceAsync(vm);
        await GraceAsync(vm);

        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.News);
    }

    /// <summary>A card of the chat the user left is not read out, and does not hold up the news of the chat they went to.</summary>
    [WpfFact]
    public async Task A_card_of_the_chat_the_user_left_does_not_hold_up_the_news_of_the_one_they_went_to()
    {
        _brain.Answer = _ => [new BrainText("Okay.")];
        var (vm, asks) = await TrafficVmAsync();
        vm.PressMic(TalkInput.MicButton);
        _ = asks.HoldAsync(PermittingIn("b", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        vm.SelectedChat = ChatNumbered(vm, 2);
        Speak();
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);

        Changes("a", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);

        _teller.Asked.ShouldHaveSingleItem();
        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Raven && e.Text.StartsWith("Chat ContentAutomatorX finished:"));
    }
}

/// <summary>Counts the sounds instead of playing them; each play is done at once.</summary>
internal sealed class FakeSounds : IChatSounds
{
    private readonly List<string> _ids = [];

    public int Plays => Ids.Count;

    public List<string> Ids
    {
        get
        {
            lock (_ids)
            {
                return [.. _ids];
            }
        }
    }

    /// <summary>When set, each play lasts until it completes (or the play is cancelled).</summary>
    public TaskCompletionSource? Hold { get; set; }

    public Task PlayAsync(string soundId, CancellationToken ct)
    {
        lock (_ids)
        {
            _ids.Add(soundId);
        }

        return Hold is { } hold ? hold.Task.WaitAsync(ct).ContinueWith(_ => { }, TaskScheduler.Default) : Task.CompletedTask;
    }

    public TimeSpan LengthOf(string soundId) => TimeSpan.Zero;
}
