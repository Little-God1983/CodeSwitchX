using System.Text.Json;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using LittleGod.Speech.Whisper;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>What the user says to a card when it is less than plain (#535): short words, a card beside new orders, a failure they have gone on from.</summary>
public sealed partial class RavenPanelViewModelTests
{
    /// <summary>A short word: under half a second of speech, as "No." and "Send it." are. The listener ends it as a short turn.</summary>
    private async Task<(RavenPanelViewModel Vm, OrderCard Card)> SaysShortToACardAsync(string first, string? second = null)
    {
        var said = first;
        _dictation.TranscribeAsync(Arg.Any<ReadOnlyMemory<float>>(), Arg.Any<WhisperRequest?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Transcript(said, TimeSpan.FromSeconds(1))));
        var (vm, _, _) = await MissionsVmAsync(openMic: true);
        _yard.RunsHere("docs");
        await ToOpenMicAsync(vm);
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        await WithinAsync(vm.PendingFollowUp);
        await Until(() => vm.TakesTurnsWithoutName);
        _brain.Answer = _ => Says("Hm.");
        foreach (var words in new[] { first, second }.OfType<string>())
        {
            said = words;
            _time.Advance(TimeSpan.FromSeconds(2));
            _openMic.SayShort();
            await WithinAsync(vm.PendingTranscriptions);
            await SettleAsync();
        }

        return (vm, card);
    }

    [WpfTheory]
    [InlineData("No.")]
    [InlineData("Cancel.")]
    public async Task A_short_no_in_Open_mic_drops_the_card(string no)
    {
        var (_, card) = await SaysShortToACardAsync(no);

        (card.IsOpen, card.Outcome).ShouldBe((false, "Not sent."));
    }

    [WpfFact]
    public async Task A_short_no_in_Open_mic_and_a_yes_to_somebody_else_send_nothing()
    {
        await SaysShortToACardAsync("No.", "Yes.");

        _delivery.Given.ShouldBeEmpty();
    }

    [WpfTheory]
    [InlineData("Yes.")]
    [InlineData("Send it.")]
    public async Task A_short_yes_in_Open_mic_sends_it(string yes)
    {
        await SaysShortToACardAsync(yes);

        _delivery.Given.ShouldHaveSingleItem();
    }

    /// <summary>With the asking off, "no, only the unit tests" goes at once; the card it is instead of has to go.</summary>
    [WpfFact]
    public async Task With_asking_off_new_words_take_the_card_s_place_too()
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs("Run the tests.")]); // or from a report, which asks in the short form too
        vm.AskBeforeSending = false;
        _brain.Answer = _ => Places(vm, [ToDocs("Run only the unit tests.")]).SkipLast(1);

        await TypesAsync(vm, "no, only the unit tests");

        _delivery.Given.ShouldHaveSingleItem();
        card.IsOpen.ShouldBeFalse("else it waits for a yes in front of every question");
    }

    /// <summary>"Yes, and also have the lamp tried again": the brain has the card read again and orders the lamp's.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_card_read_again_beside_a_new_order_is_not_thrown_away(bool readFirst)
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        var before = _speech.Spoken.Count;
        IEnumerable<BrainEvent> Both()
        {
            if (readFirst)
            {
                _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, 1, drop: false));
            }

            _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToLamp()]));
            if (!readFirst)
            {
                _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, 1, drop: false));
            }

            yield break;
        }

        _brain.Answer = _ => Both();
        await TypesAsync(vm, "yes, and also have the lamp tried again");

        _placed[^1].Result.ShouldBe(RavenPanelViewModel.OnACardReply, "the brain was told that both are read");
        _placed[^2].Result.ShouldBe(RavenPanelViewModel.OnACardReply);
        SpokenSince(before).ShouldContain("Publish the pages", customMessage: $"card 1: {card.Outcome}");
        await TypesAsync(vm, "yes");
        _delivery.Given.Count.ShouldBe(2, "one yes is for both");
    }

    private async Task<(RavenPanelViewModel Vm, ChatAsks Asks)> AllowAndCardAsync()
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        _yard.RunsHere("docs");
        var prompt = Permitting();
        _ = asks.HoldAsync(prompt with { Step = prompt.Step with { SessionId = "lamp" } }, CancellationToken.None);
        await SettleAsync();
        IEnumerable<BrainEvent> Both()
        {
            _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]));
            asks.Propose("p1", true);
            yield break;
        }

        _brain.Answer = _ => Both();
        await TypesAsync(vm, "allow that, and have the pages published");
        return (vm, asks);
    }

    /// <summary>The user clicks Allow instead of saying yes.</summary>
    [WpfFact]
    public async Task A_card_behind_an_allow_that_was_clicked_is_read()
    {
        var (vm, asks) = await AllowAndCardAsync();

        asks.Permit("p1", true).ShouldBeTrue();
        await SettleVoiceAsync();
        await TellsAllAsync(vm);

        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeTrue();
    }

    [WpfFact]
    public async Task A_card_behind_an_allow_that_was_clicked_is_not_read_behind_a_later_one()
    {
        var (vm, asks) = await AllowAndCardAsync();
        asks.Permit("p1", true);
        await SettleVoiceAsync();
        var prompt = Permitting();
        _ = asks.HoldAsync(prompt with { Id = "p2", Step = prompt.Step with { SessionId = "crane" } }, CancellationToken.None);
        await SettleAsync();
        IEnumerable<BrainEvent> Allows()
        {
            asks.Propose("p2", true);
            yield break;
        }

        _brain.Answer = _ => Allows();
        await TypesAsync(vm, "allow the other one");
        var before = _speech.Spoken.Count;
        await TypesAsync(vm, "yes");

        SpokenSince(before).ShouldNotContain("Publish the pages");
    }

    /// <summary>With the asking off: the sending takes seconds, the user goes on, and it fails.</summary>
    [WpfFact]
    public async Task With_asking_off_what_could_not_be_sent_after_the_user_went_on_is_told()
    {
        var (vm, _) = await OrdersVmAsync();
        vm.AskBeforeSending = false;
        _delivery.Gate = new TaskCompletionSource();
        _delivery.Failures["docs"] = "It is not open any more.";
        _brain.Answer = _ => Places(vm, [ToDocs()]);
        _brain.Ending = new TaskCompletionSource(); // the tool has not come back
        Type(vm, "have the pages published");
        await Until(() => _delivery.Given.Count == 1);
        _brain.Ending = null;
        _brain.Answer = _ => Says("Quiet.");
        await TypesAsync(vm, "what does the lamp do?");

        _delivery.Gate.SetResult();
        await SettleAsync();
        await TypesAsync(vm, "and now?");

        vm.Log.ShouldContain(e => e.Kind == RavenLogKind.Warning && e.Text.Contains("It is not open any more."));
        _brain.Asked[^1].ShouldContain("not open any more");
    }

    /// <summary>As above, but it went out: the brain, whose call was cut off, would order it once more.</summary>
    [WpfFact]
    public async Task With_asking_off_what_went_out_after_the_user_went_on_is_known_to_the_brain()
    {
        var (vm, _) = await OrdersVmAsync();
        vm.AskBeforeSending = false;
        _delivery.Gate = new TaskCompletionSource();
        _brain.Answer = _ => Places(vm, [ToDocs()]);
        _brain.Ending = new TaskCompletionSource();
        Type(vm, "have the pages published");
        await Until(() => _delivery.Given.Count == 1);
        _brain.Ending = null;
        _brain.Answer = _ => Says("Quiet.");
        await TypesAsync(vm, "what does the lamp do?");
        _brain.Asked[^1].ShouldContain("Publish the pages.", customMessage: "it is being sent as the brain is asked");
    }

    /// <summary>Claude Code asks for a ref, so the first message is sent again; the second is never sent.</summary>
    [WpfFact]
    public async Task Of_two_messages_to_one_tab_the_one_that_was_not_sent_is_named()
    {
        var (vm, _, _) = await MissionsVmAsync();
        await AskedToSendAsync(vm, [ToDocs("Publish the pages.")], [ToDocs("Mend the header.")]);
        string Input(string to) => JsonSerializer.Serialize(new { to, message = "Publish the pages." });
        _brain.Answer = _ =>
        [
            new BrainToolCall("s1", "SendMessage", Input("docs-1a")), new BrainToolResult("s1", true),
            new BrainToolCall("s2", "SendMessage", Input("docs-1a [3fa9c1]")), new BrainToolResult("s2", false),
            new BrainText("Sent."),
        ];

        await TypesAsync(vm, "yes");

        vm.Log.Where(e => e.Kind == RavenLogKind.Warning).ShouldHaveSingleItem().Text.ShouldContain("did not get \"Mend the header.\"");
    }

    [WpfFact]
    public async Task The_setting_s_card_does_not_say_that_something_was_sent()
    {
        var (vm, _) = await OrdersVmAsync();
        IEnumerable<BrainEvent> Asks()
        {
            vm.AskToStopAsking();
            yield break;
        }

        _brain.Answer = _ => Asks();
        await TypesAsync(vm, "stop asking me");
        await TypesAsync(vm, "yes");

        SendCards(vm).Single().Outcome.ShouldNotBe("Sent.");
    }

    /// <summary>The setting beside a message for a VS Code tab: the user hears what became of both, and the brain is told no nonsense.</summary>
    [WpfFact]
    public async Task The_setting_beside_a_message_for_a_tab_is_told_to_the_brain_as_what_it_is()
    {
        var (vm, _, _) = await MissionsVmAsync();
        _brain.Answer = _ => PlacesAndStopsAsking(vm, settingFirst: false);
        await TypesAsync(vm, "have the pages published, and from now on send at once");
        _brain.Answer = _ => Gives("docs", "Publish the pages.", "Sent.");
        await TypesAsync(vm, "yes");

        _brain.Asked[^1].ShouldNotContain("Sent by the app: Raven.");
        _brain.Asked[^1].ShouldContain("say as well that you send at once from now on");
    }

    /// <summary>Whether anything at all the user can see, or the brain can say later, names the step that was not sent.</summary>
    private static bool StepIsTold(RavenPanelViewModel vm) => vm.Log.Any(e => e.Kind is RavenLogKind.Warning or RavenLogKind.Note or RavenLogKind.Raven && e.Text.Contains("Run the tests"));

    private async Task FailsAsync(ChatLedger ledger)
    {
        _askedOf["docs.jsonl"] = "Publish the pages.";
        _ledgerTeller.Answer = _ => [new BrainText("the upload broke off")];
        _time.Advance(TimeSpan.FromSeconds(60));
        var ended = _time.GetUtcNow();
        Changes("docs", SessionState.Working, SessionState.Errored);
        _time.Advance(ChatLedger.Settle);
        await Until(() => ledger.Of("docs")?.At == ended);
    }

    /// <summary>The turn failed, so the step is not sent; the brain has the report, and the user talks before its first word.</summary>
    [WpfFact]
    public async Task A_step_not_sent_is_told_though_the_user_talks_before_the_reports_first_word()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        await FailsAsync(ledger);
        _brain.Gate = new TaskCompletionSource();
        await TellingBeginsAsync(vm, () => _brain.Sent.Exists(q => q.Contains("[Report from CodeSwitchX")));

        _brain.Answer = _ => Says("Noon.");
        Type(vm, "what time is it?");
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await TellsAllAsync(vm);
        await TypesAsync(vm, "and now?");

        SentToDocs().ShouldBe(["docs: Publish the pages."]);
        var later = _brain.Asked.SkipWhile(q => !q.Contains("what time is it?")).ToList();
        (StepIsTold(vm) || later.Exists(q => q.Contains("Run the tests"))).ShouldBeTrue(string.Join("\n", vm.Log.Select(e => $"{e.Kind}: {e.Text}")) + "\n--- " + string.Join("\n--- ", later));
    }

    /// <summary>The same, and the brain cannot be reached: the plan's limit, no Claude Code.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_step_not_sent_is_told_though_the_brain_fails(bool beforeSent)
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        _brain.FailsBeforeSent = beforeSent;
        _brain.Answer = _ => [new BrainFailed("The limit is reached.")];
        await FailsAsync(ledger);
        await TellsAllAsync(vm);

        StepIsTold(vm).ShouldBeTrue(string.Join("\n", vm.Log.Select(e => $"{e.Kind}: {e.Text}")));
    }

    /// <summary>A step that is the brain's to send, to a VS Code tab, and the brain never takes the report.</summary>
    [WpfFact]
    public async Task A_step_the_brain_was_to_send_is_told_though_it_never_took_the_report()
    {
        var (vm, _, ledger) = await MissionsVmAsync();
        await AskedToSendAsync(vm, [ToDocs("Publish the pages.", "Run the tests.")]);
        _brain.Answer = _ => Gives("docs", "Publish the pages.", "Sent.");
        await TypesAsync(vm, "yes");
        _brain.FailsBeforeSent = true;
        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        StepIsTold(vm).ShouldBeTrue(string.Join("\n", vm.Log.Select(e => $"{e.Kind}: {e.Text}")));
    }

    private async Task<RavenPanelViewModel> TwoOpenCardsAsync()
    {
        var (vm, _) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => Says("Quiet.");
        await TypesAsync(vm, "what does the lamp do?");
        await AskedToSendAsync(vm, [ToLamp()]);
        SendCards(vm).Count(c => c.IsOpen).ShouldBe(2);
        return vm;
    }

    /// <summary>"Read me both": the brain calls send_card for each, and is told of each that it will be read.</summary>
    [WpfFact]
    public async Task Two_cards_that_are_to_be_read_again_are_both_read()
    {
        var vm = await TwoOpenCardsAsync();
        IEnumerable<BrainEvent> Both()
        {
            _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, 1, drop: false));
            _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, 2, drop: false));
            yield break;
        }

        _brain.Answer = _ => Both();
        var before = _speech.Spoken.Count;
        await TypesAsync(vm, "yes, send the pages one and the lamp one");

        var told = _placed.TakeLast(2).ToList();
        if (told.TrueForAll(p => p.IsCompletedSuccessfully && p.Result == RavenPanelViewModel.OnACardReply))
        {
            SpokenSince(before).ShouldContain("Publish the pages");
            SpokenSince(before).ShouldContain("Try again");
        }

        await TypesAsync(vm, "yes");
        _delivery.Given.Count.ShouldBe(2);
    }

    /// <summary>One card was read and one is open from before: "send both" is for both, or is asked about.</summary>
    [WpfFact]
    public async Task Send_both_with_two_open_cards_does_not_quietly_send_one()
    {
        var vm = await TwoOpenCardsAsync();
        _brain.Answer = _ => Says("Which?");
        var asked = _brain.Asked.Count;

        await TypesAsync(vm, "send both");

        (_delivery.Given.Count == 2 || _brain.Asked.Count > asked).ShouldBeTrue($"sent: {_delivery.Given.Count}, open: {SendCards(vm).Count(c => c.IsOpen)}, said: {LastSaid(vm).Text}");
    }

    /// <summary>The user presses the mic into the read-back and says what they want instead: the new card is instead of the old one, as with typed words.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Words_said_into_the_read_back_that_change_it_take_the_cards_place(bool byMic)
    {
        var (vm, _) = await OrdersVmAsync();
        _speech.Gate = new TaskCompletionSource();
        _brain.Answer = _ => Places(vm, [ToDocs("Run the tests.")]);
        Type(vm, "go with that");
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        var old = SendCards(vm).Single();
        old.AwaitsYes.ShouldBeTrue();
        _brain.Answer = _ => Places(vm, [ToDocs("Run only the unit tests.")]);

        if (byMic)
        {
            await SaysAsync(vm, "no, only the unit tests");
        }
        else
        {
            Type(vm, "no, only the unit tests");
        }

        _speech.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        SendCards(vm).Count.ShouldBe(2);
        old.IsOpen.ShouldBeFalse(_brain.Asked[^1]);
    }

    /// <summary>The allow is clicked as the user holds the mic, or while Raven still reads the allow: the card gets its yes all the same.</summary>
    [WpfFact]
    public async Task A_card_behind_an_allow_clicked_during_its_read_back_can_be_sent_by_a_yes()
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        _yard.RunsHere("docs");
        var prompt = Permitting();
        _ = asks.HoldAsync(prompt with { Step = prompt.Step with { SessionId = "lamp" } }, CancellationToken.None);
        await SettleAsync();
        IEnumerable<BrainEvent> Both()
        {
            _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]));
            asks.Propose("p1", true);
            yield break;
        }

        _speech.Gate = new TaskCompletionSource();
        _brain.Answer = _ => Both();
        Type(vm, "allow that, and have the pages published");
        await WithinAsync(vm.PendingAnswers);
        asks.Permit("p1", true).ShouldBeTrue();
        await SettleAsync();
        _speech.Gate.SetResult();
        await SettleVoiceAsync();
        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldHaveSingleItem();
    }

    /// <summary>A message that was refused and sent anew, on top of a follow-up with steps of its own: every step is there once, in its order.</summary>
    [WpfFact]
    public void Steps_after_a_refused_message_are_there_once_and_in_order()
    {
        var missions = new Missions(_time);
        Missions.Mission M(string? call, string sent, params string[] then) =>
            new(call, "docs", Guid.Empty, "Docs pass", "Harbor", [new UserLine("go", null)], sent, _time.GetUtcNow(), 1, false, true) { Then = then };
        missions.Note(M(null, "one", "x"));
        missions.Note(M("c1", "two", "a"));
        missions.Drop("c1");
        missions.Open.Single().Then.ShouldBe(["x"]);
        missions.Note(M("c2", "two", "a"));
        missions.Note(M("c3", "three", "b"));
        missions.Drop("c2");
        missions.Open.Single().Then.ShouldBe(["x", "b"]);
        missions.Drop("c3");
        missions.Open.Single().Then.ShouldBe(["x"]);
    }

    /// <summary>The sending takes seconds, and the user holds the mic for their next words: nothing is said into it.</summary>
    [WpfFact]
    public async Task What_became_of_it_is_not_said_into_the_open_mic()
    {
        var (vm, _) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        _delivery.Gate = new TaskCompletionSource();
        Type(vm, "yes");
        await Until(() => _delivery.Given.Count == 1);
        var before = _speech.Spoken.Count;
        vm.PressMic(TalkInput.MicButton);
        await SettleAsync();

        _delivery.Gate.SetResult();
        await SettleVoiceAsync();

        SpokenSince(before).ShouldBeEmpty();
    }

    /// <summary>The asking is off, a card about GitHub waits; the user orders something else first. The card was neither sent nor refused.</summary>
    [WpfFact]
    public async Task With_asking_off_an_order_for_another_chat_does_not_drop_a_card_without_a_word()
    {
        var (vm, _) = await OrdersVmAsync();
        vm.AskBeforeSending = false;
        var card = await AskedToSendAsync(vm, [ToDocs("Run gh issue close 12 here.")]);
        card.AwaitsYes.ShouldBeTrue();
        _brain.Answer = _ => Places(vm, [ToLamp()]).SkipLast(1).Append(new BrainText("The lamp tries again."));
        var logged = vm.Log.Count;

        await TypesAsync(vm, "first have the lamp try again");
        await TypesAsync(vm, "and now?");

        (card.IsOpen || vm.Log.Skip(logged).Any(e => e.Text.Contains("issue close"))).ShouldBeTrue($"{card.Outcome}\n" + string.Join("\n", vm.Log.Skip(logged).Select(e => $"{e.Kind}: {e.Text}")));
    }

    /// <summary>Its tab was closed, or its chat ended, before the turn's end was told.</summary>
    [WpfFact]
    public async Task A_step_for_a_chat_that_is_gone_is_told()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        _yard.Gone("docs");
        await TellsAllAsync(vm);

        StepIsTold(vm).ShouldBeTrue(string.Join("\n", vm.Log.Select(e => $"{e.Kind}: {e.Text}")));
    }

    /// <summary>Two steps: the first is sent by the app, but its report is cut off before a word. The second still goes out after it.</summary>
    [WpfFact]
    public async Task The_second_step_goes_out_though_the_first_report_was_cut_off()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.", "Check the links.");
        _brain.Gate = new TaskCompletionSource();
        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellingBeginsAsync(vm, () => _brain.Sent.Exists(q => q.Contains("[Report from CodeSwitchX")));
        Type(vm, "what time is it?");
        _brain.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await TellsAllAsync(vm);
        await EndsAskedAsync(ledger, "docs", "Run the tests.", "the tests pass");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages.", "docs: Run the tests.", "docs: Check the links."]);
    }
}
