using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// A chat's question waits in the panel: a card with its options, read out once the floor is free, answered by a click,
/// by Send, or by voice through the brain, or left to VS Code.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private async Task<(RavenPanelViewModel Vm, ChatAsks Asks)> QuestionsVmAsync(ChatNews? news = null, bool openMic = false, IUiDispatcher? dispatcher = null)
    {
        _yard.Show("a", "ContentAutomatorX", "Fix the upload retry");
        var asks = new ChatAsks(_bus, _time) { Takes = _ => true };
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, dispatcher ?? new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, news, _teller, openMic ? _openMic : null, asks: asks, yard: _yard);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        InContentAutomatorX(vm);
        return (vm, asks);
    }

    /// <summary>ContentAutomatorX, where "a" runs, is window 1, and the user is in its chat: a chat on no tile asks in VS Code (#148).</summary>
    private static void InContentAutomatorX(RavenPanelViewModel vm)
    {
        vm.SetWorkspaces([(FakeYardDirectory.WorkspaceOf("ContentAutomatorX"), 1, "ContentAutomatorX")]);
        vm.Shows(vm.Chats.Single(c => c.Number == 1).WorkspaceId);
    }

    /// <summary>What Raven is told of what is on screen (#534), with ContentAutomatorX open, where "a" runs.</summary>
    private static readonly string InChatOne = ScreenIs("ContentAutomatorX");

    /// <summary>What Raven is told with a project on screen, and maybe a chat of it, as in <c>, with its Claude Code chat "…" (id …)</c>.</summary>
    private static string ScreenIs(string project, string chat = "") => $"[On screen is {project}{chat}. \"Here\" and \"this chat\" mean that; \"it\" means "
        + "what you were last talking about. For anything that sends, closes or answers, what is on screen is never enough.]\n";

    /// <summary>What Raven is told with the Yard on screen.</summary>
    private const string OnTheYard = "[On screen is the Yard, and no project in particular.]\n";

    private ChatAsk Asking(params ChatQuestion[] questions) => new("toolu_1",
        new HookEvent { SessionId = "a", EventName = "PreToolUse", At = _time.GetUtcNow(), ToolName = "AskUserQuestion", ToolUseId = "toolu_1" },
        questions.Length > 0 ? questions : [Fruit]);

    private static readonly ChatQuestion Fruit = new("Which fruit?", "Fruit", [new ChatQuestionOption("Apple", "red"), new ChatQuestionOption("Banana", null)], false);

    private static readonly ChatQuestion Colours = new("Which colours?", null, [new ChatQuestionOption("Red", null), new ChatQuestionOption("Blue", null)], true);

    private static ChatAskCard Card(RavenPanelViewModel vm) => vm.Log.Single(e => e.Kind == RavenLogKind.Question).Ask!;

    [WpfFact]
    public async Task A_chat_s_question_is_shown_read_out_and_answered_by_a_click_on_its_option()
    {
        var (vm, asks) = await QuestionsVmAsync();

        var held = asks.HoldAsync(Asking(), CancellationToken.None);
        var card = Card(vm);
        vm.OpenQuestions.ShouldBe(1);
        await GraceAsync(vm);
        // Spoken in pieces, a sentence each: wait for the last.
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("Banana.", StringComparison.Ordinal));

        card.Chat.ShouldBe("ContentAutomatorX · Fix the upload retry");
        string.Join(" ", _speech.Spoken).ShouldBe("In ContentAutomatorX, Fix the upload retry wants to know: Which fruit? Apple or Banana.");
        card.NeedsSend.ShouldBeFalse();

        vm.ChooseOptionCommand.Execute(card.Questions[0].Options[1]);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Answers.ShouldBe(["Banana"]);
        card.IsOpen.ShouldBeFalse();
        card.Outcome.ShouldBe("Answered: Banana");
        vm.OpenQuestions.ShouldBe(0);
        vm.ChooseOptionCommand.Execute(card.Questions[0].Options[0]);
        await SettleAsync();
        card.Questions[0].Options[0].IsChosen.ShouldBeFalse("an answered card takes no more clicks");
    }

    [WpfFact]
    public async Task Several_questions_are_sent_together_once_each_has_an_option()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(Fruit, Colours), CancellationToken.None);
        var card = Card(vm);
        card.NeedsSend.ShouldBeTrue();

        vm.ChooseOptionCommand.Execute(card.Questions[0].Options[0]);
        vm.ChooseOptionCommand.Execute(card.Questions[1].Options[0]);
        vm.ChooseOptionCommand.Execute(card.Questions[1].Options[1]);
        await SettleAsync();
        held.IsCompleted.ShouldBeFalse("nothing goes before Send");
        vm.ChooseOptionCommand.Execute(card.Questions[0].Options[1]);
        card.Questions[0].Options.Select(o => o.IsChosen).ShouldBe([false, true], "a question that takes one option keeps the last one clicked");
        card.CanSend.ShouldBeTrue();

        vm.SendAnswersCommand.Execute(card);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Answers.ShouldBe(["Banana", "Red, Blue"]);
    }

    [WpfFact]
    public async Task Send_waits_until_every_question_has_an_option()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(Fruit, Colours), CancellationToken.None);
        var card = Card(vm);

        vm.ChooseOptionCommand.Execute(card.Questions[0].Options[0]);
        card.CanSend.ShouldBeFalse();
        vm.SendAnswersCommand.Execute(card);

        await SettleAsync();
        held.IsCompleted.ShouldBeFalse();
    }

    [WpfFact]
    public async Task Answer_in_VS_Code_leaves_the_question_to_the_chat_s_tab()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(), CancellationToken.None);
        var card = Card(vm);

        vm.AnswerInVsCodeCommand.Execute(card);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Outcome.ShouldBe(ChatAskOutcome.ToVsCode);
        card.IsOpen.ShouldBeFalse();
        card.Outcome.ShouldBe("Left to VS Code: it asks there.");
        card.AskedInVsCode.ShouldBeTrue("VS Code asks it now: the card says so in its box, not greyed out");
        card.HandedToVsCode.ShouldBeTrue();
    }

    [WpfFact]
    public async Task A_question_let_go_as_the_Cab_opened_its_chat_says_the_user_answers_it_in_VS_Code()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(), CancellationToken.None);
        var card = Card(vm);

        asks.Keeps = _ => false;
        asks.OpenInVsCode = _ => true;
        asks.Recheck();

        await WithinAsync(held);
        (card.IsOpen, card.AskedInVsCode).ShouldBe((false, true));
        card.Outcome.ShouldBe("You opened this chat in VS Code, so you answer it there.");
    }

    [WpfFact]
    public async Task A_question_left_to_VS_Code_and_answered_there_no_longer_says_VS_Code_asks_it()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(), CancellationToken.None);
        var card = Card(vm);
        vm.AnswerInVsCodeCommand.Execute(card);
        await WithinAsync(held);

        _bus.Publish(new HookEventReceived(new HookEvent
        {
            SessionId = "a", EventName = "PostToolUse", At = _time.GetUtcNow(), ToolName = "AskUserQuestion", ToolUseId = "toolu_1",
        }));

        (card.IsOpen, card.AskedInVsCode, card.Outcome).ShouldBe((false, false, "Answered in VS Code."));
        card.HandedToVsCode.ShouldBeTrue("its options were answered there: they do not come back greyed out");
    }

    [WpfFact]
    public async Task A_question_left_to_VS_Code_whose_turn_ends_there_unanswered_says_it_is_done_there()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(), CancellationToken.None);
        var card = Card(vm);
        vm.AnswerInVsCodeCommand.Execute(card);
        await WithinAsync(held);

        _bus.Publish(new HookEventReceived(new HookEvent { SessionId = "a", EventName = "Stop", At = _time.GetUtcNow() }));

        (card.AskedInVsCode, card.Outcome).ShouldBe((false, "Done in VS Code."));
    }

    [WpfFact]
    public async Task A_question_answered_here_is_not_asked_in_VS_Code()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(), CancellationToken.None);
        var card = Card(vm);

        vm.ChooseOptionCommand.Execute(card.Questions[0].Options[1]);

        await WithinAsync(held);
        (card.IsOpen, card.AskedInVsCode, card.HandedToVsCode).ShouldBe((false, false, false));
    }

    [WpfTheory]
    [InlineData(ChatAskOutcome.TimedOut, "Not answered within 10 minutes: VS Code asks it now.", true)]
    [InlineData(ChatAskOutcome.OpenedInVsCode, "You opened this chat in VS Code, so you answer it there.", true)]
    [InlineData(ChatAskOutcome.Gone, "The chat stopped waiting for it.", false)]
    public void A_closed_question_card_says_how_it_ended_and_whether_VS_Code_asks_it(ChatAskOutcome outcome, string said, bool inVsCode)
    {
        var closed = new ChatAskClosed(Asking(), outcome, null);

        RavenPanelViewModel.OutcomeOf(closed).ShouldBe(said);
        ChatAsks.AsksInVsCode(closed.Outcome).ShouldBe(inVsCode);
    }

    [WpfFact]
    public async Task The_brain_that_acts_is_told_the_question_with_the_user_s_words_so_the_first_one_answers_it()
    {
        _brain.Answer = _ => [new BrainText("Answered.")];
        var (vm, asks) = await QuestionsVmAsync();
        _ = asks.HoldAsync(Asking(), CancellationToken.None);
        await GraceAsync(vm);
        await SettleVoiceAsync();

        Type(vm, "the first one");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldBe(InChatOne + Told + "read out to them: ContentAutomatorX, chat \"Fix the upload retry\" (chat id a) asks, and waits for the "
            + "answer here: \"Which fruit?\" (one of: Apple, Banana). answer_question answers it.]\nthe first one");
    }

    [WpfFact]
    public async Task A_question_answered_since_it_was_read_out_is_not_told_to_the_brain_as_waiting()
    {
        _brain.Answer = _ => [new BrainText("Nothing waits.")];
        var (vm, asks) = await QuestionsVmAsync();
        _ = asks.HoldAsync(Asking(), CancellationToken.None);
        await GraceAsync(vm);
        await Until(() => _speech.Spoken.Count > 0);
        vm.ChooseOptionCommand.Execute(Card(vm).Questions[0].Options[1]);

        Type(vm, "does anything wait for me?");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldNotContain("waits for the answer here");
    }

    [WpfFact]
    public async Task A_chat_stopped_while_its_question_waits_says_so_on_the_card()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(), CancellationToken.None);

        asks.Stop("a");

        await WithinAsync(held);
        Card(vm).Outcome.ShouldBe("The chat was stopped.");
    }

    [WpfFact]
    public async Task A_question_answered_by_voice_shows_its_answer_on_the_card()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Asking(), CancellationToken.None);

        asks.Answer("toolu_1", ["something of my own"]);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Answers.ShouldBe(["something of my own"]);
        Card(vm).Outcome.ShouldBe("Answered: something of my own");
    }

    [WpfFact]
    public async Task Muted_the_question_is_only_shown()
    {
        var (vm, asks) = await QuestionsVmAsync();
        vm.IsMuted = true;
        _ = asks.HoldAsync(Asking(), CancellationToken.None);

        await GraceAsync(vm);

        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
        Card(vm).IsOpen.ShouldBeTrue();
    }

    [WpfFact]
    public async Task With_chat_news_off_a_question_is_still_read_out()
    {
        var (vm, asks) = await QuestionsVmAsync();
        vm.SpeakNews = false;
        _ = asks.HoldAsync(Asking(), CancellationToken.None);

        await GraceAsync(vm);

        await SettleVoiceAsync();
        string.Join(" ", _speech.Spoken).ShouldContain("Which fruit?", customMessage: "the setting is about what merely finished; the mutes are for cards (#534)");
        Card(vm).IsOpen.ShouldBeTrue();
    }

    [WpfFact]
    public async Task A_question_goes_before_the_news_and_its_waiting_is_no_news()
    {
        _teller.Answer = _ => [new BrainText("Release notes is done.")];
        _yard.Show("b", "ContentAutomatorX", "Release notes"); // in the window the user is in: its news is spoken
        var asks = new ChatAsks(_bus, _time) { Takes = _ => true };
        var news = new ChatNews(_bus, _yard, _time, _ => null, askedHere: asks.Explains);
        _time.Advance(TimeSpan.FromSeconds(1));
        var (vm, _) = await QuestionsVmAsyncWith(asks, news);
        vm.TalkedAbout(FakeYardDirectory.WorkspaceOf("ContentAutomatorX")); // what merely finishes is said there

        Changes("b", SessionState.Working, SessionState.Idle);
        _ = asks.HoldAsync(Asking(), CancellationToken.None);
        Changes("a", SessionState.Working, SessionState.Waiting);
        await GraceAsync(vm);
        await GraceAsync(vm);
        // The question is read in two pieces: wait for the news itself. It has no last words: the app says it, no teller.
        await Until(() => _speech.Spoken.Contains("In ContentAutomatorX, Release notes is finished."));

        string.Join(" ", _speech.Spoken).ShouldStartWith("In ContentAutomatorX, Fix the upload retry wants to know: Which fruit?");
        _speech.Spoken[^1].ShouldBe("In ContentAutomatorX, Release notes is finished.");
        await SettleAsync();
        vm.Log.Single(e => e.Kind == RavenLogKind.News).Lines!.Select(l => l.SessionId).ShouldBe(["b"], "the card tells that the chat needs the user");
    }

    private async Task<(RavenPanelViewModel Vm, ChatAsks Asks)> QuestionsVmAsyncWith(ChatAsks asks, ChatNews news)
    {
        _yard.Show("a", "ContentAutomatorX", "Fix the upload retry");
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, news, _teller, asks: asks, yard: _yard);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        InContentAutomatorX(vm);
        return (vm, asks);
    }

    [WpfFact]
    public void What_Raven_says_of_several_questions_names_each_and_its_options()
    {
        var card = new ChatAskCard(Asking(Fruit, Colours)) { Said = "CodeSwitchX, chat \"Release notes\"", Work = NotesWork };

        RavenPanelViewModel.QuestionSentence([card]).ShouldBe(
            "In CodeSwitchX, Release notes wants to know 2 things. Which fruit? Apple or Banana. Which colours? Any of Red or Blue.");
    }
}
