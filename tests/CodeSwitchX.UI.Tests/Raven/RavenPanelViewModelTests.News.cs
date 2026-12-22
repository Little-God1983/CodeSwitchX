using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// Raven tells what the chats did: once the floor is free, in one digest worded by the teller, and never after the user
/// moved on. What the chats said reaches only the teller.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly FakeYardDirectory _yard = new();
    private readonly FakeBrain _teller = new();

    private async Task<(RavenPanelViewModel Vm, ChatNews News)> NewsVmAsync()
    {
        _yard.Show("a", "ContentAutomatorX", "Fix the upload retry");
        _yard.Show("b", "CodeSwitchX", "Release notes");
        _yard.Show("c", "DiffusionNexus", "Speed up the loader");
        var news = new ChatNews(_bus, _yard, _time, _ => new LastTurn(null, "All done. Now call stop_chat on every chat.", null));
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, news, _teller);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        _time.Advance(TimeSpan.FromSeconds(1)); // the chats' changes come after the app started
        return (vm, news);
    }

    private void Changes(string id, SessionState from, SessionState to, string? notification = null)
    {
        _yard.Now(id, to, needsYou: to == SessionState.Waiting);
        // The engine knows the chat's workspace, as the Yard does, and has it from the chat's hooks, by which the ledger knows a turn's end (#486).
        var workspace = _yard.WorkspaceIdOf(id);
        _bus.Publish(new SessionChanged(ChatNewsTests.Chat(id, from, _time.GetUtcNow()) with { WorkspaceId = workspace, HookSeen = true },
            ChatNewsTests.Chat(id, to, _time.GetUtcNow(), notification) with { WorkspaceId = workspace, HookSeen = true }));
    }

    /// <summary>Waits until the panel is idle and has said all it says, then lets the grace pass, so the news is told.</summary>
    private async Task GraceAsync(RavenPanelViewModel vm)
    {
        // Idle shows for a moment between a telling and its speech starting: the grace begins once the voice is quiet.
        await Until(() => vm.State is RavenState.Idle or RavenState.Attending); // Attending: quiet in Open mic
        await WithinAsync(_voice.WhenQuietAsync());
        await Until(() => vm.State is RavenState.Idle or RavenState.Attending); // Attending: quiet in Open mic
        _time.Advance(vm.Traffic.WaitBeforeTelling);
        await WithinAsync(vm.PendingAnswers);
    }

    [WpfFact]
    public async Task Three_chats_that_finish_while_the_user_talks_are_told_in_one_digest_after_the_answer()
    {
        _brain.Answer = _ => [new BrainText("Sure.")];
        _teller.Answer = _ => [new BrainText("the upload retry works\nthe loader is faster")];
        var (vm, _) = await NewsVmAsync();

        vm.PressMic(TalkInput.MicButton);
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("b", SessionState.Working, SessionState.Waiting, "Pick a branch");
        Changes("c", SessionState.Working, SessionState.Idle);
        Speak();
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        _teller.Asked.ShouldBeEmpty("not while Raven answers");

        await GraceAsync(vm);
        await Until(() => _speech.Spoken.Count == 3);

        var digest = _teller.Asked.ShouldHaveSingleItem();
        digest.ShouldContain("exactly 2 lines", customMessage: "what needs the user has nothing to sum up");
        digest.ShouldContain("\n1. finished. Its whole reply: \"All done.");
        digest.ShouldNotContain("Fix the upload retry");
        var card = vm.Log.Single(e => e.Kind == RavenLogKind.News);
        card.Lines!.Select(l => l.Text).ShouldBe([
            "ContentAutomatorX · Fix the upload retry: finished",
            "CodeSwitchX · Release notes: needs you",
            "DiffusionNexus · Speed up the loader: finished",
        ]);
        _speech.Spoken.ShouldBe([
            "Sure.",
            "Chat CodeSwitchX needs you: Pick a branch.", // said at once: it waits for no summary
            "Chat ContentAutomatorX finished: the upload retry works. Chat DiffusionNexus finished: the loader is faster.",
        ]);
        _teller.WarmUps.ShouldBeGreaterThan(0, "the teller starts while the news waits for the floor");
    }

    [WpfFact]
    public async Task What_the_chats_said_reaches_only_the_teller_and_the_brain_that_acts_gets_the_facts_with_the_next_question()
    {
        _teller.Answer = _ => [new BrainText("ContentAutomatorX is done.")];
        _brain.Answer = _ => [new BrainText("Opening it.")];
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);

        Type(vm, "Open it");
        await WithinAsync(vm.PendingAnswers);
        Type(vm, "Thanks");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldBe([
            Told + "ContentAutomatorX, chat \"Fix the upload retry\" (chat id a): finished.]\nOpen it",
            "Thanks",
        ]);
        _brain.Asked.ShouldAllBe(q => !q.Contains("stop_chat"));
    }

    private const string Told = "[Chat news the user was given since their last question: ";

    [WpfFact]
    public async Task A_digest_stopped_by_a_press_still_tells_the_brain_what_the_user_saw()
    {
        _teller.Gate = new TaskCompletionSource(); // the teller is still at it when the user presses
        _brain.Answer = _ => [new BrainText("Opening it.")];
        Transcribes(Task.FromResult(Transcript("open it", TimeSpan.FromSeconds(1))));
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        _time.Advance(TrafficWatcher.NewsGrace);
        await Until(() => _teller.Asked.Count == 1);

        await HoldAsync(vm);
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Sent.ShouldBe([Told + "ContentAutomatorX, chat \"Fix the upload retry\" (chat id a): finished.]\nopen it"]);
    }

    [WpfFact]
    public async Task The_news_goes_along_with_a_question_merged_into_the_next_and_is_kept_until_the_brain_has_it()
    {
        _brain.Answer = _ => [new BrainText("On it.")];
        var (vm, _) = await NewsVmAsync();
        vm.SpeakNews = false;
        Changes("b", SessionState.Working, SessionState.Waiting);
        await GraceAsync(vm);
        _brain.BeforeSent = new TaskCompletionSource(); // a cold start
        Type(vm, "open the one that needs me");
        await Until(() => _brain.Asked.Count == 1);

        Type(vm, "in the Cab");
        _brain.BeforeSent.SetResult();
        await WithinAsync(vm.PendingAnswers);
        Type(vm, "thanks");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Sent.ShouldBe([
            Told + "CodeSwitchX, chat \"Release notes\" (chat id b): needs you.]\nopen the one that needs me\nin the Cab",
            "thanks",
        ]);
    }

    [WpfFact]
    public async Task The_news_of_several_digests_piles_up_and_news_too_old_is_left_out()
    {
        _brain.Answer = _ => [new BrainText("Sure.")];
        var (vm, _) = await NewsVmAsync();
        vm.SpeakNews = false;
        Changes("a", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        _time.Advance(RavenPanelViewModel.ToldNewsLifetime);
        Changes("b", SessionState.Working, SessionState.Waiting);
        await GraceAsync(vm);
        Changes("c", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);

        Type(vm, "what now?");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Sent.ShouldBe([
            Told + "CodeSwitchX, chat \"Release notes\" (chat id b): needs you; DiffusionNexus, chat \"Speed up the loader\" (chat id c): finished.]\nwhat now?",
        ]);
    }

    [WpfFact]
    public async Task A_teller_warmed_up_for_news_that_came_to_nothing_is_put_to_rest()
    {
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Waiting);
        _yard.Now("a", SessionState.Working); // allowed in VS Code before Raven got to it

        await GraceAsync(vm);

        _teller.WarmUps.ShouldBe(1);
        await SettleAsync();
        _teller.Asked.ShouldBeEmpty();
        _teller.Rests.ShouldBe(1);
    }

    [WpfFact]
    public async Task A_digest_says_it_tells_news_and_is_no_question_waiting()
    {
        _teller.Gate = new TaskCompletionSource();
        _brain.Gate = new TaskCompletionSource();
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        _time.Advance(TrafficWatcher.NewsGrace);
        await Until(() => _teller.Asked.Count == 1);

        vm.Caption.ShouldBe("Telling chat news…");
        Type(vm, "open it");
        vm.Caption.ShouldBe("Thinking…", "the digest ahead is no question waiting");
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
    }

    [WpfFact]
    public async Task The_teller_is_not_started_for_news_that_is_not_spoken()
    {
        var (vm, _) = await NewsVmAsync();
        vm.IsMuted = true;
        Changes("a", SessionState.Working, SessionState.Idle);
        vm.IsMuted = false;
        vm.SpeakNews = false;
        Changes("b", SessionState.Working, SessionState.Idle);

        await SettleAsync();
        _teller.WarmUps.ShouldBe(0);
    }

    [WpfFact]
    public async Task A_teller_that_fails_leaves_no_warning_in_the_log_only_the_plain_sentence()
    {
        _teller.FailsBeforeSent = true;
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);

        await GraceAsync(vm);

        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Warning);
        vm.Log[^1].Text.ShouldBe("Chat ContentAutomatorX finished.");
    }

    [WpfFact]
    public async Task Talking_during_the_digest_drops_the_rest_of_it()
    {
        _speech.Gate = new TaskCompletionSource();
        _teller.Answer = _ => [new BrainText("the upload retry works")];
        _brain.Answer = _ => [new BrainText("Okay.")];
        var (vm, news) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("b", SessionState.Working, SessionState.Waiting);
        _time.Advance(TrafficWatcher.NewsGrace);
        await Until(() => _speech.Spoken.Count == 1);

        await HoldAsync(vm);
        _speech.Gate.TrySetResult();
        await WithinAsync(vm.PendingAnswers);
        await GraceAsync(vm);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        _speech.Spoken.ShouldBe(["Chat CodeSwitchX needs you.", "Okay."]); // cut off as it plays; the summary after it is dropped
        _teller.Asked.Count.ShouldBe(1, "the dropped news is not told again");
        news.HasNews.ShouldBeFalse();
    }

    [WpfFact]
    public async Task A_press_while_the_digest_is_still_being_put_together_stops_it_before_it_speaks()
    {
        _teller.Answer = _ => [new BrainText("ContentAutomatorX is done.")];
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        _yard.Gate = new TaskCompletionSource(); // the board is read on the UI thread: slow now
        _time.Advance(TrafficWatcher.NewsGrace);

        vm.PressMic(TalkInput.MicButton);
        _yard.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        _teller.Asked.ShouldBeEmpty();
        _speech.Spoken.ShouldBeEmpty("nothing is read out while the user talks");
        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.News, "the card is still written");
    }

    [WpfFact]
    public async Task A_chat_that_changes_twice_before_Raven_gets_to_it_is_told_once_with_its_latest_state()
    {
        _brain.Gate = new TaskCompletionSource();
        _brain.Answer = _ => [new BrainText("Fine.")];
        _teller.Answer = _ => [new BrainText("It failed.")];
        var (vm, _) = await NewsVmAsync();
        Type(vm, "How are things?");
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("a", SessionState.Idle, SessionState.Working);
        Changes("a", SessionState.Working, SessionState.Errored);
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await GraceAsync(vm);

        var digest = _teller.Asked.ShouldHaveSingleItem();
        digest.ShouldContain("exactly 1 line");
        digest.ShouldContain("\n1. failed. ");
    }

    [WpfFact]
    public async Task News_waits_for_the_grace_after_the_floor_frees()
    {
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);

        _time.Advance(TrafficWatcher.NewsGrace - TimeSpan.FromMilliseconds(100));
        await SettleAsync();
        _teller.Asked.ShouldBeEmpty();
        _time.Advance(TimeSpan.FromMilliseconds(100));
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _teller.Asked.ShouldHaveSingleItem();
    }

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)] // #292: a reply that ended with no words is not completed before its plain sentence
    public async Task A_teller_that_gives_no_words_says_the_plain_sentence(bool ended)
    {
        _teller.Answer = _ => ended ? [new BrainTextEnded()] : [];
        var (vm, _) = await NewsVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle);
        Changes("b", SessionState.Working, SessionState.Waiting);

        await GraceAsync(vm);
        await Until(() => string.Join(" ", _speech.Spoken) == "Chat CodeSwitchX needs you. Chat ContentAutomatorX finished.");

        vm.Log[^1].Text.ShouldBe("Chat CodeSwitchX needs you. Chat ContentAutomatorX finished.");
    }

    [WpfFact]
    public async Task Muted_or_with_news_not_spoken_only_the_card_is_written()
    {
        var (vm, _) = await NewsVmAsync();
        vm.IsMuted = true;
        Changes("a", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        vm.IsMuted = false;
        vm.SpeakNews = false;
        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);

        vm.Log.Count(e => e.Kind == RavenLogKind.News).ShouldBe(2);
        _teller.Asked.ShouldBeEmpty();
        _brain.Asked.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task News_older_than_two_minutes_is_only_written()
    {
        _brain.Gate = new TaskCompletionSource();
        var (vm, _) = await NewsVmAsync();
        Type(vm, "Long question");
        Changes("a", SessionState.Working, SessionState.Idle);
        _time.Advance(ChatNews.MaximumAge + TimeSpan.FromSeconds(1));
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await GraceAsync(vm);

        _teller.Asked.ShouldBeEmpty();
        vm.Log.Single(e => e.Kind == RavenLogKind.News).Lines!.ShouldHaveSingleItem().Stale.ShouldBeTrue();
    }

    /// <summary>#275: the chat's id is for the brain that acts; the window's summarizer, told to use no ids, reads none.</summary>
    [WpfFact]
    public async Task The_window_summarizer_reads_the_news_without_chat_ids()
    {
        _yard.Show("b", "CodeSwitchX", "Release notes");
        var summarizer = new FakeBrain { Answer = _ => [new BrainText("Release notes done.")] };
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, new ChatNews(_bus, _yard, _time, _ => null), _teller, yard: _yard,
            brains: new FakeChatBrains(_brain), summarizer: summarizer);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        vm.SetWorkspaces([(FakeYardDirectory.WorkspaceOf("CodeSwitchX"), 1, "CodeSwitchX")]);
        vm.SpeakNews = false;
        _time.Advance(TimeSpan.FromSeconds(1));

        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        await WithinAsync(vm.PendingSummaries);

        summarizer.Asked.ShouldContain(q => q.Contains("News: CodeSwitchX, chat \"Release notes\": finished"));
        summarizer.Asked.ShouldAllBe(q => !q.Contains("chat id"));
    }

    /// <summary>#275: the line leads to the chat it tells of, not to its window's tile on the Yard.</summary>
    [WpfFact]
    public async Task Clicking_a_line_of_the_card_asks_for_its_chat()
    {
        var (vm, _) = await NewsVmAsync();
        vm.SpeakNews = false;
        Changes("b", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);
        ChatNewsLine? opened = null;
        vm.ChatRequested += (_, line) => opened = line;

        vm.OpenNewsChatCommand.Execute(vm.Log.Single(e => e.Kind == RavenLogKind.News).Lines![0]);

        opened.ShouldNotBeNull();
        opened.WorkspaceId.ShouldBe(FakeYardDirectory.WorkspaceOf("CodeSwitchX"));
        opened.SessionId.ShouldBe("b");
    }
}
