using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #486: the news and the catch-up tell what the chat ledger has of a chat's turn, as the app builds the panel: nobody is asked for
/// it at the moment of speaking. The ledger's teller is another than the news's, which is left the remark on the other chats.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private readonly FakeBrain _ledgerTeller = new();
    private ChatAsks? _ledgerAsks;

    /// <summary>Three windows, each with a chat, and a ledger; the user is in chat 1, CodeSwitchX's, where "b" and "b2" run.</summary>
    private async Task<(RavenPanelViewModel Vm, IChatLedger Ledger)> LedgerVmAsync(IChatLedger? ledger = null, bool teller = true)
    {
        string[] workspaces = ["CodeSwitchX", "ContentAutomatorX", "DiffusionNexus"];
        _yard.Show("b", workspaces[0], "Task b");
        _yard.Show("b2", workspaces[0], "Task b2");
        _yard.Show("a", workspaces[1], "Task a");
        _yard.Show("a2", workspaces[1], "Task a2");
        _yard.Show("c", workspaces[2], "Task c");
        ledger ??= new ChatLedger(_bus, _ledgerTeller, new FakeLedgerStore(), _time, path => new LastTurn($"do {path}", "Done.", null), _ => false,
            NullLogger<ChatLedger>.Instance);
        var news = new ChatNews(_bus, _yard, _time, _ => new LastTurn(null, "Done.", null));
        _ledgerAsks = new ChatAsks(_bus, _time) { Takes = _ => true };
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, news, teller ? _teller : null, asks: _ledgerAsks, yard: _yard, sounds: _sounds, picks: _picks,
            cues: new ChatSoundCues(_bus, news, _time), ledger: ledger);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        _time.Advance(TimeSpan.FromSeconds(1)); // the chats' changes come after the app started
        vm.SetWorkspaces([.. workspaces.Select((w, i) => (FakeYardDirectory.WorkspaceOf(w), i + 1, w))]);
        vm.SelectedChat = ChatNumbered(vm, 1);
        return (vm, ledger);
    }

    /// <summary>The ledger's teller says this of each chat's turn, whichever turns share a question.</summary>
    private void Outcomes(params (string Id, string Said)[] outcomes) => _ledgerTeller.Answer = question =>
        [new BrainText(string.Join('\n', question.Split('\n').Where(l => l.Contains("Asked: \"do "))
            .Select((l, i) => $"{i + 1}. {outcomes.Single(o => l.Contains($"\"do {o.Id}.jsonl\"")).Said}")))];

    private static ChatLedgerEntry Entry(string id, DateTimeOffset at, string? outcome, string? ask = null) =>
        new(id, FakeYardDirectory.WorkspaceOf("CodeSwitchX"), LedgerKind.Finished, at, null, outcome, ask);

    /// <summary>The grace passes and the news is being told: its card is written, and the telling has come to what it waits for.</summary>
    private async Task TellingAsync(RavenPanelViewModel vm)
    {
        await Until(() => vm.State == RavenState.Idle);
        var cards = vm.Log.Count(e => e.Kind == RavenLogKind.News);
        _time.Advance(vm.Traffic.WaitBeforeTelling);
        await Until(() => vm.Log.Count(e => e.Kind == RavenLogKind.News) > cards);
        await SettleAsync();
    }

    private string Said() => string.Join(" ", _speech.Spoken);

    [WpfFact]
    public async Task A_finished_chat_is_told_with_the_ledger_s_entry_and_the_news_teller_is_not_asked()
    {
        Outcomes(("b", "the tests pass | it asks whether to merge PR 12"));
        var (vm, _) = await LedgerVmAsync();

        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX finished: the tests pass; it asks whether to merge PR 12.");
        vm.Log[^1].Text.ShouldBe("Chat CodeSwitchX finished: the tests pass; it asks whether to merge PR 12.");
        _ledgerTeller.Asked.ShouldHaveSingleItem();
        _teller.Asked.ShouldBeEmpty();
        _teller.WarmUps.ShouldBe(0, "nothing of the news waits for it");
    }

    [WpfFact]
    public async Task A_chat_s_line_waits_for_an_entry_still_in_the_making()
    {
        Outcomes(("b", "the tests pass"));
        _ledgerTeller.Gate = new TaskCompletionSource();
        var (vm, _) = await LedgerVmAsync();
        Changes("b", SessionState.Working, SessionState.Idle);
        await TellingAsync(vm);

        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
        vm.Caption.ShouldBe("Telling chat news…");
        _ledgerTeller.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX finished: the tests pass.");
    }

    /// <summary>The wait is counted from the telling's start, for all its lines together, not for each.</summary>
    [WpfFact]
    public async Task Chats_whose_entries_take_too_long_are_told_without_them()
    {
        _ledgerTeller.Gate = new TaskCompletionSource();
        var (vm, _) = await LedgerVmAsync();
        Changes("b", SessionState.Working, SessionState.Idle);
        Changes("b2", SessionState.Working, SessionState.Errored);
        await TellingAsync(vm);

        _time.Advance(RavenPanelViewModel.LedgerWait - TimeSpan.FromMilliseconds(1));
        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
        _time.Advance(TimeSpan.FromMilliseconds(1));
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX failed. Chat CodeSwitchX finished.");
        _teller.Asked.ShouldBeEmpty("the news teller does not stand in for the ledger's");
    }

    [WpfFact]
    public async Task A_chat_the_ledger_s_teller_failed_on_is_told_without_an_outcome()
    {
        _ledgerTeller.FailsBeforeSent = true;
        var (vm, _) = await LedgerVmAsync();

        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX finished.");
        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Warning);
    }

    /// <summary>No turn ended with it, so the ledger has nothing of it: what came of the last one is not what failed.</summary>
    [WpfFact]
    public async Task A_chat_whose_claude_goes_after_its_turn_is_told_as_failed_without_that_turn_s_outcome()
    {
        Outcomes(("b", "the tests pass"));
        var (vm, _) = await LedgerVmAsync();
        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Changes("b", SessionState.Idle, SessionState.Errored);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX finished: the tests pass. Chat CodeSwitchX failed.");
        _ledgerTeller.Asked.ShouldHaveSingleItem();
    }

    [WpfFact]
    public async Task Two_chats_are_told_each_with_its_own_outcome_the_most_pressing_first()
    {
        Outcomes(("b", "the tests pass | it asks whether to merge"), ("b2", "the build broke on a missing file"));
        var (vm, _) = await LedgerVmAsync();

        Changes("b", SessionState.Working, SessionState.Idle);
        Changes("b2", SessionState.Working, SessionState.Errored);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX failed: the build broke on a missing file. Chat CodeSwitchX finished: the tests pass; it asks whether to merge.");
        _ledgerTeller.Asked.ShouldHaveSingleItem().ShouldContain("exactly 2 lines,");
    }

    /// <summary>What is known is said, and does not wait for another chat's entry; each line's turn is asked for by its own time.</summary>
    [WpfFact]
    public async Task A_line_whose_entry_is_there_is_said_while_the_next_one_s_is_still_made()
    {
        var ledger = Substitute.For<IChatLedger>();
        var slow = new TaskCompletionSource<ChatLedgerEntry?>();
        var (vm, _) = await LedgerVmAsync(ledger);
        var failed = _time.GetUtcNow();
        Changes("b2", SessionState.Working, SessionState.Errored);
        _time.Advance(TimeSpan.FromMilliseconds(100));
        var finished = _time.GetUtcNow();
        Changes("b", SessionState.Working, SessionState.Idle);
        ledger.EntryAsync("b2", failed, Arg.Any<CancellationToken>()).Returns(Entry("b2", failed, "the build broke"));
        ledger.EntryAsync("b", finished, Arg.Any<CancellationToken>()).Returns(slow.Task);

        await TellingAsync(vm);
        await Until(() => _speech.Spoken.Count == 1);
        Said().ShouldBe("Chat CodeSwitchX failed: the build broke.");
        slow.SetResult(Entry("b", finished, null, "it asks which branch to use"));
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX failed: the build broke. Chat CodeSwitchX finished: it asks which branch to use.");
    }

    [WpfFact]
    public async Task The_other_waiting_chats_are_all_the_news_teller_is_asked_about()
    {
        Outcomes(("b", "the tests pass"), ("a", "the docs build"));
        _teller.Answer = _ => [new BrainText("R. ContentAutomatorX finished too.")];
        var (vm, _) = await LedgerVmAsync();

        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX finished: the tests pass. ContentAutomatorX finished too.");
        var question = _teller.Asked.ShouldHaveSingleItem();
        question.ShouldBe(RavenPanelViewModel.SummaryPrompt("News of the chats", [], [new WaitingChat("a", "ContentAutomatorX", "finished", new object())]));
        question.ShouldNotContain("exactly");
        question.ShouldNotContain("the tests pass");
    }

    /// <summary>The remark comes after the chat's line, which is said while the teller is still at it; a press then leaves the line heard.</summary>
    [WpfFact]
    public async Task The_chat_s_line_does_not_wait_for_the_remark()
    {
        Outcomes(("b", "the tests pass"), ("a", "the docs build"));
        _teller.Gate = new TaskCompletionSource();
        var (vm, _) = await LedgerVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("b", SessionState.Working, SessionState.Idle);
        await TellingAsync(vm);

        await Until(() => _speech.Spoken.Count == 1);
        Said().ShouldBe("Chat CodeSwitchX finished: the tests pass.");
        _teller.Asked.ShouldHaveSingleItem();
        vm.PressMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);

        vm.Log.Single(e => e.Kind == RavenLogKind.Raven).Text.ShouldBe("Chat CodeSwitchX finished: the tests pass.");
    }

    [WpfFact]
    public async Task A_chat_that_needs_the_user_is_told_with_its_notification_and_no_entry_is_asked_for()
    {
        var ledger = Substitute.For<IChatLedger>();
        var (vm, _) = await LedgerVmAsync(ledger);

        Changes("b", SessionState.Working, SessionState.Waiting, "Claude needs your permission to use Bash");
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX needs you: Claude needs your permission to use Bash.");
        await ledger.DidNotReceiveWithAnyArgs().EntryAsync(default!, default, default);
        _teller.Asked.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task A_catch_up_tells_the_entries_made_while_the_user_was_away_and_asks_nobody()
    {
        Outcomes(("a", "the docs build | it asks whether to publish them"), ("a2", "the export stopped on a full disk"));
        var (vm, ledger) = await LedgerVmAsync();
        vm.CatchUp = true;
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("a2", SessionState.Working, SessionState.Errored);
        await GraceAsync(vm);
        await Until(() => ChatNumbered(vm, 2).Unread == 2 && ledger.Entries.Count == 2);
        _time.Advance(TimeSpan.FromMinutes(5));
        _ledgerTeller.Asked.Clear();
        _speech.Spoken.ShouldBeEmpty();

        vm.SelectedChat = ChatNumbered(vm, 2);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat ContentAutomatorX failed: the export stopped on a full disk. "
            + "Chat ContentAutomatorX finished: the docs build; it asks whether to publish them.");
        _teller.Asked.ShouldBeEmpty();
        _teller.WarmUps.ShouldBe(0);
        _ledgerTeller.Asked.ShouldBeEmpty("the turns were summed up when they ended");
    }

    /// <summary>The user takes the floor while the telling waits: it ends at once, without the entry and without its time running out.</summary>
    [WpfFact]
    public async Task A_telling_stopped_while_it_waits_for_an_entry_says_nothing_and_leaves_the_news_unread()
    {
        _ledgerTeller.Gate = new TaskCompletionSource();
        var (vm, ledger) = await LedgerVmAsync();
        vm.IsOpen = false; // collapsed, news counts as unread until it is heard
        Changes("b", SessionState.Working, SessionState.Idle);
        await TellingAsync(vm);

        vm.PressMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);
        _ledgerTeller.Gate.SetResult();
        await Until(() => ledger.Entries.Count == 1);

        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Raven);
        ChatNumbered(vm, 1).Unread.ShouldBe(1);
    }

    [WpfFact]
    public async Task What_the_ledger_had_said_is_read_once_it_is_heard()
    {
        Outcomes(("b", "the tests pass"));
        var (vm, _) = await LedgerVmAsync();
        vm.IsOpen = false;

        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await SettleVoiceAsync();
        await WithinAsync(vm.PendingHeardCheck);

        Said().ShouldNotBeEmpty();
        ChatNumbered(vm, 1).Unread.ShouldBe(0);
    }

    /// <summary>The ledger has what the teller was started for; what is left to it in advance is a long command.</summary>
    [WpfFact]
    public async Task Only_a_long_command_warms_the_news_teller()
    {
        Outcomes(("b", "the tests pass"), ("a", "the docs build"));
        var (vm, _) = await LedgerVmAsync();
        vm.CatchUp = true;
        vm.PressMic(TalkInput.MicButton); // the floor is busy: the news waits

        Changes("b", SessionState.Working, SessionState.Idle);
        Changes("a", SessionState.Working, SessionState.Idle);
        vm.SelectedChat = ChatNumbered(vm, 2); // whose news waits
        vm.SelectedChat = ChatNumbered(vm, 1);
        await SettleAsync();
        _teller.WarmUps.ShouldBe(0);

        _ = _ledgerAsks!.HoldAsync(PermittingIn("b", "p1") with { Permission = new ChatPermission("PowerShell", "run a command", LongCommand, null) },
            CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.Permission));
        _teller.WarmUps.ShouldBe(1);
    }

    [WpfFact]
    public async Task Without_a_news_teller_the_lines_wait_for_their_entries_all_the_same()
    {
        Outcomes(("b", "the tests pass"));
        _ledgerTeller.Gate = new TaskCompletionSource();
        var (vm, _) = await LedgerVmAsync(teller: false);
        Changes("b", SessionState.Working, SessionState.Idle);
        await TellingAsync(vm);

        _ledgerTeller.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        Said().ShouldBe("Chat CodeSwitchX finished: the tests pass.");
    }
}
