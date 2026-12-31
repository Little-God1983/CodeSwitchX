using System.IO;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#538: what a lock cuts off, and what the user hears once as they are back.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private string SaidFrom(int before) => string.Join(" | ", _speech.Spoken.Skip(before));

    /// <summary>Two failures are told, the PC is locked as the first is said, and unlocked half a minute later: the second is named once.</summary>
    [WpfFact]
    public async Task News_cut_by_a_short_lock_is_told_once_after_it()
    {
        var (vm, _, _, _) = await RemindingVmAsync(news: true);
        DocsAsks(false);
        await PassesAsync(1);
        Changes("crane", SessionState.Working, SessionState.Errored);
        Changes("lamp", SessionState.Working, SessionState.Errored);
        _speech.Gate = new TaskCompletionSource();
        await UntilSaidAsync(vm);
        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        var before = _speech.Spoken.Count;
        await PassesAsync(0.25);
        await LocksAsync(false);
        await PassesAsync(3);

        SaidFrom(before).Split("Lamp timer").Length.ShouldBe(2, SaidFrom(before));
        SaidFrom(before).Split("Crane log").Length.ShouldBe(2, SaidFrom(before));
    }

    /// <summary>Snoozed right as they are back: an hour later a chat of VS Code's comes to wait, which is VS Code's to show.</summary>
    [WpfFact]
    public async Task A_snooze_as_the_user_is_back_ends_the_back()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await LocksAsync(true);
        await PassesAsync(20);
        await LocksAsync(false);
        _time.Advance(RavenPanelViewModel.BackAfter);
        await SettleAsync();
        vm.HasReminder.ShouldBeTrue();
        await vm.SnoozeAsync(null, TimeSpan.FromHours(1));
        DocsAsks(false);
        await PassesAsync(65);
        Said().ShouldBe("");

        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(30);

        Said().ShouldBe("");
    }

    /// <summary>The user talks with Raven as they are back, and answers what waited meanwhile: the back is over.</summary>
    [WpfFact]
    public async Task What_was_answered_before_the_back_was_told_ends_it()
    {
        var (vm, raven, _, _) = await RemindingVmAsync();
        await LocksAsync(true);
        await PassesAsync(20);
        await LocksAsync(false);
        raven.Gate = new TaskCompletionSource();
        Type(vm, "how far is it");
        await SettleAsync();
        _time.Advance(RavenPanelViewModel.BackAfter);
        await SettleAsync();
        DocsAsks(false);
        for (var i = 0; i < 4; i++)
        {
            _time.Advance(RavenPanelViewModel.RemindersLookEvery);
            await SettleAsync();
        }

        raven.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        await PassesAsync(60);
        var before = _speech.Spoken.Count;

        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(30);

        SaidFrom(before).ShouldBe("");
    }

    /// <summary>Only the card is read as they are back; "I'm on it" is for that, not for what was not named as its project was on screen or muted.</summary>
    [WpfFact]
    public async Task On_it_after_the_card_is_not_for_what_was_not_named()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        await LocksAsync(true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(20);
        vm.MuteChat(2, true);
        await LocksAsync(false);
        await PassesAsync(1);
        Said().ShouldContain("npm test");
        Said().ShouldNotContain("Docs pass");

        var answer = await vm.SnoozeAsync(null, null);
        vm.MuteChat(2, false);
        asks.Permit("p1", allow: true);
        var before = _speech.Spoken.Count;
        await PassesAsync(90);

        SaidFrom(before).ShouldContain("Docs pass", customMessage: answer);
    }

    /// <summary>"Next question", and the PC is locked before a sound of it came: the card is not read to an empty room.</summary>
    [WpfFact]
    public async Task A_card_asked_for_is_not_read_behind_the_lock()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);
        var before = _speech.Spoken.Count;
        _speech.Gate = new TaskCompletionSource();
        vm.GoToNextQuestionByKey();
        for (var i = 0; i < 40 && _speech.Spoken.Count == before; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(500));
            await SettleAsync();
        }

        await Patience.Shared.UntilAsync(() => _speech.Spoken.Count > before);
        _speech.Spoken.Count.ShouldBe(before + 1);
        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(5);

        _speech.Spoken.Count.ShouldBe(before + 1, SaidFrom(before));
    }

    private async Task<(RavenPanelViewModel Vm, FakeBrain Raven, ChatLedger Ledger)> FollowingVmAsync(string report)
    {
        _remindersFile = new RemindersFile(Path.Combine(Path.GetTempPath(), $"csx-none-{Guid.NewGuid():N}?", "reminders.json"));
        _pcLock = new FakePcLock();
        var (vm, raven, ledger) = await MissionsVmAsync();
        raven.Answer = Answers(Gives("docs", "publish the pages", "On it."), Says(report));
        await AsksInAsync(vm, 2, "have the docs published");
        await SettleVoiceAsync();
        return (vm, raven, ledger);
    }

    /// <summary>What Raven follows ended on a question behind the lock: its report says so, and that is once.</summary>
    [WpfFact]
    public async Task What_a_report_told_as_the_user_is_back_is_not_named_again()
    {
        var (vm, _, ledger) = await FollowingVmAsync("The docs are published. Docs pass asks whether to tell the others.");
        await LocksAsync(true);
        var before = _speech.Spoken.Count;
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online | it asks whether to tell the others");
        await PassesAsync(10);
        SaidFrom(before).ShouldBe("");
        await LocksAsync(false);
        await PassesAsync(5);

        SaidFrom(before).Split("Docs pass").Length.ShouldBe(2, SaidFrom(before));
    }

    /// <summary>The report the user asked for is cut by the lock before a sound of it: they hear it as they are back.</summary>
    [WpfFact]
    public async Task A_report_cut_by_the_lock_is_told_after_it()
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

        await Patience.Shared.UntilAsync(() => _speech.Spoken.Count == before + 1); // the voice begins on a thread of its own, which a busy machine keeps waiting
        await LocksAsyncNoVoice(true);
        var gate = _speech.Gate;
        _speech.Gate = null;
        gate.SetResult();
        await SettleVoiceAsync();
        await PassesAsync(0.5);
        var cut = _speech.Spoken.Count;
        await LocksAsync(false);
        await PassesAsync(5);

        SaidFrom(cut).ShouldNotBe("");
    }

    /// <summary>Named as they were back, a chat of VS Code's can be taken over.</summary>
    [WpfFact]
    public async Task On_it_after_the_back_names_a_chat_of_VS_Code()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(20);
        await LocksAsync(false);
        await PassesAsync(1);
        Said().ShouldContain("Lamp timer");

        (await vm.SnoozeAsync(null, null)).ShouldNotStartWith("Nothing");
    }

    /// <summary>An answer in the making as the PC is locked.</summary>
    [WpfFact]
    public async Task An_answer_in_the_making_is_not_said_behind_the_lock()
    {
        var (vm, raven, _, _) = await RemindingVmAsync();
        raven.Gate = new TaskCompletionSource();
        Type(vm, "how far is it");
        await SettleAsync();
        await LocksAsyncNoVoice(true);
        raven.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        Said().ShouldBe("");
    }

    /// <summary>"Next question" said in the first seconds after the unlock: the card just read is not named again.</summary>
    [WpfFact]
    public async Task A_card_read_right_after_the_unlock_is_not_named_again()
    {
        var (vm, _, asks, _) = await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(20);
        await LocksAsync(false);
        _time.Advance(TimeSpan.FromSeconds(4));
        await SettleVoiceAsync();
        vm.GoToNextQuestionByKey();
        await SettleVoiceAsync();
        await PassesAsync(2);

        Said().ShouldBe("In Lighthouse, Lamp timer wants to run npm test.");
    }

    /// <summary>The Yard is stuck as the user is back: what went to VS Code behind the lock is named once it can be read.</summary>
    [WpfFact]
    public async Task A_Yard_that_cannot_be_read_as_the_user_is_back_loses_nothing()
    {
        await RemindingVmAsync();
        DocsAsks(false);
        await LocksAsync(true);
        _yard.Now("lamp", SessionState.Waiting, needsYou: true, since: _time.GetUtcNow());
        await PassesAsync(20);
        await LocksAsync(false);
        _yard.Gate = new TaskCompletionSource();
        for (var i = 0; i < 30; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await SettleAsync();
        }

        _yard.Gate.SetResult();
        _yard.Gate = null;
        await SettleVoiceAsync();
        await PassesAsync(3);

        Said().ShouldContain("Lamp timer");
    }

    /// <summary>The time of one thing is said while everything is snoozed for longer: it is reminded of then.</summary>
    [WpfFact]
    public async Task One_thing_snoozed_for_ten_minutes_comes_back_out_of_a_long_snooze()
    {
        var (vm, _, _, _) = await RemindingVmAsync();
        await vm.SnoozeAsync(null, TimeSpan.FromHours(3));
        (await vm.SnoozeAsync(_yard.Find("docs"), TimeSpan.FromMinutes(20))).ShouldContain("for 20 minutes");
        await PassesAsync(30);

        Said().ShouldContain("Docs pass");
    }

    /// <summary>A turn that ended on an API error, reminded of once; the app is restarted: that the turn failed is not saved with the chat (SessionSnapshot.TurnFailed), the ledger has it.</summary>
    [WpfFact]
    public async Task A_failed_turn_is_reminded_of_after_a_restart_too()
    {
        var folder = Directory.CreateTempSubdirectory("csx-reminders-").FullName;
        _pcLock = new FakePcLock();
        _remindersFile = new RemindersFile(Path.Combine(folder, "reminders.json"));
        var (vm, _, _, ledger) = await BriefedVmAsync();
        Outcomes(("crane", "the log could not be kept"));
        var ended = _time.GetUtcNow();
        _yard.Now("crane", SessionState.Idle, failed: true, since: ended);
        var chat = ChatNewsTests.Chat("crane", SessionState.Working, ended) with { WorkspaceId = Quay, HookSeen = true };
        _bus.Publish(new SessionChanged(chat, chat with { State = SessionState.Idle, StateSince = ended, TurnFailed = true }));
        _time.Advance(ChatLedger.Settle);
        await Until(() => ledger.Of("crane")?.Kind == LedgerKind.Failed);
        await PassesAsync(12);
        _speech.Spoken.Count.ShouldBe(1);

        await _remindersFile.FlushAsync();
        vm.Dispose();
        ledger.Dispose();
        _ledgerStore.Stored.Clear();
        _ledgerStore.Stored.AddRange(_ledgerStore.Saved);
        _remindersFile = new RemindersFile(Path.Combine(folder, "reminders.json"));
        _time.Advance(TimeSpan.FromMinutes(1));
        _yard.Now("crane", SessionState.Idle, failed: false, since: ended);
        await BriefedVmAsync(again: true);
        await PassesAsync(90);

        _speech.Spoken.Count.ShouldBeGreaterThan(1);
    }

    /// <summary>A build started the app while nobody was there.</summary>
    [WpfFact]
    public async Task Started_behind_the_lock_Raven_is_quiet_until_the_user_is_back()
    {
        _lockedAtStart = true;
        await RemindingVmAsync();
        await PassesAsync(60);
        Said().ShouldBe("");

        await LocksAsync(false);
        await PassesAsync(1);

        Said().ShouldContain("Docs pass");
    }
}
