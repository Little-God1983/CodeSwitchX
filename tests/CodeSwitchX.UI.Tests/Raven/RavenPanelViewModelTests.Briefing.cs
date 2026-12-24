using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #487: the panel as the app builds it, with a brain per chat and a ledger. Every question goes with a briefing in front, chat 0's on every
/// window and a window chat's on its own; nobody sums the window chats up for it. The words themselves: <see cref="BriefingTests"/>.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private static readonly Guid Lighthouse = FakeYardDirectory.WorkspaceOf("Lighthouse");
    private static readonly Guid Harbor = FakeYardDirectory.WorkspaceOf("Harbor");
    private static readonly Guid Quay = FakeYardDirectory.WorkspaceOf("Quay");

    /// <summary>What a chat's turn was asked, by its transcript, for a test that goes by it: "do docs.jsonl" for one not in here. Null for a prompt with no words.</summary>
    private readonly Dictionary<string, string?> _askedOf = [];

    /// <summary>When a chat said the last words in its transcript, by that, for a test that goes by it; no time stands with those of one not in here.</summary>
    private readonly Dictionary<string, DateTimeOffset> _saidAt = [];

    /// <summary>What the ledger of <see cref="BriefedVmAsync"/> saves its entries in.</summary>
    private readonly FakeLedgerStore _ledgerStore = new();

    /// <summary>The chats the engine knows and no tile shows, as they are (#503): one whose tab was closed, or that sat idle for long.</summary>
    private readonly Dictionary<string, YardChat> _hidden = [];

    /// <summary>What the window chats were summed up by before: it stands ready, and is not asked.</summary>
    private readonly FakeBrain _idleSummarizer = new() { Answer = _ => [new BrainText("A summary.")] };

    /// <summary>Three windows, each with an idle chat; the user is in chat 0.</summary>
    /// <param name="stopped">Whether Raven stopped the chat's turn; it stopped none, without it.</param>
    /// <param name="openMic">Open mic can be switched to (<see cref="ToOpenMicAsync"/>).</param>
    /// <param name="followUps">Where what Raven follows is saved; nowhere, without it.</param>
    /// <param name="again">The app was started before (<see cref="RestartsAsync"/>): the chats are on the Yard.</param>
    /// <param name="given">The ledger as the panel is given it; as it is, without it.</param>
    private async Task<(RavenPanelViewModel Vm, FakeChatBrains Brains, ChatAsks Asks, ChatLedger Ledger)> BriefedVmAsync(bool news = false,
        IRavenNotes? notes = null, bool sounds = false, Func<string, bool>? stopped = null, ILogger<RavenPanelViewModel>? log = null, bool openMic = false,
        FollowUpsFile? followUps = null, bool again = false, Func<ChatLedger, IChatLedger>? given = null, UnaskedTurns? unasked = null)
    {
        if (!again)
        {
            _yard.Show("lamp", "Lighthouse", "Lamp timer");
            _yard.Show("docs", "Harbor", "Docs pass");
            _yard.Show("crane", "Quay", "Crane log");
        }

        LastTurn LastTurnIn(string? path) => new(_askedOf.GetValueOrDefault(path!, $"do {path}"), "Done.", null, _saidAt.TryGetValue(path!, out var at) ? at : null);
        SessionSnapshot? SessionOf(string id) => (_yard.Find(id) ?? _hidden.GetValueOrDefault(id)) is { } chat
            ? ChatNewsTests.Chat(id, chat.State, chat.StateSince) with { WorkspaceId = chat.WorkspaceId } : null;
        var ledger = new ChatLedger(_bus, _ledgerTeller, _ledgerStore, _time, LastTurnIn, stopped ?? (_ => false), NullLogger<ChatLedger>.Instance, sessionOf: SessionOf);
        var asks = new ChatAsks(_bus, _time) { Takes = _ => true };
        var brains = new FakeChatBrains(_brain);
        _brain.Answer = _ => [new BrainText("Yard answer.")];
        var told = news ? new ChatNews(_bus, _yard, _time, _ => new LastTurn(null, "Done.", null)) : null;
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            log ?? NullLogger<RavenPanelViewModel>.Instance, told, _teller, asks: asks, yard: _yard, brains: brains, summarizer: _idleSummarizer,
            sounds: sounds ? _sounds : null, picks: _picks, cues: sounds && told is not null ? new ChatSoundCues(_bus, told, _time) : null,
            ledger: given?.Invoke(ledger) ?? ledger, notes: notes, openMic: openMic ? _openMic : null, followUps: followUps, issueChats: _issueChats, unasked: unasked);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        _time.Advance(TimeSpan.FromSeconds(1)); // the chats' changes come after the app started
        vm.SetWorkspaces([(Lighthouse, 1, "Lighthouse"), (Harbor, 2, "Harbor"), (Quay, 3, "Quay")]);
        return (vm, brains, asks, ledger);
    }

    /// <summary>The chat's turn ends, and the ledger has what came of it, as its teller says it.</summary>
    private async Task EndsWithAsync(ChatLedger ledger, string id, string said)
    {
        Outcomes((id, said));
        await EndsNowAsync(ledger, id);
    }

    /// <summary>
    /// The chat's turn ends now, and the ledger has its entry and has told the panel of it (#489). Its worker is done then, which the teller's rest says:
    /// a turn that ends while it is not would wait for the clock to go on once more.
    /// </summary>
    private async Task EndsNowAsync(ChatLedger ledger, string id)
    {
        var rests = _ledgerTeller.Rests;
        var ended = _time.GetUtcNow();
        Changes(id, SessionState.Working, SessionState.Idle);
        _time.Advance(ChatLedger.Settle);
        await Until(() => ledger.Of(id)?.At == ended && _ledgerTeller.Rests > rests);
    }

    /// <summary>The user asks in the chat with the number, and it is answered.</summary>
    private async Task AsksInAsync(RavenPanelViewModel vm, int chat, string words)
    {
        vm.SelectedChat = chat == 0 ? vm.YardChat : ChatNumbered(vm, chat);
        Type(vm, words);
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
    }

    [WpfFact]
    public async Task Chat_zero_s_question_begins_with_what_every_window_s_chats_did_and_ask()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");

        await AsksInAsync(vm, 0, "What's going on?");

        _brain.Asked.ShouldHaveSingleItem().ShouldBe(BriefingTests.EveryWindow
            + "\nChat 2, Harbor: \"Docs pass\" (id docs) finished just now, it was asked: \"do docs.jsonl\": the pages are rewritten; it asks whether to publish them."
            + "\nNothing going on in chat 1 Lighthouse, chat 3 Quay.]\nWhat's going on?");
    }

    [WpfFact]
    public async Task A_window_chat_s_question_begins_with_its_own_window_and_where_else_something_waits()
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        await EndsWithAsync(ledger, "lamp", "the timer counts down");

        await AsksInAsync(vm, 1, "how far is it?");

        brains.Windows[Lighthouse].Asked.ShouldHaveSingleItem().ShouldBe(BriefingTests.ThisWindow
            + "\nLighthouse: \"Lamp timer\" (id lamp) finished just now: the timer counts down."
            + "\nElsewhere something waits for the user in chat 2 Harbor.]\n"
            + "[The user is in chat 1, Lighthouse: \"it\" and \"this\" mean that window unless they name another.]\nhow far is it?");
        _brain.Asked.ShouldBeEmpty();
    }

    /// <summary>
    /// What the user told Raven to keep (#490) comes first, in chat 0 and in a window's chat: their standing word, then what goes on now, then
    /// their question.
    /// </summary>
    [WpfFact]
    public async Task The_notes_come_before_the_briefing_and_the_question_after_both()
    {
        var (vm, brains, _, _) = await BriefedVmAsync(notes: _notes);
        _notes.Add(null, "Answer in short sentences");
        _notes.Add(Harbor, "never delete branches");
        const string notes = "[Notes the user told you to keep: (everything) Answer in short sentences; (Harbor) never delete branches.]\n";

        await AsksInAsync(vm, 0, "What's going on?");
        await AsksInAsync(vm, 2, "And here?");

        var yard = _brain.Asked.ShouldHaveSingleItem();
        yard.ShouldStartWith(notes + BriefingTests.EveryWindow);
        yard.ShouldEndWith("]\nWhat's going on?");
        var window = brains.Windows[Harbor].Asked.ShouldHaveSingleItem();
        window.ShouldStartWith(notes + BriefingTests.ThisWindow);
        window.ShouldEndWith("]\n[The user is in chat 2, Harbor: \"it\" and \"this\" mean that window unless they name another.]\nAnd here?");
    }

    /// <summary>What was true at the question before is out of date: each question gets the briefing anew.</summary>
    [WpfFact]
    public async Task Every_question_is_briefed_as_the_chats_are_then()
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync();
        await AsksInAsync(vm, 2, "anything here?");
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 2, "and now?");
        await EndsWithAsync(ledger, "docs", "the pages are rewritten");

        await AsksInAsync(vm, 2, "and now?");

        brains.Windows[Harbor].Asked.Select(q => q.Split('\n')[1]).ShouldBe([
            "Harbor: nothing going on.]",
            "Harbor: \"Docs pass\" (id docs) is working, for 1m.]",
            "Harbor: \"Docs pass\" (id docs) finished just now: the pages are rewritten.]",
        ]);
    }

    /// <summary>The chat's turn ends now, on an API error or not, as the engine tells it and the board shows it.</summary>
    private void TurnEnds(string id, SessionState to, bool failed = false)
    {
        var now = _time.GetUtcNow();
        SessionSnapshot Chat(SessionState state) => ChatNewsTests.Chat(id, state, now) with { WorkspaceId = _yard.WorkspaceIdOf(id), HookSeen = true };
        _bus.Publish(new SessionChanged(Chat(SessionState.Working), Chat(to) with { TurnFailed = failed }));
        _yard.Now(id, to, since: now, failed: failed);
    }

    /// <summary>
    /// Asked right as a chat's turn ends, its entry is still in the making: the ledger has the turn before's, which asks what the user has
    /// answered since. The turn is told as ended, with nothing of what came of it, and the question does not wait for that.
    /// </summary>
    [WpfTheory]
    [InlineData(SessionState.Idle, false, "finished")]
    [InlineData(SessionState.Idle, true, "failed")] // an API error, which leaves the chat idle
    [InlineData(SessionState.Errored, false, "failed")]
    public async Task A_turn_whose_entry_is_still_being_made_is_not_told_by_the_one_before(SessionState ended, bool failed, string how)
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        Changes("docs", SessionState.Idle, SessionState.Working); // the user said yes
        _time.Advance(TimeSpan.FromMinutes(5));
        Outcomes(("docs", "the pages are online"));
        _ledgerTeller.Gate = new TaskCompletionSource();
        TurnEnds("docs", ended, failed);

        await AsksInAsync(vm, 0, "What's going on?");
        await AsksInAsync(vm, 2, "is it done?");

        _brain.Asked.ShouldHaveSingleItem().ShouldStartWith(BriefingTests.EveryWindow + $"\nChat 2, Harbor: \"Docs pass\" (id docs) {how} just now.\n");
        brains.Windows[Harbor].Asked.ShouldHaveSingleItem().ShouldStartWith(BriefingTests.ThisWindow + $"\nHarbor: \"Docs pass\" (id docs) {how} just now.]\n");

        _time.Advance(ChatLedger.Settle);
        _ledgerTeller.Gate.SetResult();
        await Until(() => ledger.Of("docs")?.Outcome == "the pages are online");
        await AsksInAsync(vm, 2, "and?");
        brains.Windows[Harbor].Asked[^1].ShouldContain($"\"Docs pass\" (id docs) {how} just now");
        brains.Windows[Harbor].Asked[^1].ShouldContain(": the pages are online.]\n");
    }

    /// <summary>The user answers within seconds of the turn's end, and asks Raven: the entry there is then is of the turn before the last.</summary>
    [WpfFact]
    public async Task A_chat_that_works_again_while_its_entry_is_made_is_told_with_no_turn_before()
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten");
        _time.Advance(TimeSpan.FromMinutes(30));
        Outcomes(("docs", "the pages are online"));
        _ledgerTeller.Gate = new TaskCompletionSource();
        TurnEnds("docs", SessionState.Idle);
        _time.Advance(TimeSpan.FromSeconds(3));
        Changes("docs", SessionState.Idle, SessionState.Working);
        _yard.Now("docs", SessionState.Working, since: _time.GetUtcNow());

        await AsksInAsync(vm, 2, "how far is it?");
        _ledgerTeller.Gate.SetResult();
        await Until(() => ledger.Of("docs")?.Outcome == "the pages are online");
        await AsksInAsync(vm, 2, "and?");

        brains.Windows[Harbor].Asked.Select(q => q.Split('\n')[1]).ShouldBe([
            "Harbor: \"Docs pass\" (id docs) is working, for 1m.]",
            "Harbor: \"Docs pass\" (id docs) is working, for 1m; its turn before finished just now: the pages are online.]",
        ]);
    }

    /// <summary>What the ledger is making is known without the Yard too: that turn is no more told by the one before it then.</summary>
    [WpfFact]
    public async Task A_turn_in_the_making_is_told_as_ended_with_the_Yard_not_read()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        _time.Advance(TimeSpan.FromMinutes(30));
        _ledgerTeller.Gate = new TaskCompletionSource();
        TurnEnds("docs", SessionState.Idle, failed: true);
        _yard.Gate = new TaskCompletionSource(); // never answers
        Type(vm, "What's going on?");
        await Until(() => vm.State == RavenState.Thinking);

        _time.Advance(TimeSpan.FromSeconds(2));
        await WithinAsync(vm.PendingAnswers);

        _brain.Asked.ShouldHaveSingleItem().ShouldBe(BriefingTests.EveryWindow + BriefingTests.NotRead
            + "\nChat 2, Harbor: A chat (id docs) failed just now."
            + "\nNo recent turn and no card in chat 1 Lighthouse, chat 3 Quay.]\nWhat's going on?");
    }

    /// <summary>The user said yes in the chat, and the end of that turn was told to nobody: what it asked before is answered.</summary>
    [WpfFact]
    public async Task A_chat_used_since_its_entry_does_not_wait_for_the_answer_it_has_had()
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        _time.Advance(TimeSpan.FromMinutes(5));
        _yard.Now("docs", SessionState.Idle, used: _time.GetUtcNow());
        _time.Advance(TimeSpan.FromMinutes(15));

        await AsksInAsync(vm, 0, "Which chats need me?");
        await AsksInAsync(vm, 1, "how far is it?");

        _brain.Asked.ShouldHaveSingleItem().ShouldBe(BriefingTests.EveryWindow
            + "\nChat 2, Harbor: \"Docs pass\" (id docs) is idle, last used 15 minutes ago; what its last turn came to is not known."
            + "\nNothing going on in chat 1 Lighthouse, chat 3 Quay.]\nWhich chats need me?");
        brains.Windows[Lighthouse].Asked.ShouldHaveSingleItem().ShouldStartWith(BriefingTests.ThisWindow + "\nLighthouse: nothing going on.]\n");
    }

    [WpfFact]
    public async Task The_news_the_user_was_given_comes_after_the_briefing_then_where_they_are()
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync(news: true);
        vm.SelectedChat = ChatNumbered(vm, 2);
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));

        await AsksInAsync(vm, 2, "publish them");

        brains.Windows[Harbor].Asked.ShouldHaveSingleItem().ShouldBe(BriefingTests.ThisWindow
            + "\nHarbor: \"Docs pass\" (id docs) finished just now, it was asked: \"do docs.jsonl\": the pages are rewritten; it asks whether to publish them.]\n"
            + "[Chat news the user was given since their last question: Harbor, chat \"Docs pass\" (chat id docs): finished.]\n"
            + "[The user is in chat 2, Harbor: \"it\" and \"this\" mean that window unless they name another.]\npublish them");
    }

    /// <summary>The briefing takes the place of the window chats' summaries: no small model is asked for them, and no question waits for one.</summary>
    [WpfFact]
    public async Task Nobody_sums_the_window_chats_up_and_chat_zero_s_question_waits_for_nothing()
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        await AsksInAsync(vm, 2, "Start the docs");
        _ = asks.HoldAsync(PermittingIn("docs", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));
        Changes("crane", SessionState.Working, SessionState.Idle);
        await GraceAsync(vm);

        await AsksInAsync(vm, 0, "What's going on?"); // answered with no time gone by

        _brain.Asked.ShouldHaveSingleItem().ShouldStartWith("[Briefing: ");
        _idleSummarizer.Asked.ShouldBeEmpty();
        vm.PendingSummaries.IsCompleted.ShouldBeTrue();
    }

    [WpfFact]
    public async Task A_Yard_that_does_not_answer_in_time_leaves_chat_zero_the_entries_alone()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten");
        _yard.Gate = new TaskCompletionSource(); // never answers
        Type(vm, "What's going on?");
        await Until(() => vm.State == RavenState.Thinking);
        await SettleAsync();
        _brain.Asked.ShouldBeEmpty();

        _time.Advance(TimeSpan.FromSeconds(2));
        await WithinAsync(vm.PendingAnswers);

        _brain.Asked.ShouldHaveSingleItem().ShouldBe(BriefingTests.EveryWindow + BriefingTests.NotRead
            + "\nChat 2, Harbor: A chat (id docs) finished just now: the pages are rewritten."
            + "\nNo recent turn and no card in chat 1 Lighthouse, chat 3 Quay.]\nWhat's going on?");
    }

    [WpfFact]
    public async Task A_Yard_that_does_not_answer_in_time_holds_a_window_chat_s_question_no_longer_either()
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        _yard.Gate = new TaskCompletionSource(); // never answers
        vm.SelectedChat = ChatNumbered(vm, 3);
        Type(vm, "how far is it?");
        await Until(() => vm.State == RavenState.Thinking);

        _time.Advance(TimeSpan.FromSeconds(2));
        await WithinAsync(vm.PendingAnswers);

        brains.Windows[Quay].Asked.ShouldHaveSingleItem().ShouldStartWith(BriefingTests.ThisWindow + BriefingTests.NotRead
            + "\nQuay: no recent turn and no card.\nElsewhere something waits for the user in chat 2 Harbor.]\n[The user is in chat 3, Quay: ");
    }

    /// <summary>Words said while the Yard is read go with those before them, once, in a window's chat as in chat 0.</summary>
    [WpfFact]
    public async Task A_window_chat_s_question_merged_while_the_Yard_is_read_goes_once()
    {
        var (vm, brains, _, _) = await BriefedVmAsync();
        _yard.Gate = new TaskCompletionSource();
        vm.SelectedChat = ChatNumbered(vm, 2);
        Type(vm, "stop it");
        await Until(() => vm.State == RavenState.Thinking);

        Type(vm, "or no, leave it");
        _yard.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        brains.Windows[Harbor].Asked.ShouldHaveSingleItem().ShouldEndWith("]\nstop it\nor no, leave it");
    }

    /// <summary>The window's brain went with its window: asked all the same, it would say Raven's brain has shut down.</summary>
    [WpfFact]
    public async Task A_question_whose_window_goes_while_the_Yard_is_read_is_the_Yard_brain_s()
    {
        var (vm, brains, _, _) = await BriefedVmAsync();
        _yard.Gate = new TaskCompletionSource();
        vm.SelectedChat = ChatNumbered(vm, 2);
        Type(vm, "hello");
        await Until(() => vm.State == RavenState.Thinking);

        vm.SetWorkspaces([(Lighthouse, 1, "Lighthouse"), (Quay, 3, "Quay")]);
        _yard.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldStartWith(BriefingTests.EveryWindow);
        brains.Windows.Values.ShouldAllBe(b => b.Asked.Count == 0);
    }

    /// <summary>Chat 0 answers no card, and is given none: it knows how many wait, and where. The window's own brain is told what its card asks.</summary>
    [WpfFact]
    public async Task Chat_zero_is_told_how_many_cards_wait_and_never_what_they_ask()
    {
        var (vm, brains, asks, _) = await BriefedVmAsync();
        _ = asks.HoldAsync(PermittingIn("docs", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));
        _yard.Now("docs", SessionState.Waiting, needsYou: true);

        await AsksInAsync(vm, 0, "Which chats need me?");
        await AsksInAsync(vm, 2, "deny it");

        _brain.Asked.ShouldHaveSingleItem().ShouldBe(BriefingTests.EveryWindow
            + "\nChat 2, Harbor (1 card waiting): \"Docs pass\" (id docs) waits for the user."
            + "\nNothing going on in chat 1 Lighthouse, chat 3 Quay.]\nWhich chats need me?");
        var window = brains.Windows[Harbor].Asked.ShouldHaveSingleItem();
        window.ShouldStartWith(BriefingTests.ThisWindow + "\nHarbor (1 card waiting): \"Docs pass\" (id docs) waits for the user.]\n[Chat news the user was given ");
        window.ShouldContain("(ask id p1)");
    }

    /// <summary>Of a news line that is new, what came of the turn it is of, and of no other: a chat has one entry, its latest turn's.</summary>
    [WpfFact]
    public async Task Whats_new_gives_what_came_of_a_turn_with_its_line()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync(news: true);
        vm.SelectedChat = ChatNumbered(vm, 1);
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        await GraceAsync(vm);

        vm.WhatsNewForBrain(YardMcp.OverviewChat, null).ShouldBe(
            "New in chat 2, Harbor:\n- Harbor, chat \"Docs pass\" (chat id docs): finished: the pages are rewritten; it asks whether to publish them");

        Changes("docs", SessionState.Idle, SessionState.Working);
        await EndsWithAsync(ledger, "docs", "the pages are online");
        await GraceAsync(vm);

        vm.WhatsNewForBrain(YardMcp.OverviewChat, null).ShouldBe("New in chat 2, Harbor:\n- Harbor, chat \"Docs pass\" (chat id docs): finished\n"
            + "- Harbor, chat \"Docs pass\" (chat id docs): finished: the pages are online");
    }

    [WpfFact]
    public async Task Whats_new_of_a_turn_the_ledger_has_no_words_for_gives_the_facts()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync(news: true);
        vm.SelectedChat = ChatNumbered(vm, 1);
        _ledgerTeller.FailsBeforeSent = true;
        Changes("docs", SessionState.Working, SessionState.Idle);
        _time.Advance(ChatLedger.Settle);
        await Until(() => ledger.Of("docs") is not null);
        await GraceAsync(vm);

        vm.WhatsNewForBrain(YardMcp.OverviewChat, null).ShouldBe("New in chat 2, Harbor:\n- Harbor, chat \"Docs pass\" (chat id docs): finished");
    }

    /// <summary>
    /// The user has heard that a chat asks something, has not answered it yet, and asks what is new. Nothing is, and no card waits: that nothing
    /// waits for them was said beside a briefing which held the question. It is listed (#499).
    /// </summary>
    [WpfFact]
    public async Task Whats_new_with_nothing_new_lists_what_a_chat_still_asks()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync(news: true);
        vm.SelectedChat = ChatNumbered(vm, 2);
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));
        await SettleVoiceAsync();
        await WithinAsync(vm.PendingHeardCheck);
        _time.Advance(TimeSpan.FromMinutes(10));
        List<Task<string>> given = [];
        _brain.Answer = _ => Tells();
        IEnumerable<BrainEvent> Tells()
        {
            given.Add(vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null));
            yield return new BrainText("Nothing new, but Docs pass still asks whether to publish the pages.");
        }

        await AsksInAsync(vm, 0, "What's new?");

        _brain.Asked.ShouldHaveSingleItem().ShouldContain("(id docs) finished 10 minutes ago, it was asked: \"do docs.jsonl\": the pages are rewritten; "
            + "it asks whether to publish them.");
        (await WithinAsync(given.ShouldHaveSingleItem())).ShouldBe("Nothing new: no news the user has not read, and no card waits.\n"
            + "Asked at the end of a turn and not answered since (the user's answer is told to the chat):\n"
            + "- Harbor, chat \"Docs pass\" (chat id docs): it asks whether to publish them");
    }

    /// <summary>One brain for every chat has no overview to give: it is told what it was told before there were briefings.</summary>
    [WpfFact]
    public async Task With_one_brain_for_every_chat_a_ledger_briefs_nobody()
    {
        Outcomes(("b", "the tests pass"), ("a", "the docs build"));
        var (vm, _) = await LedgerVmAsync();
        Changes("a", SessionState.Working, SessionState.Idle); // chat 2's
        await GraceAsync(vm);
        await Until(() => vm.Log.Any(e => e.Kind == RavenLogKind.News));

        await AsksInAsync(vm, 0, "What's going on?");

        _brain.Asked.ShouldHaveSingleItem().ShouldBe(
            "[Chat news the user was given since their last question: ContentAutomatorX, chat \"Task a\" (chat id a): finished.]\nWhat's going on?");
        vm.WhatsNewForBrain(YardMcp.OverviewChat, null).ShouldBe("New in chat 2, ContentAutomatorX:\n- ContentAutomatorX, chat \"Task a\" (chat id a): finished");
    }

    /// <summary>As before there were briefings: only chat 0's question reads the Yard.</summary>
    [WpfFact]
    public async Task Without_a_ledger_a_window_chat_s_question_does_not_wait_for_the_Yard()
    {
        var (vm, brains, _, _) = await OverviewVmAsync();
        _yard.Gate = new TaskCompletionSource(); // never answers

        await AsksInAsync(vm, 3, "how far is it?");

        brains.Windows[ContentAutomatorX].Asked.ShouldBe(
            ["[The user is in chat 3, ContentAutomatorX: \"it\" and \"this\" mean that window unless they name another.]\nhow far is it?"]);
    }
}
