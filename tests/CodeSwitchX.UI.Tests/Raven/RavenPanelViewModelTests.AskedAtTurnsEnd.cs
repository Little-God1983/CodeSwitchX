using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Tests.Raven.Measure;
using LittleGod.Speech.Whisper;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #499: a chat that ended its turn on a question has no card, and waits for the user all the same. "Next question" with no card open is a question for the brain then, whose tool
/// says which chats those are, and whats_new lists them. Which count is <see cref="BriefingTests"/>'s.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string NoneWaits = "No questions are waiting.";

    /// <summary>Each of the chats is open in a VS Code tab: SendMessage reaches it as "docs-1a".</summary>
    private void InTabs(params string[] ids)
    {
        foreach (var id in ids)
        {
            _yard.Named(id, $"{id}-1a");
        }
    }

    /// <summary>As <see cref="BriefedVmAsync"/>, with each chat in a tab, and Harbor's has ended its turn on a question.</summary>
    /// <param name="asks">Or it had: it works again, and asks nothing.</param>
    private async Task<(RavenPanelViewModel Vm, FakeChatBrains Brains, ChatAsks Asks, ChatLedger Ledger)> DocsAskVmAsync(bool openMic = false, bool asks = true)
    {
        var (vm, brains, cards, ledger) = await BriefedVmAsync(openMic: openMic);
        InTabs("lamp", "docs", "crane");
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        DocsAsks(asks);
        return (vm, brains, cards, ledger);
    }

    /// <summary>Whether the docs chat still asks: at work, it has its answer.</summary>
    private void DocsAsks(bool asks) => _yard.Now("docs", asks ? SessionState.Idle : SessionState.Working);

    /// <summary>What next_question returns to the brain of chat 0.</summary>
    private static Task<string> NextOfTheToolAsync(RavenPanelViewModel vm) => WithinAsync(vm.NextQuestionForBrainAsync(YardMcp.OverviewChat));

    /// <summary>
    /// What Raven says to "next question" where none waits, by either of its ways: asked of the brain, whose tool returns it, or typed in chat 0; then it is written and said, and no
    /// brain is asked.
    /// </summary>
    /// <param name="meanwhile">What happens before Raven has looked who asked.</param>
    private async Task<string> NoneOfThemAsync(RavenPanelViewModel vm, bool byTool, Action? meanwhile = null)
    {
        if (byTool)
        {
            var answer = NextOfTheToolAsync(vm);
            meanwhile?.Invoke();
            return await answer;
        }

        Type(vm, "next question");
        meanwhile?.Invoke();
        await IsOverAsync(vm);
        _brain.Asked.ShouldBeEmpty();
        var line = vm.Log.ShouldHaveSingleItem();
        (line.Kind, line.Chat).ShouldBe((RavenLogKind.Note, vm.YardChat));
        Said().ShouldBe(line.Text);
        return line.Text;
    }

    /// <summary>The user asks for the next question: "said" with a press of the mic, "typed", or by its hotkey ("key"). What comes of it is over then.</summary>
    private async Task AsksForNextAsync(RavenPanelViewModel vm, string way)
    {
        if (way == "said")
        {
            await SayAloudAsync(vm, "Next question.");
        }
        else if (way == "typed")
        {
            Type(vm, "next question");
        }
        else
        {
            vm.GoToNextQuestionByKey();
        }

        await IsOverAsync(vm);
    }

    /// <summary>Raven has looked who asked, and what it says of it is written, and said.</summary>
    private async Task IsOverAsync(RavenPanelViewModel vm)
    {
        await SettleAsync();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
    }

    /// <summary>A brain that goes by its prompt: on "next question" it calls next_question, and says what that returns. Anything else is passed on, it says.</summary>
    /// <param name="window">The window whose chat's brain it is; null for chat 0's.</param>
    private static Func<string, IEnumerable<BrainEvent>> GoesByItsPrompt(RavenPanelViewModel vm, Guid? window)
    {
        return text => SpokenNextQuestion.Is(text[(text.LastIndexOf('\n') + 1)..]) ? Next() : Says("Passed on.");

        IEnumerable<BrainEvent> Next()
        {
            yield return new BrainToolCall("next", "next_question", "{}");
            var line = vm.NextQuestionForBrainAsync(YardMcp.ChatKey(window, overview: window is null));
            yield return new BrainToolResult("next", Failed: false);
            yield return new BrainText(line.IsCompletedSuccessfully ? line.Result : "The Yard was not read at once.");
        }
    }

    /// <summary>
    /// "Next question", said or typed, is for the brain of the chat the user is in, as any other words of theirs: it is asked once, with what goes with any question there, to the letter,
    /// and Raven writes and says nothing of its own. The hotkey has no words, and stands for them.
    /// </summary>
    [WpfTheory]
    [InlineData("said", 0, "Next question.")]
    [InlineData("typed", 0, "next question")]
    [InlineData("key", 0, "Next question.")]
    [InlineData("said", 1, "Next question.")]
    [InlineData("typed", 1, "next question")]
    [InlineData("key", 1, "Next question.")]
    public async Task Next_question_with_no_card_open_is_asked_of_the_brain_when_a_chat_has_asked_something(string way, int chat, string words)
    {
        var (vm, brains, _, ledger) = await DocsAskVmAsync();
        var (userIn, brain, answer) = chat == 0 ? (vm.YardChat, _brain, "Yard answer.") : (ChatNumbered(vm, chat), (FakeBrain)brains.For(Lighthouse), "Window answer.");
        vm.SelectedChat = userIn;

        await AsksForNextAsync(vm, way);

        brain.Asked.ShouldHaveSingleItem().ShouldBe(QuestionText.Of(await KnownAsync(ledger), chat, words, []));
        brains.Windows.Values.Append(_brain).Sum(b => b.Asked.Count).ShouldBe(1, "no other brain hears of it");
        vm.Log.Select(e => (e.Kind, e.Text, e.Chat)).ShouldBe([(RavenLogKind.You, words, userIn), (RavenLogKind.Raven, answer, userIn)]);
        Said().ShouldBe(answer);
        vm.SelectedChat.ShouldBe(userIn);
    }

    /// <summary>
    /// "Say your answer, and I pass it on": the brain that passes it on says that itself, so it knows which chat the user's next words are for, and "yes" goes to it with nothing but what
    /// goes with any question. The briefing alone would not do: Lighthouse's says what Lighthouse's own chat asks, and the yes is for Harbor's.
    /// </summary>
    [WpfTheory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Next_question_is_answered_by_the_brain_the_user_s_answer_goes_to(int chat)
    {
        var (vm, brains, _, ledger) = await DocsAskVmAsync();
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "lamp", "the timer counts down | it asks whether to keep the old one");
        var (userIn, brain) = chat == 0 ? (vm.YardChat, _brain) : (ChatNumbered(vm, chat), (FakeBrain)brains.For(Lighthouse));
        brain.Answer = GoesByItsPrompt(vm, chat == 0 ? null : Lighthouse);
        vm.SelectedChat = userIn;
        const string line = "No card is waiting, but 2 chats asked something at the end of their turn. The oldest: in Harbor, Docs pass asks whether to publish them. "
            + "Say your answer, and I pass it on.";

        await AsksForNextAsync(vm, "typed");
        (LastSaid(vm).Text, LastSaid(vm).Chat).ShouldBe((line, userIn));
        Said().ShouldBe(line);
        await AsksInAsync(vm, chat, "yes");

        brain.Asked.Count.ShouldBe(2);
        brain.Asked[1].ShouldBe(QuestionText.Of(await KnownAsync(ledger), chat, "yes", []));
        brains.Windows.Values.Append(_brain).Sum(b => b.Asked.Count).ShouldBe(2);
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
    [InlineData("Harbor", "Rename the button to \"Go!\".", "Harbor, Rename the button to \"Go\"")]
    [InlineData("Harbor", "Why not (now!)?", "Harbor, Why not (now)")]
    public async Task Next_question_says_all_of_its_line_whatever_the_chat_is_called(string window, string title, string called)
    {
        var (vm, _, _, _) = await DocsAskVmAsync();
        _yard.Gone("docs");
        _yard.Show("docs", window, title, "docs-1a");
        _brain.Answer = GoesByItsPrompt(vm, window: null);

        await AsksForNextAsync(vm, "typed");

        LastSaid(vm).Text.ShouldBe($"No card is waiting. In {called} asks whether to publish them. Say your answer, and I pass it on.");
        Said().ShouldBe(LastSaid(vm).Text.Replace("…", "..."), "the voice has an ellipsis as dots");
    }

    [WpfFact]
    public async Task Next_question_with_no_card_open_says_what_a_chat_asked_at_the_end_of_its_turn()
    {
        var (vm, _, _, _) = await DocsAskVmAsync();
        vm.SelectedChat = ChatNumbered(vm, 1);

        (await NextOfTheToolAsync(vm)).ShouldBe("No card is waiting. In Harbor, Docs pass asks whether to publish them. Say your answer, and I pass it on.");

        vm.SelectedChat.ShouldBe(ChatNumbered(vm, 1), "the answer can be said here");
    }

    /// <summary>The one that has waited longest is named, wherever it is on the Yard, and the rest are counted. One that is done, or failed, asked nothing.</summary>
    [WpfFact]
    public async Task Next_question_with_no_card_open_counts_the_chats_that_asked_and_names_the_oldest()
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

        (await NextOfTheToolAsync(vm)).ShouldBe("No card is waiting, but 3 chats asked something at the end of their turn. The oldest: in Harbor, Docs pass needs the new addresses. "
            + "Say your answer, and I pass it on.");
    }

    [WpfFact]
    public async Task Next_question_gives_what_a_chat_asked_in_other_words_as_it_is()
    {
        _ledgerStore.Stored.Add(new ChatLedgerEntry("docs", Harbor, LedgerKind.Finished, _time.GetUtcNow(), null, "the pages are rewritten", "which pages go online first?"));
        var (vm, _, _, ledger) = await BriefedVmAsync();
        InTabs("docs");
        await Until(() => ledger.Of("docs") is not null);

        (await NextOfTheToolAsync(vm)).ShouldBe("No card is waiting. In Harbor, Docs pass asks: which pages go online first? Say your answer, and I pass it on.");
    }

    /// <summary>
    /// Nothing can be told to a chat that is closed, or runs in a terminal, so "say your answer, and I pass it on" could not be kept: it is neither named nor counted. With
    /// only such chats asking none waits. Opened in a tab, it is one of them.
    /// </summary>
    [WpfFact]
    public async Task Next_question_names_and_counts_only_chats_that_can_be_told_the_answer()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync();
        _yard.Named("crane", "");
        InTabs("lamp");
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "crane", "the cranes are logged | it asks whether to go on with the ships");
        (await NextOfTheToolAsync(vm)).ShouldBe("No questions are waiting.");

        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "lamp", "the timer counts down | it needs the new bulbs");
        (await NextOfTheToolAsync(vm)).ShouldBe("No card is waiting. In Lighthouse, Lamp timer needs the new bulbs. Say your answer, and I pass it on.");

        InTabs("crane");
        (await NextOfTheToolAsync(vm)).ShouldBe("No card is waiting, but 2 chats asked something at the end of their turn. The oldest: in Quay, Crane log asks whether to go on with "
            + "the ships. Say your answer, and I pass it on.");
    }

    /// <summary>With only such chats asking, its tool would tell the brain that none waits: Raven says so itself, at once.</summary>
    [WpfFact]
    public async Task Next_question_is_for_the_brain_only_when_a_chat_that_asked_can_be_told_the_answer()
    {
        var (vm, _, _, ledger) = await BriefedVmAsync();
        _yard.Named("crane", "");
        await EndsWithAsync(ledger, "docs", "the pages are rewritten | it asks whether to publish them");
        await EndsWithAsync(ledger, "crane", "the cranes are logged | it asks whether to go on with the ships");
        (await NoneOfThemAsync(vm, byTool: false)).ShouldBe("No questions are waiting.");

        InTabs("crane");
        await AsksForNextAsync(vm, "typed");

        _brain.Asked.ShouldHaveSingleItem().ShouldEndWith("\nnext question");
    }

    /// <summary>The user has answered in the chat, and what came of that turn is not known, or not yet: what it asked before is no question that waits.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_and_nobody_asking_says_that_none_waits(bool byTool)
    {
        var (vm, _, _, ledger) = await DocsAskVmAsync();
        _time.Advance(TimeSpan.FromMinutes(5));
        _yard.Now("docs", SessionState.Idle, used: _time.GetUtcNow());
        await EndsWithAsync(ledger, "lamp", "the timer counts down");

        (await NoneOfThemAsync(vm, byTool)).ShouldBe("No questions are waiting.");
    }

    /// <summary>The entry of a turn that has just ended is in the making for some seconds, and until then the ledger has the one before (#487).</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_does_not_go_by_the_turn_before_one_that_has_just_ended(bool byTool)
    {
        var (vm, _, _, ledger) = await DocsAskVmAsync();
        Changes("docs", SessionState.Idle, SessionState.Working); // the user said yes
        _time.Advance(TimeSpan.FromMinutes(5));
        _ledgerTeller.Gate = new TaskCompletionSource();
        TurnEnds("docs", SessionState.Idle);

        (await NoneOfThemAsync(vm, byTool)).ShouldBe("No questions are waiting.");

        ledger.Of("docs")!.Ask.ShouldBe("it asks whether to publish them");
    }

    /// <summary>What the Yard would have shown is not known, and neither is whether a chat has been answered since.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_the_Yard_not_read_in_time_says_that_none_waits(bool byTool)
    {
        var (vm, _, _, _) = await DocsAskVmAsync();
        _yard.Gate = new TaskCompletionSource(); // never answers

        (await NoneOfThemAsync(vm, byTool, () => _time.Advance(TimeSpan.FromSeconds(2)))).ShouldBe("No questions are waiting.");
    }

    /// <summary>
    /// One brain for every chat is given no briefing from the ledger (#487), and "next question" says no more than it did, and as fast: it does not wait for a Yard that tells it nothing.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_ledger_to_go_by_says_at_once_that_none_waits(bool byTool)
    {
        var (vm, ledger) = await LedgerVmAsync();
        InTabs("a");
        await EndsWithAsync((ChatLedger)ledger, "a", "the tests pass | it asks whether to merge"); // chat 2's
        await GraceAsync(vm);
        _yard.Gate = new TaskCompletionSource(); // never answers

        if (byTool)
        {
            (await NextOfTheToolAsync(vm)).ShouldBe("No questions are waiting.");
        }
        else
        {
            Type(vm, "next question");
            vm.Log[^1].Text.ShouldBe("No questions are waiting.");
            _brain.Asked.ShouldBeEmpty();
        }
    }

    /// <summary>Where a card is open nothing has changed: it is gone to at once, without a look at the Yard, and nothing is said of the chat that asked before it.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_goes_to_an_open_card_whatever_chats_asked_at_the_end_of_their_turns(bool byTool)
    {
        var (vm, _, asks, _) = await DocsAskVmAsync();
        await PromptsAsync(vm, asks);
        var (written, said) = (vm.Log.Count, _speech.Spoken.Count);
        _yard.Gate = new TaskCompletionSource(); // never answers

        if (byTool)
        {
            (await WithinAsync(vm.NextQuestionForBrainAsync(null))).ShouldBe("Chat 3, Quay. Its question is read out next.");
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
        _brain.Asked.ShouldBeEmpty();
    }

    /// <summary>The crane chat in Quay, chat 3, asks for a permission, and its card is there.</summary>
    private async Task PromptsAsync(RavenPanelViewModel vm, ChatAsks asks)
    {
        _ = asks.HoldAsync(PermittingIn("crane", "p1"), CancellationToken.None);
        await Until(() => vm.Log.Any(e => e.Ask is { ShownIn: not null }));
    }

    /// <summary>The Yard takes a moment to be read. By then that no card is waiting is wrong, and the card is what the user asked for.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_goes_to_a_card_that_comes_as_it_looks_who_asked(bool byTool)
    {
        var (vm, _, asks, _) = await DocsAskVmAsync();
        var board = _yard.Gate = new TaskCompletionSource();
        var answer = byTool ? vm.NextQuestionForBrainAsync(null) : null;
        if (!byTool)
        {
            Type(vm, "next question");
        }

        _yard.Gate = null; // the card's chat is named at once
        await PromptsAsync(vm, asks);
        board.SetResult();

        await Until(() => vm.SelectedChat == ChatNumbered(vm, 3));
        if (answer is not null)
        {
            (await WithinAsync(answer)).ShouldBe("Chat 3, Quay. Its question is read out next.");
        }

        await Until(() => Said() == "Chat Quay wants to run npm test.");
        await IsOverAsync(vm);
        vm.Log.ShouldHaveSingleItem().Kind.ShouldBe(RavenLogKind.Permission);
        _brain.Asked.ShouldBeEmpty();
    }

    /// <summary>Said in Open mic, the user may go on after a breath: the card that came is read after the grace, as one that was open already (#252).</summary>
    [WpfFact]
    public async Task Next_question_said_in_Open_mic_reads_a_card_that_comes_as_it_looks_who_asked_after_the_grace()
    {
        Transcribes(Task.FromResult(Transcript("Raven, next question.", TimeSpan.FromSeconds(1))));
        var (vm, _, asks, _) = await DocsAskVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        var board = _yard.Gate = new TaskCompletionSource();
        await TurnAsync(vm);
        _yard.Gate = null; // the card's chat is named at once
        await PromptsAsync(vm, asks);
        board.SetResult();
        await Until(() => vm.SelectedChat == ChatNumbered(vm, 3));
        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();

        _time.Advance(TrafficWatcher.NewsGrace);

        await Until(() => Said() == "Chat Quay wants to run npm test.");
    }

    /// <summary>The Yard takes a moment to be read, and the user moves on meanwhile: neither the line nor a brain would answer anything then.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_comes_to_nothing_once_the_user_has_moved_on(bool toAnotherChat)
    {
        var (vm, brains, _, _) = await DocsAskVmAsync();
        vm.SelectedChat = toAnotherChat ? ChatNumbered(vm, 1) : vm.YardChat;
        var board = _yard.Gate = new TaskCompletionSource();
        Type(vm, "next question");

        if (toAnotherChat)
        {
            vm.SelectedChat = vm.YardChat;
        }
        else
        {
            Type(vm, "what time is it");
        }

        board.SetResult();
        await IsOverAsync(vm);

        vm.Log.Select(e => e.Text).ShouldBe(toAnotherChat ? [] : ["what time is it", "Yard answer."]);
        Said().ShouldBe(toAnotherChat ? "" : "Yard answer.");
        _brain.Asked.Count.ShouldBe(toAnotherChat ? 0 : 1);
        brains.Windows.Values.ShouldAllBe(b => b.Asked.Count == 0);
    }

    /// <summary>The brain, still at what the user asked before, calls next_question itself as they ask for the next question too: they are told once, by the brain.</summary>
    [WpfFact]
    public async Task Next_question_with_no_card_open_comes_to_nothing_once_the_brain_has_called_for_it_itself()
    {
        var (vm, _, _, _) = await DocsAskVmAsync();
        var board = _yard.Gate = new TaskCompletionSource();
        Type(vm, "next question");
        _yard.Gate = null;

        (await NextOfTheToolAsync(vm)).ShouldStartWith("No card is waiting. In Harbor, Docs pass asks ");
        board.SetResult();
        await IsOverAsync(vm);

        vm.Log.ShouldBeEmpty();
        _brain.Asked.ShouldBeEmpty();
    }

    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_asked_twice_with_no_card_open_comes_to_one_answer(bool asks)
    {
        var (vm, _, _, _) = await DocsAskVmAsync(asks: asks);
        var board = _yard.Gate = new TaskCompletionSource();
        Type(vm, "next question");
        Type(vm, "next question");
        board.SetResult();

        await IsOverAsync(vm);

        vm.Log.Select(e => e.Text).ShouldBe(asks ? ["next question", "Yard answer."] : [NoneWaits]);
        Said().ShouldBe(asks ? "Yard answer." : NoneWaits);
    }

    /// <summary>
    /// The user presses the mic before Raven has looked. They may want something else, so no brain is asked over them, and nothing is said; that none waits is written at once. A press that
    /// brings no words leaves what they asked for to come after it.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_waits_out_a_press_of_the_mic(bool asks)
    {
        var (vm, _, _, _) = await DocsAskVmAsync(asks: asks);
        await PressesAsNextIsLookedForAsync(vm);
        vm.Log.Select(e => e.Text).ShouldBe(asks ? [] : [NoneWaits]);
        _brain.Asked.ShouldBeEmpty();
        _speech.Spoken.ShouldBeEmpty();

        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton); // nothing was said
        await Until(() => Said() == (asks ? "Yard answer." : NoneWaits));
        await IsOverAsync(vm);

        vm.Log.Select(e => e.Text).ShouldBe(asks ? ["I didn't hear anything.", "next question", "Yard answer."] : [NoneWaits, "I didn't hear anything."]);
        _brain.Asked.Count.ShouldBe(asks ? 1 : 0);
        vm.State.ShouldBe(RavenState.Idle);
    }

    /// <summary>The user has typed "next question", and presses the mic before Raven has looked who asked; it has by now.</summary>
    private async Task PressesAsNextIsLookedForAsync(RavenPanelViewModel vm)
    {
        var board = _yard.Gate = new TaskCompletionSource();
        Type(vm, "next question");
        vm.PressMic(TalkInput.MicButton);
        board.SetResult();
        _yard.Gate = null;
        await SettleVoiceAsync();
    }

    /// <summary>What the press has put off comes to nothing once the user says something else, goes to another chat, or tells Raven to stop.</summary>
    [WpfTheory]
    [InlineData("says something else")]
    [InlineData("goes to another chat")]
    [InlineData("tells Raven to stop")]
    public async Task Next_question_with_no_card_open_that_was_put_off_comes_to_nothing_once_the_user_has_moved_on(string how)
    {
        var (vm, brains, _, _) = await DocsAskVmAsync();
        vm.SelectedChat = ChatNumbered(vm, 1);
        await PressesAsNextIsLookedForAsync(vm);
        if (how == "says something else")
        {
            Transcribes(Task.FromResult(Transcript("What time is it?", TimeSpan.FromSeconds(1))));
            Speak();
        }
        else if (how == "goes to another chat")
        {
            vm.SelectedChat = vm.YardChat;
        }
        else
        {
            Type(vm, "stop");
        }

        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await IsOverAsync(vm);

        vm.Log.ShouldNotContain(e => e.Text == "next question");
        var asked = brains.Windows.Values.Append(_brain).SelectMany(b => b.Asked).ToList();
        asked.Count.ShouldBe(how == "says something else" ? 1 : 0);
        asked.ShouldAllBe(q => q.EndsWith("]\nWhat time is it?", StringComparison.Ordinal));
        Said().ShouldBe(how == "says something else" ? "Window answer." : "");
    }

    /// <summary>
    /// Once the press is over Raven looks again who asks, which takes a moment too. The user goes to another chat in it, or says something else: they are done, and their words still to
    /// be written, as Raven has looked.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_comes_to_nothing_once_the_user_moves_on_as_Raven_looks_again(bool toAnotherChat)
    {
        var (vm, brains, _, _) = await DocsAskVmAsync();
        vm.SelectedChat = ChatNumbered(vm, 1);
        await PressesAsNextIsLookedForAsync(vm);
        var board = _yard.Gate = new TaskCompletionSource();
        _time.Advance(Hold);
        await WithinAsync(vm.ReleaseMicAsync(TalkInput.MicButton)); // nothing was said
        await SettleAsync();
        var words = new TaskCompletionSource<WhisperTranscript>();
        if (toAnotherChat)
        {
            vm.SelectedChat = vm.YardChat;
        }
        else
        {
            Transcribes(words.Task);
            vm.PressMic(TalkInput.MicButton);
            await WithinAsync(vm.PendingStart);
            Speak();
            _time.Advance(Hold);
            _ = vm.ReleaseMicAsync(TalkInput.MicButton);
            await WithinAsync(vm.PendingStop);
        }

        _yard.Gate = null;
        board.SetResult();
        await SettleAsync();
        words.SetResult(Transcript("What time is it?", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await IsOverAsync(vm);

        vm.Log.ShouldNotContain(e => e.Text == "next question");
        var asked = brains.Windows.Values.Append(_brain).SelectMany(b => b.Asked).ToList();
        asked.Count.ShouldBe(toAnotherChat ? 0 : 1);
        asked.ShouldAllBe(q => q.EndsWith("]\nWhat time is it?", StringComparison.Ordinal));
        Said().ShouldBe(toAnotherChat ? "" : "Window answer.");
    }

    /// <summary>A card that comes while it is put off is what the user asked for, and no brain is asked. It has a word before it only where that none waits is written.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_that_was_put_off_goes_to_a_card_that_came(bool asks)
    {
        var (vm, _, cards, _) = await DocsAskVmAsync(asks: asks);
        await PressesAsNextIsLookedForAsync(vm);
        await PromptsAsync(vm, cards);

        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton); // nothing was said

        await Until(() => Said() == "Chat Quay wants to run npm test.");
        await IsOverAsync(vm);
        vm.SelectedChat.ShouldBe(ChatNumbered(vm, 3));
        vm.Log.Where(e => e.Ask is null).Select(e => e.Text).ShouldBe(asks ? ["I didn't hear anything."] : [NoneWaits, "I didn't hear anything.", "A question came meanwhile."]);
        _brain.Asked.ShouldBeEmpty();
    }

    /// <summary>Once it is asked it is a question like any: the one behind it goes to the brain when its turn is over, and not beside it.</summary>
    [WpfFact]
    public async Task A_question_waits_for_the_turn_of_a_next_question_that_was_put_off()
    {
        var (vm, _, _, _) = await DocsAskVmAsync();
        await PressesAsNextIsLookedForAsync(vm);
        _brain.Gate = new TaskCompletionSource();
        _brain.IgnoresCancel = true; // an answer cut off takes a while to end
        _time.Advance(Hold);
        await WithinAsync(vm.ReleaseMicAsync(TalkInput.MicButton)); // nothing was said
        await Until(() => _brain.Sent.Count == 1);

        Type(vm, "what time is it");
        await SettleAsync();
        _brain.Asked.Count.ShouldBe(1);
        _brain.Gate.SetResult();
        await IsOverAsync(vm);

        _brain.Asked.Count.ShouldBe(2);
        _brain.Asked[1].ShouldEndWith("]\nwhat time is it");
    }

    /// <summary>
    /// Asked for by its hotkey while they talk in Open mic, it comes once they are done, and after the grace, as they may go on after a breath: and then as it is by then. The chat may have
    /// had its answer meanwhile, or have asked something.
    /// </summary>
    [WpfTheory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Next_question_with_no_card_open_put_off_by_talk_in_Open_mic_goes_by_who_asks_by_then(bool asks, bool asksThen)
    {
        var rest = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), rest.Task);
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        await AnsweredAMomentAgoAsync(vm);
        _openMic.Speak(); // in the follow-up: the user's, and it takes the floor
        DocsAsks(asks);
        var (written, said) = (vm.Log.Count, _speech.Spoken.Count);

        vm.GoToNextQuestionByKey();
        await SettleVoiceAsync();
        DocsAsks(asksThen);
        _openMic.EndTurn();
        rest.SetResult(Transcript("", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await SettleVoiceAsync();
        vm.Log.Skip(written).Select(e => e.Text).ShouldBe(asks ? [] : [NoneWaits], "that none waits is written at once, and no brain is asked yet");
        SpokenSince(said).ShouldBeEmpty("Raven does not talk over the user, and they may go on after a breath");

        _time.Advance(TrafficWatcher.NewsGrace);
        await Until(() => _speech.Spoken.Count > said);
        await IsOverAsync(vm);

        SpokenSince(said).ShouldBe(asksThen ? "Yard answer." : NoneWaits);
        string[] asked = asksThen ? ["Next question.", "Yard answer."] : [];
        vm.Log.Skip(written).Select(e => e.Text).ShouldBe([.. asks && asksThen ? [] : (string[])[NoneWaits], .. asked]);
        _brain.Asked.Count(q => q.EndsWith("\nNext question.", StringComparison.Ordinal)).ShouldBe(asksThen ? 1 : 0);
    }

    /// <summary>The user begins to talk in Open mic before Raven has looked: they may go on after a breath, as when they talked already.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_waits_the_grace_for_a_user_who_began_to_talk_meanwhile(bool asks)
    {
        var rest = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), rest.Task);
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        await AnsweredAMomentAgoAsync(vm);
        DocsAsks(asks);
        var said = _speech.Spoken.Count;
        var board = _yard.Gate = new TaskCompletionSource();
        vm.GoToNextQuestionByKey();
        _openMic.Speak();
        board.SetResult();
        await SettleAsync();

        _openMic.EndTurn();
        rest.SetResult(Transcript("", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await SettleVoiceAsync();
        SpokenSince(said).ShouldBeEmpty();
        _brain.Asked.Count.ShouldBe(1, "Raven was greeted before");
        _time.Advance(TrafficWatcher.NewsGrace);

        await Until(() => SpokenSince(said) == (asks ? "Yard answer." : NoneWaits));
    }

    /// <summary>Said in Open mic, with nobody asking: that none waits is said after the grace (#252), also when the Yard took a moment to be read.</summary>
    [WpfFact]
    public async Task Next_question_said_in_Open_mic_with_nobody_asking_says_so_after_the_grace_once_it_has_looked()
    {
        Transcribes(Task.FromResult(Transcript("Raven, next question.", TimeSpan.FromSeconds(1))));
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: true, asks: false);
        await ToOpenMicAsync(vm);
        var board = _yard.Gate = new TaskCompletionSource();
        await TurnAsync(vm);
        await SettleAsync();
        board.SetResult();
        await SettleVoiceAsync();
        vm.Log.ShouldHaveSingleItem().Text.ShouldBe(NoneWaits);
        _speech.Spoken.ShouldBeEmpty();

        _time.Advance(TrafficWatcher.NewsGrace);

        await Until(() => Said() == NoneWaits);
    }

    /// <summary>
    /// The Yard is not read in time as Raven looks again: it goes by what it found before. A brain is asked all the same, and that none waits is not written twice, nor after a chat was
    /// found to ask.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_with_no_card_open_that_was_put_off_goes_by_what_was_found_before_with_the_Yard_not_read_in_time(bool asks)
    {
        var (vm, _, _, _) = await DocsAskVmAsync(asks: asks);
        await PressesAsNextIsLookedForAsync(vm);
        var board = _yard.Gate = new TaskCompletionSource();
        _time.Advance(Hold);
        await WithinAsync(vm.ReleaseMicAsync(TalkInput.MicButton)); // nothing was said
        await SettleAsync();
        _time.Advance(TimeSpan.FromSeconds(2));
        await SettleAsync();
        board.SetResult(); // the question itself is briefed as ever

        await Until(() => Said() == (asks ? "Yard answer." : NoneWaits));

        vm.Log.Count(e => e.Text == NoneWaits).ShouldBe(asks ? 0 : 1);
    }

    /// <summary>
    /// In Open mic the question goes at once, with no grace, and its answer opens the usual follow-up when it was said (#217): "yes, publish them" needs no name for a while. After a key it
    /// opens none, as after what is typed. With nobody asking there is nothing to answer, and the name is needed as ever.
    /// </summary>
    [WpfTheory]
    [InlineData("said", true, true)]
    [InlineData("typed", true, false)]
    [InlineData("key", true, false)]
    [InlineData("said", false, false)]
    public async Task Next_question_in_Open_mic_opens_the_follow_up_a_question_opens(string way, bool asks, bool opens)
    {
        var words = "Raven, next question.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(words, TimeSpan.FromSeconds(1))));
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: true, asks);
        await ToOpenMicAsync(vm);
        if (way == "said")
        {
            await TurnAsync(vm);
            _time.Advance(asks ? TimeSpan.Zero : TrafficWatcher.NewsGrace);
        }
        else
        {
            await AsksForNextAsync(vm, way);
        }

        await Until(() => Said() == (asks ? "Yard answer." : NoneWaits));
        await SettleVoiceAsync();
        await WithinAsync(vm.PendingFollowUp);
        _time.Advance(RavenPanelViewModel.ContinueWindow + TimeSpan.FromSeconds(1)); // no rest of what they said with the name
        if (opens)
        {
            await Until(() => vm.TakesTurnsWithoutName); // and Raven quiet: the follow-up does not run while it speaks
        }

        words = "Yes, publish them.";
        await TurnAsync(vm);
        await SettleAsync();

        _brain.Asked.Count(q => q.EndsWith("\nYes, publish them.", StringComparison.Ordinal)).ShouldBe(opens ? 1 : 0);
    }

    /// <summary>
    /// The user goes on with the next press, or in Open mic's follow-up, while "next question" is transcribed. What they said first is written and asked as any words would be: put off
    /// until they were done, it was gone with what they said then, and nothing showed that it had been heard.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Next_question_is_asked_while_the_user_goes_on_talking(bool openMic)
    {
        var (first, second) = (new TaskCompletionSource<WhisperTranscript>(), new TaskCompletionSource<WhisperTranscript>());
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(Transcript("Raven, hello.", TimeSpan.FromSeconds(1))), first.Task, second.Task);
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: openMic);
        if (openMic)
        {
            await ToOpenMicAsync(vm);
            await AnsweredAMomentAgoAsync(vm);
            _openMic.Speak();
            _openMic.EndTurn();
            _openMic.Speak(); // goes on, and needs no name yet
        }
        else
        {
            await HoldAsync(vm);
            await QueueClipsAsync(vm, 1);
            vm.PressMic(TalkInput.MicButton); // goes on
            await WithinAsync(vm.PendingStart);
            Speak();
        }

        first.SetResult(Transcript("Next question.", TimeSpan.FromSeconds(1)));
        await SettleAsync();
        _time.Advance(Hold);
        if (openMic)
        {
            _openMic.EndTurn();
        }
        else
        {
            _ = vm.ReleaseMicAsync(TalkInput.MicButton);
        }

        second.SetResult(Transcript("The one in Harbor.", TimeSpan.FromSeconds(1)));
        await WithinAsync(vm.PendingTranscriptions);
        await IsOverAsync(vm);

        vm.Log.Where(e => e.Kind == RavenLogKind.You).Select(e => e.Text).TakeLast(2).ShouldBe(["Next question.", "The one in Harbor."]);
        string.Concat(_brain.Asked).ShouldContain("Next question.");
        _brain.Asked[^1].ShouldEndWith("\nThe one in Harbor.");
    }

    /// <summary>As of any request with Raven's name (#219): what the user adds after a breath is the rest of it, and the brain is told so.</summary>
    [WpfFact]
    public async Task What_the_user_adds_after_a_breath_goes_on_from_next_question()
    {
        var words = "Raven, next question.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(words, TimeSpan.FromSeconds(1))));
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: true);
        await ToOpenMicAsync(vm);
        _brain.Gate = new TaskCompletionSource(); // Raven thinks about it meanwhile
        await TurnAsync(vm, answered: false);
        await Until(() => _brain.Sent.Count == 1);

        words = "The one in Harbor.";
        _time.Advance(TimeSpan.FromSeconds(1));
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await IsOverAsync(vm);

        _brain.Asked.Count.ShouldBe(2);
        _brain.Asked[1].ShouldContain("\n[After a pause the user goes on from what they asked just before: \"Next question.\"]\n");
        _brain.Asked[1].ShouldEndWith("]\nThe one in Harbor.");
    }

    /// <summary>Words that asked nothing are gone on from by none: the rest of a "next question" where none waits, or of a chat there is not, is no rest of the request before that (#219).</summary>
    [WpfTheory]
    [InlineData("Raven, next question.")]
    [InlineData("Raven, chat nine.")]
    public async Task What_the_user_adds_after_a_breath_goes_on_from_no_request_before_words_that_asked_nothing(string between)
    {
        var words = "Raven, how is the lamp timer doing?";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(words, TimeSpan.FromSeconds(1))));
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: true, asks: false);
        await ToOpenMicAsync(vm);
        _brain.Gate = new TaskCompletionSource(); // it has the request, and thinks
        await TurnAsync(vm, answered: false);
        await Until(() => _brain.Sent.Count == 1);
        words = between;
        await TurnAsync(vm, answered: false);
        await SettleVoiceAsync();

        words = "What time is it?";
        _time.Advance(TimeSpan.FromSeconds(1));
        await TurnAsync(vm, answered: false);
        _brain.Gate.SetResult();
        await IsOverAsync(vm);

        _brain.Asked.Count.ShouldBe(2);
        _brain.Asked[1].ShouldEndWith("\nWhat time is it?");
        _brain.Asked[1].ShouldNotContain("After a pause the user goes on");
    }

    /// <summary>
    /// As any words it goes to the chat it was said in, wherever the user has gone while it was transcribed, and so do those said right behind it: it switched to no chat they would follow
    /// it to.
    /// </summary>
    [WpfFact]
    public async Task What_is_said_right_behind_next_question_goes_to_the_chat_both_were_said_in()
    {
        var (vm, brains, _, _) = await DocsAskVmAsync();
        vm.SelectedChat = ChatNumbered(vm, 1);
        var first = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(first.Task, Task.FromResult(Transcript("And the lamp?", TimeSpan.FromSeconds(1))));
        var said = await QueueClipsAsync(vm, 2);
        vm.SelectedChat = ChatNumbered(vm, 2); // a click

        first.SetResult(Transcript("Next question.", TimeSpan.FromSeconds(1)));
        await WithinAsync(Task.WhenAll(said));
        await IsOverAsync(vm);

        vm.Log.Where(e => e.Kind == RavenLogKind.You).Select(e => (e.Text, e.Chat.Number)).ShouldBe([("Next question.", 1), ("And the lamp?", 1)]);
        brains.Windows[Lighthouse].Asked.Count.ShouldBe(2);
        vm.SelectedChat.ShouldBe(ChatNumbered(vm, 2));
    }

    /// <summary>Where a card is open "next question" does go to a chat, and what is said behind it is for there: also when the user has clicked that chat before Raven heard them.</summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_said_right_behind_next_question_goes_to_the_chat_of_the_card_it_found(bool clicked)
    {
        var (vm, brains, asks, _) = await DocsAskVmAsync();
        await PromptsAsync(vm, asks);
        vm.SelectedChat = ChatNumbered(vm, 1);
        var first = new TaskCompletionSource<WhisperTranscript>();
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(first.Task, Task.FromResult(Transcript("What does it test?", TimeSpan.FromSeconds(1))));
        var said = await QueueClipsAsync(vm, 2);
        vm.SelectedChat = ChatNumbered(vm, clicked ? 3 : 1);

        first.SetResult(Transcript("Next question.", TimeSpan.FromSeconds(1)));
        await WithinAsync(Task.WhenAll(said));
        await IsOverAsync(vm);

        var asked = vm.Log.Where(e => e.Kind == RavenLogKind.You).ShouldHaveSingleItem();
        (asked.Text, asked.Chat.Number).ShouldBe(("What does it test?", 3));
        brains.Windows[Quay].Asked.ShouldHaveSingleItem();
    }

    /// <summary>As any question it takes the floor from an answer on its way, and words that have not gone to the brain yet go along as its first half.</summary>
    [WpfFact]
    public async Task Next_question_asked_of_the_brain_takes_the_floor_as_any_question()
    {
        var (vm, _, _, _) = await DocsAskVmAsync();
        _brain.Gate = new TaskCompletionSource();
        _brain.IgnoresCancel = true; // an answer cut off takes a while to end
        Type(vm, "how is the lamp timer doing?");
        await Until(() => _brain.Sent.Count == 1);
        Type(vm, "and the crane log?");
        vm.GoToNextQuestionByKey();
        await SettleAsync();
        _brain.Gate.SetResult();
        _brain.Gate = null;

        await IsOverAsync(vm);

        _brain.Asked.Count.ShouldBe(2);
        _brain.Asked[1].ShouldEndWith("]\nand the crane log?\nNext question.");
        vm.Log.Select(e => e.Text).ShouldBe(["how is the lamp timer doing?", "and the crane log?", "Next question.", "Yard answer."]);
    }

    /// <summary>
    /// "Next?" is the app's own, and no brain has heard it. The card it was for has gone to VS Code by the time the user says yes: the brain is given what the yes stands for, and what is
    /// written is what they said.
    /// </summary>
    [WpfFact]
    public async Task A_yes_to_the_offer_of_a_card_that_is_gone_asks_the_brain_for_the_next_question()
    {
        var (vm, brains, asks, _) = await DocsAskVmAsync();
        vm.SelectedChat = ChatNumbered(vm, 1);
        var answered = await AsksFruitAsync(vm, asks, "lamp");
        _ = await AsksFruitAsync(vm, asks, "crane");
        await GraceAsync(vm);
        vm.ChooseOptionCommand.Execute(CardOf(vm, "lamp").Questions[0].Options[1]);
        await WithinAsync(answered);
        await GraceAsync(vm);
        await Until(() => vm.OffersNext); // heard to its end
        asks.ToVsCode("toolu_crane").ShouldBeTrue();
        await Until(() => !CardOf(vm, "crane").IsOpen);
        var written = vm.Log.Count;

        Type(vm, "yes");
        await IsOverAsync(vm);

        brains.Windows[Lighthouse].Asked.ShouldHaveSingleItem().ShouldEndWith("]\nNext question.");
        vm.Log.Skip(written).Select(e => (e.Kind, e.Text)).ShouldBe([(RavenLogKind.You, "yes"), (RavenLogKind.Raven, "Window answer.")]);
    }

    // #242: as any words of the user's: muted, what was said aloud is answered aloud, and what was typed, or asked for by a key, in writing
    [WpfTheory]
    [InlineData("said", true, true)]
    [InlineData("typed", true, false)]
    [InlineData("key", true, false)]
    [InlineData("said", false, true)]
    [InlineData("key", false, false)]
    public async Task Next_question_with_no_card_open_is_answered_aloud_while_muted_only_when_it_was_said_aloud(string way, bool asks, bool aloud)
    {
        var (vm, _, _, _) = await DocsAskVmAsync(asks: asks);
        vm.IsMuted = true;

        await AsksForNextAsync(vm, way);

        vm.Log[^1].Text.ShouldBe(asks ? "Yard answer." : NoneWaits);
        Said().ShouldBe(aloud ? vm.Log[^1].Text : "");
    }

    /// <summary>Asked for aloud, and muted before anything came of it, as before a meeting: the brain's answer is only written, and a card that came meanwhile only shown.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_question_said_aloud_is_quiet_once_Raven_was_muted_as_it_looked_who_asked(bool cardCame)
    {
        var (vm, _, asks, _) = await DocsAskVmAsync();
        var board = _yard.Gate = new TaskCompletionSource();
        await SayAloudAsync(vm, "Next question.", waitForAnswer: false);
        vm.IsMuted = true;
        _yard.Gate = null;
        if (cardCame)
        {
            await PromptsAsync(vm, asks);
        }

        board.SetResult();
        await IsOverAsync(vm);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        vm.SelectedChat.ShouldBe(cardCame ? ChatNumbered(vm, 3) : vm.YardChat);
        vm.Log.Where(e => e.Ask is null).Select(e => e.Text).ShouldBe(cardCame ? [] : ["Next question.", "Yard answer."]);
        _speech.Spoken.ShouldBeEmpty();
    }

    /// <summary>So is that none waits: only written, once Raven was muted since, in the grace too, and as it looks again.</summary>
    [WpfTheory]
    [InlineData("as Raven looks")]
    [InlineData("in the grace")]
    [InlineData("as Raven looks again")]
    public async Task Next_question_with_nobody_asking_is_only_written_once_Raven_was_muted_since(string when)
    {
        Transcribes(Task.FromResult(Transcript("Raven, next question.", TimeSpan.FromSeconds(1))));
        var (vm, _, _, _) = await DocsAskVmAsync(openMic: true, asks: false);
        await ToOpenMicAsync(vm);
        var board = new TaskCompletionSource();
        _yard.Gate = when == "as Raven looks" ? board : null;
        await TurnAsync(vm);
        vm.IsMuted = when != "as Raven looks again";
        _yard.Gate = when == "as Raven looks again" ? board : null;
        if (when == "as Raven looks")
        {
            board.SetResult();
        }

        await SettleAsync();
        _time.Advance(TrafficWatcher.NewsGrace);
        await SettleAsync();
        vm.IsMuted = true;
        board.TrySetResult();
        await IsOverAsync(vm);

        vm.Log.ShouldHaveSingleItem().Text.ShouldBe(NoneWaits);
        _speech.Spoken.ShouldBeEmpty();
    }

    /// <summary>"Next?" is for the cards: a chat that asked at the end of its turn is told when the user asks for the next question, and is not offered.</summary>
    [WpfFact]
    public async Task Next_question_is_not_offered_after_the_last_card_for_a_chat_that_asked_at_the_end_of_its_turn()
    {
        var (vm, _, asks, _) = await DocsAskVmAsync();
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
        var (vm, _, _, ledger) = await DocsAskVmAsync();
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
        var (vm, _, asks, _) = await DocsAskVmAsync();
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
        var (vm, _, _, ledger) = await DocsAskVmAsync();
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

        (await WithinAsync(Task.WhenAll(given))).ShouldBe([NothingNew + AskedSince + DocsAsked, NothingNew + AskedSince + DocsAsked, NothingNew, NothingNew]);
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
        var (vm, _, _, _) = await DocsAskVmAsync();
        _yard.Gate = new TaskCompletionSource(); // never answers

        var asking = vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null);
        _time.Advance(TimeSpan.FromSeconds(2));

        (await WithinAsync(asking)).ShouldBe(NothingNew);
    }

    /// <summary>One brain for every chat is given what it was before there were briefings, and the Yard is not looked at for it.</summary>
    [WpfFact]
    public async Task Whats_new_with_no_ledger_to_go_by_lists_nothing_asked()
    {
        var (vm, ledger) = await LedgerVmAsync();
        await EndsWithAsync((ChatLedger)ledger, "a", "the tests pass | it asks whether to merge"); // chat 2's
        await GraceAsync(vm);
        _yard.Gate = new TaskCompletionSource(); // never answers

        (await WithinAsync(vm.WhatsNewWithHeldAsync(YardMcp.OverviewChat, null))).ShouldBe(
            "New in chat 2, ContentAutomatorX:\n- ContentAutomatorX, chat \"Task a\" (chat id a): finished");
    }

    [WpfFact]
    public async Task A_chat_that_runs_in_CodeSwitchX_can_be_told_the_answer_too()
    {
        var (vm, _, _, _) = await DocsAskVmAsync();
        _yard.RunsHere("docs");

        (await NextOfTheToolAsync(vm)).ShouldContain("Docs pass");
    }
}
