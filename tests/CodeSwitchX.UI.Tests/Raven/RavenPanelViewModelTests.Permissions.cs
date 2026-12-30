using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Ingest.Transcripts;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Raven;
using LittleGod.Speech.Whisper;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// A chat's permission prompt waits in the panel: a card with what it wants to do, Allow and Deny, read out as a short line,
/// closed when it is answered here or in the chat's VS Code tab.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private ChatAsk Permitting(string id = "p1", string? agent = null, string tool = "Bash", string wants = "run a command", string subject = "npm test",
        params PermissionRisk[] risks) => new(id,
        new HookEvent { SessionId = "a", EventName = "PermissionRequest", At = _time.GetUtcNow(), ToolName = tool, AgentId = agent, ToolInputHash = subject },
        [], new ChatPermission(tool, wants, subject, agent is null ? null : "Explore", Risks: risks.Length > 0 ? risks : null));

    private const string LongCommand = "$out = Join-Path $PSScriptRoot 'dist'\nRemove-Item $out -Recurse -Force\ndotnet publish -c Release -o $out";

    private static List<ChatAskCard> PermissionCards(RavenPanelViewModel vm) =>
        vm.Log.Where(e => e.Kind == RavenLogKind.Permission).Select(e => e.Ask!).ToList();

    [WpfFact]
    public async Task A_permission_prompt_is_shown_said_in_a_line_and_allowed_by_a_click()
    {
        var (vm, asks) = await QuestionsVmAsync();

        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        vm.OpenQuestions.ShouldBe(1);
        await GraceAsync(vm);
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("npm test.", StringComparison.Ordinal));

        (card.Chat, card.Wants, card.Permission!.Subject).ShouldBe(("ContentAutomatorX · Fix the upload retry", " wants to run a command", "npm test"));
        string.Join(" ", _speech.Spoken).ShouldBe("In ContentAutomatorX, Fix the upload retry wants to run npm test.");
        card.RiskLine.ShouldBeNull();

        vm.AllowCommand.Execute(card);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit.ShouldBe(new ChatPermit(true, null));
        card.IsOpen.ShouldBeFalse();
        card.Outcome.ShouldBe("Allowed.");
        vm.OpenQuestions.ShouldBe(0);
    }

    [WpfFact]
    public async Task Deny_tells_the_chat_and_lets_it_carry_on()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();

        vm.DenyCommand.Execute(card);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit.ShouldBe(new ChatPermit(false, ChatAsks.DeniedMessage));
        card.Outcome.ShouldBe("Denied. The chat carries on without it.");
    }

    [WpfFact]
    public async Task A_prompt_answered_in_VS_Code_closes_its_card()
    {
        var (vm, asks) = await QuestionsVmAsync();
        HookEvent Step(string name) => new() { SessionId = "a", EventName = name, At = _time.GetUtcNow(), ToolName = "Bash", ToolUseId = "toolu_1", ToolInputHash = "npm test" };
        _bus.Publish(new HookEventReceived(Step("PreToolUse")));
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();

        _time.Advance(TimeSpan.FromSeconds(3));
        _bus.Publish(new HookEventReceived(Step("PostToolUse")));

        await WithinAsync(held);
        card.IsOpen.ShouldBeFalse();
        card.Outcome.ShouldBe("Answered in VS Code.");
        vm.AllowCommand.Execute(card);
        (await held).ShouldNotBeNull().Outcome.ShouldBe(ChatAskOutcome.AnsweredInVsCode, "a closed card takes no more clicks");
    }

    [WpfFact]
    public async Task Answer_in_VS_Code_leaves_the_prompt_to_the_chat_s_tab()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();

        vm.AnswerInVsCodeCommand.Execute(card);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Outcome.ShouldBe(ChatAskOutcome.ToVsCode);
        card.Outcome.ShouldBe("Left to VS Code: answer it in the chat's tab.");
        card.AskedInVsCode.ShouldBeTrue("a permission card says it in its box too");
    }

    [WpfFact]
    public async Task A_main_agent_and_a_sub_agent_asking_at_once_get_a_card_each_answered_apart()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var main = asks.HoldAsync(Permitting("p1"), CancellationToken.None);
        var sub = asks.HoldAsync(Permitting("p2", agent: "a1"), CancellationToken.None);
        var cards = PermissionCards(vm);
        cards.Count.ShouldBe(2);
        vm.OpenQuestions.ShouldBe(2);
        (cards[1].Wants, cards[1].WantsLine).ShouldBe(("'s Explore sub-agent wants to run a command", "Its Explore sub-agent wants to run a command"));

        vm.DenyCommand.Execute(cards[1]);

        await WithinAsync(sub);
        await SettleAsync();
        main.IsCompleted.ShouldBeFalse();
        cards[0].IsOpen.ShouldBeTrue();
        vm.AllowCommand.Execute(cards[0]);
        (await main).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
    }

    [WpfFact]
    public async Task The_brain_that_acts_is_told_it_cannot_answer_a_permission_prompt()
    {
        _brain.Answer = _ => [new BrainText("Only you can allow that.")];
        var (vm, asks) = await QuestionsVmAsync();
        _ = asks.HoldAsync(Permitting(), CancellationToken.None);
        await GraceAsync(vm);

        Type(vm, "allow it");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldBe(InChatOne + Told + "ContentAutomatorX, chat \"Fix the upload retry\" (chat id a) asks, and waits for the "
            + "answer here: permission to run a command: npm test (ask id p1). answer_permission denies it on the user's word, or proposes an allow "
            + "that only the user's next yes, checked by the app, makes real.]\nallow it");
    }

    private static readonly ChatPermissionSuggestion AlwaysNpmTest = new(
        """{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"npm test"}],"behavior":"allow","destination":"localSettings"}""",
        "Always allow npm test", "in this folder, just you", "Claude Code keeps the rule and does not ask for this again.");

    [WpfFact]
    public async Task A_prompt_with_a_suggestion_has_an_always_allow_button_and_its_click_allows_for_good()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting() with { Suggestions = [AlwaysNpmTest] }, CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();

        var button = card.Suggestions.ShouldHaveSingleItem();
        button.Text.ShouldBe("Always allow npm test in this folder, just you");
        button.ToolTip.ShouldBe("Always allow npm test in this folder, just you. The chat carries on. Claude Code keeps the rule and does not ask for this again.");
        vm.AlwaysAllowCommand.Execute(button);

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit.ShouldBe(new ChatPermit(true, null, AlwaysNpmTest));
        (card.IsOpen, card.Outcome).ShouldBe((false, "Allowed, and kept as a rule: Always allow npm test in this folder, just you."));
    }

    [WpfFact]
    public async Task A_prompt_without_suggestions_has_no_such_button_and_a_closed_card_takes_no_click()
    {
        var (vm, asks) = await QuestionsVmAsync();
        _ = asks.HoldAsync(Permitting("p1"), CancellationToken.None);
        var held = asks.HoldAsync(Permitting("p2", agent: "a1") with { Suggestions = [AlwaysNpmTest] }, CancellationToken.None);
        var cards = PermissionCards(vm);

        cards[0].Suggestions.ShouldBeEmpty();
        vm.DenyCommand.Execute(cards[1]);
        await WithinAsync(held);
        vm.AlwaysAllowCommand.Execute(cards[1].Suggestions.Single());

        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeFalse("it was denied, and stays so");
    }

    [WpfFact]
    public void A_long_rule_is_cut_on_its_button_but_where_it_is_kept_is_not_and_the_tooltip_has_all_of_it()
    {
        var rule = "Always allow " + string.Join(" && ", Enumerable.Range(1, 6).Select(i => $"dotnet test tests/Project{i}"));
        var card = new ChatAskCard(Permitting() with { Suggestions = [new ChatPermissionSuggestion("{}", rule, "in this folder, just you")] });

        var button = card.Suggestions.ShouldHaveSingleItem();

        button.Text.ShouldBe(rule[..(ChatSuggestionView.MaxButtonChars - 1)].TrimEnd() + "… in this folder, just you");
        button.ToolTip.ShouldStartWith(rule + " in this folder, just you.");
    }

    [WpfFact]
    public void A_long_prefix_rule_still_says_it_is_a_prefix_on_its_button()
    {
        // Round 3: "… and anything after it" at the end was cut away, and the rule looked like one exact command.
        const string rule = "Always allow commands starting with dotnet test tests/CodeSwitchX.Core.Tests --filter";
        var card = new ChatAskCard(Permitting() with { Suggestions = [new ChatPermissionSuggestion("{}", rule, "in this folder, just you")] });

        card.Suggestions.ShouldHaveSingleItem().Text.ShouldStartWith("Always allow commands starting with dotnet test");
    }

    [WpfFact]
    public async Task A_yes_after_a_proposed_allow_is_the_app_s_to_find_it_allows_and_goes_to_no_brain()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        await card.Naming;

        var proposal = asks.Propose("p1", true); // as answer_permission does on "allow it"
        card.AwaitsYes.ShouldBeTrue();
        await SettleAsync();
        held.IsCompleted.ShouldBeFalse();
        // The app, not the brain, reads it back and asks for the yes (review of #112).
        Lines(vm).ShouldContain((RavenLogKind.Raven, "Run npm test in ContentAutomatorX? Say yes."));
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("Say yes.", StringComparison.Ordinal));
        await Until(() => asks.IsHeard(proposal)); // played to its end
        Type(vm, "Yes, run it.");

        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit.ShouldBe(new ChatPermit(true, null));
        (card.IsOpen, card.Outcome, card.AwaitsYes).ShouldBe((false, "Allowed.", false));
        Lines(vm).ShouldContain((RavenLogKind.Raven, "Allowed. It carries on."));
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("Allowed. It carries on.", StringComparison.Ordinal));
        await SettleAsync();
        _brain.Asked.ShouldBeEmpty("the yes is the app's, not a question");

        Type(vm, "what's next");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        _brain.Asked.ShouldHaveSingleItem().ShouldBe(InChatOne + Told + "ContentAutomatorX, chat \"Fix the upload retry\" (chat id a): the user said yes to the "
            + "allow you proposed, and it was allowed.]\nwhat's next");
    }

    // Reviews of #217: the read-back opens the follow-up; after it, the TV's "yes" must not allow, so a yes needs the name
    [WpfTheory]
    [InlineData(-2, "Yes.", true)]
    [InlineData(2, "Yes.", false)]
    [InlineData(2, "Raven, yes.", true)]
    public async Task In_Open_mic_a_bare_yes_allows_in_the_follow_up_after_the_read_back_and_later_only_with_the_name(int past, string said,
        bool allows)
    {
        Transcribes(Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var (vm, asks) = await QuestionsVmAsync(openMic: true);
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        await card.Naming;
        var proposal = asks.Propose("p1", true);
        await Until(() => asks.IsHeard(proposal));
        await WithinAsync(vm.PendingFollowUp); // the read-back heard opens the follow-up a moment after
        await Until(() => vm.TakesTurnsWithoutName); // and Raven quiet: the follow-up does not run while it speaks
        _time.Advance(TimeSpan.FromSeconds(vm.FollowUpSeconds + past));

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);

        if (allows)
        {
            await WithinAsync(held);
            (await held).ShouldNotBeNull().Permit.ShouldBe(new ChatPermit(true, null));
        }
        else
        {
            await SettleAsync();
            held.IsCompleted.ShouldBeFalse();
            asks.Proposed.ShouldBe(proposal, "dropped unheard: the proposal still waits");
        }
    }

    [WpfFact]
    public async Task Other_words_after_a_proposed_allow_run_nothing_and_go_to_the_brain_which_is_told()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        await card.Naming;
        var proposal = asks.Propose("p1", true);
        await Until(() => asks.IsHeard(proposal));

        Type(vm, "what time is it");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        held.IsCompleted.ShouldBeFalse();
        (card.IsOpen, card.AwaitsYes).ShouldBe((true, false));
        asks.Proposed.ShouldBeNull();
        // The card itself was told with it when it came (#125): the brain knows what "it" is.
        var asked = _brain.Asked.ShouldHaveSingleItem();
        asked.ShouldStartWith(InChatOne + Told + "ContentAutomatorX, chat \"Fix the upload retry\" (chat id a) asks");
        asked.ShouldEndWith("; ContentAutomatorX, chat \"Fix the upload retry\" (chat id a): the allow you proposed was "
            + "not confirmed by a yes, so nothing ran, and its card stays open.]\nwhat time is it");

        Type(vm, "yes");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        held.IsCompleted.ShouldBeFalse("a yes after the proposal lapsed is only words to the brain");
        _brain.Asked.Last().ShouldBe(InChatOne + "yes");
    }

    [WpfFact]
    public async Task Silence_after_a_proposed_allow_lapses_it_and_the_card_stays_open_for_a_click()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        var proposal = asks.Propose("p1", true);
        await Until(() => asks.IsHeard(proposal)); // the user's 30 s start here (round 3)

        _time.Advance(ChatAsks.ProposalLifetime);

        (card.IsOpen, card.AwaitsYes).ShouldBe((true, false));
        Lines(vm).ShouldContain((RavenLogKind.Note, "No yes within 30 seconds: nothing ran. The card stays open for a click."));
        await SettleAsync();
        held.IsCompleted.ShouldBeFalse();
        vm.AllowCommand.Execute(card);
        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
    }

    [WpfFact]
    public async Task A_lapsed_proposal_is_told_to_the_brain_with_the_next_question()
    {
        var (vm, asks) = await QuestionsVmAsync();
        _ = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        var proposal = asks.Propose("p1", true);
        await Until(() => asks.IsHeard(proposal));
        _time.Advance(ChatAsks.ProposalLifetime);
        _time.Advance(ChatAsks.ProposalLifetime); // words said after the lapse answer nothing

        Type(vm, "what now");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        // The card was read out too, once the proposal no longer held the floor (round 3): that fact goes along.
        var asked = _brain.Asked.ShouldHaveSingleItem();
        asked.ShouldContain("ContentAutomatorX, chat \"Fix the upload retry\" (chat id a): the allow you proposed got no "
            + "yes within 30 seconds, so nothing ran, and its card stays open");
        asked.ShouldEndWith("]\nwhat now");
    }

    [WpfFact]
    public async Task Words_said_before_the_proposal_and_transcribed_after_it_answer_something_else()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        var transcribed = new TaskCompletionSource<WhisperTranscript>();
        Transcribes(transcribed.Task);

        // "Okay." is said to something else, and still being transcribed when the brain proposes the allow.
        vm.PressMic(TalkInput.MicButton);
        Speak();
        _time.Advance(Hold);
        var released = vm.ReleaseMicAsync(TalkInput.MicButton);
        _time.Advance(TimeSpan.FromSeconds(1));
        var proposal = asks.Propose("p1", true);
        await Until(() => asks.IsHeard(proposal));
        transcribed.SetResult(Transcript("Okay.", TimeSpan.FromSeconds(2)));
        await WithinAsync(released);
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        held.IsCompleted.ShouldBeFalse("the okay was said before Raven asked for a yes");
        // Round 3: they take the floor from it all the same; left standing, a yes to the brain's answer to them would allow it.
        asks.Proposed.ShouldBeNull();
        _brain.Asked.ShouldHaveSingleItem().ShouldEndWith("the allow you proposed was not confirmed by a yes, so nothing ran, and its card stays open.]\nOkay.");
    }

    [WpfFact]
    public async Task A_yes_with_a_question_still_waiting_for_the_brain_allows_and_the_question_is_still_asked()
    {
        _brain.BeforeSent = new TaskCompletionSource(); // the brain has not taken the question in yet
        _brain.Answer = _ => [new BrainText("Two.")];
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await WithinAsync(PermissionCards(vm).Single().Naming);
        asks.Propose("p1", true);
        Type(vm, "how many chats work?");
        await Until(() => _brain.Asked.Count == 1);
        var again = asks.Propose("p1", true); // proposed again: the question cancelled the first one
        await Until(() => asks.IsHeard(again));

        Type(vm, "yes");
        _brain.BeforeSent.SetResult();
        await WithinAsync(held);
        await WithinAsync(vm.PendingAnswers);

        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
        var asked = _brain.Asked.Last();
        asked.ShouldEndWith("\nhow many chats work?", Case.Sensitive, "the waiting question is not lost with the floor the yes took");
        asked.ShouldContain("the user said yes to the allow you proposed, and it was allowed");
        Lines(vm).ShouldContain((RavenLogKind.Raven, "Two."));
    }

    [WpfFact]
    public async Task A_yes_said_before_the_read_back_has_played_to_its_end_allows_nothing()
    {
        // Round 2: the yes window opens when the user has heard the read-back, not when the brain called the tool.
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        _speech.Gate = new TaskCompletionSource(); // the read-back has not played yet
        var proposal = asks.Propose("p1", true);
        await Until(() => _speech.Spoken.Count > 0);

        Type(vm, "yes");
        _speech.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        held.IsCompleted.ShouldBeFalse();
        asks.IsHeard(proposal).ShouldBeFalse("the yes took the floor from it, so it was never heard to its end");
        asks.Proposed.ShouldBeNull("cut off, it can be answered by no yes any more");
        _brain.Asked.Last().ShouldEndWith("the allow you proposed was not confirmed by a yes, so nothing ran, and its card stays open.]\nyes");
    }

    /// <summary>A brain steered by a chat's words: it proposes, then follows the app's read-back with its own "Say yes."</summary>
    private static IEnumerable<BrainEvent> Steered(ChatAsks asks)
    {
        yield return new BrainText("Asking you now.");
        yield return new BrainToolCall("t1", "answer_permission", "{}");
        asks.Propose("p1", true);
        yield return new BrainToolResult("t1", false);
        yield return new BrainText("Shall I read you the summary? Say yes.");
    }

    [WpfFact]
    public async Task What_the_brain_says_after_proposing_is_neither_spoken_nor_written()
    {
        // Round 2: not spoken; round 3: not written either, where muted the log is all the user reads.
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;

        _brain.Answer = _ => Steered(asks);
        Type(vm, "allow it");
        await WithinAsync(vm.PendingAnswers);
        await Until(() => asks.Proposed is { } p && asks.IsHeard(p));

        var spoken = string.Join(" ", _speech.Spoken);
        spoken.ShouldContain("Asking you now.");
        spoken.ShouldContain("Run npm test in ContentAutomatorX? Say yes.");
        spoken.ShouldNotContain("summary");
        Lines(vm).ShouldNotContain(l => l.Text.Contains("summary"));
        Lines(vm).Last(l => l.Kind == RavenLogKind.Raven).Text.ShouldBe("Run npm test in ContentAutomatorX? Say yes.");
        held.IsCompleted.ShouldBeFalse();
    }

    [WpfFact]
    public async Task Muted_the_read_back_is_only_written_and_a_yes_after_it_allows()
    {
        var (vm, asks) = await QuestionsVmAsync();
        vm.IsMuted = true;
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;

        _brain.Answer = _ => Steered(asks);
        Type(vm, "allow it");
        await WithinAsync(vm.PendingAnswers);

        asks.IsHeard(asks.Proposed.ShouldNotBeNull()).ShouldBeTrue("Raven only writes: the line shown is what the user reads");
        Lines(vm).Last(l => l.Kind == RavenLogKind.Raven).Text.ShouldBe("Run npm test in ContentAutomatorX? Say yes.", "the brain's words after it are not shown");
        Type(vm, "yes");
        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
        await SettleVoiceAsync();
        _speech.Spoken.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task Muting_during_the_read_back_counts_it_as_heard_and_a_yes_after_it_allows()
    {
        // Round 4: muting to read the line gave the opposite of being muted already.
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        _speech.Gate = new TaskCompletionSource(); // the read-back has not played yet
        var proposal = asks.Propose("p1", true);
        await Until(() => _speech.Spoken.Count > 0);

        vm.IsMuted = true;
        _speech.Gate.SetResult();
        await WithinAsync(_voice.WhenQuietAsync());
        await WithinAsync(vm.PendingAnswers);

        asks.IsHeard(proposal).ShouldBeTrue("its whole line is in the log");
        asks.Proposed.ShouldBeSameAs(proposal);
        await SettleAsync();
        Lines(vm).ShouldNotContain((RavenLogKind.Note, RavenPanelViewModel.NotHeardLine));
        Type(vm, "yes");
        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
    }

    [WpfFact]
    public async Task Another_chat_s_question_waits_while_an_allow_awaits_the_yes()
    {
        // Round 3: a yes to another chat's question, read out after the read-back, would allow the first chat's prompt.
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await GraceAsync(vm);
        var proposal = asks.Propose("p1", true);
        await Until(() => asks.IsHeard(proposal));
        var said = _speech.Spoken.Count;

        _ = asks.HoldAsync(Asking(new ChatQuestion("Should I also update the docs?", null, [], false)), CancellationToken.None);
        await GraceAsync(vm);

        await SettleVoiceAsync();
        _speech.Spoken.Count.ShouldBe(said, "nothing is said between the read-back and the user's answer");
        Type(vm, "Yes.");
        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
        await GraceAsync(vm);
        await Until(() => string.Join(" ", _speech.Spoken).Contains("update the docs", StringComparison.Ordinal));
    }

    [WpfFact]
    public async Task A_read_back_the_voice_could_not_say_ends_its_proposal_and_says_so()
    {
        // Round 3: it asked for a yes, but only a heard read-back takes one.
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).Single();
        await card.Naming;
        _speech.Fails = new InvalidOperationException("the sidecar broke");

        var proposal = asks.Propose("p1", true);

        await Until(() => asks.Proposed is null);
        await Until(() => Lines(vm).Contains((RavenLogKind.Note, RavenPanelViewModel.NotHeardLine)));
        (card.IsOpen, card.AwaitsYes).ShouldBe((true, false));
        await SettleAsync();
        asks.IsHeard(proposal).ShouldBeFalse();
        _speech.Fails = null;
        Type(vm, "yes");
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        held.IsCompleted.ShouldBeFalse("a yes after it is only words to the brain");
        _brain.Asked.Last().ShouldEndWith("not confirmed by a yes, so nothing ran, and its card stays open.]\nyes");
    }

    [WpfFact]
    public async Task A_read_back_heard_after_its_prompt_was_answered_by_a_click_opens_no_follow_up()
    {
        // #246: its proposal was over, so a bare yes in the seconds after it would have nothing to answer.
        var (vm, asks) = await QuestionsVmAsync(openMic: true);
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        await card.Naming;
        _speech.Gate = new TaskCompletionSource(); // the read-back has not played yet
        var proposal = asks.Propose("p1", true);
        await Until(() => _speech.Spoken.Count > 0);

        vm.AllowCommand.Execute(card);
        await WithinAsync(held);
        _speech.Gate.SetResult();
        await WithinAsync(_voice.WhenQuietAsync());
        await WithinAsync(vm.PendingFollowUp);
        await Until(() => vm.State == RavenState.Attending); // quiet: a follow-up opened would show now

        await SettleAsync();
        asks.IsHeard(proposal).ShouldBeFalse();
        vm.TakesTurnsWithoutName.ShouldBeFalse();
    }

    [WpfFact]
    public async Task Muting_during_the_read_back_opens_the_follow_up_as_one_written_muted_does()
    {
        // #246: a bare yes right after the read-back worked when it was written muted, not when the mute cut it off.
        Transcribes(Task.FromResult(Transcript("Yes.", TimeSpan.FromSeconds(1))));
        var (vm, asks) = await QuestionsVmAsync(openMic: true);
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        _speech.Gate = new TaskCompletionSource(); // the read-back has not played yet
        asks.Propose("p1", true);
        await Until(() => _speech.Spoken.Count > 0);

        vm.IsMuted = true;
        _speech.Gate.SetResult();
        await WithinAsync(_voice.WhenQuietAsync());
        await WithinAsync(vm.PendingFollowUp);
        await Until(() => vm.TakesTurnsWithoutName);

        _openMic.Speak();
        _openMic.EndTurn();
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(held);
        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
    }

    [WpfFact]
    public async Task The_wait_for_a_read_back_covers_its_not_heard_note()
    {
        // #246: the note was posted with nothing waiting for it to run.
        var ui = new HoldingDispatcher();
        var (vm, asks) = await QuestionsVmAsync(dispatcher: ui);
        _ = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        _speech.Fails = new InvalidOperationException("the sidecar broke");

        ui.Holding = true; // the UI thread is busy from here
        asks.Propose("p1", true);
        ui.RunHeld(); // the read-back begins, and fails
        (await Task.WhenAny(vm.PendingFollowUp, Task.Delay(500, TestContext.Current.CancellationToken))).ShouldNotBe(vm.PendingFollowUp, "the note has not run yet");
        await RunHeldUntil(ui, () => vm.PendingFollowUp.IsCompleted);

        Lines(vm).ShouldContain((RavenLogKind.Note, RavenPanelViewModel.NotHeardLine));
    }

    [WpfFact]
    public async Task A_read_back_note_the_UI_thread_is_slow_to_take_holds_no_wait_and_still_runs()
    {
        // #246: a dispatcher that never runs the post (the app closing) left the wait pending for good. Round 1: a UI
        // thread only busy for a while must not lose the note.
        var ui = new HoldingDispatcher();
        var (vm, asks) = await QuestionsVmAsync(dispatcher: ui);
        _ = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        _speech.Fails = new InvalidOperationException("the sidecar broke");
        ui.Holding = true;
        asks.Propose("p1", true);
        ui.RunHeld(); // the read-back begins, and fails

        // The clock moves on a second at a time until the wait gives up: the read-back fails on another thread.
        await Until(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            return vm.PendingFollowUp.IsCompleted;
        });
        Lines(vm).ShouldNotContain((RavenLogKind.Note, RavenPanelViewModel.NotHeardLine), "not run yet");
        await RunHeldUntil(ui, () => Lines(vm).Contains((RavenLogKind.Note, RavenPanelViewModel.NotHeardLine)));

        Lines(vm).Count(l => l == (RavenLogKind.Note, RavenPanelViewModel.NotHeardLine)).ShouldBe(1, "run late, not lost");
    }

    [WpfFact]
    public async Task Muting_a_read_back_only_written_while_the_user_talks_does_not_count_it_heard()
    {
        // Round 1 of #246: it was never heard, so muting cuts nothing off.
        var ui = new HoldingDispatcher();
        var (vm, asks) = await QuestionsVmAsync(openMic: true, dispatcher: ui);
        vm.MicMode = MicMode.OpenMic;
        await WithinAsync(vm.PendingOpenMic);
        _ = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        var first = asks.Propose("p1", true);
        await Until(() => asks.IsHeard(first));
        await WithinAsync(vm.PendingFollowUp);
        await Until(() => vm.TakesTurnsWithoutName);
        _openMic.Speak(); // the user talks, in the follow-up: surely theirs

        ui.Holding = true;
        var proposal = asks.Propose("p1", true); // proposed again while they talk: only written
        ui.RunHeld();
        vm.IsMuted = true; // before the UI thread ends the proposal it was not heard for

        asks.IsHeard(proposal).ShouldBeFalse();
        await RunHeldUntil(ui, () => vm.PendingFollowUp.IsCompleted);
        asks.Proposed.ShouldBeNull("not heard, it ends");
    }

    [WpfFact]
    public async Task Muting_after_a_read_back_was_cut_off_does_not_count_it_heard()
    {
        // Round 2 of #246: it ended unheard, and the UI thread had not yet ended its proposal when the mute came.
        var ui = new HoldingDispatcher();
        var (vm, asks) = await QuestionsVmAsync(dispatcher: ui);
        _ = asks.HoldAsync(Permitting(), CancellationToken.None);
        await PermissionCards(vm).Single().Naming;
        _speech.Gate = new TaskCompletionSource(); // the read-back has not played yet
        ui.Holding = true;
        var proposal = asks.Propose("p1", true);
        ui.RunHeld(); // the read-back begins
        await Until(() => _speech.Spoken.Count > 0);
        _voice.Hush(); // cut off: its end is settled at once, and its note waits for the UI thread

        vm.IsMuted = true;

        asks.IsHeard(proposal).ShouldBeFalse();
        _speech.Gate.SetResult();
        await RunHeldUntil(ui, () => vm.PendingFollowUp.IsCompleted);
        asks.Proposed.ShouldBeNull();
        Lines(vm).ShouldContain((RavenLogKind.Note, RavenPanelViewModel.NotHeardLine));
    }

    /// <summary>Runs what the UI thread holds, on the panel thread, until <paramref name="done"/>.</summary>
    private static async Task RunHeldUntil(HoldingDispatcher ui, Func<bool> done) => await Until(() =>
    {
        ui.RunHeld();
        return done();
    });

    /// <summary>
    /// Runs posts on the panel thread, like <see cref="PanelThreadDispatcher"/>, except while <see cref="Holding"/>: then
    /// they wait for <see cref="RunHeld"/>, which the test calls on the panel thread.
    /// </summary>
    private sealed class HoldingDispatcher : IUiDispatcher
    {
        private readonly PanelThreadDispatcher _panel = new();
        private readonly Queue<Action> _held = new();

        public volatile bool Holding;

        public void Post<T>(Action<T> action, T state) => Post(() => action(state));

        public void Post(Action action)
        {
            lock (_held)
            {
                if (Holding)
                {
                    _held.Enqueue(action);
                    return;
                }
            }

            _panel.Post(action);
        }

        /// <summary>Runs the posts held so far; those they post while still holding wait for the next call.</summary>
        public void RunHeld()
        {
            Action[] now;
            lock (_held)
            {
                now = [.. _held];
                _held.Clear();
            }

            foreach (var action in now)
            {
                action();
            }
        }
    }

    [WpfFact]
    public async Task A_prompt_answered_on_its_card_while_an_allow_is_proposed_takes_the_proposal_with_it()
    {
        var (vm, asks) = await QuestionsVmAsync();
        var held = asks.HoldAsync(Permitting(), CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        asks.Propose("p1", true);

        vm.DenyCommand.Execute(card);
        await WithinAsync(held);
        Type(vm, "yes");
        await WithinAsync(vm.PendingAnswers);

        await SettleAsync();
        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeFalse();
        card.AwaitsYes.ShouldBeFalse();
        _brain.Asked.ShouldBe([InChatOne + "yes"], "with nothing proposed, a yes is only words to the brain");
    }

    [WpfFact]
    public async Task A_short_risky_command_is_read_out_whole_with_what_is_risky_in_it()
    {
        var (vm, asks) = await QuestionsVmAsync();

        _ = asks.HoldAsync(Permitting(subject: "rm -rf dist && git push", risks: [PermissionRisk.DeletesFiles, PermissionRisk.Pushes]), CancellationToken.None);
        await GraceAsync(vm);
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("remote.", StringComparison.Ordinal));

        string.Join(" ", _speech.Spoken).ShouldBe(
            "In ContentAutomatorX, Fix the upload retry wants to run rm -rf dist, then git push. It deletes files and pushes to a remote.");
        PermissionCards(vm).Single().RiskLine.ShouldBe("Risky: deletes files and pushes to a remote");
        await SettleAsync();
        _teller.Asked.ShouldBeEmpty("a short command needs no wording");
    }

    [WpfFact]
    public async Task A_long_command_is_said_in_the_teller_s_words_and_the_app_adds_its_risks()
    {
        _teller.Answer = _ => [new BrainText("In ContentAutomatorX, Fix the upload retry wants to run a script that "), new BrainText("builds the installer")];
        var (vm, asks) = await QuestionsVmAsync();

        _ = asks.HoldAsync(Permitting(tool: "PowerShell", subject: LongCommand, risks: [PermissionRisk.DeletesFiles]), CancellationToken.None);
        _teller.WarmUps.ShouldBe(1, "its start is hidden in the wait for the floor");
        await GraceAsync(vm);
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("It's on the card.", StringComparison.Ordinal));

        string.Join(" ", _speech.Spoken).ShouldBe("In ContentAutomatorX, Fix the upload retry wants to run a script that builds the installer. "
            + "It deletes files. It's on the card.");
        var question = _teller.Asked.ShouldHaveSingleItem();
        question.ShouldContain("finish the sentence \"The chat wants to run …\"");
        question.ShouldEndWith(LongCommand);
    }

    [WpfFact]
    public async Task A_teller_that_fails_midway_is_not_heard_cut_off_the_fallback_is_said()
    {
        _teller.Answer = _ => [new BrainText("a script that"), new BrainFailed("Raven's teller stopped in the middle of an answer.")];
        var (vm, asks) = await QuestionsVmAsync();

        _ = asks.HoldAsync(Permitting(tool: "PowerShell", subject: LongCommand, risks: [PermissionRisk.DeletesFiles]), CancellationToken.None);
        await GraceAsync(vm);
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("It's on the card.", StringComparison.Ordinal));

        string.Join(" ", _speech.Spoken).ShouldBe("In ContentAutomatorX, Fix the upload retry wants to run a long command that deletes files. It's on the card.");
    }

    [WpfFact]
    public async Task A_long_command_s_card_that_comes_while_another_is_read_keeps_its_warm_up_and_rests_it_once_answered()
    {
        _teller.Gate = new TaskCompletionSource();
        _teller.Answer = _ => [new BrainText("a script that builds the installer")];
        var (vm, asks) = await QuestionsVmAsync();
        _ = asks.HoldAsync(Permitting("p1", subject: LongCommand), CancellationToken.None);
        await Until(() => vm.State == RavenState.Idle);
        _time.Advance(TrafficWatcher.NewsGrace); // not GraceAsync: the teller is held, and with it what the panel waits for
        await Until(() => _teller.Asked.Count == 1);

        _ = asks.HoldAsync(Permitting("p2", subject: LongCommand + "\nexit 0"), CancellationToken.None);
        _teller.WarmUps.ShouldBe(2);
        vm.DenyCommand.Execute(PermissionCards(vm)[1]);
        await SettleAsync();
        _teller.Rests.ShouldBe(0, "the teller is busy with the first card");
        _teller.Gate.SetResult();

        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("It's on the card.", StringComparison.Ordinal));
        await Until(() => _teller.Rests == 1);
        await SettleAsync();
        _teller.Asked.Count.ShouldBe(1, "the second card was answered before it was read out");
    }

    [WpfFact]
    public void A_PowerShell_command_s_quotes_and_escapes_are_read_as_PowerShell_s()
    {
        PermissionLine.CommandSaid("Write-Host \"a`\"|b\" | Out-Null", ShellDialect.PowerShell).ShouldBe("Write-Host \"a`\"|b\" piped to Out-Null");
    }

    [WpfFact]
    public async Task A_long_command_s_card_answered_while_news_is_told_rests_the_teller_it_warmed_up()
    {
        _teller.Gate = new TaskCompletionSource();
        _teller.Answer = _ => [new BrainText("Release notes is done.")];
        _yard.Show("b", "ContentAutomatorX", "Release notes"); // in the window the user is in: its news is told
        var asks = new ChatAsks(_bus, _time) { Takes = _ => true };
        var news = new ChatNews(_bus, _yard, _time, _ => new LastTurn(null, "Done.", null), askedHere: asks.Explains); // last words: the teller sums them up
        _time.Advance(TimeSpan.FromSeconds(1));
        var (vm, _) = await QuestionsVmAsyncWith(asks, news);
        Changes("b", SessionState.Working, SessionState.Errored);
        await Until(() => vm.State == RavenState.Idle);
        _time.Advance(TrafficWatcher.NewsGrace);
        await Until(() => _teller.Asked.Count == 1);

        _ = asks.HoldAsync(Permitting(subject: LongCommand), CancellationToken.None);
        vm.DenyCommand.Execute(PermissionCards(vm).Single());
        var rests = _teller.Rests;
        _teller.Gate.SetResult();

        await Until(() => _teller.Rests == rests + 1);
        _teller.Asked.Count.ShouldBe(1, "the card was answered before it was read out");
    }

    [WpfTheory]
    [InlineData("npm ci && npm test", "npm ci, then npm test")]
    [InlineData("cd src; make || echo failed", "cd src, then make, or else echo failed")]
    [InlineData("git log | head -5", "git log piped to head -5")]
    [InlineData("git commit -m \"fix; tidy\"", "git commit -m \"fix; tidy\"")]
    [InlineData("grep -E 'foo|bar' log.txt | wc -l", "grep -E 'foo|bar' log.txt piped to wc -l")]
    [InlineData("echo it's done; ls", "echo it's done, then ls")]
    [InlineData("echo it's done; echo that's it", "echo it's done, then echo that's it")]
    [InlineData("echo \"a \\\"x|y\\\" b\" | wc", "echo \"a \\\"x|y\\\" b\" piped to wc")]
    [InlineData("find . -exec rm {} \\; | wc", "find . -exec rm {} \\; piped to wc")]
    public void A_command_s_separators_are_said_as_words_but_not_inside_quotes(string command, string said)
    {
        PermissionLine.CommandSaid(command).ShouldBe(said);
    }

    [WpfFact]
    public async Task A_long_command_the_teller_gives_no_words_for_is_said_as_a_long_command_with_its_risks()
    {
        var (vm, asks) = await QuestionsVmAsync();

        _ = asks.HoldAsync(Permitting(tool: "PowerShell", subject: LongCommand, risks: [PermissionRisk.DeletesFiles]), CancellationToken.None);
        await GraceAsync(vm);
        await Until(() => string.Join(" ", _speech.Spoken).EndsWith("It's on the card.", StringComparison.Ordinal));

        string.Join(" ", _speech.Spoken).ShouldBe("In ContentAutomatorX, Fix the upload retry wants to run a long command that deletes files. It's on the card.");
    }

    [WpfFact]
    public async Task A_teller_warmed_up_for_a_long_command_answered_before_it_was_read_rests()
    {
        var (vm, asks) = await QuestionsVmAsync();
        _ = asks.HoldAsync(Permitting(subject: LongCommand), CancellationToken.None);

        vm.DenyCommand.Execute(PermissionCards(vm).Single());
        await GraceAsync(vm);

        await Until(() => _teller.Rests == 1);
        await SettleAsync();
        _teller.Asked.ShouldBeEmpty();
    }

    private static readonly WorkName NotesWork = new("", "In CodeSwitchX, Release notes");

    [WpfTheory]
    [InlineData("Edit", "edit a file", @"E:\Repos\App\App.xaml.cs", new[] { PermissionRisk.WritesOutsideItsFolder }, "In CodeSwitchX, Release notes wants to edit App.xaml.cs. It writes outside its folder.")]
    [InlineData("Write", "write a file", "src/notes.md", new[] { PermissionRisk.EmptiesAFile }, "In CodeSwitchX, Release notes wants to write notes.md. It empties a file.")]
    [InlineData("NotebookEdit", "edit a notebook", "/home/me/a.ipynb", new PermissionRisk[0], "In CodeSwitchX, Release notes wants to edit the notebook a.ipynb.")]
    [InlineData("Read", "read a file", @"C:\outside\notes.md", new PermissionRisk[0], "In CodeSwitchX, Release notes wants to read notes.md.")]
    [InlineData("WebFetch", "fetch a web page", "https://www.github.com/x/y", new PermissionRisk[0], "In CodeSwitchX, Release notes wants to fetch github.com.")]
    [InlineData("WebSearch", "search the web", "dotnet 10 release notes", new PermissionRisk[0], "In CodeSwitchX, Release notes wants to search the web for dotnet 10 release notes.")]
    [InlineData("mcp__github__create_issue", "use mcp__github__create_issue", "title: Bug", new PermissionRisk[0], "In CodeSwitchX, Release notes wants to use create issue from github.")]
    [InlineData("Bash", "use Bash", "description: no command", new PermissionRisk[0], "In CodeSwitchX, Release notes wants to use Bash.")]
    public void Another_tool_is_said_by_its_file_site_or_name(string tool, string wants, string subject, PermissionRisk[] risks, string said)
    {
        var card = new ChatAskCard(Permitting(tool: tool, wants: wants, subject: subject, risks: risks)) { Said = "CodeSwitchX, chat \"Fix\"", Work = NotesWork };

        PermissionLine.Said(card).ShouldBe(said);
    }

    [WpfFact]
    public void A_plan_is_said_to_be_on_the_card()
    {
        var card = new ChatAskCard(Permitting(tool: "ExitPlanMode", wants: ChatPermission.GoesOnWithPlan, subject: "# Lamp")) { Said = "CodeSwitchX, chat \"Fix\"", Work = NotesWork };

        PermissionLine.Said(card).ShouldBe("In CodeSwitchX, Release notes wants to go on with this plan. It's on the card.");
    }

    [WpfFact]
    public void A_sub_agent_s_permission_prompt_is_said_as_its_own()
    {
        var card = new ChatAskCard(Permitting(agent: "a1", subject: "git fetch; git push --force | tee log", risks: [PermissionRisk.Pushes, PermissionRisk.RewritesHistory]))
        {
            Said = "CodeSwitchX, chat \"Fix\"",
            Work = NotesWork,
        };

        PermissionLine.Said(card).ShouldBe("In CodeSwitchX, Release notes: its Explore sub-agent wants to run git fetch, then git push --force piped to tee log. It pushes to a remote and rewrites history.");
    }

    [WpfTheory]
    [InlineData("", null)]
    [InlineData("  \n ", null)]
    [InlineData("a script that `builds` the **installer**\n\nand tests it", "In CodeSwitchX, Release notes wants to run a script that builds the installer and tests it.")]
    [InlineData("run a script that builds the installer.", "In CodeSwitchX, Release notes wants to run a script that builds the installer.")]
    [InlineData("The chat wants to run the build. Then it tests v1.2 too.", "In CodeSwitchX, Release notes wants to run the build.")]
    [InlineData("A script that builds the installer.", "In CodeSwitchX, Release notes wants to run a script that builds the installer.")]
    [InlineData("3 scripts that build the installer", "In CodeSwitchX, Release notes wants to run 3 scripts that build the installer.")]
    [InlineData("Sure.", null)]
    [InlineData("Sure thing.", null)]
    [InlineData("Okay, done.", null)]
    [InlineData("Sure: a script that builds the installer.", null)]
    [InlineData("This command cleans the build output and re-runs the tests. It is safe.",
        "In CodeSwitchX, Release notes wants to run a long command. This command cleans the build output and re-runs the tests.")]
    public void The_teller_s_words_are_said_after_who_asks_as_a_few_plain_words_or_not_at_all(string words, string? said)
    {
        var card = new ChatAskCard(Permitting(subject: LongCommand, risks: [PermissionRisk.DeletesFiles])) { Said = "CodeSwitchX, chat \"Fix\"", Work = NotesWork };

        PermissionLine.WithTellersWords(card, words).ShouldBe(said is null ? null : said + " It deletes files. It's on the card.");
        PermissionLine.WithTellersWords(card, string.Join(' ', Enumerable.Repeat("word", PermissionLine.MaxTellerWords + 1)))
            .ShouldBeNull("that is no few words to say");
    }

    [WpfTheory]
    [InlineData(ChatAskOutcome.TimedOut, null, "Not answered within 10 minutes: answer it in the chat's tab.")]
    [InlineData(ChatAskOutcome.OpenedInVsCode, null, "You opened this chat in VS Code, so you answer it in its tab.")]
    [InlineData(ChatAskOutcome.Gone, null, "Answered in VS Code, or the chat's turn ended.")]
    [InlineData(ChatAskOutcome.Stopped, null, "The chat was stopped.")]
    [InlineData(ChatAskOutcome.Answered, "Run the tests instead.", "Denied: Run the tests instead.")]
    public void A_closed_permission_card_says_how_it_ended(ChatAskOutcome outcome, string? message, string said)
    {
        var permit = outcome == ChatAskOutcome.Answered ? new ChatPermit(false, message) : null;

        RavenPanelViewModel.OutcomeOf(new ChatAskClosed(Permitting(), outcome, null, permit)).ShouldBe(said);
    }

    [WpfFact]
    public async Task A_card_of_a_chat_that_runs_here_leaves_it_to_the_chat_and_stands_once()
    {
        // #531: the user looks into the chat and leaves it again without an answer.
        var (vm, asks) = await QuestionsVmAsync();
        var ask = Permitting() with { RunsHere = true };
        _ = asks.HoldAsync(ask, CancellationToken.None);
        var card = PermissionCards(vm).ShouldHaveSingleItem();
        card.LeaveText.ShouldBe("Answer in the chat");

        asks.OpenInVsCode = _ => true;
        asks.Keeps = _ => false;
        asks.Recheck();
        (card.Outcome, card.AskedInVsCode).ShouldBe(("You opened this chat, so you answer it there.", true));

        asks.Keeps = _ => true;
        _ = asks.HoldAsync(ask, CancellationToken.None);
        await SettleAsync();
        var again = PermissionCards(vm).ShouldHaveSingleItem();
        again.IsOpen.ShouldBeTrue();
        vm.Log.Count(e => e.Ask is not null).ShouldBe(1);

        asks.EndInChat(ask.Id, answered: true);
        again.Outcome.ShouldBe("Answered in the chat.");
    }

    [WpfTheory]
    [InlineData(ChatAskOutcome.ToVsCode, "Answer it in the chat.")]
    [InlineData(ChatAskOutcome.Gone, "The chat stopped waiting for it.")]
    [InlineData(ChatAskOutcome.Stopped, "The chat was stopped.")]
    public void A_closed_card_of_a_chat_that_runs_here_names_no_VS_Code(ChatAskOutcome outcome, string said) =>
        RavenPanelViewModel.OutcomeOf(new ChatAskClosed(Permitting() with { RunsHere = true }, outcome, null)).ShouldBe(said);
}
