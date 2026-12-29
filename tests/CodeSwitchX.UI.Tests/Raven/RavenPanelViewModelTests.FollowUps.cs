using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using LittleGod.Speech;
using LittleGod.Speech.Whisper;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>
/// #503: what the user says later of something Raven follows, and what Raven knows of it. Every brain is told what is followed with each question. The words of that by
/// themselves: <see cref="MissionsTests"/>. What comes of a follow-up: <c>RavenPanelViewModelTests.Missions.cs</c>.
/// </summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string InHarborNow = "[The user is in chat 2, Harbor: \"it\" and \"this\" mean that window unless they name another.]\n";

    /// <summary>What the brain was told of what is followed in front of a question or a report; "" for nothing.</summary>
    private static string FollowUpsIn(string asked)
    {
        var from = asked.IndexOf("[Follow-ups: ", StringComparison.Ordinal);
        return from < 0 ? "" : asked[from..(asked.IndexOf("]\n", from, StringComparison.Ordinal) + 2)];
    }

    /// <summary>"What are you waiting for?" was answered with a guess: a brain's conversation may have begun anew, and another chat's brain had never known.</summary>
    [WpfFact]
    public async Task A_question_goes_with_what_Raven_follows_right_after_the_briefing()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Says("The docs."));
        await AsksInAsync(vm, 2, "have the docs published");
        _yard.Now("docs", SessionState.Working);
        _time.Advance(TimeSpan.FromMinutes(3));

        await AsksInAsync(vm, 2, "what are you waiting for?");
        await AsksInAsync(vm, 0, "what are you waiting for?");

        FollowUpsIn(harbor.Asked[0]).ShouldBeEmpty("nothing was followed yet");
        const string docs = "\n\"Docs pass\" in Harbor (id docs): given the task \"publish the pages\" 3 minutes ago, for the user's words \"have the docs published\"; still at work";
        harbor.Asked[1].ShouldBe(KeptNote + BriefingTests.ThisWindow + "\nHarbor: \"Docs pass\" (id docs, send_to \"docs-1a\") is working, for 1m.]\n"
            + MissionsTests.FollowUps + docs + ".]\n" + InHarborNow + "what are you waiting for?");
        _brain.Asked.ShouldHaveSingleItem().ShouldEndWith("]\n" + MissionsTests.FollowUps + docs + "; asked in chat 2 Harbor.]\nwhat are you waiting for?");
    }

    /// <summary>The report says what is to be told of its own. Beside it stands what else is followed, one that waits for its turn to be told too.</summary>
    [WpfFact]
    public async Task A_report_goes_with_what_else_is_followed_and_not_with_its_own()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = Answers([.. Gives("docs", "publish the pages"), .. Gives("crane", "log the cranes"), .. Gives("lamp", "light the lamp")], Says("Published."), Says("Logged."));
        await AsksInAsync(vm, 2, "have the docs published, the cranes logged and the lamp lit");
        _yard.Now("lamp", SessionState.Working);
        vm.PressMic(TalkInput.MicButton); // the user talks: neither is told before both are due
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await EndsAskedAsync(ledger, "crane", "log the cranes", "the cranes are logged");
        _time.Advance(Hold);
        await vm.ReleaseMicAsync(TalkInput.MicButton);

        await TellsAllAsync(vm);

        var (first, second) = (Reports(harbor)[0], Reports(harbor)[1]);
        const string words = "2 minutes ago, for the user's words \"have the docs published, the cranes logged and the lamp lit\"";
        const string lamp = "\n\"Lamp timer\" in Lighthouse (id lamp): given the task \"light the lamp\" " + words + "; still at work.]\n";
        first.ShouldContain("You gave the chat \"Docs pass\" in Harbor");
        FollowUpsIn(first).ShouldBe(MissionsTests.FollowUps + "\n\"Crane log\" in Quay (id crane): given the task \"log the cranes\" " + words
            + "; its report is next." + lamp);
        first.ShouldContain("; still at work.]\n[Report from CodeSwitchX, ", customMessage: "after the briefing, right before the report");
        second.ShouldContain("You gave the chat \"Crane log\" in Quay");
        FollowUpsIn(second).ShouldBe(MissionsTests.FollowUps + lamp, "the docs are told by then");
        Reports(harbor).Count.ShouldBe(2);
    }

    /// <summary>Two tasks that one turn ended are told in one report: the one that goes along is no follow-up beside it either.</summary>
    [WpfFact]
    public async Task What_a_report_takes_in_is_not_told_beside_it_as_followed()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Gives("docs", "and check the links"));
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 2, "have the docs published");
        vm.PressMic(TalkInput.MicButton); // the user talks on
        await EndsAskedAsync(ledger, "docs", "mend the header", "the header is mended");
        IsInAnotherTurn("docs"); // the first task's own
        await vm.ReleaseMicAsync(TalkInput.MicButton);
        await AsksInAsync(vm, 2, "and the links checked");
        await TellsAllAsync(vm);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        var report = Reports(harbor).ShouldHaveSingleItem();
        UserSaid(report).ShouldBe("Earlier the user said to you, in this order: \"have the docs published\"; \"and the links checked\".");
        FollowUpsIn(report).ShouldBeEmpty();
    }

    /// <summary>
    /// A chat is noted by the title it has then, which for one just started is the start of its task. The briefing names it as the Yard does now, and so do the follow-ups; and where it
    /// stands is what the Yard shows. With the Yard not read, neither is known: it is told by the name it was noted with.
    /// </summary>
    [WpfFact]
    public async Task What_is_followed_is_told_as_the_Yard_shows_its_chat_now()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), [], [], []);
        await AsksInAsync(vm, 2, "have the docs published");
        _yard.Titled("docs", "Pages online");
        await AsksInAsync(vm, 2, "what are you waiting for?");
        _yard.Now("docs", SessionState.Waiting, needsYou: true);
        await AsksInAsync(vm, 2, "and now?");
        _yard.Gate = new TaskCompletionSource(); // never answers
        Type(vm, "and now?");
        await PassUntil(() => harbor.Asked.Count == 4);
        await WithinAsync(vm.PendingAnswers);

        FollowUpsIn(harbor.Asked[1]).ShouldStartWith(MissionsTests.FollowUps + "\n\"Pages online\" in Harbor (id docs): ");
        harbor.Asked[1..].Select(a => FollowUpsIn(a)[(FollowUpsIn(a).LastIndexOf("\"; ", StringComparison.Ordinal) + 3)..]).ShouldBe([
            "not at work now, and what came of it is not known yet.]\n", "it can't go on until the user has answered it.]\n", "whether it is still at work is not known.]\n",
        ]);
        FollowUpsIn(harbor.Asked[3]).ShouldContain("\n\"Docs pass\" in Harbor (id docs): ");
    }

    /// <summary>
    /// The chat's tab was closed, or it sat idle for long: the Yard does not show it, and it is followed all the same, as what came of it may still be told. Left out, "nothing is followed" was
    /// said, and its report came after that. It is told as not on the Yard, by the title it had, and the user can have it changed or dropped by the id that stands there.
    /// </summary>
    [WpfFact]
    public async Task A_chat_that_is_off_the_Yard_is_told_as_that_and_can_be_changed_by_its_id()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach([.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")], ChangesFollowUp(vm, null, by: Harbor),
            ChangesFollowUp(vm, "docs", by: Harbor), ChangesFollowUp(vm, "docs", drop: true, by: Harbor), ChangesFollowUp(vm, "docs", by: Harbor), []);
        await AsksInAsync(vm, 2, "have the docs published and the lamp lit");
        _yard.Gone("docs");

        foreach (var words in new[] { "and in English", "the docs", "never mind the docs", "or do", "what are you waiting for?" })
        {
            await AsksInAsync(vm, 2, words);
        }

        FollowUpsIn(harbor.Asked[1]).ShouldStartWith(MissionsTests.FollowUps + "\n\"Docs pass\" in Harbor (id docs): given the task \"publish the pages\" just now, for the user's words "
            + "\"have the docs published and the lamp lit\"; its chat is not on the Yard now.\n\"Lamp timer\" in Lighthouse (id lamp): ");
        (await ChangesAsync()).ShouldBe([
            "Several chats are followed: Docs pass (id docs); Lamp timer (id lamp). Call this again with the id of the one the user means, or ask them.",
            "Noted for the Docs pass chat, but that is not on the Yard now: no report of it comes, and no step is taken, unless it is there again. Say so. This call tells the chat itself nothing.",
            "No longer followed: the Docs pass chat. What its turn comes to is told as any chat's news.",
            null,
        ], "it is on no Yard, and followed no more");
        FollowUpsIn(harbor.Asked[^1]).ShouldNotContain("docs)");
    }

    /// <summary>
    /// The chat's turn is over, and the ledger is still at its words, for some seconds: the user, who has heard the chat's sound, asks. The briefing says that it finished, and the follow-ups
    /// beside it said that no end of its turn was seen. A turn that had ended before the chat was given its task is none of it, and what Raven stopped is told of by no report.
    /// </summary>
    [WpfTheory]
    [InlineData("it ends", "its report is next")]
    [InlineData("it had ended before", "not at work now, and what came of it is not known yet")]
    [InlineData("Raven stopped it", "not at work now, and what came of it is not known yet")]
    public async Task A_turn_whose_words_are_still_being_made_has_ended_for_the_follow_ups_too(string how, string stands)
    {
        var (vm, brains, _, ledger) = await BriefedVmAsync(stopped: _ => how == "Raven stopped it");
        vm.IsMuted = true;
        _yard.Named("docs", "docs-1a");
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Says("The docs."));
        _ledgerTeller.Gate = new TaskCompletionSource();
        if (how == "it had ended before")
        {
            Changes("docs", SessionState.Working, SessionState.Idle);
            _time.Advance(TimeSpan.FromMilliseconds(1));
        }

        await AsksInAsync(vm, 2, "have the docs published");
        if (how != "it had ended before")
        {
            _time.Advance(TimeSpan.FromSeconds(60));
            Changes("docs", SessionState.Working, SessionState.Idle); // the ledger waits a moment for others before it asks for words
        }

        await AsksInAsync(vm, 2, "what are you waiting for?");
        ledger.InTheMaking.ShouldHaveSingleItem().SessionId.ShouldBe("docs");
        _ledgerTeller.Gate.SetResult();

        FollowUpsIn(harbor.Asked[^1]).ShouldEndWith($"\"have the docs published\"; {stands}.]\n");
    }

    /// <summary>What change_follow_up answers the brain that calls it, in the order of the calls. The Yard here is read at once, so each is done before the turn goes on.</summary>
    private readonly List<Task<string?>> _changes = [];

    private async Task<string?[]> ChangesAsync() => await Task.WhenAll(_changes);

    /// <summary>The brain of the chat has change_follow_up do this in the turn of the user's question, and says so.</summary>
    /// <param name="chat">The id of the chat the brain gives, or its start; null for none.</param>
    /// <param name="by">The window whose brain it is; null for chat 0's.</param>
    private IEnumerable<BrainEvent> ChangesFollowUp(RavenPanelViewModel vm, string? chat, bool drop = false, Guid? by = null)
    {
        yield return new BrainToolCall("c", "change_follow_up", "{}");
        _changes.Add(vm.ChangeFollowUpAsync(YardMcp.ChatKey(by, overview: by is null), chat, drop));
        yield return new BrainToolResult("c", false);
        yield return new BrainText("Noted.");
    }

    private static List<(RavenChat Chat, string Text)> Notes(RavenPanelViewModel vm) => [.. vm.Log.Where(e => e.Kind == RavenLogKind.Note).Select(e => (e.Chat, e.Text))];

    /// <summary>
    /// "Forget the readers": the further step is called off while the first is still at it. The brain that is told what came of that has the user's word on it, in their own
    /// words and after what they had asked, though its conversation may have begun anew since; and so has any question before that.
    /// </summary>
    [WpfFact]
    public async Task What_the_user_says_later_of_what_is_followed_is_in_its_report()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), ChangesFollowUp(vm, "docs", by: Harbor), Says("The docs."));
        await AsksInAsync(vm, 2, ThenTheReaders);

        await AsksInAsync(vm, 2, "forget the readers");

        (await ChangesAsync()).ShouldBe(["Noted for the Docs pass chat: its report will repeat what the user said now. This call tells the chat itself nothing."]);
        vm.Shown.TakeLast(4).Select(e => (e.Kind, e.Text)).ShouldBe([
            (RavenLogKind.You, "forget the readers"),
            (RavenLogKind.Action, "change_follow_up"),
            (RavenLogKind.Note, "The \"Docs pass\" chat is followed with what you said now."),
            (RavenLogKind.Raven, "Noted."),
        ]);
        await AsksInAsync(vm, 2, "what are you waiting for?");
        FollowUpsIn(harbor.Asked[^1]).ShouldContain($"for the user's words \"{ThenTheReaders} / forget the readers\"; not at work now, and what came of it is not known yet.]");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        var report = Reports(harbor).ShouldHaveSingleItem();
        UserSaid(report).ShouldBe($"Earlier the user said to you, in this order: \"{ThenTheReaders}\"; \"forget the readers\".");
        report.ShouldContain("\"forget the readers\". " + MissionsTests.LaterHolds, customMessage: "it is not taken for a step that is due");
    }

    /// <summary>
    /// The request has had its three steps, and the user names one more while the last is at it: that is a word of theirs in between, and its report may take the step. It said to take
    /// none, and to let the user decide, who had just done so.
    /// </summary>
    [WpfFact]
    public async Task A_step_the_user_names_at_the_last_one_is_taken_when_that_is_done()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var (questions, reports) = (0, 0);
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? reports++ switch { 0 => Gives("crane", "log the cranes"), 1 => Gives("lamp", "light the lamp"), _ => Says("Done.") }
            : questions++ == 0 ? Gives("docs", "publish the pages") : ChangesFollowUp(vm, null, by: Harbor);
        await AsksInAsync(vm, 2, "publish the pages, then log the cranes, then light the lamp");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);
        await EndsAskedAsync(ledger, "crane", "log the cranes", "the cranes are logged");
        await TellsAllAsync(vm);

        await AsksInAsync(vm, 2, "and when that is done, run the tests too");
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        var last = Reports(harbor)[^1];
        UserSaid(last).ShouldEndWith("\"and when that is done, run the tests too\".");
        last.ShouldEndWith("the lamp is lit. " + TellsAndSteps);
    }

    /// <summary>
    /// The user answers what a report on the docs asked, and with it calls off a step of the lamp's. What they had asked of the docs is no part of that: in the lamp's report it stood
    /// as if said of the lamp, with a step that had long been taken. The task that goes out for their yes is of the docs' request, and has it. What Raven had asked goes with each line to both.
    /// </summary>
    [WpfFact]
    public async Task What_the_user_had_asked_of_other_work_is_not_added_with_the_answer_to_its_report()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var (questions, reports) = (0, 0);
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? reports++ == 0 ? Says("The pages are online. Shall I have the readers told?") : Says("Done.")
            : questions++ switch
            {
                0 => Gives("lamp", "light the lamp"),
                1 => Gives("docs", "publish the pages"),
                2 => Says("In English?"),
                _ => [.. Gives("crane", "tell the readers"), .. ChangesFollowUp(vm, "lamp", by: Harbor)],
            };
        await AsksInAsync(vm, 2, "have the lamp lit, and then the wick cut");
        await AsksInAsync(vm, 2, ThenTheReaders);
        vm.SelectedChat = ChatNumbered(vm, 2);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        await AsksInAsync(vm, 2, "yes, and leave the wick alone");
        await AsksInAsync(vm, 2, "in English");
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);
        await EndsAskedAsync(ledger, "crane", "tell the readers", "the readers know");
        await TellsAllAsync(vm);

        Reports(harbor)[1..].Select(UserSaid).ShouldBe([
            Answered(["have the lamp lit, and then the wick cut", "yes, and leave the wick alone", "in English"], null, "The pages are online. Shall I have the readers told?", "In English?"),
            Answered([ThenTheReaders, "yes, and leave the wick alone", "in English"], null, "The pages are online. Shall I have the readers told?", "In English?"),
        ]);
    }

    /// <summary>So it is where the user goes on before the brain has that answer: both go to it as one question, which answers the report as the first of them did.</summary>
    [WpfFact]
    public async Task Words_that_had_to_wait_are_still_known_to_answer_the_report_on_other_work()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var questions = 0;
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? Says("The pages are online. Shall I have the readers told?")
            : questions++ switch { 0 => Gives("lamp", "light the lamp"), 1 => Gives("docs", "publish the pages"), _ => ChangesFollowUp(vm, "lamp", by: Harbor) };
        await AsksInAsync(vm, 2, "have the lamp lit, and then the wick cut");
        await AsksInAsync(vm, 2, ThenTheReaders);
        vm.SelectedChat = ChatNumbered(vm, 2);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        harbor.BeforeSent = new TaskCompletionSource();
        var asked = harbor.Asked.Count;
        Type(vm, "no, leave them");
        await Until(() => harbor.Asked.Count > asked);
        Type(vm, "and leave the wick alone");
        harbor.BeforeSent.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor)[^1]).ShouldBe(
            Answered(["have the lamp lit, and then the wick cut", "no, leave them and leave the wick alone"], null, "The pages are online. Shall I have the readers told?"));
    }

    private const string LinksThen = "The docs chat is publishing the pages. Shall I have the link check run when that is done?";

    /// <summary>The docs chat is publishing, Raven offers what may come next, and the user says yes to that: it is noted for the report.</summary>
    private async Task SaysYesToTheLinkCheckAsync(RavenPanelViewModel vm, FakeBrain harbor)
    {
        harbor.Answer = AnswersEach([.. Gives("docs", "publish the pages"), .. Says(LinksThen)], ChangesFollowUp(vm, "docs", by: Harbor),
            Says("The docs."));
        await AsksInAsync(vm, 2, "have the pages published");
        await AsksInAsync(vm, 2, "Yes, please.");
    }

    /// <summary>
    /// Raven offered the step itself, and all the user said to it is yes (#511). The report had the yes alone: a brain whose conversation had begun anew could not tell to what, and the step was
    /// not taken. Now what Raven had asked goes with it, in front of a question too.
    /// </summary>
    [WpfFact]
    public async Task A_yes_to_what_Raven_offered_is_in_the_report_with_what_it_had_offered()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        await SaysYesToTheLinkCheckAsync(vm, harbor);

        await AsksInAsync(vm, 2, "what are you waiting for?");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        FollowUpsIn(harbor.Asked[2]).ShouldContain($"for the user's words \"have the pages published / Yes, please. (said after Raven's question: {LinksThen})\"; ");
        var report = Reports(harbor).ShouldHaveSingleItem();
        UserSaid(report).ShouldBe(Answered(["have the pages published", "Yes, please."], null, LinksThen));
        report.ShouldContain("or said yes to a step Raven had offered them for after this work, and that step is due now and not taken yet, take it now with SendMessage, tell_chat or start_chat");
    }

    /// <summary>
    /// The brain says what it is about, does it, and then asks, and the call stands between the two (#511): the sentence in front of the question is the one before the call, in an answer as in a
    /// report. A report is heard in the chat it is written in, or in another one.
    /// </summary>
    [WpfTheory]
    [InlineData("answer")]
    [InlineData("report")]
    [InlineData("report heard elsewhere")]
    public async Task A_question_after_a_tool_call_goes_along_with_what_was_said_before_it(string askedIn)
    {
        const string asked = "The lamp chat is still at it. Shall I have the wick cut when that is done?";
        BrainEvent[] asks = [new BrainText("One moment. The lamp chat is still at it."), new BrainToolCall("l", "list_chats", "{}"), new BrainToolResult("l", false),
            new BrainText("Shall I have the wick cut when that is done?")];
        var (vm, brains, ledger) = await MissionsVmAsync(muted: askedIn != "report heard elsewhere");
        var harbor = (FakeBrain)brains.For(Harbor);
        var here = askedIn == "report heard elsewhere" ? 3 : 2;
        var questions = 0;
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? askedIn != "answer" && Reports(harbor).Count == 1 ? asks : Says("Done.")
            : questions++ switch
            {
                0 => Gives("lamp", "light the lamp"),
                1 => askedIn == "answer" ? asks : Gives("docs", "publish the pages"),
                _ => ChangesFollowUp(vm, "lamp", by: Harbor),
            };
        ((FakeBrain)brains.For(Quay)).Answer = AnswersEach(ChangesFollowUp(vm, "lamp", by: Quay));
        await AsksInAsync(vm, 2, "have the lamp lit");
        await AsksInAsync(vm, 2, "see to the docs");
        if (askedIn != "answer")
        {
            vm.SelectedChat = ChatNumbered(vm, here);
            await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
            await TellsAllAsync(vm);
        }

        await AsksInAsync(vm, here, "Yes, please.");
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor)[^1]).ShouldBe(askedIn == "answer" ? Answered(["have the lamp lit", "see to the docs", "Yes, please."], null, null, asked)
            : Answered(["have the lamp lit", "Yes, please."], null, asked));
    }

    /// <summary>
    /// Only what the brain wrote in the turn that asked stands in front of its question (#511). As it thinks, what it said in a turn of its own is written into the chat: "that" was the fence then. Or
    /// the entry the turn began behind is swapped for another, as a note on the voice is once its install has failed, and what Raven had said long before came in front.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_Raven_wrote_in_another_turn_is_not_in_front_of_its_question(bool inAReport)
    {
        const string asks = "Shall I have the wick cut when that is done?";
        var unasked = new UnaskedTurns();
        var (vm, brains, _, ledger) = await BriefedVmAsync(news: true, unasked: unasked);
        _yard.Named("lamp", "lamp-1a");
        _yard.Named("docs", "docs-1a");
        vm.IsMuted = true;
        var harbor = (FakeBrain)brains.For(Harbor);
        var questions = 0;
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? inAReport && Reports(harbor).Count == 1 ? Says(asks) : Says("Done.")
            : questions++ switch
            {
                0 => Gives("lamp", "light the lamp"),
                1 => [.. inAReport ? Gives("docs", "publish the pages") : [], .. Says("Hello. The crane chat has closed issue 7.")],
                2 when !inAReport => Says(asks),
                _ => ChangesFollowUp(vm, "lamp", by: Harbor),
            };
        await AsksInAsync(vm, 2, "have the lamp lit");
        await AsksInAsync(vm, 2, "see to the docs");
        vm.SelectedChat = ChatNumbered(vm, 2);
        var asked = harbor.Asked.Count;
        var thinks = harbor.Gate = new TaskCompletionSource();
        var telling = Task.CompletedTask;
        if (inAReport)
        {
            _speech.Report(new TextToSpeechStatus(TextToSpeechState.Installing, "downloading the model"));
            await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
            telling = TellsAllAsync(vm);
        }
        else
        {
            Type(vm, "how is the lamp doing?");
        }

        await Until(() => harbor.Asked.Count > asked);
        if (inAReport)
        {
            _speech.Report(new TextToSpeechStatus(TextToSpeechState.Failed, "the disk is full"));
        }
        else
        {
            unasked.Report(new UnaskedTurn(Harbor, "The pier chat writes that it is painting the fence.", [], null));
        }

        await SettleAsync();
        harbor.Gate = null;
        thinks.SetResult();
        await WithinAsync(telling);
        await WithinAsync(vm.PendingAnswers);
        await AsksInAsync(vm, 2, "Yes, please.");
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor)[^1]).ShouldBe(inAReport ? Answered(["have the lamp lit", "Yes, please."], null, asks)
            : Answered(["have the lamp lit", "how is the lamp doing?", "Yes, please."], null, null, asks));
    }

    /// <summary>
    /// Raven asked, and what the user says next is no answer to it: they had gone to another chat, or the answer after it asked nothing. What they say then stands in the report by itself.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_user_says_later_answers_nothing_once_they_have_moved_on(bool leaves)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach([[.. Gives("docs", "publish the pages"), .. Says($"On it. {LinksThen}")], .. leaves ? [] : new[] { Says("It is noon.") }, ChangesFollowUp(vm, "docs", by: Harbor)]);
        await AsksInAsync(vm, 2, "have the pages published");
        if (leaves)
        {
            vm.SelectedChat = ChatNumbered(vm, 3);
        }
        else
        {
            await AsksInAsync(vm, 2, "what time is it?");
        }

        await AsksInAsync(vm, 2, "and in English");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(InThisOrder("have the pages published", "and in English"));
    }

    /// <summary>
    /// The lamp is still at work, and its follow-up gets the user's yes to a step Raven had offered for after it (#511). A report on the docs had asked something before, which the user passed over;
    /// or it was that report that offered the lamp's step. Without the question the lamp's report had a bare yes: which of the user's lines is of which work the app cannot tell.
    /// </summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_yes_goes_to_other_work_with_what_Raven_had_offered_though_a_report_had_asked(bool theReportOffers)
    {
        const string wick = "The lamp chat is still at it. Shall I have the wick cut once the lamp is lit?";
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var questions = 0;
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX")
            ? Says(Reports(harbor).Count > 1 ? "Done." : theReportOffers ? $"The pages are online. {wick}" : "The pages are online. Is there anything else?")
            : questions++ switch
            {
                0 => Gives("lamp", "light the lamp"),
                1 => Gives("docs", "publish the pages"),
                2 when !theReportOffers => Says(wick),
                _ => ChangesFollowUp(vm, "lamp", by: Harbor),
            };
        await AsksInAsync(vm, 2, "have the lamp lit");
        await AsksInAsync(vm, 2, "have the pages published");
        vm.SelectedChat = ChatNumbered(vm, 2);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);
        string[] said = theReportOffers ? ["Yes, please."] : ["how is the lamp doing?", "Yes, please."];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor)[^1]).ShouldBe(theReportOffers ? Answered(["have the lamp lit", .. said], null, wick)
            : Answered(["have the lamp lit", .. said], null, "The pages are online. Is there anything else?", wick));
    }

    private const string PublishCheckTell = "have the pages published, then the links checked, and then the readers told";

    /// <summary>What the report says of what the user said, each of these in its order.</summary>
    private static string InThisOrder(params IEnumerable<string> said) => Answered([.. said]);

    /// <summary>The same with what Raven had asked right before a line of theirs (#511).</summary>
    /// <param name="questions">For each of what they said in its order, the question right before it or null; the rest have none.</param>
    private static string Answered(string[] said, params string?[] questions) => "Earlier the user said to you, in this order: "
        + string.Join("; ", said.Select((s, at) => $"\"{s}\"" + (questions.ElementAtOrDefault(at) is { } question ? $" (said right after Raven had asked them: \"{question}\")" : ""))) + ".";

    /// <summary>
    /// A long talk, as each answer of Raven's ends on a question: the second thing said calls a step of the first off. With the first line and the last ones kept alone, "forget the links" was
    /// dropped and came back with a later one, in front of the request it calls off: what stands last holds, and that named the links again.
    /// </summary>
    /// <param name="byTasks">The chat is told each time, and one task takes the other's place, in place of a word on the follow-up.</param>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task However_long_the_talk_what_calls_a_step_off_stays_behind_the_request_that_named_it(bool byTasks)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var asked = 0;
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? []
            : [.. asked++ == 0 ? Gives("docs", "publish the pages") : byTasks ? AnotherCall($"call {asked}", Gives("docs", $"and this too {asked}")) : Silently(ChangesFollowUp(vm, null, by: Harbor)),
                .. Says("Noted. Anything else?")];
        string[] said = [PublishCheckTell, "in English, and forget the links", "and put them on the blog", "and mind the footer", "and tell me the address"];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(Answered(said, [null, .. Enumerable.Repeat("Noted. Anything else?", 4)]));
    }

    /// <summary>
    /// The answer to a report on the docs calls off a step of the lamp's, and does not get to a brain the straight way: it waits for the window's, and is asked again as the user says yes to a prompt,
    /// or goes on in another chat; or the window is closed meanwhile, and it goes along with what they say in chat 0. What they had asked of the docs is known for that on each of them, and not
    /// said of the lamp.
    /// </summary>
    [WpfTheory]
    [InlineData("with a yes", "leave the wick alone")]
    [InlineData("in another chat", "leave the wick alone")]
    [InlineData("its window is closed", "leave the wick alone", "and be quick")]
    public async Task However_the_answer_to_a_report_gets_to_a_brain_what_that_was_for_is_not_added_with_it(string way, params string[] added)
    {
        var (vm, brains, asks, ledger) = await BriefedVmAsync(news: true);
        _yard.Named("docs", "docs-1a");
        _yard.Named("lamp", "lamp-1a");
        var harbor = (FakeBrain)brains.For(Harbor);
        _brain.Answer = text => text.Contains("[Report from CodeSwitchX") ? [] : _brain.Asked.Count == 1 ? Gives("lamp", "light the lamp") : ChangesFollowUp(vm, "lamp");
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? Says("The pages are online. Shall I have the readers told?")
            : harbor.Asked.Count == 1 ? Gives("docs", "publish the pages") : ChangesFollowUp(vm, "lamp", by: Harbor);
        await AsksInAsync(vm, 0, "have the lamp lit, and then the wick cut");
        await AsksInAsync(vm, 2, ThenTheReaders);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        harbor.BeforeSent = new TaskCompletionSource();
        var asked = harbor.Asked.Count;
        Type(vm, "leave the wick alone");
        await Until(() => harbor.Asked.Count > asked);
        if (way == "with a yes")
        {
            _ = asks.HoldAsync(PermittingIn("docs", "p1"), CancellationToken.None);
            await Until(() => vm.OpenQuestions == 1);
            var proposal = asks.Propose("p1", Harbor);
            await Until(() => asks.IsHeard(proposal));
            Type(vm, "yes");
        }
        else
        {
            if (way == "its window is closed")
            {
                vm.SetWorkspaces([(Lighthouse, 1, "Lighthouse"), (Quay, 3, "Quay")]);
            }

            vm.SelectedChat = way == "in another chat" ? ChatNumbered(vm, 3) : vm.YardChat;
            Type(vm, "and be quick");
        }

        harbor.BeforeSent.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        (await ChangesAsync()).ShouldHaveSingleItem().ShouldStartWith("Noted for the Lamp timer chat");
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(_brain).ShouldHaveSingleItem()).ShouldBe(Answered(["have the lamp lit, and then the wick cut", .. added], null, "The pages are online. Shall I have the readers told?"));
    }

    /// <summary>Nor when they say it in Open mic with a breath in the middle: the second half goes on from the first, and so from what that answered (#219).</summary>
    [WpfFact]
    public async Task Nor_is_it_when_that_answer_is_split_by_a_pause()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true, openMic: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var questions = 0;
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? Says("The pages are online. Shall I have the readers told?")
            : questions++ switch { 0 => Gives("lamp", "light the lamp"), 1 => Gives("docs", "publish the pages"), _ => ChangesFollowUp(vm, "lamp", by: Harbor) };
        await AsksInAsync(vm, 2, "have the lamp lit, and then the wick cut");
        await AsksInAsync(vm, 2, ThenTheReaders);
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        await ToOpenMicAsync(vm);
        var said = "Raven, leave the wick alone.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var sent = harbor.Sent.Count;
        harbor.Gate = new TaskCompletionSource(); // it has the first half, and thinks
        await TurnAsync(vm, answered: false);
        await Until(() => harbor.Sent.Count == sent + 1);
        said = "And dim it.";
        _time.Advance(TimeSpan.FromSeconds(1.5));
        await TurnAsync(vm, answered: false);
        harbor.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        harbor.Asked[^1].ShouldContain("[After a pause the user goes on from what they asked just before: ");
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor)[^1]).ShouldBe(Answered(["have the lamp lit, and then the wick cut", "Leave the wick alone.", "And dim it."], null, "The pages are online. Shall I have the readers told?"),
            "the second half answers nothing itself");
    }

    /// <summary>The same events of a call with this id: <see cref="Gives"/> has one id for each chat.</summary>
    private static IEnumerable<BrainEvent> AnotherCall(string id, IEnumerable<BrainEvent> events) => events.Select(e => e switch
    {
        BrainToolCall call => call with { Id = id },
        BrainToolResult result => result with { Id = id },
        _ => e,
    });

    /// <summary>The step that was called off is so in the report of the step after it, too: the user's yes to the first report goes on with all they had said for the request.</summary>
    [WpfFact]
    public async Task What_calls_a_step_off_outlives_the_yes_to_a_report()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var (questions, reports) = (0, 0);
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? reports++ == 0 ? Says("The pages are online. Shall I have the readers told?") : Says("Done.")
            : questions++ switch
            {
                0 => Gives("docs", "publish the pages"),
                1 => Says("Which step?"),
                2 or 3 => ChangesFollowUp(vm, null, by: Harbor),
                _ => Gives("crane", "tell the readers"),
            };
        string[] said = [PublishCheckTell, "forget a step of the docs", "the links", "and in English"];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);
        await AsksInAsync(vm, 2, "yes");
        await EndsAskedAsync(ledger, "crane", "tell the readers", "the readers know");
        await TellsAllAsync(vm);

        Reports(harbor).Select(UserSaid).ShouldBe([Answered(said, null, null, "Which step?"), Answered([.. said, "yes"], null, null, "Which step?", null, "The pages are online. Shall I have the readers told?")]);
    }

    /// <summary>
    /// The exchange began with other work, for which the docs chat was given a task, and the user calls off a step of the lamp's as they answer what Raven asked on it. What they had said before
    /// goes along, whichever chat had a task for it: which of their lines is of which work the app cannot tell. A line too many in a report is seen, and one that is missing is not.
    /// </summary>
    [WpfTheory]
    [InlineData("lamp", "light the lamp", "have the lamp lit, and then the wick cut")]
    [InlineData("docs", "publish the pages")]
    public async Task What_the_user_had_said_before_it_is_added_whichever_chat_had_a_task_for_it(string changed, string task, params string[] asked)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("lamp", "light the lamp"), Says("Publish them, or rewrite them?"), [.. Gives("docs", "publish the pages"), .. Says("On it. In English?")],
            ChangesFollowUp(vm, changed, by: Harbor));
        await AsksInAsync(vm, 2, "have the lamp lit, and then the wick cut");
        string[] said = ["do the docs pages, and then tell the readers", "publish them", "yes, and leave that step alone"];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        await EndsAskedAsync(ledger, changed, task, "it is done");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(
            Answered([.. asked, .. said], [.. asked.Select(_ => (string?)null), null, "Publish them, or rewrite them?", "On it. In English?"]));
    }

    /// <summary>A message that was refused gave nobody a task, and Raven asks whether it is to go out later. "Yes" alone would say nothing of what.</summary>
    [WpfFact]
    public async Task What_the_user_had_said_for_a_message_that_was_refused_is_added()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("lamp", "light the lamp"),
            [.. Gives("docs", "publish the pages", failed: true), .. Says("I could not reach the docs chat. Shall I have it done once the lamp is lit?")], ChangesFollowUp(vm, "lamp", by: Harbor));
        string[] said = ["have the lamp lit", "have the docs published", "yes"];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(Answered(said, null, null, "I could not reach the docs chat. Shall I have it done once the lamp is lit?"));
    }

    /// <summary>One sentence has a task for the site and a step for after other work, and Raven asks which work that is. "After the docs" alone does not say what is to be done then.</summary>
    [WpfFact]
    public async Task A_step_named_in_one_breath_with_a_task_for_another_chat_is_added()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        _yard.Show("site", "Harbor", "Site build", sendName: "site-1a");
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach([.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")],
            [.. Gives("site", "build the site"), .. Says("The site chat is on it. After the docs, or after the lamp?")], ChangesFollowUp(vm, "docs", by: Harbor));
        string[] said = ["have the docs published and the lamp lit", "have the site built, and when that other one is through, tell the readers too", "after the docs"];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(Answered(said, null, null, "The site chat is on it. After the docs, or after the lamp?"));
    }

    /// <summary>The first thing said calls a step of the docs off, the answer to what Raven asked of it has a task for the site too, and Raven asks once more. None of it is lost on the way.</summary>
    [WpfFact]
    public async Task What_calls_a_step_off_is_added_though_another_chat_had_a_task_since()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        _yard.Show("site", "Harbor", "Site build", sendName: "site-1a");
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Says("Which step?"),
            [.. Gives("site", "build the site"), .. Says("The site chat is on it. The links between the pages, or those to other sites?")], ChangesFollowUp(vm, "docs", by: Harbor));
        string[] said = ["publish the pages, then check the links", "forget a step of the docs", "the links, and have the site built", "those to other sites"];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(Answered(said, null, null, "Which step?",
            "The site chat is on it. The links between the pages, or those to other sites?"));
    }

    /// <summary>
    /// Open mic, and a breath in the middle of a sentence: "Raven, have the docs published." "Once the lamp is lit." The brain has begun to act on the first half by then, and notes the whole for after
    /// the lamp. Whether the message of that half never went out or the docs chat has it: without it the lamp's report has "once the lamp is lit", and not what is to be done then.
    /// </summary>
    /// <param name="isOut">The message has gone out as the user goes on.</param>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_first_half_of_a_sentence_is_added_though_the_brain_had_begun_to_act_on_it(bool isOut)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true, openMic: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("lamp", "light the lamp"), Gives("docs", "publish the pages"), ChangesFollowUp(vm, "lamp", by: Harbor));
        await AsksInAsync(vm, 2, "have the lamp lit");
        vm.SelectedChat = ChatNumbered(vm, 2);
        await ToOpenMicAsync(vm);
        var said = "Raven, have the docs published.";
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var calls = vm.Log.Count(e => e.Kind == RavenLogKind.Action);
        var goesOn = new TaskCompletionSource();
        harbor.Pause = isOut ? null : goesOn;
        harbor.Ending = isOut ? goesOn : null;
        await TurnAsync(vm, answered: false);
        await Until(() => isOut ? Following(vm).Count == 2 : vm.Log.Count(e => e.Kind == RavenLogKind.Action) > calls);

        said = "Once the lamp is lit.";
        _time.Advance(TimeSpan.FromSeconds(1.5));
        await TurnAsync(vm, answered: false);
        goesOn.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        harbor.Asked[^1].ShouldContain("[After a pause the user goes on from what they asked just before: \"Have the docs published.\"]");
        Following(vm).Count.ShouldBe(isOut ? 2 : 1);
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(InThisOrder("have the lamp lit", "Have the docs published.", "Once the lamp is lit."));
    }

    /// <summary>
    /// In one turn the docs chat is told something more and a step of its is called off, in either order, and the message is refused. What it had taken the place of is followed again, and has what the
    /// user said with it.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_calls_a_step_off_outlives_a_message_that_was_refused_beside_it(bool messageFirst)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var message = AnotherCall("send more", Gives("docs", "mend the footer", failed: true)).ToList();
        var change = ChangesFollowUp(vm, "docs", by: Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), messageFirst ? message.Take(1).Concat(change).Concat(message.Skip(1)) : change.Concat(message));
        _yard.Now("docs", SessionState.Working);
        string[] said = ["publish the pages, then check the links", "have the footer mended too, and forget the links"];
        foreach (var words in said)
        {
            await AsksInAsync(vm, 2, words);
        }

        (await ChangesAsync()).ShouldHaveSingleItem().ShouldStartWith("Noted for the Docs pass chat");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(InThisOrder(said));
    }

    /// <summary>
    /// The docs chat was given something from chat 0 before, and is given more in Harbor's: what the user calls off there is said of both, with what they had said for the chat's own task in that
    /// talk. Alone it would be "yes, and leave that step alone", and which step nobody could tell.
    /// </summary>
    [WpfFact]
    public async Task What_the_user_had_said_for_a_task_of_that_chat_is_added_to_another_follow_up_of_it()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        _brain.Answer = Answers(Gives("docs", "check the links"));
        harbor.Answer = AnswersEach([.. Gives("docs", "publish the pages"), .. Says("On it. In English?")], ChangesFollowUp(vm, "docs", by: Harbor));
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 0, "have the links checked");
        await AsksInAsync(vm, 2, ThenTheReaders);
        await AsksInAsync(vm, 2, "yes, and leave that step alone");

        await EndsAskedAsync(ledger, "docs", "check the links", "it is done");
        await TellsAllAsync(vm);

        UserSaid(Reports(_brain).ShouldHaveSingleItem()).ShouldBe(
            Answered(["have the links checked", ThenTheReaders, "yes, and leave that step alone"], null, null, "On it. In English?"));
        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(Answered([ThenTheReaders, "yes, and leave that step alone"], null, "On it. In English?"));
    }

    /// <summary>The tool reads the Yard for the chats' names, and the user goes on in that moment: their next words take the floor, and the turn is broken off. What they had said of the work counts.</summary>
    [WpfFact]
    public async Task What_the_user_says_later_is_noted_though_they_go_on_as_the_Yard_is_read()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var questions = 0;
        IEnumerable<BrainEvent> ChangesSlowly()
        {
            yield return new BrainToolCall("c", "change_follow_up", "{}");
            _yard.Gate = new TaskCompletionSource();
            _changes.Add(vm.ChangeFollowUpAsync(YardMcp.ChatKey(Harbor, overview: false), null, drop: false));
            harbor.Pause = new TaskCompletionSource();
            yield return new BrainToolResult("c", false);
        }

        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? [] : questions++ switch { 0 => Gives("docs", "publish the pages"), 1 => ChangesSlowly(), _ => Says("Noon.") };
        await AsksInAsync(vm, 2, ThenTheReaders);
        Type(vm, "forget the readers");
        await Until(() => _changes.Count == 1);
        Type(vm, "what time is it?");
        await SettleAsync();
        _yard.Gate!.SetResult();
        (_yard.Gate, harbor.Pause) = (null, null);
        await PassUntil(() => harbor.Sent.Count == 3);
        await WithinAsync(vm.PendingAnswers);

        (await ChangesAsync()).ShouldHaveSingleItem().ShouldStartWith("Noted for the Docs pass chat");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);
        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(InThisOrder(ThenTheReaders, "forget the readers"));
    }

    /// <summary>
    /// The chats have other titles by now than as they were given their tasks: the follow-ups in front of the question name them by these, and so does what the tool answers. Two names
    /// for one chat, and a brain took them for two.
    /// </summary>
    [WpfFact]
    public async Task What_the_tool_answers_names_the_chats_as_the_follow_ups_do()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach([.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")], ChangesFollowUp(vm, null, by: Harbor));
        await AsksInAsync(vm, 2, "have the docs published and the lamp lit");
        _yard.Titled("docs", "Pages online");
        _yard.Titled("lamp", string.Join(' ', Enumerable.Repeat("light", 20)));

        await AsksInAsync(vm, 2, "forget the second step");
        FollowUpsIn(harbor.Asked[^1]).ShouldContain("\n\"Pages online\" in Harbor (id docs): ");
        var cut = string.Join(' ', Enumerable.Repeat("light", 10)) + "…";
        FollowUpsIn(harbor.Asked[^1]).ShouldContain($"\n\"{cut}\" in Lighthouse (id lamp): ");
        (await ChangesAsync()).ShouldHaveSingleItem().ShouldBe($"Several chats are followed: Pages online (id docs); {cut} (id lamp). Call this again with the id of the one the user means, or ask them.");
        _yard.Gone("lamp");
        (await vm.ChangeFollowUpAsync(null, "docs", drop: true)).ShouldNotBeNull().ShouldStartWith("No longer followed: the Pages online chat.");
        Notes(vm)[^1].Text.ShouldBe("No longer following the \"Pages online\" chat.");
    }

    /// <summary>
    /// Two Raven chats had the docs chat do something, and the user says in a third that a step is off: they hear one Raven, and that holds for whatever is reported of that
    /// chat. With no chat given it is the one that is followed, however many follow it. What answered Raven's question back goes along with it.
    /// </summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_user_says_later_goes_to_every_follow_up_of_that_chat_wherever_it_was_asked_for(bool named)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var (lighthouse, harbor, quay) = ((FakeBrain)brains.For(Lighthouse), (FakeBrain)brains.For(Harbor), (FakeBrain)brains.For(Quay));
        lighthouse.Answer = Answers(Gives("docs", "publish the pages"));
        harbor.Answer = Answers(Gives("docs", "check the links"));
        quay.Answer = AnswersEach(Says("Which step?"), ChangesFollowUp(vm, named ? "DO" : null, by: Quay)); // the start of its id is enough
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 1, "have the docs published");
        await AsksInAsync(vm, 2, "and the links checked");

        await AsksInAsync(vm, 3, "forget a step of the docs");
        await AsksInAsync(vm, 3, "the last");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        (await ChangesAsync()).ShouldBe(["Noted for the Docs pass chat: its report will repeat what the user said now. This call tells the chat itself nothing."]);
        UserSaid(Reports(lighthouse).ShouldHaveSingleItem()).ShouldBe(Answered(["have the docs published", "forget a step of the docs", "the last"], null, null, "Which step?"));
        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe(Answered(["and the links checked", "forget a step of the docs", "the last"], null, null, "Which step?"));
        Notes(vm).ShouldContain((ChatNumbered(vm, 3), "The \"Docs pass\" chat is followed with what you said now."), "where the user said it");
    }

    /// <summary>"Never mind the docs": no brain is asked with a report of it, whichever had asked for it, and what the turn comes to is the chat's news.</summary>
    [WpfFact]
    public async Task What_the_user_wants_to_hear_of_no_more_is_followed_by_nobody_and_told_as_news()
    {
        var (vm, brains, ledger) = await MissionsVmAsync();
        var (lighthouse, harbor) = ((FakeBrain)brains.For(Lighthouse), (FakeBrain)brains.For(Harbor));
        lighthouse.Answer = Answers([.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")]);
        harbor.Answer = AnswersEach(Gives("docs", "check the links"), Gives("docs", "and mend them"), ChangesFollowUp(vm, "docs", drop: true, by: Harbor));
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 1, "have the docs published and the lamp lit");
        await AsksInAsync(vm, 2, "and the links checked");
        await AsksInAsync(vm, 2, "and mended");

        await AsksInAsync(vm, 2, "never mind the docs");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        (await ChangesAsync()).ShouldBe(["No longer followed: the Docs pass chat. What its turn comes to is told as any chat's news."]);
        Notes(vm)[^1].ShouldBe((ChatNumbered(vm, 2), "No longer following the \"Docs pass\" chat."));
        Reports(lighthouse).Concat(Reports(harbor)).ShouldBeEmpty();
        Said().ShouldBe("Noted. Chat Harbor finished: the pages are online.");
        await EndsAskedAsync(ledger, "lamp", "light the lamp", "the lamp is lit");
        await TellsAllAsync(vm);
        Reports(lighthouse).ShouldHaveSingleItem().ShouldContain("You gave the chat \"Lamp timer\" in Lighthouse", customMessage: "the other one is followed as ever");
    }

    /// <summary>Its turn had ended already, and the news had left the line of it to the report. With nobody to report it, the app says the line after all.</summary>
    [WpfFact]
    public async Task What_is_followed_no_longer_as_its_report_is_next_is_said_as_the_news_it_was_left_out_of()
    {
        var (vm, brains, ledger) = await MissionsVmAsync();
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), ChangesFollowUp(vm, null, drop: true, by: Harbor));
        await AsksInAsync(vm, 2, "have the docs published");
        vm.PressMic(TalkInput.MicButton); // the user talks as it ends
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await vm.ReleaseMicAsync(TalkInput.MicButton);

        await AsksInAsync(vm, 2, "never mind the docs");
        await TellsAllAsync(vm);

        FollowUpsIn(harbor.Asked[^1]).ShouldContain("; its report is next.]");
        Reports(harbor).ShouldBeEmpty();
        Said().ShouldBe("Noted. Chat Harbor finished: the pages are online.");
    }

    /// <summary>
    /// The chat's turn has ended, and its tab is closed before that is told: no report comes of it in this run (#489), so none is promised. One from before a restart is told of all the same.
    /// </summary>
    [WpfTheory]
    [InlineData(false, "its chat is not on the Yard now")]
    [InlineData(true, "its report is next")]
    public async Task A_report_is_said_to_be_next_only_where_one_is_to_come(bool restarted, string stands)
    {
        var run = restarted ? await RestartsAsync(await PublishingAsTheAppClosesAsync()) : await PublishingAsTheAppClosesAsync();
        var harbor = (FakeBrain)run.Brains.For(Harbor);
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? Says("The pages are online.") : Says("The docs.");
        Is("docs", SessionState.Working);
        run.Vm.PressMic(TalkInput.MicButton); // the user talks as it ends
        await EndsAskedAsync(run.Ledger, "docs", "publish the pages", "the pages are online");
        _yard.Gone("docs");
        await run.Vm.ReleaseMicAsync(TalkInput.MicButton);

        await AsksInAsync(run.Vm, 2, "what are you waiting for?");
        await TellsAllAsync(run.Vm);

        FollowUpsIn(harbor.Asked.Last(q => q.EndsWith("what are you waiting for?", StringComparison.Ordinal))).ShouldContain($"\"{ThenTheReaders}\"; {stands}.]");
        Reports(harbor).Count.ShouldBe(restarted ? 1 : 0);
    }

    /// <summary>
    /// The chat was at work as it was given the task. The turn it was in ends, and it has begun another as the user asks, which may be the task's own: the panel lets the first go as its report is to be told,
    /// and waits for the end of the second. So no report is next, and the chat is at work.
    /// </summary>
    [WpfFact]
    public async Task No_report_is_said_to_be_next_of_a_chat_that_has_begun_the_turn_that_may_be_the_task_s()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), Says("The docs."));
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 2, "have the docs published");
        vm.PressMic(TalkInput.MicButton); // the user begins to talk as the turn ends
        await EndsAskedAsync(ledger, "docs", "mend the header", "the header is mended");
        IsInAnotherTurn("docs");
        await vm.ReleaseMicAsync(TalkInput.MicButton);

        await AsksInAsync(vm, 2, "what are you waiting for?");
        await TellsAllAsync(vm);

        FollowUpsIn(harbor.Asked[^1]).ShouldEndWith("\"have the docs published\"; still at work.]\n");
        Reports(harbor).ShouldBeEmpty("that turn is let go");
    }

    /// <summary>What the tool adds where there is nothing to change: a step for when a chat is through with work of its own needs that chat watched.</summary>
    private const string WatchInstead = " For a step that is due when a chat's turn ends, call watch_chat: it follows that chat.";

    /// <summary>The brain is told which there are, and changes none of them on a guess; and what is not followed is said to be that.</summary>
    [WpfFact]
    public async Task What_is_meant_has_to_be_one_that_is_followed()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        const string nothing = "Nothing is followed now." + WatchInstead;
        harbor.Answer = AnswersEach(ChangesFollowUp(vm, null, by: Harbor), ChangesFollowUp(vm, "crane", drop: true, by: Harbor), [.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")],
            ChangesFollowUp(vm, null, by: Harbor), ChangesFollowUp(vm, null, drop: true, by: Harbor), ChangesFollowUp(vm, "crane", by: Harbor),
            ChangesFollowUp(vm, "pier", by: Harbor));
        await AsksInAsync(vm, 2, "forget the second step");
        await AsksInAsync(vm, 2, "never mind the crane");
        (await ChangesAsync()).ShouldBe([nothing, nothing]);
        await AsksInAsync(vm, 2, "have the docs published and the lamp lit");
        _changes.Clear();

        await AsksInAsync(vm, 2, "forget the second step");
        await AsksInAsync(vm, 2, "never mind it");
        await AsksInAsync(vm, 2, "forget the crane");
        await AsksInAsync(vm, 2, "and the pier");

        const string which = "Several chats are followed: Docs pass (id docs); Lamp timer (id lamp). Call this again with the id of the one the user means, or ask them.";
        (await ChangesAsync()).ShouldBe([which, which, "The Crane log chat is not followed." + WatchInstead, null], "the last is on no Yard, and nobody follows it: the tool says so");
        Notes(vm).ShouldNotContain(n => n.Text.Contains("what you said now") || n.Text.StartsWith("No longer"));
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);
        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldBe("Earlier the user asked you: \"have the docs published and the lamp lit\".");
    }

    /// <summary>
    /// Only what is said in a question of the user's can be added: a brain in any other turn, and a caller that is no Raven chat, are told so. That a chat is to be followed
    /// no longer needs no words of theirs, and the tool is closed to a brain that nobody asked (ToolActs): its line is where the report would have been.
    /// </summary>
    [WpfFact]
    public async Task With_no_question_being_answered_nothing_is_added()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        ((FakeBrain)brains.For(Harbor)).Answer = Answers(Gives("docs", "publish the pages"));
        await AsksInAsync(vm, 2, "have the docs published");
        const string nothing = "Nothing was noted: no question of the user's is being answered here.";

        (await vm.ChangeFollowUpAsync(YardMcp.ChatKey(Harbor, overview: false), "docs", drop: false)).ShouldBe(nothing);
        (await vm.ChangeFollowUpAsync(YardMcp.OverviewChat, null, drop: false)).ShouldBe(nothing);
        (await vm.ChangeFollowUpAsync(null, "docs", drop: false)).ShouldBe(nothing);
        Notes(vm).Count.ShouldBe(1);

        (await vm.ChangeFollowUpAsync(null, "docs", drop: true)).ShouldNotBeNull().ShouldStartWith("No longer followed: the Docs pass chat.");
        Notes(vm)[^1].ShouldBe((ChatNumbered(vm, 2), "No longer following the \"Docs pass\" chat."));
        (await vm.ChangeFollowUpAsync(null, "docs", drop: true)).ShouldBe("Nothing is followed now." + WatchInstead);
    }

    /// <summary>
    /// What comes of the work answers what the user said last: typed first and changed aloud, with Raven muted, it is said. Raven muted while that is answered, it is only
    /// written, as any answer to what was said before a mute.
    /// </summary>
    [WpfTheory]
    [InlineData(false, "The docs are published.")]
    [InlineData(true, "")]
    public async Task What_comes_of_it_is_said_when_the_user_changed_it_aloud(bool mutedMeanwhile, string said)
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: !mutedMeanwhile);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? Says("The docs are published.")
            : text.EndsWith("forget the readers", StringComparison.Ordinal) ? Silently(ChangesFollowUp(vm, null, by: Harbor)) : Gives("docs", "publish the pages");
        await AsksInAsync(vm, 2, ThenTheReaders);
        harbor.Gate = new TaskCompletionSource();

        await SaysAsync(vm, "forget the readers");
        await Until(() => harbor.Sent.Count == 2);
        vm.IsMuted = true;
        harbor.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        vm.IsMuted = !mutedMeanwhile;
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        LastSaid(vm).Text.ShouldBe("The docs are published.");
        Said().ShouldBe(said);
    }

    /// <summary>What the brain does, without what it says of it.</summary>
    private static IEnumerable<BrainEvent> Silently(IEnumerable<BrainEvent> events) => events.Where(e => e is not BrainText);

    /// <summary>With one brain for every chat there is no ledger to follow anything by, and nothing is told of it.</summary>
    [WpfFact]
    public async Task A_panel_that_briefs_nobody_tells_of_no_follow_up()
    {
        var (vm, _) = await LedgerVmAsync();

        await AsksInAsync(vm, 1, "what are you waiting for?");

        FollowUpsIn(_brain.Asked.ShouldHaveSingleItem()).ShouldBeEmpty();
        (await vm.ChangeFollowUpAsync(YardMcp.OverviewChat, null, drop: true)).ShouldBe("Nothing is followed now." + WatchInstead);
    }
}
