using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#538: what ends or outlives a lock of the PC, and what a reminder leaves alone.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private async Task LocksAsync(bool locked)
    {
        _pcLock!.Now(locked);
        await SettleVoiceAsync();
    }

    [WpfFact]
    public async Task What_failed_during_the_lock_is_told_once_after_it()
    {
        await RemindingVmAsync(news: true);
        await PassesAsync(1);
        await LocksAsync(true);
        var before = _speech.Spoken.Count;
        Changes("crane", SessionState.Working, SessionState.Errored);
        _yard.Now("crane", SessionState.Errored, since: _time.GetUtcNow());
        await PassesAsync(1);
        _speech.Spoken.Count.ShouldBe(before);

        await LocksAsync(false);
        await PassesAsync(3);

        string.Join(" | ", _speech.Spoken.Skip(before)).Split("Crane log").Length.ShouldBe(2, string.Join(" | ", _speech.Spoken.Skip(before)));
    }

    [WpfFact]
    public async Task What_asked_at_its_turns_end_during_the_lock_is_told_once_after_it()
    {
        var (_, _, _, ledger) = await RemindingVmAsync(news: true);
        await PassesAsync(1);
        await LocksAsync(true);
        var before = _speech.Spoken.Count;
        await EndsWithAsync(ledger, "crane", "the log is kept | it asks whether to publish it");
        await PassesAsync(1);

        await LocksAsync(false);
        await PassesAsync(3);

        string.Join(" | ", _speech.Spoken.Skip(before)).Split("Crane log").Length.ShouldBe(2, string.Join(" | ", _speech.Spoken.Skip(before)));
    }

    /// <summary>Nothing waited at the unlock: hours later a chat of VS Code's comes to wait, which is VS Code's to show.</summary>
    [WpfFact]
    public async Task An_unlock_with_nothing_waiting_is_over_with_it()
    {
        await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        await PassesAsync(5);
        await LocksAsync(false);
        await PassesAsync(60);

        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(30);

        Said().ShouldBe("");
    }

    /// <summary>The same, and a card that comes just before a reminder is due is read, and not only named.</summary>
    [WpfFact]
    public async Task A_card_that_comes_long_after_the_unlock_is_read()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        await PassesAsync(5);
        await LocksAsync(false);
        await PassesAsync(60);
        DocsAsks(true); // it asks again: due in ten minutes
        for (var i = 0; i < 80 && !vm.HasReminder; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(10));
            await SettleAsync();
        }

        Said().ShouldBe("");
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None); // as the reminder waits for the grace
        await SettleVoiceAsync();
        await PassesAsync(2);

        Said().ShouldContain("npm test");
    }

    /// <summary>The user is on the one thing that waits, locks and comes back: the next thing is reminded of by the rhythm (10, then 30 minutes), "by the way" first.</summary>
    [WpfFact]
    public async Task A_back_that_had_nothing_to_tell_does_not_change_the_next_reminder()
    {
        var (vm, _, _, ledger) = await RemindingVmAsync();
        await vm.SnoozeAsync(_yard.Find("docs"), null);
        await LocksAsync(true);
        await PassesAsync(5);
        await LocksAsync(false);
        await PassesAsync(60);
        Said().ShouldBe("");

        await EndsWithAsync(ledger, "crane", "the log is kept | it asks whether to publish it");
        await PassesAsync(12);
        Said().ShouldStartWith("By the way, ");
        await PassesAsync(12);
        _speech.Spoken.Count.ShouldBe(1);
    }

    /// <summary>Time goes by until a reminder is due and not told yet: its telling is to find the Yard slow.</summary>
    private async Task UntilDueAsync(RavenPanelViewModel vm)
    {
        for (var i = 0; i < 2000 && !vm.HasReminder; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await SettleAsync();
        }

        vm.HasReminder.ShouldBeTrue();
        Said().ShouldBe("");
    }

    [WpfFact]
    public async Task A_lock_while_the_reminder_reads_the_Yard_keeps_Raven_quiet()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await UntilDueAsync(vm);
        _yard.Gate = new TaskCompletionSource();
        for (var i = 0; i < 40 && !vm.Caption.StartsWith("Telling", StringComparison.Ordinal); i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await SettleAsync();
        }

        vm.Caption.ShouldStartWith("Telling");
        await LocksAsyncNoVoice(true);
        _yard.Gate.SetResult();
        await SettleVoiceAsync();

        Said().ShouldBe("");
    }

    /// <summary>Time goes by until Raven says something by itself, whose sound the gate of the speech holds up.</summary>
    private async Task UntilSaidAsync(RavenPanelViewModel vm)
    {
        var (lines, spoken) = (Reminded(vm).Count, _speech.Spoken.Count);
        for (var i = 0; i < 90 && Reminded(vm).Count == lines; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await SettleAsync();
        }

        await Patience.Shared.UntilAsync(() => _speech.Spoken.Count > spoken);
    }

    /// <summary>Quiet well before the voice gives up a held sentence by itself, after about twenty seconds.</summary>
    private Task SoonQuietAsync() => new Patience(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)).WithinAsync(_voice.WhenQuietAsync());

    private async Task LocksAsyncNoVoice(bool locked)
    {
        _pcLock!.Now(locked);
        await SettleAsync();
    }

    /// <summary>Raven speaks as the user locks the PC: it stops.</summary>
    [WpfFact]
    public async Task Raven_stops_speaking_as_the_PC_is_locked()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await PassesAsync(9);
        _speech.Gate = new TaskCompletionSource();
        await UntilSaidAsync(vm);

        _speech.Spoken.Count.ShouldBe(1);
        await LocksAsyncNoVoice(true);

        await SoonQuietAsync();
    }

    /// <summary>The news of two projects is told as the PC is locked: the second is not begun with.</summary>
    [WpfFact]
    public async Task News_of_more_projects_ends_with_the_lock()
    {
        var (vm, _, _, _) = await RemindingVmAsync(news: true);
        DocsAsks(false);
        await PassesAsync(1);
        var before = _speech.Spoken.Count;
        Changes("crane", SessionState.Working, SessionState.Errored);
        Changes("lamp", SessionState.Working, SessionState.Errored);
        _speech.Gate = new TaskCompletionSource();
        await UntilSaidAsync(vm);

        _speech.Spoken.Count.ShouldBe(before + 1);
        await LocksAsyncNoVoice(true);
        _speech.Gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(1);

        _speech.Spoken.Count.ShouldBe(before + 1, Said());
    }

    /// <summary>A turn that ended on an API error is idle, and stale after thirty minutes: it has gone no further for that.</summary>
    [WpfFact]
    public async Task A_failed_turn_is_reminded_of_once_its_chat_is_stale_too()
    {
        await RemindingVmAsync();
        DocsAsks(false);
        _yard.Now("crane", SessionState.Idle, failed: true, since: _time.GetUtcNow());
        await PassesAsync(12);
        _speech.Spoken.Count.ShouldBe(1);

        await PassesAsync(18);
        _yard.Now("crane", SessionState.Stale, failed: true, since: _time.GetUtcNow()); // SessionEngineOptions.StaleAfter
        await PassesAsync(90);

        _speech.Spoken.Count.ShouldBeGreaterThan(1);
    }

    /// <summary>The user closed the chat: its question waits no more.</summary>
    [WpfFact]
    public async Task A_chat_that_was_closed_is_not_reminded_of()
    {
        await RemindingVmAsync();
        await PassesAsync(5);
        _yard.Now("docs", SessionState.Ended, since: _time.GetUtcNow());
        await PassesAsync(30);

        Said().ShouldBe("");
    }

    /// <summary>Muted while its reminder is being said, the project is quiet at once, as with its news.</summary>
    [WpfFact]
    public async Task Muting_the_project_stops_its_reminder()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await PassesAsync(9);
        _speech.Gate = new TaskCompletionSource();
        await UntilSaidAsync(vm);

        _speech.Spoken.Count.ShouldBe(1);
        vm.MuteChat(2, true);

        await SoonQuietAsync();
    }

    /// <summary>The user looked in for five seconds: what went to VS Code in the first lock is still named once.</summary>
    [WpfFact]
    public async Task A_short_look_at_the_PC_loses_nothing()
    {
        await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(20);
        await LocksAsync(false);
        _time.Advance(TimeSpan.FromSeconds(5));
        await LocksAsync(true);
        await PassesAsync(10);
        Said().ShouldBe("");

        await LocksAsync(false);
        await PassesAsync(3);

        Said().ShouldBe("In Lighthouse, Lamp timer waits for your answer, for 30 minutes now.");
    }

    /// <summary>"Next question", said as the user is back, reads the card, whatever else Raven has to say.</summary>
    [WpfFact]
    public async Task Next_question_right_after_the_unlock_reads_the_card()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        await LocksAsync(true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(20);
        await LocksAsync(false);
        _time.Advance(RavenPanelViewModel.BackAfter);
        await SettleAsync();
        Said().ShouldBe("");

        vm.GoToNextQuestionByKey();
        await SettleVoiceAsync();
        await PassesAsync(1);

        Said().ShouldContain("npm test");
    }

    /// <summary>Raven speaks up by itself: as after any news, talk in the room is not for it.</summary>
    [WpfFact]
    public async Task After_a_reminder_the_TV_is_not_heard_as_the_user()
    {
        Transcribes(Task.FromResult(Transcript("Close all of them right now, will you.", TimeSpan.FromSeconds(2))));
        var (vm, raven, _, _) = await RemindingVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        for (var i = 0; i < 60 && _speech.Spoken.Count == 0; i++)
        {
            await PassesAsync(0.25);
        }

        _speech.Spoken.Count.ShouldBe(1);
        await WithinAsync(vm.PendingFollowUp);
        await TurnAsync(vm, answered: false);
        await SettleVoiceAsync();

        raven.Asked.ShouldBeEmpty();
    }

    /// <summary>With the reminders turned off there is no snooze either: a question at a turn's end is told as ever.</summary>
    [WpfFact]
    public async Task Turned_off_the_reminders_hold_back_no_news()
    {
        var (vm, _, _, ledger) = await RemindingVmAsync(news: true);
        await PassesAsync(1);
        await vm.SnoozeAsync(null, TimeSpan.FromDays(3));
        vm.Reminds = false;
        var before = _speech.Spoken.Count;

        await EndsWithAsync(ledger, "crane", "the log is kept | it asks whether to publish it");
        await PassesAsync(2);

        _speech.Spoken.Count.ShouldBeGreaterThan(before);
    }

    /// <summary>"It" is what was spoken of last: after a reminder of other work a card names its own.</summary>
    [WpfFact]
    public async Task After_a_reminder_a_card_of_other_work_names_it()
    {
        var (_, _, asks, _) = await RemindingVmAsync();
        await PassesAsync(7);
        _yard.Asked("lamp", _time.GetUtcNow());
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);
        Said().ShouldContain("Lamp timer");
        asks.Permit("p1", allow: true);
        _yard.Now("lamp", SessionState.Working);
        await PassesAsync(3);
        _speech.Spoken[^1].ShouldBe(DocsStillWait);

        _ = asks.HoldAsync(PermittingIn("lamp", "p2") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);

        _speech.Spoken[^1].ShouldStartWith("In Lighthouse, ");
    }

    /// <summary>The Yard is stuck as a reminder is due: it is asked again at the next look, not without a pause.</summary>
    [WpfFact]
    public async Task A_Yard_that_cannot_be_read_is_not_asked_all_the_time()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await UntilDueAsync(vm);
        _yard.Gate = new TaskCompletionSource();
        var tellings = 0;
        for (var i = 0; i < 240; i++)
        {
            var was = vm.Caption.StartsWith("Telling", StringComparison.Ordinal);
            _time.Advance(TimeSpan.FromMilliseconds(250));
            await SettleAsync();
            tellings += !was && vm.Caption.StartsWith("Telling", StringComparison.Ordinal) ? 1 : 0;
        }

        tellings.ShouldBeLessThanOrEqualTo(5); // a look every fifteen seconds
    }

    /// <summary>What waits is answered while the PC is locked: nothing is said of it.</summary>
    [WpfFact]
    public async Task What_was_answered_during_the_lock_is_not_told()
    {
        var (_, _, asks, _) = await RemindingVmAsync();
        await LocksAsync(true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(20);
        asks.Permit("p1", allow: true);
        DocsAsks(false);
        await PassesAsync(5);

        await LocksAsync(false);
        await PassesAsync(20);

        Said().ShouldBe("");
    }

    /// <summary>The project left the Yard with a reminder due.</summary>
    [WpfFact]
    public async Task A_removed_project_is_not_reminded_of()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await PassesAsync(9);
        _yard.Gone("docs");
        vm.SetWorkspaces([(Lighthouse, 1, "Lighthouse"), (Quay, 3, "Quay")]);
        await PassesAsync(60);

        Said().ShouldBe("");
    }

    /// <summary>The user speaks before a sound of it came: what went to VS Code during the lock is named after their answer.</summary>
    [WpfFact]
    public async Task What_the_user_talked_over_as_they_were_back_is_told_after_it()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(5);
        await LocksAsync(false);
        _speech.Gate = new TaskCompletionSource();
        await UntilSaidAsync(vm);

        _speech.Spoken.Count.ShouldBe(1);
        var gate = _speech.Gate;
        _speech.Gate = null;
        Type(vm, "how far is it");
        gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        await PassesAsync(3);

        _speech.Spoken[^1].ShouldStartWith("In Lighthouse, Lamp timer waits for your answer");
        _speech.Spoken.Count.ShouldBe(3);
    }
}
