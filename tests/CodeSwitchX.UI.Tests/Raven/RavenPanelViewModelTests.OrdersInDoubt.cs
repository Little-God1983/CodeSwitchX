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
}
