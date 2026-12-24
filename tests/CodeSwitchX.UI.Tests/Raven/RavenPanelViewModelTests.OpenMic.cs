using System.Net.Http;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.Voice.Audio;
using LittleGod.Speech;
using LittleGod.Speech.Listening;
using LittleGod.Speech.Speaking;
using LittleGod.Speech.Whisper;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>Open mic: speech hushes Raven, a finished turn is transcribed and asked, and the mic button pauses.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private readonly FakeOpenMic _openMic = new();

    private async Task<RavenPanelViewModel> NewOpenMicVmAsync(ReplyVoice? voice = null, IUiDispatcher? dispatcher = null)
    {
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, voice ?? _voice, _speech,
            dispatcher ?? new PanelThreadDispatcher(), _time, NullLogger<RavenPanelViewModel>.Instance, openMic: _openMic, sounds: _sounds, picks: _picks);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        return vm;
    }

    /// <summary>A panel that listens in Open mic (<see cref="ToOpenMicAsync"/>).</summary>
    private async Task<RavenPanelViewModel> InOpenMicAsync(ReplyVoice? voice = null)
    {
        var vm = await NewOpenMicVmAsync(voice);
        await ToOpenMicAsync(vm);
        return vm;
    }

    /// <summary>
    /// Switches to Open mic and waits until it listens. The start is held until the switch has returned, so it goes on
    /// after the switch, as in the app: a start before it would set Attending, and the switch would then write the state and
    /// caption it worked out before (Idle, "Starting Open mic…"), which would stay (#464).
    /// </summary>
    private async Task ToOpenMicAsync(RavenPanelViewModel vm)
    {
        var switched = new TaskCompletionSource();
        _openMic.StartGate = switched;
        try
        {
            vm.MicMode = MicMode.OpenMic;
        }
        finally
        {
            switched.SetResult(); // or a switch that throws would leave a pool thread waiting at the start for the whole run
        }

        await WithinAsync(vm.PendingOpenMic);
    }

    /// <summary>
    /// Types a question and waits until Raven speaks its answer. The voice is held until the answer's turn has ended, the
    /// order the app has: the end of the turn and the start of the voice each set State and Caption, and the later one's
    /// stay (#464). The caption is read once the voice has written it as well as the state, which comes first.
    /// </summary>
    private async Task SpeaksAnswerToAsync(RavenPanelViewModel vm, string question)
    {
        var turnEnded = new TaskCompletionSource();
        _speech.Gate = turnEnded;
        Type(vm, question);
        await WithinAsync(vm.PendingAnswers);
        turnEnded.SetResult();
        await Until(() => vm.State == RavenState.Speaking && vm.Caption.StartsWith("Speaking…", StringComparison.Ordinal));
    }

    [WpfFact]
    public async Task Switching_to_Open_mic_listens_on_the_selected_microphone_and_the_orb_waits()
    {
        var vm = await InOpenMicAsync();

        _openMic.Listening.ShouldBe(Headset.Id);
        vm.State.ShouldBe(RavenState.Attending);
        vm.Caption.ShouldBe("Open mic");
    }

    [WpfFact]
    public async Task Switching_back_to_push_to_talk_stops_listening()
    {
        var vm = await InOpenMicAsync();

        vm.MicMode = MicMode.PushToTalk;
        await WithinAsync(vm.PendingOpenMic);

        _openMic.Listening.ShouldBeNull();
        vm.State.ShouldBe(RavenState.Idle);
    }

    [WpfFact]
    public async Task Missing_models_are_downloaded_first_and_a_failed_download_goes_back_to_push_to_talk()
    {
        _openMic.ModelsPresent = false;
        _openMic.DownloadFails = new HttpRequestException("no network");
        var vm = await NewOpenMicVmAsync();

        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);

        _openMic.Downloads.ShouldBe(1);
        vm.MicMode.ShouldBe(MicMode.PushToTalk);
        await SettleAsync();
        _openMic.Listening.ShouldBeNull();
        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Warning && e.Text.Contains("no network"));
    }

    [WpfFact]
    public async Task A_model_that_will_not_load_goes_back_to_push_to_talk_with_a_warning()
    {
        _openMic.StartFails = new ListeningModelException(ListeningModelStore.SmartTurn, new Exception("bad file"));
        var vm = await NewOpenMicVmAsync();

        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);

        vm.MicMode.ShouldBe(MicMode.PushToTalk);
        var warning = vm.Log.Last();
        warning.Kind.ShouldBe(RavenLogKind.Warning);
        warning.Text.ShouldContain("smart-turn");
        warning.Text.ShouldEndWith(". Back to push to talk for now; Open mic is tried again at the next launch. Click Push to talk to stop trying Open mic.");
        warning.Text.ShouldNotContain("next time", Case.Insensitive, "one retry promise: the fallback's");
    }

    [WpfFact]
    public async Task The_mic_button_and_the_hotkey_pause_and_resume()
    {
        var vm = await InOpenMicAsync();

        await vm.TapMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingOpenMic);
        _openMic.Listening.ShouldBeNull();
        vm.State.ShouldBe(RavenState.AttendingPaused);
        vm.Caption.ShouldBe("Open mic paused");
        vm.MicButtonName.ShouldBe("Resume Open mic");

        vm.PressMic(TalkInput.Hotkey);
        await vm.ReleaseMicAsync(TalkInput.Hotkey);
        await WithinAsync(vm.PendingOpenMic);
        _openMic.Listening.ShouldBe(Headset.Id);
        vm.State.ShouldBe(RavenState.Attending);
        vm.MicButtonName.ShouldBe("Pause Open mic");
        _recorder.DidNotReceive().Start(Arg.Any<string>());
    }

    [WpfFact]
    public async Task Speech_hushes_Raven_and_a_finished_turn_is_transcribed_and_asked()
    {
        var vm = await InOpenMicAsync();

        _openMic.Speak();
        vm.State.ShouldBe(RavenState.Listening);
        vm.Caption.ShouldBe("Listening…");
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);

        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.You && e.Text == "Open Diffusion Nexus", "Raven's name is cut off");
        _brain.Asked.ShouldContain(q => q.Contains("Open Diffusion Nexus") && !q.Contains("Raven"));
        vm.State.ShouldBe(RavenState.Attending);
    }

    // #217: the TV was taken for the user
    [WpfTheory]
    [InlineData("At least someone's happy I'm home.")]
    [InlineData("Yes.")]
    [InlineData("Chat three.")]
    public async Task An_Open_mic_turn_without_Ravens_name_is_dropped_unnoted(string said)
    {
        Transcribes(Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();
        var before = vm.Log.Count;
        var chat = vm.CurrentChat;

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);

        await SettleAsync();
        vm.Log.Count.ShouldBe(before);
        vm.CurrentChat.ShouldBe(chat);
        _brain.Asked.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task Soon_after_Ravens_answer_a_turn_needs_no_name_and_later_it_does()
    {
        var said = "Raven, what's waiting on me?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Answer = _ => [new BrainText("One chat waits.")];
        var vm = await InOpenMicAsync();

        await TurnAsync(vm);
        _time.Advance(RavenPanelViewModel.ContinueWindow + TimeSpan.FromSeconds(1)); // past the rest of the turn with the name (#219)
        await WithinAsync(vm.PendingFollowUp); // the answer was heard to its end
        await Until(() => vm.TakesTurnsWithoutName); // and Raven quiet: the follow-up does not run while it speaks
        said = "And in chat seven?";
        _time.Advance(TimeSpan.FromSeconds(6));
        await TurnAsync(vm);
        // The second answer heard: until then the first one's follow-up held the window open (#231).
        await WithinAsync(vm.PendingFollowUp);
        // Past the first answer's follow-up (it ran from 3 s at the latest), not the second's (from 9 s).
        _time.Advance(TimeSpan.FromSeconds(vm.FollowUpSeconds - 5));
        await Until(() => vm.TakesTurnsWithoutName); // and Raven quiet: the follow-up does not run while it speaks
        said = "Wohnzimmer 100%.";
        _time.Advance(TimeSpan.FromSeconds(6)); // past the second's too
        await TurnAsync(vm);

        await SettleAsync();
        _brain.Asked.Count.ShouldBe(2);
        _brain.Asked[1].ShouldContain("And in chat seven?");
        vm.Log.ShouldNotContain(e => e.Text.Contains("Wohnzimmer"));
    }

    // Review of #217: a turn begun while Raven thinks took the floor from the answer the user waited for
    [WpfFact]
    public async Task While_Raven_thinks_a_turn_needs_the_name()
    {
        var said = "Raven, what's waiting on me?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Gate = new TaskCompletionSource();
        _brain.Answer = _ => [new BrainText("One chat waits.")];
        var vm = await InOpenMicAsync();
        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        await Until(() => _brain.Asked.Count == 1);
        _time.Advance(RavenPanelViewModel.ContinueWindow + TimeSpan.FromSeconds(1)); // past the rest of the turn with the name (#219)

        said = "At least someone's happy I'm home.";
        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem();
        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Raven && e.Text == "One chat waits.");
    }

    [WpfFact]
    public async Task Ravens_name_alone_asks_nothing_and_the_next_words_need_no_name()
    {
        var said = "Hey Raven.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();
        var before = vm.Log.Count;

        await TurnAsync(vm);
        await SettleAsync();
        vm.Log.Count.ShouldBe(before);
        _brain.Asked.ShouldBeEmpty();

        said = "What's waiting on me?";
        _time.Advance(TimeSpan.FromSeconds(5));
        await TurnAsync(vm);
        _brain.Asked.ShouldHaveSingleItem().ShouldContain("What's waiting on me?");
    }

    // On-screen check of #217: "Raven." on its own is too short to start a turn, and comes as a short one
    [WpfFact]
    public async Task Ravens_name_as_a_short_turn_lets_the_next_words_through()
    {
        var said = "Raven.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();

        _openMic.SayShort();
        await WithinAsync(vm.PendingTranscriptions);
        said = "What's waiting on me?";
        _time.Advance(TimeSpan.FromSeconds(1)); // begun after the name ended
        await TurnAsync(vm);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldContain("What's waiting on me?");
    }

    // On-screen check of #217: a short word counts only as the name, or as a yes in the follow-up
    [WpfTheory]
    [InlineData("Yes.", true, true)]
    [InlineData("Thank you.", true, false)] // a cough, as Whisper writes it
    [InlineData("Yes.", false, false)]
    public async Task A_short_word_in_the_follow_up_counts_only_as_a_yes(string said, bool inFollowUp, bool asked)
    {
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();
        await AnsweredAMomentAgoAsync(vm);
        if (!inFollowUp)
        {
            _time.Advance(TimeSpan.FromSeconds(vm.FollowUpSeconds + 1));
        }

        _openMic.SayShort();
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.Count.ShouldBe(asked ? 2 : 1);
    }

    // #219: "Raven, check chat three." (a pause ends the turn) "And then chat five." lost its second half
    [WpfTheory]
    [InlineData(1.5, true)]
    [InlineData(2.3, true)] // it counts once half a second of it is heard: it began 1.8 s after
    [InlineData(3, false)]
    public async Task A_turn_begun_soon_after_one_with_Ravens_name_is_the_rest_of_it(double after, bool asked)
    {
        var said = "Raven, check chat three.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Gate = new TaskCompletionSource(); // Raven thinks about the first half meanwhile
        var vm = await InOpenMicAsync();
        await TurnAsync(vm, answered: false);
        await Until(() => _brain.Asked.Count == 1);

        said = "And then tell me about chat five.";
        _time.Advance(TimeSpan.FromSeconds(after));
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        _brain.Asked.Any(q => q.Contains("chat five")).ShouldBe(asked);
        if (asked)
        {
            // The first half went to the brain at once; the rest takes the floor from its answer, so it goes with it.
            _brain.Asked.Last().ShouldContain("goes on from what they asked just before: \"Check chat three.\"");
        }
    }

    // Third review of #219: through speakers, Raven's answer begun within the 2 s was taken as the rest, and asked
    [WpfFact]
    public async Task Talk_begun_while_Raven_speaks_is_never_the_rest_of_a_request()
    {
        var player = new HoldingPlayer();
        using var voice = _speech.NewVoice(player);
        var said = "Raven, what time is it?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Answer = _ => [new BrainText("It's three.")];
        var vm = await InOpenMicAsync(voice);
        await TurnAsync(vm);
        await Until(() => vm.State == RavenState.Speaking);

        said = "It's three.";
        _time.Advance(TimeSpan.FromSeconds(1));
        await TurnAsync(vm, answered: false);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem();
        voice.IsSpeaking.ShouldBeTrue();
    }

    // Third review of #219: a throat-clear Whisper wrote as "Thank you." was asked as the rest and took the floor
    [WpfFact]
    public async Task Whispers_noise_right_after_a_question_is_not_asked()
    {
        var said = "Raven, what's waiting on me?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Gate = new TaskCompletionSource();
        var vm = await InOpenMicAsync();
        await TurnAsync(vm, answered: false);
        await Until(() => _brain.Asked.Count == 1);

        said = "Thank you.";
        _time.Advance(TimeSpan.FromSeconds(1));
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem();
    }

    // Second and third reviews of #219: the rest of a request stops the answer on its way, which would be said over it;
    // a cough there leaves that answer written
    [WpfFact]
    public async Task A_cough_right_after_a_question_leaves_its_answer_written()
    {
        var said = "Raven, what's waiting on me?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Gate = new TaskCompletionSource();
        _brain.Answer = _ => [new BrainText("One chat waits.")];
        var vm = await InOpenMicAsync();
        await TurnAsync(vm, answered: false);
        await Until(() => _brain.Asked.Count == 1);

        said = "";
        _time.Advance(TimeSpan.FromSeconds(1));
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Raven && e.Text == "One chat waits.");
        await SettleVoiceAsync();
        _speech.Spoken.ShouldNotContain(t => t.Contains("One chat waits."), "hushed as the rest began, so it is not said over it");
    }

    // Review of #219: the words after the name alone are the turn with the name, and their rest goes with them too
    [WpfFact]
    public async Task The_words_after_Ravens_name_alone_have_their_rest_after_a_pause_too()
    {
        var said = "Raven.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Gate = new TaskCompletionSource();
        var vm = await InOpenMicAsync();
        await TurnAsync(vm, answered: false);

        said = "Check chat three.";
        _time.Advance(TimeSpan.FromSeconds(3));
        await TurnAsync(vm, answered: false);
        said = "And then tell me about chat five.";
        _time.Advance(TimeSpan.FromSeconds(1.5));
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        _brain.Asked.Last().ShouldContain("chat five");
    }

    // #219: a turn taken as the rest of one with the name does not open the window again, so the TV cannot chain on
    [WpfFact]
    public async Task Only_a_turn_with_Ravens_name_opens_the_window_for_the_rest()
    {
        var said = "Raven, check chat three.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Gate = new TaskCompletionSource();
        var vm = await InOpenMicAsync();
        await TurnAsync(vm, answered: false);

        said = "At least someone's happy I'm home.";
        _time.Advance(TimeSpan.FromSeconds(1.5));
        await TurnAsync(vm, answered: false);
        said = "You agree with me about that, right?";
        _time.Advance(TimeSpan.FromSeconds(1.9)); // within 2 s of the TV line, not of the turn with the name
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldNotContain(q => q.Contains("agree with me"));
    }

    // Second review of #217: the words after the name began before the name was transcribed
    [WpfFact]
    public async Task The_words_after_Ravens_name_alone_need_no_name_though_they_began_before_it_was_transcribed()
    {
        var name = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(name.Task, Task.FromResult(Transcript("What's waiting on me?", TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();

        _openMic.Speak();
        _openMic.EndTurn(); // "Raven.", still being transcribed
        _time.Advance(TimeSpan.FromSeconds(1));
        _openMic.Speak();
        _openMic.EndTurn();
        name.SetResult(Transcript("Raven.", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldContain("What's waiting on me?");
    }

    // Second review of #217: a typed question's answer opened Open mic to the TV
    [WpfFact]
    public async Task A_typed_questions_answer_opens_no_follow_up()
    {
        _brain.Answer = _ => [new BrainText("One chat waits.")];
        var vm = await InOpenMicAsync();

        Type(vm, "What's waiting on me?");
        await WithinAsync(vm.PendingAnswers);
        await Task.Delay(100, TestContext.Current.CancellationToken); // heard

        vm.TakesTurnsWithoutName.ShouldBeFalse();
    }

    /// <summary>#306: Raven hearing its name alone plays its sound at once, past the queue and the floor, and even muted.</summary>
    [WpfFact]
    public async Task Ravens_name_alone_plays_its_sound_at_once_even_muted()
    {
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript("Raven?", TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();
        vm.IsMuted = true;

        await TurnAsync(vm, answered: false);

        _sounds.Ids.ShouldBe([ShippedSounds.DefaultFor(SoundSlot.HearsName)]);
    }

    [WpfFact]
    public async Task Ravens_name_with_its_sound_picked_none_plays_nothing()
    {
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript("Raven?", TimeSpan.FromSeconds(1))));
        _picks.Set(SoundSlot.HearsName, null);
        var vm = await InOpenMicAsync();

        await TurnAsync(vm, answered: false);

        await SettleAsync();
        _sounds.Plays.ShouldBe(0);
    }

    // Second review of #217: the name alone hushed the answer on its way, which was then only written
    [WpfFact]
    public async Task Ravens_name_alone_while_it_thinks_leaves_the_answer_to_be_said()
    {
        var said = "Raven, what's waiting on me?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Gate = new TaskCompletionSource();
        _brain.Answer = _ => [new BrainText("One chat waits.")];
        var vm = await InOpenMicAsync();
        await TurnAsync(vm, answered: false);
        await Until(() => _brain.Asked.Count == 1);
        _time.Advance(RavenPanelViewModel.ContinueWindow + TimeSpan.FromSeconds(1)); // past the rest of the turn with the name (#219)

        said = "Raven?";
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await Until(() => _speech.Spoken.Any(s => s.Contains("One chat waits.")));
    }

    // Second and third reviews of #217: the TV talking, and its words being transcribed, hid that Raven thinks
    [WpfFact]
    public async Task Talk_around_the_room_while_Raven_thinks_leaves_it_thinking()
    {
        var transcript = new TaskCompletionSource<WhisperTranscript>();
        Transcribes(transcript.Task);
        _brain.Gate = new TaskCompletionSource();
        var vm = await InOpenMicAsync();
        Type(vm, "What's waiting on me?");
        await Until(() => vm.Caption.StartsWith("Thinking", StringComparison.Ordinal));

        _openMic.Speak();
        vm.Caption.ShouldStartWith("Thinking");
        _openMic.EndTurn(); // being transcribed now
        vm.Caption.ShouldStartWith("Thinking");

        transcript.SetResult(Transcript("At least someone's happy I'm home.", TimeSpan.FromSeconds(1)));
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingTranscriptions);
    }

    [WpfFact]
    public async Task With_no_follow_up_every_turn_needs_the_name_but_the_name_alone_still_lets_the_next_through()
    {
        var said = "Raven, what's waiting on me?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _brain.Answer = _ => [new BrainText("One chat waits.")];
        var vm = await InOpenMicAsync();
        vm.FollowUpSeconds = 0;

        await TurnAsync(vm);
        await WithinAsync(vm.PendingFollowUp); // the answer heard
        _time.Advance(RavenPanelViewModel.ContinueWindow + TimeSpan.FromSeconds(1)); // past the rest of the turn with the name (#219)
        said = "Yes.";
        await TurnAsync(vm);
        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem();

        said = "Raven.";
        await TurnAsync(vm);
        said = "And in chat seven?";
        _time.Advance(TimeSpan.FromSeconds(1)); // begun after the name ended
        await TurnAsync(vm);
        _brain.Asked.Count.ShouldBe(2);
        _brain.Asked[1].ShouldContain("And in chat seven?");
    }

    /// <summary>An Open mic turn (the first transcript, "Raven, hello.") answered and heard: the follow-up runs, so the
    /// user's next Open mic turns are theirs (#217).</summary>
    private async Task AnsweredAMomentAgoAsync(RavenPanelViewModel vm)
    {
        await TurnAsync(vm);
        _time.Advance(RavenPanelViewModel.ContinueWindow + TimeSpan.FromSeconds(1)); // past the rest of the turn with the name (#219)
        await WithinAsync(vm.PendingFollowUp);
        await Until(() => vm.TakesTurnsWithoutName); // and Raven quiet: the follow-up does not run while it speaks
    }

    /// <summary>One Open mic turn, transcribed and, unless told not to wait for it, answered.</summary>
    private async Task TurnAsync(RavenPanelViewModel vm, bool answered = true)
    {
        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        if (answered)
        {
            await WithinAsync(vm.PendingAnswers);
        }
    }

    [WpfFact]
    public async Task An_empty_transcript_in_Open_mic_is_not_noted_in_the_log()
    {
        Transcribes(Task.FromResult(Transcript("", TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();
        var before = vm.Log.Count;

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);

        await SettleAsync();
        vm.Log.Count.ShouldBe(before);
    }

    [WpfFact]
    public async Task With_barge_in_off_speech_is_ignored_while_Raven_speaks()
    {
        _brain.Answer = _ => [new BrainText("You have one chat waiting.")];
        var vm = await InOpenMicAsync();
        vm.BargeIn = false;

        Type(vm, "What's waiting on me?");
        await Until(() => vm.State == RavenState.Speaking);
        _openMic.IgnoreSpeech.ShouldBeTrue();

        vm.BargeIn = true;
        _openMic.IgnoreSpeech.ShouldBeFalse();
    }

    [WpfFact]
    public async Task A_microphone_that_sends_nothing_in_Open_mic_is_warned_of_once()
    {
        var vm = await InOpenMicAsync();

        for (var i = 0; i < 100; i++) // 5 s of digital silence, in 50 ms batches
        {
            _openMic.Hear(0f);
        }

        await SettleAsync();
        vm.Log.Count(e => e.Kind == RavenLogKind.Warning && e.Text.StartsWith("No sound from")).ShouldBe(1);
    }

    // Review focus 1
    [WpfFact]
    public async Task Open_mic_saved_from_last_time_starts_once_the_microphones_are_listed()
    {
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech,
            new PanelThreadDispatcher(), _time, NullLogger<RavenPanelViewModel>.Instance, openMic: _openMic);

        vm.MicMode = MicMode.OpenMic; // the shell sets it from the settings before the list arrives
        await WithinAsync(vm.RefreshMicrophonesAsync());
        await WithinAsync(vm.PendingOpenMic);

        _openMic.Listening.ShouldBe(Headset.Id);
    }

    // Review focus 2
    [WpfFact]
    public async Task Picking_another_microphone_moves_Open_mic_to_it()
    {
        var vm = await InOpenMicAsync();

        vm.SelectedMicrophone = Desk;
        await WithinAsync(vm.PendingOpenMic);

        _openMic.Listening.ShouldBe(Desk.Id);
        _openMic.Started.ShouldBe([Headset.Id, Desk.Id]);
    }

    // Review focus 3
    [WpfFact]
    public async Task Pausing_mid_turn_drops_the_turn()
    {
        var vm = await InOpenMicAsync();
        _openMic.Speak();

        await vm.TapMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingOpenMic);

        vm.State.ShouldBe(RavenState.AttendingPaused);
        vm.Caption.ShouldBe("Open mic paused");
        await SettleAsync();
        await _dictation.DidNotReceive().TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>());
    }

    // Review focus 4
    [WpfFact]
    public async Task A_dead_microphone_warns_once_and_pauses_and_a_press_starts_it_again()
    {
        var vm = await InOpenMicAsync();

        _openMic.Fail();
        await WithinAsync(vm.PendingOpenMic);

        vm.MicMode.ShouldBe(MicMode.OpenMic);
        vm.State.ShouldBe(RavenState.AttendingPaused);
        await SettleAsync();
        vm.Log.Count(e => e.Kind == RavenLogKind.Warning).ShouldBe(1);

        await vm.TapMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingOpenMic);
        _openMic.Listening.ShouldBe(Headset.Id);
    }

    // Review focus 5
    [WpfFact]
    public async Task A_held_push_to_talk_recording_is_finished_when_the_user_switches_to_Open_mic()
    {
        var vm = await NewOpenMicVmAsync();
        vm.PressMic(TalkInput.Hotkey);
        await WithinAsync(vm.PendingStart);
        Speak();
        _time.Advance(Hold);

        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        await WithinAsync(vm.PendingTranscriptions);
        await vm.ReleaseMicAsync(TalkInput.Hotkey);

        await SettleAsync();
        _recorder.Received(1).Stop();
        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.You);
        _openMic.Listening.ShouldBe(Headset.Id, "the late release must not pause Open mic");
    }

    // Fix round 1, review 1
    [WpfFact]
    public async Task A_start_still_opening_when_paused_and_resumed_never_closes_the_newer_run()
    {
        var vm = await NewOpenMicVmAsync();
        _openMic.StartGate = new TaskCompletionSource();
        vm.MicMode = MicMode.OpenMic; // its Start blocks

        await WithinAsync(vm.TapMic(TalkInput.MicButton)); // pause
        await WithinAsync(vm.TapMic(TalkInput.MicButton)); // resume, while the first Start is still blocked
        _openMic.StartGate.SetResult();
        await WithinAsync(vm.PendingOpenMic);

        _openMic.Listening.ShouldBe(Headset.Id);
        vm.State.ShouldBe(RavenState.Attending);
    }

    // Fix round 1, review 3
    [WpfFact]
    public async Task A_microphone_picked_while_Open_mic_opens_is_the_one_it_listens_on()
    {
        var vm = await NewOpenMicVmAsync();
        _openMic.StartGate = new TaskCompletionSource();
        vm.MicMode = MicMode.OpenMic;
        var opening = vm.PendingOpenMic;

        vm.SelectedMicrophone = Desk;
        _openMic.StartGate.SetResult();
        await WithinAsync(opening);

        _openMic.Listening.ShouldBe(Desk.Id);
        vm.State.ShouldBe(RavenState.Attending);
    }

    // Fix round 1, review 5
    [WpfFact]
    public async Task A_microphone_that_fails_while_Open_mic_opens_pauses_it_with_one_warning()
    {
        var vm = await NewOpenMicVmAsync();
        _openMic.StartGate = new TaskCompletionSource();
        vm.MicMode = MicMode.OpenMic;
        var opening = vm.PendingOpenMic;
        await Until(() => _openMic.Opening);

        _openMic.Fail();
        _openMic.StartGate.SetResult();
        await WithinAsync(opening);

        vm.State.ShouldBe(RavenState.AttendingPaused);
        await SettleAsync();
        vm.Log.Count(e => e.Kind == RavenLogKind.Warning).ShouldBe(1);
    }

    // PR #89 review: the silent-mic watch
    [WpfFact]
    public async Task A_microphone_that_goes_digitally_silent_in_Open_mic_is_warned_of_and_its_return_noted()
    {
        var vm = await InOpenMicAsync();

        HearFor(0.02f, seconds: 1); // heard
        HearFor(0f, seconds: 11); // a mute key: exact zeros
        await SettleAsync();
        vm.Log.Count(e => e.Kind == RavenLogKind.Warning && e.Text == $"{Headset.Name} stopped sending sound. Check that it isn't muted or gone to sleep.")
            .ShouldBe(1);

        HearFor(0.02f, seconds: 1);
        vm.Log.Last().Text.ShouldBe($"{Headset.Name} is sending sound again.");
    }

    // PR #89 review: Open mic runs for hours, so a second mute is warned of too
    [WpfFact]
    public async Task A_second_mute_in_Open_mic_is_warned_of_again()
    {
        var vm = await InOpenMicAsync();
        var dropped = $"{Headset.Name} stopped sending sound. Check that it isn't muted or gone to sleep.";

        HearFor(0.02f, seconds: 1);
        HearFor(0f, seconds: 11);
        HearFor(0.02f, seconds: 1);
        vm.Log.Last().Text.ShouldBe($"{Headset.Name} is sending sound again.");
        HearFor(0f, seconds: 11);

        vm.Log.Count(e => e.Kind == RavenLogKind.Warning && e.Text == dropped).ShouldBe(2);
    }

    // PR #89 review: the silent-mic watch
    [WpfFact]
    public async Task A_microphone_that_starts_late_in_Open_mic_replaces_the_No_sound_warning()
    {
        var vm = await InOpenMicAsync();

        HearFor(0f, seconds: 3);
        HearFor(0.02f, seconds: 1); // the Bluetooth headset has switched to its microphone

        await SettleAsync();
        vm.Log.ShouldNotContain(e => e.Text.StartsWith("No sound from"));
        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Note && e.Text.StartsWith($"{Headset.Name} took a moment to start sending sound."));
    }

    // PR #89 review: each start watches afresh
    [WpfFact]
    public async Task Each_start_of_Open_mic_watches_the_microphone_afresh()
    {
        var vm = await InOpenMicAsync();
        HearFor(0f, seconds: 3);

        await vm.TapMic(TalkInput.MicButton); // pause
        await vm.TapMic(TalkInput.MicButton); // resume
        await WithinAsync(vm.PendingOpenMic);
        HearFor(0f, seconds: 3);

        vm.Log.Count(e => e.Kind == RavenLogKind.Warning && e.Text.StartsWith("No sound from")).ShouldBe(2);
    }

    // PR #89 review: only a bad model file is downloaded again
    [WpfFact]
    public async Task A_listener_that_will_not_start_for_another_reason_goes_back_to_push_to_talk_without_promising_a_download()
    {
        _openMic.StartFails = new DllNotFoundException("onnxruntime.dll was not found");
        var vm = await NewOpenMicVmAsync();

        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);

        vm.MicMode.ShouldBe(MicMode.PushToTalk);
        var warning = vm.Log.Last();
        warning.Kind.ShouldBe(RavenLogKind.Warning);
        warning.Text.ShouldBe("Open mic could not start: onnxruntime.dll was not found. "
            + "Back to push to talk for now; Open mic is tried again at the next launch. Click Push to talk to stop trying Open mic.");
        warning.Text.ShouldNotContain("downloaded");
    }

    // PR #89 review: Open mic's wording
    [WpfFact]
    public async Task A_failed_speech_model_download_in_Open_mic_says_to_speak_again_not_to_press_the_mic()
    {
        _models.IsPresentOf(Arg.Any<WhisperModel>()).Returns(false);
        _models.DownloadAsync(Arg.Any<WhisperModel>(), Arg.Any<IProgress<double>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new IOException("disk full")));
        var vm = await InOpenMicAsync();

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);

        vm.Log.Last().Text.ShouldBe("The speech model could not be downloaded: disk full. Speak again to try again.");
    }

    // PR #89 review: Open mic's wording
    [WpfFact]
    public async Task A_speech_model_that_will_not_load_in_Open_mic_says_what_Whisper_found()
    {
        var load = new WhisperModelLoadException(@"c:\m\ggml.bin", "Vulkan", new InvalidOperationException("out of memory."));
        Transcribes(Task.FromException<WhisperTranscript>(load));
        var vm = await InOpenMicAsync();

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);

        vm.Log.Last().Text.ShouldBe(load.Message);
    }

    // PR #89 review: runs
    [WpfFact]
    public async Task What_an_old_run_raises_after_Open_mic_moved_on_is_ignored()
    {
        var vm = await InOpenMicAsync();
        var old = _openMic.Run!;
        vm.SelectedMicrophone = Desk;
        await WithinAsync(vm.PendingOpenMic);
        var before = vm.Log.Count;

        _openMic.Speak(old);
        _openMic.EndTurn(old);
        _openMic.Fail(old);

        await SettleAsync();
        vm.State.ShouldBe(RavenState.Attending);
        vm.Log.Count.ShouldBe(before);
        _openMic.Listening.ShouldBe(Desk.Id);
        await _dictation.DidNotReceive().TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>());
    }

    /// <summary>Batches of 50 ms at one level for <paramref name="seconds"/>, as the listener raises them.</summary>
    private void HearFor(float rms, double seconds)
    {
        for (var i = 0; i < (int)(seconds * 20); i++)
        {
            _openMic.Hear(rms);
        }
    }

    // Final review 1; #217: only the name, or a follow-up, takes the floor
    [WpfFact]
    public async Task Talk_over_Raven_in_Open_mic_stops_it_once_it_is_heard_to_start_with_its_name()
    {
        var player = new HoldingPlayer();
        using var voice = _speech.NewVoice(player);
        _brain.Answer = _ => [new BrainText("You have one chat waiting.")];
        var transcript = new TaskCompletionSource<WhisperTranscript>();
        Transcribes(transcript.Task);
        var vm = await InOpenMicAsync(voice);
        Type(vm, "What's waiting on me?");
        await Until(() => vm.State == RavenState.Speaking);
        var stops = player.Stops;

        _openMic.Speak(); // the TV, as far as anyone knows yet
        await SettleAsync();
        voice.IsSpeaking.ShouldBeTrue();
        vm.State.ShouldBe(RavenState.Speaking);
        _openMic.EndTurn();
        transcript.SetResult(Transcript("Raven, stop.", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);

        voice.IsSpeaking.ShouldBeFalse();
        await Until(() => player.Stops > stops);
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        _brain.Sent.ShouldNotContain(q => q.Contains("stop", StringComparison.OrdinalIgnoreCase), "a stop is the app's: it goes to no brain (#250)");
        await WithinAsync(vm.PendingFollowUp);
    }

    // #250: "Raven, stop." silences Raven, and that is all: no brain is asked, nothing is written, nothing said back
    [WpfFact]
    public async Task Raven_stop_in_Open_mic_ends_an_answer_on_its_way_and_says_nothing_back()
    {
        _brain.Answer = q => q.Contains("waiting") ? [new BrainText("You have one chat waiting.")] : [new BrainText("Okay, I stopped.")];
        Transcribes(Task.FromResult(Transcript("Raven, stop.", TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();
        _brain.Gate = new TaskCompletionSource(); // the answer is on its way
        Type(vm, "What's waiting on me?");
        await Until(() => _brain.Sent.Count == 1);
        var lines = vm.Log.Count;
        var said = _speech.Spoken.Count;

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await WithinAsync(_voice.WhenQuietAsync());

        await SettleVoiceAsync();
        _brain.Sent.ShouldHaveSingleItem("the stop went to no brain");
        _speech.Spoken.Count.ShouldBe(said, "nothing is said after a stop");
        vm.Log.Skip(lines).ShouldNotContain(e => e.Kind == RavenLogKind.You, "nothing is written for it");
        vm.Log.ShouldNotContain(e => e.Text.Contains("one chat waiting"), "the answer on its way stopped");
    }

    // Round 2 of #250: a lone "Stop." in Open mic's follow-up is let through as a lone "Yes." is, and only silences
    [WpfFact]
    public async Task A_lone_stop_in_the_follow_up_is_taken_and_goes_to_no_brain()
    {
        _brain.Answer = _ => [new BrainText("Hi.")];
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), Task.FromResult(Transcript("Stop.", TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();
        await AnsweredAMomentAgoAsync(vm);

        _openMic.SayShort();
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Sent.ShouldHaveSingleItem("the stop went to no brain");
        vm.TakesTurnsWithoutName.ShouldBeFalse("after a stop the room's next words need the name");
    }

    // #250: a request that names what to stop is a question for the brain
    [WpfFact]
    public async Task Raven_stop_chat_two_still_goes_to_the_brain()
    {
        _brain.Answer = _ => [new BrainText("Stopping chat 2.")];
        Transcribes(Task.FromResult(Transcript("Raven, stop chat 2.", TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync();

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Sent.ShouldHaveSingleItem().ShouldEndWith("stop chat 2.");
    }

    // #217: the TV talking over Raven cut it off, and then got in as a follow-up
    [WpfFact]
    public async Task Talk_over_Raven_without_its_name_leaves_it_speaking_and_is_dropped()
    {
        var player = new HoldingPlayer();
        using var voice = _speech.NewVoice(player);
        _brain.Answer = _ => [new BrainText("You have one chat waiting.")];
        Transcribes(Task.FromResult(Transcript("At least someone's happy I'm home.", TimeSpan.FromSeconds(1))));
        var vm = await InOpenMicAsync(voice);
        Type(vm, "What's waiting on me?");
        await Until(() => vm.State == RavenState.Speaking);
        var stops = player.Stops;

        await TurnAsync(vm);

        await SettleAsync();
        voice.IsSpeaking.ShouldBeTrue();
        player.Stops.ShouldBe(stops);
        _brain.Asked.ShouldHaveSingleItem();
    }

    // #219: news began in the pause after "Raven." and was cut off by the words that came
    [WpfFact]
    public async Task After_Ravens_name_alone_news_waits_for_the_words()
    {
        Transcribes(Task.FromResult(Transcript("Raven.", TimeSpan.FromSeconds(1))));
        _teller.Answer = _ => [new BrainText("ContentAutomatorX is done.")];
        _yard.Show("a", "ContentAutomatorX", "Fix the upload retry");
        var news = new ChatNews(_bus, _yard, _time, _ => new LastTurn(null, "All done.", null));
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, news, _teller, _openMic);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        _time.Advance(TimeSpan.FromSeconds(1));

        await TurnAsync(vm, answered: false);
        Changes("a", SessionState.Working, SessionState.Idle);
        _time.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        _teller.Asked.ShouldBeEmpty("Raven listens for the words after its name");

        _time.Advance(RavenPanelViewModel.CallWindow);
        await Until(() => _teller.Asked.Count == 1);
    }

    // Final review 1; #217: the name stops it, talk around the room does not, also in the follow-up (third review)
    [WpfTheory]
    [InlineData("Raven.", true, false)]
    [InlineData("At least someone's happy I'm home.", false, false)]
    [InlineData("At least someone's happy I'm home.", false, true)]
    public async Task Ravens_name_in_Open_mic_stops_a_digest_being_told_and_other_talk_does_not(string said, bool stops, bool inFollowUp)
    {
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(inFollowUp ? Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))) : Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))),
                Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        _teller.Gate = new TaskCompletionSource(); // the teller is still at it when the user talks
        _teller.Answer = _ => [new BrainText("ContentAutomatorX is done.")];
        _yard.Show("a", "ContentAutomatorX", "Fix the upload retry");
        var news = new ChatNews(_bus, _yard, _time, _ => new LastTurn(null, "All done.", null));
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, news, _teller, _openMic);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        if (inFollowUp)
        {
            await AnsweredAMomentAgoAsync(vm); // the follow-up runs while the teller thinks: only the name takes the floor then
        }

        _time.Advance(TimeSpan.FromSeconds(1));
        Changes("a", SessionState.Working, SessionState.Idle);
        _time.Advance(TrafficWatcher.NewsGrace);
        await Until(() => _teller.Asked.Count == 1);
        await SettleAsync();
        vm.TakesTurnsWithoutName.ShouldBeFalse();

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        _teller.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        if (stops)
        {
            _speech.Spoken.ShouldBeEmpty("the digest stopped when Raven was called");
        }
        else
        {
            _speech.Spoken.ShouldNotBeEmpty("talk around the room does not stop it");
        }
    }

    // Final review 3
    [WpfFact]
    public async Task Until_the_microphone_is_open_the_orb_does_not_say_Open_mic()
    {
        _openMic.ModelsPresent = false;
        _openMic.DownloadGate = new TaskCompletionSource();
        _openMic.StartGate = new TaskCompletionSource();
        var vm = await NewOpenMicVmAsync();

        vm.MicMode = MicMode.OpenMic;
        await SettleAsync();
        vm.State.ShouldBe(RavenState.Idle);
        vm.Caption.ShouldBe("Downloading Open mic's models…");

        _openMic.DownloadGate.SetResult();
        await Until(() => vm.Caption == "Starting Open mic…");
        await SettleAsync();
        vm.State.ShouldBe(RavenState.Idle);

        _openMic.StartGate.SetResult();
        await WithinAsync(vm.PendingOpenMic);
        vm.State.ShouldBe(RavenState.Attending);
        vm.Caption.ShouldBe("Open mic");
    }

    // Final review 7
    [WpfFact]
    public async Task A_turn_the_listener_lost_mid_way_leaves_Listening_quietly()
    {
        var vm = await InOpenMicAsync();
        var before = vm.Log.Count;
        _openMic.Speak();

        _openMic.LoseTurn();
        await WithinAsync(vm.PendingTranscriptions);

        await SettleAsync();
        vm.State.ShouldBe(RavenState.Attending);
        vm.Log.Count.ShouldBe(before);
        await _dictation.DidNotReceive().TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>());
    }

    // Fourth review of #89: some 20 batches a second are posted without a closure
    [WpfFact]
    public async Task A_heard_batch_is_posted_with_its_state_and_reaches_the_orb()
    {
        var dispatcher = new CountingDispatcher();
        var vm = await NewOpenMicVmAsync(dispatcher: dispatcher);
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        var before = dispatcher.StatePosts;

        _openMic.Hear(0.2f);

        await SettleAsync();
        dispatcher.StatePosts.ShouldBe(before + 1);
        vm.Level.ShouldBeGreaterThan(0);
    }

    // Final review 2
    [WpfFact]
    public async Task The_orb_level_changes_only_when_it_would_show()
    {
        var vm = await InOpenMicAsync();
        var changes = 0;
        vm.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(RavenPanelViewModel.Level) ? 1 : 0;

        _openMic.Hear(0.05f);
        for (var i = 0; i < 20; i++)
        {
            _openMic.Hear(0.05f + (i % 2 * 0.00001f)); // an idle room: the same level, give or take nothing
        }

        await SettleAsync();
        changes.ShouldBe(1);
    }

    // Second review of #89: a stale start fails into the log only
    [WpfFact]
    public async Task A_start_that_fails_after_the_user_paused_is_only_logged()
    {
        var vm = await NewOpenMicVmAsync();
        _openMic.StartGate = new TaskCompletionSource();
        _openMic.StartFails = new DllNotFoundException("onnxruntime.dll was not found");
        vm.MicMode = MicMode.OpenMic;
        var opening = vm.PendingOpenMic;
        await Until(() => _openMic.Opening);

        await WithinAsync(vm.TapMic(TalkInput.MicButton)); // pause while it opens
        _openMic.StartGate.SetResult();
        await WithinAsync(opening);

        vm.MicMode.ShouldBe(MicMode.OpenMic);
        vm.State.ShouldBe(RavenState.AttendingPaused);
        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Warning);
    }

    // Second review of #89: a stale start fails into the log only
    [WpfFact]
    public async Task A_microphone_that_fails_to_open_after_the_user_switched_away_is_not_warned_of()
    {
        var vm = await NewOpenMicVmAsync();
        _openMic.StartGate = new TaskCompletionSource();
        _openMic.StartFails = new MicrophoneException(MicrophoneFailureKind.Missing, "gone", new Exception());
        vm.MicMode = MicMode.OpenMic;
        var opening = vm.PendingOpenMic;
        await Until(() => _openMic.Opening);

        vm.MicMode = MicMode.PushToTalk;
        _openMic.StartGate.SetResult();
        await WithinAsync(opening);

        vm.MicMode.ShouldBe(MicMode.PushToTalk);
        vm.State.ShouldBe(RavenState.Idle);
        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Warning);
    }

    // Second review of #89: a fallback is not the user's choice
    [WpfFact]
    public async Task A_failed_download_falls_back_to_push_to_talk_but_the_choice_stays_Open_mic()
    {
        _openMic.ModelsPresent = false;
        _openMic.DownloadFails = new HttpRequestException("no network."); // HttpClient's messages end with a period
        var vm = await NewOpenMicVmAsync();

        vm.ChooseMicModeCommand.Execute(MicMode.OpenMic);
        await WithinAsync(vm.PendingOpenMic);

        vm.MicMode.ShouldBe(MicMode.PushToTalk);
        vm.PreferredMicMode.ShouldBe(MicMode.OpenMic);
        vm.Log.Last().Text.ShouldBe("Open mic's models could not be downloaded: no network. "
            + "Back to push to talk for now; Open mic is tried again at the next launch. Click Push to talk to stop trying Open mic.");

        _openMic.DownloadFails = null;
        vm.ChooseMicModeCommand.Execute(MicMode.OpenMic); // the user tries again: the choice has not changed, the mode does
        await WithinAsync(vm.PendingOpenMic);
        vm.MicMode.ShouldBe(MicMode.OpenMic);
        _openMic.Listening.ShouldBe(Headset.Id);
    }

    // Second review of #89: a fallback is not the user's choice
    [WpfFact]
    public async Task The_user_s_switch_is_their_choice_and_a_stored_choice_sets_the_mode()
    {
        var vm = await NewOpenMicVmAsync();

        vm.PreferredMicMode = MicMode.OpenMic; // as the shell restores it
        await WithinAsync(vm.PendingOpenMic);
        vm.MicMode.ShouldBe(MicMode.OpenMic);

        vm.ChooseMicModeCommand.Execute(MicMode.PushToTalk);
        await WithinAsync(vm.PendingOpenMic);
        vm.PreferredMicMode.ShouldBe(MicMode.PushToTalk);
        vm.MicMode.ShouldBe(MicMode.PushToTalk);
    }

    // Third review of #89: after a fallback, a click on the Push to talk already shown is the user's choice
    [WpfFact]
    public async Task After_a_fallback_choosing_Push_to_talk_keeps_it_as_the_choice()
    {
        _openMic.StartFails = new DllNotFoundException("onnxruntime.dll was not found");
        var vm = await NewOpenMicVmAsync();
        vm.PreferredMicMode = MicMode.OpenMic; // as the shell restores it
        await WithinAsync(vm.PendingOpenMic);
        vm.MicMode.ShouldBe(MicMode.PushToTalk);

        vm.ChooseMicModeCommand.Execute(MicMode.PushToTalk); // the half already checked

        vm.PreferredMicMode.ShouldBe(MicMode.PushToTalk);
        vm.MicMode.ShouldBe(MicMode.PushToTalk);
        await SettleAsync();
        _openMic.Started.ShouldBeEmpty();
    }

    // Third review of #89: after a fallback, a click on Open mic tries again
    [WpfFact]
    public async Task After_a_fallback_choosing_Open_mic_starts_it_again()
    {
        _openMic.StartFails = new DllNotFoundException("onnxruntime.dll was not found");
        var vm = await NewOpenMicVmAsync();
        vm.PreferredMicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);

        _openMic.StartFails = null;
        vm.ChooseMicModeCommand.Execute(MicMode.OpenMic);
        await WithinAsync(vm.PendingOpenMic);

        vm.MicMode.ShouldBe(MicMode.OpenMic);
        _openMic.Listening.ShouldBe(Headset.Id);
    }

    // Second review of #89: the Speaking caption tells what interrupts
    [WpfFact]
    public async Task While_Raven_speaks_in_push_to_talk_the_caption_says_talk_to_interrupt()
    {
        var player = new HoldingPlayer();
        using var voice = _speech.NewVoice(player);
        _brain.Answer = _ => [new BrainText("You have one chat waiting.")];
        var vm = await NewOpenMicVmAsync(voice);

        await SpeaksAnswerToAsync(vm, "What's waiting on me?");

        vm.Caption.ShouldBe("Speaking… Talk to interrupt.");
    }

    // Second review of #89: the Speaking caption tells what interrupts
    [WpfFact]
    public async Task While_Raven_speaks_in_Open_mic_the_caption_says_talk_to_interrupt_only_while_talking_does()
    {
        var player = new HoldingPlayer();
        using var voice = _speech.NewVoice(player);
        _brain.Answer = _ => [new BrainText("You have one chat waiting.")];
        var vm = await InOpenMicAsync(voice);

        await SpeaksAnswerToAsync(vm, "What's waiting on me?");
        vm.Caption.ShouldBe("Speaking… Say \"Raven\" to interrupt.");

        vm.BargeIn = false; // speech is ignored while Raven speaks
        vm.Caption.ShouldBe("Speaking… Type to interrupt.");

        vm.BargeIn = true;
        vm.Caption.ShouldBe("Speaking… Say \"Raven\" to interrupt.");
    }

    // Second review of #89: the Speaking caption tells what interrupts
    [WpfFact]
    public async Task While_Raven_speaks_with_Open_mic_paused_the_caption_says_type_to_interrupt()
    {
        var player = new HoldingPlayer();
        using var voice = _speech.NewVoice(player);
        _brain.Answer = _ => [new BrainText("You have one chat waiting.")];
        var vm = await InOpenMicAsync(voice);
        await vm.TapMic(TalkInput.MicButton); // pause: a press only pauses or resumes
        await WithinAsync(vm.PendingOpenMic);

        await SpeaksAnswerToAsync(vm, "What's waiting on me?");

        vm.Caption.ShouldBe("Speaking… Type to interrupt.");
    }

    // Second review of #89: a failed startup listing pauses a waiting Open mic
    [WpfFact]
    public async Task Open_mic_waiting_for_a_listing_that_fails_pauses_and_a_press_tries_again()
    {
        Exception? failure = new System.Runtime.InteropServices.COMException("The audio service is not running.");
        _catalog.List().Returns(_ => failure is null ? [Headset, Desk] : throw failure);
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech,
            new PanelThreadDispatcher(), _time, NullLogger<RavenPanelViewModel>.Instance, openMic: _openMic);

        vm.MicMode = MicMode.OpenMic; // the stored mode, set before the first listing
        await WithinAsync(vm.RefreshMicrophonesAsync());
        await WithinAsync(vm.PendingOpenMic);

        vm.State.ShouldBe(RavenState.AttendingPaused);
        vm.Caption.ShouldBe("Open mic paused");
        vm.Log.Single().Text.ShouldBe("Windows audio is not available: The audio service is not running.");

        failure = null; // the service is back
        await WithinAsync(vm.RefreshMicrophonesAsync());
        await vm.TapMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingOpenMic);
        _openMic.Listening.ShouldBe(Headset.Id);
    }

    // Second review of #89: one click in a batch is not 50 ms of sound
    [WpfFact]
    public async Task Digital_zeros_with_a_click_in_every_batch_in_Open_mic_are_still_no_sound()
    {
        var vm = await InOpenMicAsync();

        for (var i = 0; i < 100; i++) // 5 s of 50 ms batches of zeros, each with one loud 10 ms block (a click)
        {
            _openMic.Hear(0.2f, quietest: 0f);
        }

        vm.Log.Count(e => e.Kind == RavenLogKind.Warning && e.Text.StartsWith("No sound from")).ShouldBe(1);
    }

    // Third review of #89: Raven's voice must not end up in the user's turn
    [WpfFact]
    public async Task An_answer_that_arrives_while_the_user_is_talking_in_Open_mic_is_only_written()
    {
        var transcript = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), transcript.Task);
        _brain.Answer = q => q.Contains("Hello") ? [new BrainText("Hi.")] : [new BrainText("You have one chat waiting.")];
        var vm = await InOpenMicAsync();
        await AnsweredAMomentAgoAsync(vm);
        _openMic.Speak();
        _openMic.EndTurn(); // the first question is still being transcribed

        _openMic.Speak(); // the user's next turn has started, in the follow-up: theirs
        transcript.SetResult(Transcript("Raven, what's waiting on me?", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Raven && e.Text == "You have one chat waiting.");
        _speech.Spoken.ShouldNotContain(s => s.Contains("one chat waiting"), "the user is talking");
        vm.State.ShouldBe(RavenState.Listening);
    }

    /// <summary>A player whose audio never runs out: Raven speaks until something stops it.</summary>
    private sealed class HoldingPlayer : ISpeechPlayer
    {
        private int _stops;
        private long _queued;

        public int Stops => Volatile.Read(ref _stops);

        public TimeSpan Remaining => TimeSpan.FromSeconds(30);

        public bool IsOpening => false;

        public TimeSpan Latency => TimeSpan.Zero;

        public TimeSpan Queued => TimeSpan.FromTicks(Volatile.Read(ref _queued));

        /// <summary>Nothing of it has played yet.</summary>
        public TimeSpan Position => TimeSpan.Zero;

        public event EventHandler<float>? LevelChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<DroppedAudio>? Dropped
        {
            add { }
            remove { }
        }

        public void Enqueue(SpeechChunk chunk, Func<bool>? hushed = null) => Interlocked.Add(ref _queued, chunk.Duration.Ticks);

        public void Stop()
        {
            Interlocked.Increment(ref _stops);
            Interlocked.Exchange(ref _queued, 0);
        }

        public void Dispose()
        {
        }
    }
}
