using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;
using LittleGod.Speech.Whisper;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#538: whoever is in front of a locked PC hears nothing of Raven, and nothing they say is a yes.</summary>
public sealed partial class RavenPanelViewModelTests
{
    /// <summary>"What is next?", and the PC is locked while the brain still thinks: it calls next_question after that.</summary>
    [WpfFact]
    public async Task A_card_the_brain_goes_to_after_the_lock_is_not_read()
    {
        var (vm, raven, asks, _) = await RemindingVmAsync();
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);
        var before = _speech.Spoken.Count;
        raven.Answer = _ => Next();
        raven.Gate = new TaskCompletionSource();
        Type(vm, "what is next");
        await SettleAsync();
        await LocksAsyncNoVoice(true);
        raven.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        await PassesAsync(1);

        SaidFrom(before).ShouldBe("");

        IEnumerable<BrainEvent> Next()
        {
            yield return new BrainToolCall("next", "next_question", "{}");
            var line = vm.NextQuestionForBrainAsync(YardMcp.RavenChat);
            yield return new BrainToolResult("next", Failed: false);
            yield return new BrainText(line.Result);
        }
    }

    /// <summary>"Read me its answer", and the PC is locked while the brain still thinks.</summary>
    [WpfFact]
    public async Task What_a_chat_wrote_is_not_read_out_behind_the_lock_but_written()
    {
        var (vm, raven, _, _) = await RemindingVmAsync();
        var before = _speech.Spoken.Count;
        raven.Answer = _ => Reading();
        raven.Gate = new TaskCompletionSource();
        Type(vm, "read me what the docs chat wrote");
        await SettleAsync();
        await LocksAsyncNoVoice(true);
        raven.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        await PassesAsync(1);

        SaidFrom(before).ShouldBe("");
        vm.Log.ShouldContain(e => e.Text.Contains("The secret of the pages"));

        IEnumerable<BrainEvent> Reading()
        {
            yield return new BrainToolCall("t1", "read_chat_answer", "{}");
            vm.ReadOut(YardMcp.RavenChat, _yard.Find("docs")!, "The secret of the pages is told here.");
            yield return new BrainToolResult("t1", false);
            yield return new BrainText("Here is what it wrote.");
        }
    }

    /// <summary>The words were said before the lock and are transcribed after it.</summary>
    [WpfFact]
    public async Task Words_still_being_written_down_at_the_lock_are_not_answered_aloud()
    {
        var (vm, raven, _, _) = await RemindingVmAsync();
        var words = new TaskCompletionSource<WhisperTranscript>();
        Transcribes(words.Task);
        vm.PressMic(TalkInput.MicButton);
        Speak();
        _time.Advance(Hold);
        var release = vm.ReleaseMicAsync(TalkInput.MicButton);
        await SettleAsync();
        await LocksAsyncNoVoice(true);
        words.SetResult(Transcript("what do the docs say", TimeSpan.FromSeconds(1)));
        await WithinAsync(release);
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        raven.Asked.Count.ShouldBe(1);
        Said().ShouldBe("");
    }

    /// <summary>"Next question" with no card, by its key, as the Yard is slow, and then the lock.</summary>
    [WpfFact]
    public async Task That_no_question_waits_is_not_said_behind_the_lock()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        DocsAsks(false);
        _yard.Gate = new TaskCompletionSource();
        vm.GoToNextQuestionByKey();
        await SettleAsync();
        await LocksAsyncNoVoice(true);
        _yard.Gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(1);

        Said().ShouldBe("");
    }

    /// <summary>The brain proposes an allow after the lock: its read-back.</summary>
    [WpfFact]
    public async Task An_allow_proposed_after_the_lock_is_not_read_back_and_no_yes_is_for_it()
    {
        var (vm, raven, asks, _) = await RemindingVmAsync();
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);
        var before = _speech.Spoken.Count;
        raven.Answer = _ => Proposing();
        raven.Gate = new TaskCompletionSource();
        Type(vm, "allow it");
        await SettleAsync();
        await LocksAsyncNoVoice(true);
        raven.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        SaidFrom(before).ShouldBe("");
        asks.Proposed.ShouldBeNull();

        IEnumerable<BrainEvent> Proposing()
        {
            yield return new BrainToolCall("a", "answer_permission", "{}");
            asks.Propose("p1", true);
            yield return new BrainToolResult("a", false);
        }
    }

    /// <summary>A card of a muted project asked for, not read yet as the PC is locked: after the unlock the project is as muted as before.</summary>
    [WpfFact]
    public async Task A_muted_project_s_card_asked_for_before_the_lock_is_not_read_after_it()
    {
        var (vm, raven, asks, _) = await RemindingVmAsync();
        DocsAsks(false);
        vm.MuteChat(1, true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);
        Said().ShouldBe("");
        raven.Answer = _ => Next();
        raven.Ending = new TaskCompletionSource();
        Type(vm, "what is next");
        await SettleAsync();
        await LocksAsyncNoVoice(true); // the brain's turn is not over: the card waits
        raven.Ending.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        await PassesAsync(5);
        var before = _speech.Spoken.Count;
        await LocksAsync(false);
        await PassesAsync(3);

        SaidFrom(before).ShouldBe("");

        IEnumerable<BrainEvent> Next()
        {
            yield return new BrainToolCall("next", "next_question", "{}");
            _ = vm.NextQuestionForBrainAsync(YardMcp.RavenChat);
            yield return new BrainToolResult("next", Failed: false);
        }
    }

    /// <summary>Back, the user talks with Raven, and locks again before what waits was told.</summary>
    [WpfFact]
    public async Task A_second_lock_before_what_waits_was_told_loses_nothing()
    {
        var (vm, raven, _, _) = await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(20);
        await LocksAsync(false);
        raven.Gate = new TaskCompletionSource();
        Type(vm, "how far is it");
        await SettleAsync();
        _time.Advance(RavenPanelViewModel.BackAfter);
        await SettleAsync();
        await PassesAsyncNoAnswers(1);
        await LocksAsyncNoVoice(true);
        raven.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await PassesAsync(10);
        await LocksAsync(false);
        await PassesAsync(3);

        Said().ShouldContain("Lamp timer");
    }

    private async Task PassesAsyncNoAnswers(double minutes)
    {
        for (var left = TimeSpan.FromMinutes(minutes); left > TimeSpan.Zero; left -= RavenPanelViewModel.RemindersLookEvery)
        {
            _time.Advance(RavenPanelViewModel.RemindersLookEvery);
            await SettleAsync();
        }
    }

    /// <summary>The reminder of the back is cut by a second lock before a sound of it.</summary>
    [WpfFact]
    public async Task What_waits_cut_off_by_a_second_lock_is_told_after_it()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(20);
        await LocksAsync(false);
        _speech.Gate = new TaskCompletionSource();
        await UntilSaidAsync(vm);
        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(10);
        var before = _speech.Spoken.Count;
        await LocksAsync(false);
        await PassesAsync(3);

        SaidFrom(before).ShouldContain("Lamp timer");
    }

    /// <summary>The lock comes while the brain is still writing its report.</summary>
    [WpfFact]
    public async Task A_report_still_being_written_at_the_lock_is_told_whole_after_it()
    {
        var (vm, raven, ledger) = await FollowingVmAsync("unused");
        raven.Answer = _ => [new BrainText("The docs are "), new BrainText("published, and the links hold.")];
        raven.Pause = new TaskCompletionSource();
        var before = _speech.Spoken.Count;
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        for (var i = 0; i < 60 && raven.Reported.Count == 0; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await SettleAsync();
        }

        raven.Reported.Count.ShouldBe(1);
        await SettleAsync();
        await LocksAsyncNoVoice(true);
        raven.Pause.SetResult();
        raven.Pause = null;
        await SettleVoiceAsync();
        await PassesAsync(5);
        await LocksAsync(false);
        await PassesAsync(5);

        SaidFrom(before).ShouldContain("published", customMessage: "log: " + string.Join(" | ", vm.Log.Select(e => e.Text)));
        SaidFrom(before).ShouldNotContain("interrupted");
    }

    /// <summary>The report that was cut asks something: said after the lock, it is as any question of Raven's.</summary>
    [WpfFact]
    public async Task What_a_cut_report_asks_waits_for_its_answer_once_it_was_said()
    {
        var (vm, raven, ledger) = await FollowingVmAsync("The docs are published. Shall I tell the others?");
        raven.Answer = text => text.Contains("[Report from CodeSwitchX") ? Says("The docs are published. Shall I tell the others?") : Says("Fine.");
        var before = _speech.Spoken.Count;
        _speech.Gate = new TaskCompletionSource();
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        for (var i = 0; i < 60 && _speech.Spoken.Count == before; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await SettleAsync();
        }

        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(5);
        var cut = _speech.Spoken.Count;
        await LocksAsync(false);
        await PassSecondsAsync(30, until: () => _speech.Spoken.Count > cut);
        await SettleVoiceAsync();
        SaidFrom(cut).ShouldBe("The docs are published. Shall I tell the others?");

        Changes("lamp", SessionState.Working, SessionState.Errored);
        await PassSecondsAsync(20);
        SaidFrom(cut).ShouldNotContain("failed", customMessage: "nothing comes between a question and its answer");
        await PassSecondsAsync(20);
        await WithinAsync(vm.PendingAnswers); // it is being told by now, and what it tells of is read on the pool
        await SettleVoiceAsync();
        SaidFrom(cut).ShouldContain("failed");
    }

    private async Task PassSecondsAsync(int seconds, Func<bool>? until = null)
    {
        for (var i = 0; i < seconds && until?.Invoke() != true; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await SettleVoiceAsync();
        }
    }

    /// <summary>The Yard cannot be read as the user is back: the news is told, and then not again as what waits.</summary>
    [WpfFact]
    public async Task News_told_as_the_Yard_cannot_be_read_is_not_named_again()
    {
        var (_, _, _, _) = await RemindingVmAsync(news: true);
        DocsAsks(false);
        await PassesAsync(1);
        await LocksAsync(true);
        var before = _speech.Spoken.Count;
        Changes("crane", SessionState.Working, SessionState.Errored);
        _yard.Now("crane", SessionState.Errored, since: _time.GetUtcNow());
        await PassesAsync(1);
        await LocksAsync(false);
        _time.Advance(TimeSpan.FromSeconds(9));
        await SettleAsync();
        _yard.Gate = new TaskCompletionSource();
        for (var i = 0; i < 12; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await SettleAsync();
        }

        _yard.Gate.SetResult();
        _yard.Gate = null;
        await SettleVoiceAsync();
        await PassesAsync(3);

        SaidFrom(before).Split("Crane log").Length.ShouldBe(2, SaidFrom(before));
    }

    /// <summary>The lock came before its first sound: it is said after it, and not again.</summary>
    [WpfFact]
    public async Task A_cut_report_is_said_once()
    {
        var (vm, _, ledger) = await FollowingVmAsync("The docs are published.");
        var before = _speech.Spoken.Count;
        _speech.Gate = new TaskCompletionSource();
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        for (var i = 0; i < 60 && _speech.Spoken.Count == before; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await SettleAsync();
        }

        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(5);
        var cut = _speech.Spoken.Count;
        await LocksAsync(false);
        await PassesAsync(30);

        SaidFrom(cut).ShouldBe("The docs are published.");
        vm.State.ShouldBe(RavenState.Idle);
    }

    /// <summary>A failure from before the start that the app knows of only by the ledger, and that was not among what waited, is not brought up; also not after a lock.</summary>
    [WpfFact]
    public async Task An_old_failure_of_the_ledger_is_not_brought_up()
    {
        _ledgerStore.Stored.Add(new ChatLedgerEntry("crane", Quay, LedgerKind.Failed, _time.GetUtcNow() - TimeSpan.FromDays(2), "keep the log", "it broke", null));
        await RemindingVmAsync();
        DocsAsks(false);
        await PassesAsync(60);
        await LocksAsync(true);
        await PassesAsync(5);
        await LocksAsync(false);
        await PassesAsync(60);

        Said().ShouldBe("");
    }

    /// <summary>Words said in Open mic while the PC is locked.</summary>
    [WpfFact]
    public async Task Asked_aloud_behind_the_lock_Raven_reads_no_card()
    {
        Transcribes(Task.FromResult(Transcript("Raven, next question.", TimeSpan.FromSeconds(1))));
        var (vm, _, asks, _) = await RemindingVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        await LocksAsync(true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);
        await TurnAsync(vm, answered: false);
        await PassesAsync(1);

        Said().ShouldBe("");
    }

    /// <summary>"I'm on it", then the chat's window is closed and opened again: the same question, no turn since.</summary>
    [WpfFact]
    public async Task On_it_outlives_the_window_being_closed_and_opened()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await vm.SnoozeAsync(_yard.Find("docs"), null);
        await PassesAsync(5);
        _yard.Now("docs", SessionState.Ended, since: _time.GetUtcNow());
        await PassesAsync(1);
        _yard.Now("docs", SessionState.Idle, since: _time.GetUtcNow());
        await PassesAsync(30);

        Said().ShouldBe("");
    }

    /// <summary>Raven has read what it is to send, and the PC is locked: a yes from whoever is there sends nothing.</summary>
    [WpfFact]
    public async Task A_yes_said_behind_the_lock_sends_nothing()
    {
        _pcLock = new FakePcLock();
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        card.AwaitsYes.ShouldBeTrue();

        await LocksAsync(true);

        card.AwaitsYes.ShouldBeFalse();
        card.IsOpen.ShouldBeTrue("a click sends it as the user is back");
        _brain.Answer = _ => Says("Fine.");
        await TypesAsync(vm, "yes");
        _delivery.Given.ShouldBeEmpty();
    }

    /// <summary>The same for a prompt it was to allow.</summary>
    [WpfFact]
    public async Task A_yes_said_behind_the_lock_allows_nothing()
    {
        var (_, _, asks, _) = await RemindingVmAsync();
        var held = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);
        asks.Propose("p1", true);
        await SettleVoiceAsync();
        asks.Proposed.ShouldNotBeNull();

        await LocksAsync(true);

        asks.Proposed.ShouldBeNull();
        held.IsCompleted.ShouldBeFalse("its card stays open");
    }

    /// <summary>Muted, a card counts as read by its being shown; behind the lock nobody sees it.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_is_put_on_a_card_behind_the_lock_waits_for_no_yes(bool muted)
    {
        _pcLock = new FakePcLock();
        var (vm, _) = await OrdersVmAsync(muted);
        await LocksAsync(true);
        var before = _speech.Spoken.Count;

        var card = await AskedToSendAsync(vm, [ToDocs()]);

        (card.IsOpen, card.AwaitsYes).ShouldBe((true, false));
        SaidFrom(before).ShouldBe("");
    }

    /// <summary>Asked for aloud while Raven is muted, the report is said; so it is when the lock cut it off.</summary>
    [WpfFact]
    public async Task A_cut_report_of_what_was_asked_aloud_is_said_while_muted_too()
    {
        _remindersFile = new RemindersFile(Path.Combine(Path.GetTempPath(), $"csx-none-{Guid.NewGuid():N}?", "reminders.json"));
        _pcLock = new FakePcLock();
        var (vm, raven, ledger) = await MissionsVmAsync(muted: true);
        raven.Answer = Answers(Gives("docs", "publish the pages", "On it."), Says("The docs are published."));
        await SayAloudAsync(vm, "have the docs published");
        await SettleVoiceAsync();
        var before = _speech.Spoken.Count;
        _speech.Gate = new TaskCompletionSource();
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        for (var i = 0; i < 60 && _speech.Spoken.Count == before; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await SettleAsync();
        }

        SaidFrom(before).ShouldBe("The docs are published.");
        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(5);
        var cut = _speech.Spoken.Count;
        await LocksAsync(false);
        await PassesAsync(5);

        SaidFrom(cut).ShouldBe("The docs are published.");
    }
}
