using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using LittleGod.Speech.Whisper;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #499: a chat that ended its turn on a question has no card, and waits for the user all the same. "Next question" with no card open says which chats those
/// are, and whats_new lists them. Which count is <see cref="BriefingTests"/>'s.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string DocsAsk = "No card is waiting. In Harbor, Docs pass asks whether to publish them. Say your answer, and I pass it on.";

    /// <summary>Each of the chats is open in a VS Code tab: SendMessage reaches it as "docs-1a".</summary>
    private void InTabs(params string[] ids)
    {
        foreach (var id in ids)
        {
            _yard.Named(id, $"{id}-1a");
        }
    }

    /// <summary>As <see cref="BriefedVmAsync"/>, with each chat in a tab, and Harbor's has ended its turn on a question.</summary>
    private async Task<(RavenPanelViewModel Vm, ChatAsks Asks, ChatLedger Ledger)> DocsAskVmAsync(bool openMic = false)
    {
        var (vm, _, asks, ledger) = await BriefedVmAsync(openMic: openMic);
        InTabs("lamp", "docs", "crane");
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        return (vm, asks, ledger);
    }

    /// <summary>
    /// What Raven says to "next question" with no card open, by either of its ways: asked of the brain, whose tool returns it, or typed, which no brain hears; then it
    /// is written where the user is, and all of it is said.
    /// </summary>
    /// <param name="meanwhile">What happens before Raven has looked who asked.</param>
    private async Task<string> NextLineAsync(RavenPanelViewModel vm, bool byTool, Action? meanwhile = null)
    {
        if (byTool)
        {
            var answer = vm.NextQuestionForBrainAsync(YardMcp.OverviewChat);
            meanwhile?.Invoke();
            return await answer.WaitAsync(TimeSpan.FromSeconds(5));
        }

        var (written, said) = (vm.Log.Count, _speech.Spoken.Count);
        Type(vm, "next question");
        meanwhile?.Invoke();
        await SettleVoiceAsync();
        var line = vm.Log.Skip(written).ShouldHaveSingleItem();
        (line.Kind, line.Chat).ShouldBe((RavenLogKind.Note, vm.CurrentChat));
        SpokenSince(said).ShouldBe(line.Text.Replace("…", "..."), "the voice has an ellipsis as dots");
        return line.Text;
    }

    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_says_what_a_chat_asked_at_the_end_of_its_turn(bool byTool)
    {
        var (vm, _, _) = await DocsAskVmAsync();
        vm.SelectedChat = ChatNumbered(vm, 1);

        (await NextLineAsync(vm, byTool)).ShouldBe("No card is waiting. In Harbor, Docs pass asks whether to publish them. Say your answer, and I pass it on.");

        vm.SelectedChat.ShouldBe(ChatNumbered(vm, 1), "the answer can be said here");
    }

    /// <summary>The one that has waited longest is named, wherever it is on the Yard, and the rest are counted. One that is done, or failed, asked nothing.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_counts_the_chats_that_asked_and_names_the_oldest(bool byTool)
    {
        _yard.Show("index", "Quay", "Index");
        _yard.Show("links", "Harbor", "Links");
        var (vm, _, _, ledger) = await BriefedVmAsync();
        InTabs("index", "links", "lamp", "docs", "crane");
        await EndsWithAsync(ledger, "index", "the index is built");
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it needs the new addresses");
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "lamp", "the timer counts down | it asks whether to keep the old one");
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "crane", "the cranes are logged | it asks whether to go on with the ships");
        Outcomes(("links", "the check stopped on a dead link"));
        TurnEnds("links", SessionState.Errored);
        _time.Advance(ChatLedger.Settle);
        await Until(() => ledger.Of("links") is not null);

        (await NextLineAsync(vm, byTool)).ShouldBe("No card is waiting, but 3 chats asked something at the end of their turn. The oldest: in Harbor, Docs pass needs the new addresses. "
            + "Say your answer, and I pass it on.");
    }

    /// <summary>The user has answered in the chat, and what came of that turn is not known, or not yet: what it asked before is no question that waits.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_and_nobody_asking_says_that_none_waits(bool byTool)
    {
        var (vm, _, ledger) = await DocsAskVmAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        _yard.Now("docs", SessionState.Idle, used: _time.GetUtcNow());
        await EndsWithAsync(ledger, "lamp", "the timer counts down");

        (await NextLineAsync(vm, byTool)).ShouldBe("No questions are waiting.");
    }

    /// <summary>The entry of a turn that has just ended is in the making for some seconds, and until then the ledger has the one before (#487).</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_does_not_go_by_the_turn_before_one_that_has_just_ended(bool byTool)
    {
        var (vm, _, ledger) = await DocsAskVmAsync();
        Changes("docs", SessionState.Idle, SessionState.Working); // the user said yes
        _time.Advance(TimeSpan.FromMinutes(5));
        _ledgerTeller.Gate = new TaskCompletionSource();
        TurnEnds("docs", SessionState.Idle);

        (await NextLineAsync(vm, byTool)).ShouldBe("No questions are waiting.");

        ledger.Of("docs")!.Ask.ShouldBe("it asks whether to publish them");
    }

    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_gives_what_a_chat_asked_in_other_words_as_it_is(bool byTool)
    {
        _ledgerStore.Stored.Add(new ChatLedgerEntry("docs", Harbor, LedgerKind.Finished, _time.GetUtcNow(), null, "the pages are rewritten", "which pages go online first?"));
        var (vm, _, _, ledger) = await BriefedVmAsync();
        InTabs("docs");
        await Until(() => ledger.Of("docs") is not null);

        (await NextLineAsync(vm, byTool)).ShouldBe("No card is waiting. In Harbor, Docs pass asks: which pages go online first? Say your answer, and I pass it on.");
    }

    /// <summary>
    /// Nothing can be told to a chat that is closed, or runs in a terminal, so "say your answer, and I pass it on" could not be kept: it is neither named nor counted. With
    /// only such chats asking none waits.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_names_and_counts_only_chats_that_can_be_told_the_answer(bool byTool)
    {
        var (vm, _, _, ledger) = await BriefedVmAsync();
        InTabs("lamp", "crane");
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        (await NextLineAsync(vm, byTool)).ShouldBe("No questions are waiting.");

        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "lamp", "the timer counts down | it needs the new bulbs");
        (await NextLineAsync(vm, byTool)).ShouldBe("No card is waiting. In Lighthouse, Lamp timer needs the new bulbs. Say your answer, and I pass it on.");

        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "crane", "the cranes are logged | it asks whether to go on with the ships");
        (await NextLineAsync(vm, byTool)).ShouldBe("No card is waiting, but 2 chats asked something at the end of their turn. The oldest: in Lighthouse, Lamp timer needs the new bulbs. "
            + "Say your answer, and I pass it on.");
    }

    /// <summary>
    /// Raven says three sentences of a reply. A chat is often called by the start of its first prompt, and each sentence that ends in there would cost the line its last. Its title
    /// is cut where the briefing cuts it.
    /// </summary>
    [WpfTheory]
    [InlineData("Harbor", "Why does the header jump? Please fix it.", "Harbor, Why does the header jump, Please fix it")]
    [InlineData("Harbor", "Stop! Look at the \"Save.\" button (now!) in v1.2", "Harbor, Stop, Look at the \"Save\", button (now), in v1.2")]
    [InlineData("Harbor", "1. Fix the header 2. Say \"done.\"", "Harbor, 1, Fix the header 2, Say \"done\"")]
    [InlineData("Harbor", "Fix\nthe   header", "Harbor, Fix the header")]
    [InlineData("Harbor", "Rewrite the pages on the upload (all five), check every link in them and say what's broken", "Harbor, Rewrite the pages on the upload (all five), check every…")]
    [InlineData("Harbor. Old!", "Docs pass", "Harbor, Old, Docs pass")]
    public async Task Next_question_says_all_of_its_line_whatever_the_chat_is_called(string window, string title, string called)
    {
        var (vm, _, _) = await DocsAskVmAsync();
        _yard.Gone("docs");
        _yard.Show("docs", window, title, "docs-1a");

        (await NextLineAsync(vm, byTool: false)).ShouldBe($"No card is waiting. In {called} asks whether to publish them. Say your answer, and I pass it on.");
    }

    /// <summary>What the Yard would have shown is not known, and neither is whether a chat has been answered since.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_the_Yard_not_read_in_time_says_that_none_waits(bool byTool)
    {
        var (vm, _, _) = await DocsAskVmAsync();
        _yard.Gate = new TaskCompletionSource(); // never answers

        (await NextLineAsync(vm, byTool, () => _time.Advance(TimeSpan.FromSeconds(2)))).ShouldBe("No questions are waiting.");
    }

    /// <summary>One brain for every chat is given no briefing from the ledger (#487), and "next question" says no more than it did.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_ledger_to_go_by_says_that_none_waits(bool byTool)
    {
        var (vm, ledger) = await LedgerVmAsync();
        InTabs("a");
        await EndsWithAsync((ChatLedger)ledger, "a", "the tests pass | it asks whether to merge"); // chat 2's
        await GraceAsync(vm);

        (await NextLineAsync(vm, byTool)).ShouldBe("No questions are waiting.");
    }

    /// <summary>Where a card is open nothing has changed: it is gone to at once, without a look at the Yard, and nothing is said of the chat that asked before it.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_goes_to_an_open_card_whatever_chats_asked_at_the_end_of_their_turns(bool byTool)
    {
        var (vm, asks, _) = await DocsAskVmAsync();
        _ = asks.HoldAsync(PermittingIn("crane", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));
        var (written, said) = (vm.Log.Count, _speech.Spoken.Count);
        _yard.Gate = new TaskCompletionSource(); // never answers

        if (byTool)
        {
            (await vm.NextQuestionForBrainAsync(null).WaitAsync(TimeSpan.FromSeconds(5))).ShouldBe("Chat 3, Quay. Its question is read out next.");
        }
        else
        {
            Type(vm, "next question");
        }

        vm.SelectedChat.ShouldBe(ChatNumbered(vm, 3));
        await Until(() => _speech.Spoken.Count > said);
        await SettleVoiceAsync();
        SpokenSince(said).ShouldBe("Chat Quay wants to run npm test.");
        vm.Log.Count.ShouldBe(written);
    }

    /// <summary>The Yard takes a moment to be read. By then that no card is waiting is wrong, and the card is what the user asked for.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_goes_to_a_card_that_comes_as_it_looks_who_asked(bool byTool)
    {
        var (vm, asks, _) = await DocsAskVmAsync();
        var said = _speech.Spoken.Count;
        var board = _yard.Gate = new TaskCompletionSource();
        var answer = byTool ? vm.NextQuestionForBrainAsync(null) : null;
        if (!byTool)
        {
            Type(vm, "next question");
        }

        _yard.Gate = null; // the card's chat is named at once
        _ = asks.HoldAsync(PermittingIn("crane", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));
        board.SetResult();

        await Until(() => vm.SelectedChat == ChatNumbered(vm, 3));
        if (answer is not null)
        {
            (await answer.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBe("Chat 3, Quay. Its question is read out next.");
        }

        await Until(() => _speech.Spoken.Count > said);
        await SettleVoiceAsync();
        SpokenSince(said).ShouldBe("Chat Quay wants to run npm test.");
        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Note);
    }

    /// <summary>The Yard takes a moment to be read, and the user moves on meanwhile: the line would answer nothing then.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_says_nothing_once_the_user_has_moved_on(bool toAnotherChat)
    {
        var (vm, _, _) = await DocsAskVmAsync();
        var board = _yard.Gate = new TaskCompletionSource();
        Type(vm, "next question");

        if (toAnotherChat)
        {
            vm.SelectedChat = ChatNumbered(vm, 1);
        }
        else
        {
            Type(vm, "what time is it");
        }

        board.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        vm.Log.ShouldNotContain(e => e.Kind == RavenLogKind.Note);
        Said().ShouldBe(toAnotherChat ? "" : "Yard answer.");
    }

    [WpfFact]
    public async Task Next_question_asked_twice_with_no_card_open_says_its_line_once()
    {
        var (vm, _, _) = await DocsAskVmAsync();
        var board = _yard.Gate = new TaskCompletionSource();

        (await NextLineAsync(vm, byTool: false, meanwhile: () =>
        {
            Type(vm, "next question");
            board.SetResult();
        })).ShouldBe(DocsAsk);
    }

    /// <summary>The user presses the mic before Raven has looked: Raven does not talk over them, and a press that brings no words leaves the line to be said after it.</summary>
    [WpfFact]
    public async Task Next_question_with_no_card_open_is_answered_after_a_press_of_the_mic()
    {
        var (vm, _, _) = await DocsAskVmAsync();
        var board = _yard.Gate = new TaskCompletionSource();
        Type(vm, "next question");
        vm.PressMic(TalkInput.MicButton);
        board.SetResult();
        await SettleVoiceAsync();
        vm.Log[^1].Text.ShouldBe(DocsAsk);
        _speech.Spoken.ShouldBeEmpty();

        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton); // nothing was said

        await Until(() => Said() == DocsAsk);
    }

    /// <summary>
    /// Asked for while they talk in Open mic, the line is written at once and said when they are done, as it is by then: "publish them" and "next question" in one breath have the chat
    /// at work on the answer as Raven comes to speak, and "say your answer" would be a mistake.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_said_later_says_who_asks_by_then(bool answered)
    {
        var rest = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), rest.Task);
        var (vm, _, _) = await DocsAskVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        await AnsweredAMomentAgoAsync(vm);
        _openMic.Speak(); // in the follow-up: the user's, and it takes the floor
        var (written, said) = (vm.Log.Count, _speech.Spoken.Count);

        vm.GoToNextQuestionByKey();
        await SettleVoiceAsync();
        vm.Log.Skip(written).Select(e => e.Text).ShouldBe([DocsAsk]);
        SpokenSince(said).ShouldBeEmpty("Raven does not talk over the user");
        if (answered)
        {
            _yard.Now("docs", SessionState.Working);
        }

        _openMic.EndTurn();
        rest.SetResult(Transcript("", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await SettleVoiceAsync();
        SpokenSince(said).ShouldBeEmpty("the grace first: the user may go on after a breath");
        _time.Advance(TrafficWatcher.NewsGrace);
        await Until(() => _speech.Spoken.Count > said);
        await SettleVoiceAsync();

        SpokenSince(said).ShouldBe(answered ? "No questions are waiting." : DocsAsk);
        vm.Log.Skip(written).Select(e => e.Text).ShouldBe(answered ? [DocsAsk, "No questions are waiting."] : [DocsAsk], "what was said is written, once");
    }

    /// <summary>The user begins to talk in Open mic before Raven has looked: they may go on after a breath, as when they talked already.</summary>
    [WpfFact]
    public async Task Next_question_with_no_card_open_waits_the_grace_for_a_user_who_began_to_talk_meanwhile()
    {
        var rest = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), rest.Task);
        var (vm, _, _) = await DocsAskVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        await AnsweredAMomentAgoAsync(vm);
        var said = _speech.Spoken.Count;
        var board = _yard.Gate = new TaskCompletionSource();
        vm.GoToNextQuestionByKey();
        _openMic.Speak();
        board.SetResult();

        _openMic.EndTurn();
        rest.SetResult(Transcript("", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await SettleVoiceAsync();
        SpokenSince(said).ShouldBeEmpty();
        _time.Advance(TrafficWatcher.NewsGrace);

        await Until(() => SpokenSince(said) == DocsAsk);
    }

    // #242: muted, what answers words said aloud is said all the same, and what answers a key is only written
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_is_answered_aloud_while_muted_only_when_it_was_said_aloud(bool aloud)
    {
        var (vm, _, _) = await DocsAskVmAsync();
        vm.IsMuted = true;

        if (aloud)
        {
            await SayAloudAsync(vm, "Next question.");
        }
        else
        {
            vm.GoToNextQuestionByKey();
        }

        await SettleVoiceAsync();
        vm.Log[^1].Text.ShouldBe(DocsAsk);
        Said().ShouldBe(aloud ? DocsAsk : "");
    }

    /// <summary>"Next?" is for the cards: a chat that asked at the end of its turn is told when the user asks for the next question, and is not offered.</summary>
    [WpfFact]
    public async Task Next_question_is_not_offered_after_the_last_card_for_a_chat_that_asked_at_the_end_of_its_turn()
    {
        var (vm, asks, _) = await DocsAskVmAsync();
        vm.SelectedChat = ChatNumbered(vm, 3);
        var card = await AsksFruitAsync(vm, asks, "crane");
        await GraceAsync(vm);
        await Until(() => Said().EndsWith("Banana.", StringComparison.Ordinal));

        vm.ChooseOptionCommand.Execute(CardOf(vm, "crane").Questions[0].Options[1]);
        await WithinAsync(card);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        vm.OffersNext.ShouldBeFalse();
        vm.Log.ShouldNotContain(e => e.Text.EndsWith("Next?", StringComparison.Ordinal));
    }

    private const string NothingNew = "Nothing new: no news the user has not read, and no card waits.";
    private const string AskedSince = "\nAsked at the end of a turn and not answered since (the user's answer is told to the chat):";
    private const string DocsAsked = "\n- Harbor, chat \"Docs pass\" (chat id docs): it asks whether to publish them";
    private const string LampAsked = "\n- Lighthouse, chat \"Lamp timer\" (chat id lamp): it needs the new bulbs";

    /// <summary>
    /// Asked in Quay's chat, whose briefing says of the other windows only that something waits there: the answer said that nothing is new, and that the briefing had what
    /// the chats asked. Of a window named, what is asked there; chat 0 is no window.
    /// </summary>
    [WpfTheory]
    [InlineData(null, NothingNew + AskedSince + DocsAsked + LampAsked)]
    [InlineData(1, "Nothing new in chat 1: no news there the user has not read, and no card waits there." + AskedSince + LampAsked)]
    [InlineData(2, "Nothing new in chat 2: no news there the user has not read, and no card waits there." + AskedSince + DocsAsked)]
    [InlineData(3, "Nothing new in chat 3: no news there the user has not read, and no card waits there.")]
    [InlineData(0, "Nothing new in chat 0: no news there the user has not read, and no card waits there.")]
    public async Task Whats_new_lists_what_chats_asked_at_the_end_of_their_turns_the_oldest_first(int? number, string said)
    {
        var (vm, _, ledger) = await DocsAskVmAsync();
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "lamp", "the timer counts down | it needs the new bulbs");
        await EndsWithAsync(ledger, "crane", "the cranes are logged");

        (await vm.WhatsNewWithHeldAsync(YardMcp.ChatKey(Quay, overview: false), number)).ShouldBe(said);
    }

    /// <summary>What a closed chat asked is asked all the same, and the briefing says it too: only "next question", which offers to pass the answer on, leaves it out.</summary>
    [WpfFact]
    public async Task Whats_new_lists_what_a_chat_asked_that_can_be_told_nothing_now()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync();
        InTabs("lamp");
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        _yard.Now("docs", SessionState.Ended);
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "lamp", "the timer counts down | it needs the new bulbs");

        (await vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null)).ShouldBe(NothingNew + AskedSince + DocsAsked + LampAsked);
    }

    /// <summary>The line of the news has what the chat asks; what another asked, whose news is read, comes after it.</summary>
    [WpfFact]
    public async Task Whats_new_does_not_list_a_chat_again_whose_turn_is_among_its_news()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync(news: true);
        vm.SelectedChat = ChatNumbered(vm, 1);
        await EndsWithAsync(ledger, "lamp", "the timer counts down | it needs the new bulbs");
        await GraceAsync(vm);
        await SettleVoiceAsync();
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        await GraceAsync(vm);

        (await vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null)).ShouldBe(
            "New in chat 2, Harbor:\n- Harbor, chat \"Docs pass\" (chat id docs): finished: the pages are rewritten; it asks whether to publish them" + AskedSince + LampAsked);
    }

    /// <summary>The news is of the turn before, and does not have what the later one asked, whose own news is still to come.</summary>
    [WpfFact]
    public async Task Whats_new_lists_what_a_chat_asked_after_the_turn_its_news_is_of()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync(news: true);
        vm.SelectedChat = ChatNumbered(vm, 1);
        await EndsWithAsync(ledger, "docs", "the pages are rewritten");
        await GraceAsync(vm);
        Changes("docs", SessionState.Idle, SessionState.Working);
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "docs", "the pages are checked | it asks whether to publish them");

        (await vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null)).ShouldBe("New in chat 2, Harbor:\n- Harbor, chat \"Docs pass\" (chat id docs): finished" + AskedSince + DocsAsked);
    }

    [WpfFact]
    public async Task Whats_new_lists_what_chats_asked_after_the_cards_that_wait()
    {
        var (vm, asks, _) = await DocsAskVmAsync();
        _ = asks.HoldAsync(PermittingIn("crane", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));

        (await vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null)).ShouldBe("Waiting for the user (\"next question\" goes through them, oldest first):\n"
            + "- chat 3: Quay, chat \"Crane log\" asks for a permission" + AskedSince + DocsAsked);
    }

    /// <summary>
    /// It is no news, which is read once it is told: the chat waits until it is told something. When that turn has ended too, its entry is in the making for some
    /// seconds, and until then the ledger has the one that asked.
    /// </summary>
    [WpfFact]
    public async Task Whats_new_lists_what_a_chat_asked_until_it_works_again()
    {
        var (vm, _, ledger) = await DocsAskVmAsync();
        List<Task<string>> given = [];
        _brain.Answer = _ => Tells();
        IEnumerable<BrainEvent> Tells()
        {
            given.Add(vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null));
            yield return new BrainText("Docs pass asks whether to publish the pages.");
        }

        await AsksInAsync(vm, 0, "What's new?");
        await SettleVoiceAsync();
        await AsksInAsync(vm, 0, "And now?");
        Changes("docs", SessionState.Idle, SessionState.Working);
        await AsksInAsync(vm, 0, "And now?");
        _time.Advance(TimeSpan.FromMinutes(5));
        _ledgerTeller.Gate = new TaskCompletionSource();
        TurnEnds("docs", SessionState.Idle);
        await AsksInAsync(vm, 0, "And now?");

        (await Task.WhenAll(given).WaitAsync(TimeSpan.FromSeconds(5))).ShouldBe([NothingNew + AskedSince + DocsAsked, NothingNew + AskedSince + DocsAsked, NothingNew, NothingNew]);
        ledger.Of("docs")!.Ask.ShouldBe("it asks whether to publish them");
    }

    /// <summary>A report has told of the turn (#489), so it is not new. What it asked is not answered by that.</summary>
    [WpfFact]
    public async Task Whats_new_lists_what_a_chat_asked_when_a_report_has_told_of_its_turn()
    {
        var (vm, brains, ledger) = await MissionsVmAsync();
        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", "rewrite the pages"), Says("The pages are rewritten. It asks whether to publish them."));
        await AsksInAsync(vm, 2, "have the pages rewritten");
        vm.SelectedChat = ChatNumbered(vm, 3);
        await EndsAskedAsync(ledger, "docs", "rewrite the pages", "the pages are rewritten | it asks whether to publish them");
        await TellsAllAsync(vm);

        (await vm.WhatsNewWithHeldAsync(YardMcp.ChatKey(Quay, overview: false), null)).ShouldBe(NothingNew + AskedSince + DocsAsked);
    }

    /// <summary>Whether what the ledger has still stands only the Yard says.</summary>
    [WpfFact]
    public async Task Whats_new_with_the_Yard_not_read_in_time_lists_nothing_asked()
    {
        var (vm, _, _) = await DocsAskVmAsync();
        _yard.Gate = new TaskCompletionSource(); // never answers

        var asking = vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null);
        _time.Advance(TimeSpan.FromSeconds(2));

        (await asking.WaitAsync(TimeSpan.FromSeconds(5))).ShouldBe(NothingNew);
    }

    /// <summary>One brain for every chat is given what it was before there were briefings, and the Yard is not looked at for it.</summary>
    [WpfFact]
    public async Task Whats_new_with_no_ledger_to_go_by_lists_nothing_asked()
    {
        var (vm, ledger) = await LedgerVmAsync();
        await EndsWithAsync((ChatLedger)ledger, "a", "the tests pass | it asks whether to merge"); // chat 2's
        await GraceAsync(vm);
        _yard.Gate = new TaskCompletionSource(); // never answers

        (await vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null).WaitAsync(TimeSpan.FromSeconds(5))).ShouldBe(
            "New in chat 2, ContentAutomatorX:\n- ContentAutomatorX, chat \"Task a\" (chat id a): finished");
    }
}
