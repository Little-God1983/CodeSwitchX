using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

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
            + "; its turn has ended, and its report is next." + lamp);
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
        _yard.Gate = new TaskCompletionSource();
        Type(vm, "and now?");
        await SettleAsync();
        _time.Advance(TimeSpan.FromSeconds(3)); // it is waited for no longer
        await WithinAsync(vm.PendingAnswers);

        FollowUpsIn(harbor.Asked[1]).ShouldStartWith(MissionsTests.FollowUps + "\n\"Pages online\" in Harbor (id docs): ");
        harbor.Asked[1..].Select(a => FollowUpsIn(a)[(FollowUpsIn(a).LastIndexOf("\"; ", StringComparison.Ordinal) + 3)..]).ShouldBe([
            "at rest, and no end of its turn was seen.]\n", "it waits for the user.]\n", "whether it is still at work is not known.]\n",
        ]);
        FollowUpsIn(harbor.Asked[3]).ShouldContain("\n\"Docs pass\" in Harbor (id docs): ");
    }

    /// <summary>
    /// The user closed the chat's tab in the middle of its turn: that ends it with no word of what came of it, and it stood there as at work for hours. A chat the Yard does not show is
    /// none that is waited for; with no other, the user can still have it dropped, and with others it is not in their way.
    /// </summary>
    [WpfFact]
    public async Task A_chat_that_is_off_the_Yard_is_not_told_as_followed()
    {
        var (vm, brains, _) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        harbor.Answer = AnswersEach([.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")], ChangesFollowUp(vm, null, by: Harbor), [],
            ChangesFollowUp(vm, null, drop: true, by: Harbor));
        await AsksInAsync(vm, 2, "have the docs published and the lamp lit");
        _yard.Gone("docs");

        await AsksInAsync(vm, 2, "and when that is done, cut the wick");
        _yard.Gone("lamp");
        await AsksInAsync(vm, 2, "what are you waiting for?");
        _yard.Show("lamp", "Lighthouse", "Lamp timer");
        await AsksInAsync(vm, 2, "never mind the lamp");

        FollowUpsIn(harbor.Asked[1]).ShouldNotContain("docs)");
        FollowUpsIn(harbor.Asked[1]).ShouldContain("\n\"Lamp timer\" in Lighthouse (id lamp): ");
        FollowUpsIn(harbor.Asked[2]).ShouldBeEmpty();
        (await ChangesAsync()).ShouldBe([
            "Noted for the Lamp timer chat: its report will repeat what the user said now. The chat itself was told nothing.",
            "No longer followed: the Lamp timer chat. What its turn comes to is told as any chat's news.",
        ]);
        (await vm.ChangeFollowUpAsync(null, null, drop: true)).ShouldStartWith("No longer followed: the Docs pass chat.");
    }

    /// <summary>What change_follow_up answers the brain that calls it, in the order of the calls. The Yard here is read at once, so each is done before the turn goes on.</summary>
    private readonly List<Task<string>> _changes = [];

    private async Task<string[]> ChangesAsync() => await Task.WhenAll(_changes);

    /// <summary>The chat as the Yard shows it now, as the tool that is given its id finds it.</summary>
    private async Task<YardChat> OnTheYardAsync(string id) => (await _yard.ChatsAsync(CancellationToken.None)).Single(c => c.Id == id);

    /// <summary>The brain of the chat has change_follow_up do this in the turn of the user's question, and says so.</summary>
    /// <param name="chat">The chat the brain gives; null for none.</param>
    /// <param name="by">The window whose brain it is; null for chat 0's.</param>
    private IEnumerable<BrainEvent> ChangesFollowUp(RavenPanelViewModel vm, YardChat? chat, bool drop = false, Guid? by = null)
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
        var docs = await OnTheYardAsync("docs");
        harbor.Answer = AnswersEach(Gives("docs", "publish the pages"), ChangesFollowUp(vm, docs, by: Harbor), Says("The docs."));
        await AsksInAsync(vm, 2, ThenTheReaders);

        await AsksInAsync(vm, 2, "forget the readers");

        (await ChangesAsync()).ShouldBe(["Noted for the Docs pass chat: its report will repeat what the user said now. The chat itself was told nothing."]);
        vm.Shown.TakeLast(4).Select(e => (e.Kind, e.Text)).ShouldBe([
            (RavenLogKind.You, "forget the readers"),
            (RavenLogKind.Action, "change_follow_up"),
            (RavenLogKind.Note, "The \"Docs pass\" chat is followed with what you said now."),
            (RavenLogKind.Raven, "Noted."),
        ]);
        await AsksInAsync(vm, 2, "what are you waiting for?");
        FollowUpsIn(harbor.Asked[^1]).ShouldContain($"for the user's words \"{ThenTheReaders} / forget the readers\"; at rest, and no end of its turn was seen.]");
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
    /// as if said of the lamp, with a step that had long been taken. The task that goes out for their yes is of the docs' request, and has it.
    /// </summary>
    [WpfFact]
    public async Task What_the_user_had_asked_of_other_work_is_not_added_with_the_answer_to_its_report()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var lamp = await OnTheYardAsync("lamp");
        var (questions, reports) = (0, 0);
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? reports++ == 0 ? Says("The pages are online. Shall I have the readers told?") : Says("Done.")
            : questions++ switch
            {
                0 => Gives("lamp", "light the lamp"),
                1 => Gives("docs", "publish the pages"),
                2 => Says("In English?"),
                _ => [.. Gives("crane", "tell the readers"), .. ChangesFollowUp(vm, lamp, by: Harbor)],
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
            "Earlier the user said to you, in this order: \"have the lamp lit, and then the wick cut\"; \"yes, and leave the wick alone\"; \"in English\".",
            $"Earlier the user said to you, in this order: \"{ThenTheReaders}\"; \"yes, and leave the wick alone\"; \"in English\".",
        ]);
    }

    /// <summary>So it is where the user goes on before the brain has that answer: both go to it as one question, which answers the report as the first of them did.</summary>
    [WpfFact]
    public async Task Words_that_had_to_wait_are_still_known_to_answer_the_report_on_other_work()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var lamp = await OnTheYardAsync("lamp");
        var questions = 0;
        harbor.Answer = text => text.Contains("[Report from CodeSwitchX") ? Says("The pages are online. Shall I have the readers told?")
            : questions++ switch { 0 => Gives("lamp", "light the lamp"), 1 => Gives("docs", "publish the pages"), _ => ChangesFollowUp(vm, lamp, by: Harbor) };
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
            "Earlier the user said to you, in this order: \"have the lamp lit, and then the wick cut\"; \"no, leave them and leave the wick alone\".");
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
        (await vm.ChangeFollowUpAsync(null, await OnTheYardAsync("docs"), drop: true)).ShouldStartWith("No longer followed: the Pages online chat.");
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
        quay.Answer = AnswersEach(Says("Which step?"), ChangesFollowUp(vm, named ? await OnTheYardAsync("docs") : null, by: Quay));
        _yard.Now("docs", SessionState.Working);
        await AsksInAsync(vm, 1, "have the docs published");
        await AsksInAsync(vm, 2, "and the links checked");

        await AsksInAsync(vm, 3, "forget a step of the docs");
        await AsksInAsync(vm, 3, "the last");
        await EndsAskedAsync(ledger, "docs", "publish the pages", "the pages are online");
        await TellsAllAsync(vm);

        (await ChangesAsync()).ShouldBe(["Noted for the Docs pass chat: its report will repeat what the user said now. The chat itself was told nothing."]);
        UserSaid(Reports(lighthouse).ShouldHaveSingleItem()).ShouldEndWith("in this order: \"have the docs published\"; \"forget a step of the docs\"; \"the last\".");
        UserSaid(Reports(harbor).ShouldHaveSingleItem()).ShouldEndWith("in this order: \"and the links checked\"; \"forget a step of the docs\"; \"the last\".");
        Notes(vm).ShouldContain((ChatNumbered(vm, 3), "The \"Docs pass\" chat is followed with what you said now."), "where the user said it");
    }

    /// <summary>"Never mind the docs": no brain is asked with a report of it, whichever had asked for it, and what the turn comes to is the chat's news.</summary>
    [WpfFact]
    public async Task What_the_user_wants_to_hear_of_no_more_is_followed_by_nobody_and_told_as_news()
    {
        var (vm, brains, ledger) = await MissionsVmAsync();
        var (lighthouse, harbor) = ((FakeBrain)brains.For(Lighthouse), (FakeBrain)brains.For(Harbor));
        lighthouse.Answer = Answers([.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")]);
        harbor.Answer = AnswersEach(Gives("docs", "check the links"), Gives("docs", "and mend them"), ChangesFollowUp(vm, await OnTheYardAsync("docs"), drop: true, by: Harbor));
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

        FollowUpsIn(harbor.Asked[^1]).ShouldContain("; its turn has ended, and its report is next.]");
        Reports(harbor).ShouldBeEmpty();
        Said().ShouldBe("Noted. Chat Harbor finished: the pages are online.");
    }

    /// <summary>The brain is told which there are, and changes none of them on a guess; and what is not followed is said to be that.</summary>
    [WpfFact]
    public async Task What_is_meant_has_to_be_one_that_is_followed()
    {
        var (vm, brains, ledger) = await MissionsVmAsync(muted: true);
        var harbor = (FakeBrain)brains.For(Harbor);
        var crane = await OnTheYardAsync("crane");
        const string nothing = "Nothing is followed now.";
        harbor.Answer = AnswersEach(ChangesFollowUp(vm, null, by: Harbor), ChangesFollowUp(vm, crane, drop: true, by: Harbor), [.. Gives("docs", "publish the pages"), .. Gives("lamp", "light the lamp")],
            ChangesFollowUp(vm, null, by: Harbor), ChangesFollowUp(vm, null, drop: true, by: Harbor), ChangesFollowUp(vm, crane, by: Harbor));
        await AsksInAsync(vm, 2, "forget the second step");
        await AsksInAsync(vm, 2, "never mind the crane");
        (await ChangesAsync()).ShouldBe([nothing, nothing]);
        await AsksInAsync(vm, 2, "have the docs published and the lamp lit");
        _changes.Clear();

        await AsksInAsync(vm, 2, "forget the second step");
        await AsksInAsync(vm, 2, "never mind it");
        await AsksInAsync(vm, 2, "forget the crane");

        const string which = "Several chats are followed: Docs pass (id docs); Lamp timer (id lamp). Call this again with the id of the one the user means, or ask them.";
        (await ChangesAsync()).ShouldBe([which, which, "The Crane log chat is not followed."]);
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
        var docs = await OnTheYardAsync("docs");
        const string nothing = "Nothing was noted: no question of the user's is being answered here.";

        (await vm.ChangeFollowUpAsync(YardMcp.ChatKey(Harbor, overview: false), docs, drop: false)).ShouldBe(nothing);
        (await vm.ChangeFollowUpAsync(YardMcp.OverviewChat, null, drop: false)).ShouldBe(nothing);
        (await vm.ChangeFollowUpAsync(null, docs, drop: false)).ShouldBe(nothing);
        Notes(vm).Count.ShouldBe(1);

        (await vm.ChangeFollowUpAsync(null, docs, drop: true)).ShouldStartWith("No longer followed: the Docs pass chat.");
        Notes(vm)[^1].ShouldBe((ChatNumbered(vm, 2), "No longer following the \"Docs pass\" chat."));
        (await vm.ChangeFollowUpAsync(null, docs, drop: true)).ShouldBe("Nothing is followed now.");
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
        (await vm.ChangeFollowUpAsync(YardMcp.OverviewChat, null, drop: true)).ShouldBe("Nothing is followed now.");
    }
}
