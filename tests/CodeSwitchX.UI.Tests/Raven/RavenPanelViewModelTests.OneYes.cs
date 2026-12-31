using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>One yes is enough for a message that stood word for word in Raven's own offer (#552).</summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string OffersToPublish = "In Harbor, the docs pass is through. Shall I tell it to publish the pages?";

    /// <summary>Raven offers something, and has these orders placed for whatever the user says to it.</summary>
    private async Task OffersAsync(RavenPanelViewModel vm, string offer, params RavenOrder[] orders)
    {
        _brain.Answer = _ => Says(offer);
        await TypesAsync(vm, "how far is it?");
        _brain.Answer = _ => Places(vm, orders).SkipLast(1).Append(new BrainText("It is under way."));
    }

    [WpfTheory]
    [InlineData("Yes.", false)]
    [InlineData("Go ahead.", true)]
    public async Task A_yes_to_Raven_s_own_offer_sends_what_it_said_with_no_second_question(string yes, bool needsYes)
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs("Yes, publish the pages.") with { NeedsYes = needsYes });

        await TypesAsync(vm, yes);

        SendCards(vm).ShouldBeEmpty();
        _delivery.Given.ShouldHaveSingleItem().ShouldBeOfType<MessageOrder>().Message.ShouldBe("Yes, publish the pages.");
        (await _placed.Single()).ShouldStartWith("Done. In Harbor, Docs pass: it is sent.");
        LastSaid(vm).Text.ShouldBe("It is under way.");
        Following(vm).Count.ShouldBe(1);
        _brain.Asked[^1].ShouldContain("exactly these words as the message: \"Publish the pages.\"");
    }

    /// <summary>What the offer did not say, the user has not heard: the card, as ever.</summary>
    [WpfTheory]
    [InlineData("Yes.", "Publish the old pages.", null)]
    [InlineData("Yes.", "Publish the pages.", "Run the link check.")]
    [InlineData("Yes, but only the new ones.", "Publish the pages.", null)]
    [InlineData("Yes, run it.", "Publish the pages.", null)]
    [InlineData("Yes, all of them.", "Publish the pages.", null)]
    [InlineData("Yes, both.", "Publish the pages.", null)]
    public async Task Anything_but_a_plain_yes_to_just_that_is_read_back(string words, string message, string? then)
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs(message, then is null ? [] : [then]));

        await TypesAsync(vm, words);

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeTrue();
    }

    /// <summary>Two things were asked, and the yes may be for the first: "yes, let me look".</summary>
    [WpfTheory]
    [InlineData("Do you want to look at the pages first? " + OffersToPublish)]
    [InlineData("Shall I tell the lamp timer to stop? The docs pass is through. Shall I tell it to publish the pages?")]
    public async Task An_offer_behind_another_question_is_read_back(string offer)
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, offer, ToDocs());

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    [WpfFact]
    public async Task Another_chat_than_the_one_named_is_asked_for()
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToLamp("Publish the pages."));

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    /// <summary>One yes, one message: whatever else the brain places with it, or places twice, is asked for.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_yes_is_for_one_message(bool twice)
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish);
        _brain.Answer = _ => Places(vm, [ToDocs()], [twice ? ToDocs() : ToLamp()]);

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBe([ToDocs()]);
        SendCards(vm).ShouldHaveSingleItem().Orders.ShouldHaveSingleItem().ShouldBe(twice ? ToDocs() : ToLamp());
    }

    [WpfFact]
    public async Task An_offer_heard_too_long_ago_takes_no_yes()
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs());

        _time.Advance(TimeSpan.FromSeconds(31));
        await SettleAsync();
        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
        _brain.Asked[^1].ShouldNotContain("exactly these words");
    }

    [WpfFact]
    public async Task A_yes_said_into_the_offer_is_none_to_its_end()
    {
        var (vm, _) = await OrdersVmAsync();
        _speech.Gate = new TaskCompletionSource();
        _brain.Answer = _ => Says(OffersToPublish);
        Type(vm, "how far is it?");
        await WithinAsync(vm.PendingAnswers);
        _brain.Answer = _ => Places(vm, [ToDocs()]);

        Type(vm, "yes");
        _speech.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    /// <summary>Muted, the offer is written, and the user answers what they read, as with a card.</summary>
    [WpfFact]
    public async Task Muted_a_typed_yes_to_the_written_offer_is_enough()
    {
        var (vm, _) = await OrdersVmAsync(muted: true);
        await OffersAsync(vm, OffersToPublish, ToDocs());

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldHaveSingleItem();
        SendCards(vm).ShouldBeEmpty();
    }

    /// <summary>The end of an offer is the message itself: "…, and delete the old branches" was not heard. The voice alone would say it was, as its last sentence had begun.</summary>
    [WpfTheory]
    [InlineData(0.5)]
    [InlineData(0.8)]
    [InlineData(0.99)]
    public async Task An_offer_cut_short_by_the_user_s_yes_is_read_back(double played)
    {
        using var voice = _speech.NewVoice(new EndingPlayer { Share = played });
        _ownVoice = voice;
        var (vm, _) = await OrdersVmAsync();
        _brain.Answer = _ => Says(OffersToPublish);
        Type(vm, "how far is it?");
        await WithinAsync(vm.PendingAnswers);
        await Until(() => voice.IsSpeaking);
        await SettleAsync();
        _brain.Answer = _ => Places(vm, [ToDocs()]);

        await SayAloudAsync(vm, "Yes.");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    /// <summary>The voice speaks before the brain's turn is over, and the user may talk over it then already.</summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task So_is_one_cut_short_before_the_brain_was_through(bool muted)
    {
        using var voice = _speech.NewVoice(new EndingPlayer { Share = 0.9 });
        _ownVoice = voice;
        var (vm, _) = await OrdersVmAsync(muted);
        _brain.Answer = _ => [new BrainText(OffersToPublish), new BrainTextEnded()];
        _brain.Ending = new TaskCompletionSource();
        await SayAloudAsync(vm, "how far is it?", waitForAnswer: false);
        await Until(() => voice.IsSpeaking);

        Transcribes(Task.FromResult(Transcript("Yes.", TimeSpan.FromSeconds(1))));
        vm.PressMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingStart);
        _brain.Ending.SetResult();
        _brain.Ending = null;
        await WithinAsync(vm.PendingAnswers);
        await SettleAsync();
        _brain.Answer = _ => Places(vm, [ToDocs()]);
        Speak();
        _time.Advance(Hold);
        await WithinAsync(vm.ReleaseMicAsync(TalkInput.MicButton));
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    /// <summary>The chat's answer may end on a question too: "Should I delete the old ones?"</summary>
    [WpfFact]
    public async Task After_a_chat_s_answer_was_read_out_a_yes_is_not_for_the_offer_before_it()
    {
        var (vm, _) = await OrdersVmAsync();
        _brain.Answer = _ => ReadsOut();
        await TypesAsync(vm, "read me what it wrote");
        Said().ShouldEndWith("Should I delete the old ones?");
        _brain.Answer = _ => Places(vm, [ToDocs()]);

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();

        IEnumerable<BrainEvent> ReadsOut()
        {
            yield return new BrainToolCall("r1", "read_chat_answer", "{}");
            vm.ReadOut(YardMcp.RavenChat, _yard.Find("docs")!, "The pages are written. Should I delete the old ones?");
            yield return new BrainToolResult("r1", false);
            yield return new BrainText(OffersToPublish);
        }
    }

    /// <summary>"Send it" allows no command, and what Raven asked last was whether to allow one.</summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_a_prompt_was_read_back_a_yes_is_not_for_the_offer_before_it(bool muted)
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        _yard.RunsHere("docs");
        vm.IsMuted = muted;
        var prompt = Permitting();
        _ = asks.HoldAsync(prompt with { Step = prompt.Step with { SessionId = "lamp" } }, CancellationToken.None);
        await SettleVoiceAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs());
        asks.Propose("p1", true);
        await SettleVoiceAsync();
        asks.Proposed.ShouldNotBeNull();

        await TypesAsync(vm, "send it");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    [WpfFact]
    public async Task A_yes_said_aloud_once_it_was_heard_is_enough()
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs());

        await SayAloudAsync(vm, "Yes.");

        _delivery.Given.ShouldHaveSingleItem();
        SendCards(vm).ShouldBeEmpty();
    }

    /// <summary>The answer was still on its way as the PC was locked: it was written, and nobody was there.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_offer_written_behind_the_lock_takes_no_yes(bool muted)
    {
        _pcLock = new FakePcLock();
        var (vm, _) = await OrdersVmAsync(muted);
        await LocksAsync(true);
        await OffersAsync(vm, OffersToPublish, ToDocs());

        await LocksAsync(false);
        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
    }

    /// <summary>What was read out after the offer has the next yes: a card here.</summary>
    [WpfFact]
    public async Task A_yes_to_a_card_that_came_after_the_offer_is_for_the_card()
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToLamp());
        await TypesAsync(vm, "have the lamp tried again");
        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeTrue();

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBe([ToLamp()]);
    }

    /// <summary>A yes right after the offer, and a word more before the brain has it: no plain yes any more.</summary>
    [WpfFact]
    public async Task A_yes_that_goes_on_is_read_back()
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs());
        _yard.Gate = new TaskCompletionSource();

        Type(vm, "yes");
        Type(vm, "but wait for the link check");
        _yard.Gate.SetResult();
        _yard.Gate = null;
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    /// <summary>The yes is for this turn: what the brain does with other words later has none.</summary>
    [WpfFact]
    public async Task A_yes_the_brain_did_nothing_with_is_none_later()
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish);
        _brain.Answer = _ => Says("All right.");
        await TypesAsync(vm, "yes");
        _brain.Answer = _ => Places(vm, [ToDocs()]);

        await TypesAsync(vm, "go on with the pages");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    /// <summary>The words go out in the user's name on GitHub: they are always read back (#535).</summary>
    [WpfTheory]
    [InlineData("Run gh issue close 12 here.")]
    [InlineData("Please run gh issue close 12 here.")]
    [InlineData("Yes, run gh issue close 12 here.")]
    public async Task A_job_for_a_GitHub_issue_is_read_back_however_it_was_offered(string message)
    {
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, "In Harbor, the docs pass is through. Shall I tell it to run gh issue close 12 here?", ToDocs(message));

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem();
    }

    /// <summary>What a chat in a VS Code tab is to get the brain sends, as after the yes to a card.</summary>
    [WpfFact]
    public async Task For_a_chat_in_a_VS_Code_tab_the_brain_is_given_it_to_send()
    {
        var (vm, _, _) = await MissionsVmAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs());

        await TypesAsync(vm, "yes");

        SendCards(vm).ShouldBeEmpty();
        (await _placed.Single()).ShouldContain("to \"docs-1a\" with SendMessage, letter for letter and with nothing added: <<Publish the pages.>>.");
    }

    /// <summary>The offer that a report ends on is one too, and its chat the one it tells of; behind another question it is none there either.</summary>
    [WpfTheory]
    [InlineData("", true)]
    [InlineData("Do you want to look at them first? ", false)]
    public async Task An_offer_at_the_end_of_a_report_takes_the_one_yes_too(string before, bool goes)
    {
        var (vm, ledger) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [ToDocs("Rewrite the pages.")]);
        await TypesAsync(vm, "yes");
        _delivery.Given.Clear();
        _brain.Answer = _ => Says(before + "In Harbor, the docs pass has rewritten the pages. Shall I tell it to publish them?");
        await EndsAskedAsync(ledger, "docs", "Rewrite the pages.", "the pages are rewritten | it asks whether to publish them");
        await TellsAllAsync(vm);
        _brain.Answer = _ => Places(vm, [ToDocs("Publish them.")]).SkipLast(1);

        await TypesAsync(vm, "yes");

        _delivery.Given.OfType<MessageOrder>().Select(m => m.Message).ShouldBe(goes ? ["Publish them."] : []);
        SendCards(vm).Count.ShouldBe(goes ? 1 : 2, "the one of the first order is there anyway");
    }

    /// <summary>Somebody else may be at the PC after the lock (#538).</summary>
    [WpfFact]
    public async Task After_the_lock_the_offer_takes_no_yes()
    {
        _pcLock = new FakePcLock();
        var (vm, _) = await OrdersVmAsync();
        await OffersAsync(vm, OffersToPublish, ToDocs());

        await LocksAsync(true);
        await LocksAsync(false);
        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
    }
}
