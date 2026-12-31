using System.IO;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.Tests;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>#539: Raven offers to close a chat all of whose work is merged, and the app closes it on the user's yes.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private const string OffersTheDocs = "In Harbor, Docs pass is merged and done. Shall I close it?";

    private FakeDoneWork? _doneWork;
    private OffersFile? _offers;

    private sealed class FakeDoneWork : IDoneWork
    {
        public HashSet<string> Done { get; } = [];

        public List<string> Asked { get; } = [];

        /// <summary>While set, GitHub has not answered yet.</summary>
        public TaskCompletionSource? Gate { get; set; }

        public async Task<bool> IsDoneAsync(YardChat chat, CancellationToken ct)
        {
            Asked.Add(chat.Id);
            await (Gate?.Task.WaitAsync(ct) ?? Task.CompletedTask);
            return Done.Contains(chat.Id);
        }
    }

    /// <summary>Every chat runs in CodeSwitchX; Harbor's has finished, and all it worked on is merged.</summary>
    private async Task<(RavenPanelViewModel Vm, ChatAsks Asks, ChatLedger Ledger)> OfferingVmAsync(bool openMic = false)
    {
        _doneWork = new FakeDoneWork();
        _doneWork.Done.Add("docs");
        _offers = new OffersFile(Path.Combine(Path.GetTempPath(), $"csx-none-{Guid.NewGuid():N}?", "offers.json")); // a folder that is none: kept in memory alone
        _pcLock = new FakePcLock();
        var (vm, _, asks, ledger) = await BriefedVmAsync(openMic: openMic);
        _reminding = vm;
        foreach (var id in new[] { "lamp", "docs", "crane" })
        {
            _yard.RunsHere(id);
        }

        await EndsWithAsync(ledger, "docs", "the pages are rewritten");
        return (vm, asks, ledger);
    }

    /// <summary>The user asks something, it is answered, and the pause after that is over.</summary>
    private async Task TalksAsync(RavenPanelViewModel vm, string words = "how far is it")
    {
        await TypesAsync(vm, words);
        await PassesAsync(0.25);
    }

    private static string? OutcomeOf(RavenPanelViewModel vm) => SendCards(vm)[^1].Outcome;

    [WpfFact]
    public async Task After_an_answer_a_chat_that_is_done_is_offered_to_be_closed_and_a_yes_closes_it()
    {
        var (vm, _, _) = await OfferingVmAsync();

        await PassesAsync(2);
        _doneWork!.Asked.ShouldBeEmpty("never out of the blue");
        await TalksAsync(vm);

        Said().ShouldBe("An answer. " + OffersTheDocs);
        _doneWork.Asked.ShouldBe(["docs"], "of the others nothing is known");
        var card = SendCards(vm).ShouldHaveSingleItem();
        (card.AwaitsYes, card.YesText, card.NoText, card.AwaitsYesLine).ShouldBe((true, "Close it", "Keep it", "Say yes, or click."));
        card.Lines.ShouldHaveSingleItem().Whom.ShouldBe("Harbor · Docs pass");
        _delivery.Given.ShouldBeEmpty();

        await TypesAsync(vm, "Yes, close it.");

        _delivery.Given.ShouldHaveSingleItem().ShouldBeOfType<CloseChatOrder>().Chat.Id.ShouldBe("docs");
        (card.IsOpen, card.Outcome).ShouldBe((false, "Closed."));
        LastSaid(vm).Text.ShouldBe("Done. In Harbor, Docs pass is closed. It is among the earlier chats if you need it again.");
        _brain.Asked.Count.ShouldBe(1, "the yes is the app's to find");
        Following(vm).ShouldBeEmpty("nothing comes of a closed chat");

        await TypesAsync(vm, "what else?");
        _brain.Asked[^1].ShouldContain("the user said yes to card 1 (In Harbor, Docs pass): Done. In Harbor, Docs pass is closed.");
    }

    [WpfFact]
    public async Task It_is_not_offered_after_an_answer_that_asks_something()
    {
        var (vm, _, _) = await OfferingVmAsync();
        _brain.Answer = _ => Says("The pages are rewritten. Shall I read them to you?");

        await TalksAsync(vm);
        await PassesAsync(1);

        SendCards(vm).ShouldBeEmpty();
    }

    [WpfTheory]
    [InlineData("muted")]
    [InlineData("project muted")]
    [InlineData("turned off")]
    [InlineData("locked")]
    [InlineData("offered before")]
    [InlineData("not merged")]
    [InlineData("on screen")]
    [InlineData("asks on a card")]
    [InlineData("another asks on a card")]
    [InlineData("its next turn is over, and what came of it is not known yet")]
    public async Task It_is_not_offered(string why)
    {
        var (vm, asks, _) = await OfferingVmAsync();
        switch (why)
        {
            case "muted": vm.IsMuted = true; break;
            case "project muted": vm.MuteChat(2, true); break;
            case "turned off": vm.OffersToClose = false; break;
            case "locked": _pcLock!.Now(true); break;
            case "offered before": _offers!.Add("docs"); break;
            case "not merged": _doneWork!.Done.Clear(); break;
            case "on screen": _yard.OnScreen("docs"); break;
            case "another asks on a card": _ = asks.HoldAsync(PermittingIn("crane", "p1") with { RunsHere = true }, CancellationToken.None); break;
            case var next when next.StartsWith("its next turn"): NextTurnIsInTheMaking(); break;
            default: _ = asks.HoldAsync(PermittingIn("docs", "p1") with { RunsHere = true }, CancellationToken.None); break;
        }

        await TalksAsync(vm);
        await PassesAsync(1);

        SendCards(vm).ShouldBeEmpty();
    }

    [WpfTheory]
    [InlineData("No.")]
    [InlineData("No, keep it.")]
    [InlineData("Leave it open")]
    public async Task A_no_leaves_it_open_and_it_is_not_offered_again(string no)
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);

        await TypesAsync(vm, no);

        _delivery.Given.ShouldBeEmpty();
        OutcomeOf(vm).ShouldBe("Kept open.");
        LastSaid(vm).Text.ShouldBe("Fine, it stays open.");
        await TypesAsync(vm, "what else?");
        _brain.Asked[^1].ShouldContain("the user said no to card 1 (In Harbor, Docs pass): nothing was closed");
        await PassesAsync(11);
        await TalksAsync(vm);
        SendCards(vm).Count.ShouldBe(1);
    }

    [WpfFact]
    public async Task Other_words_go_to_the_brain_with_what_was_offered_and_close_nothing()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);

        await TypesAsync(vm, "Yes, send it to the others.");

        _delivery.Given.ShouldBeEmpty();
        _brain.Asked[^1].ShouldContain("[You had offered on card 1: closing Docs pass in Harbor, as all it worked on is merged. What the user says now is no plain yes: nothing was closed.");
        SendCards(vm)[^1].IsOpen.ShouldBeTrue("it can be clicked");
    }

    /// <summary>What the user goes on to have sent is instead of an offer only where it is for that chat.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_the_user_has_sent_instead_takes_the_offer_s_place_only_for_the_same_chat(bool same)
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        _brain.Answer = _ => Places(vm, [same ? ToDocs() : ToLamp()]);

        await TypesAsync(vm, "Have it try once more.");

        SendCards(vm)[0].IsOpen.ShouldBe(!same);
    }

    [WpfTheory]
    [InlineData("works")]
    [InlineData("has worked")]
    [InlineData("gone")]
    [InlineData("in the making")]
    [InlineData("waits on a job")]
    [InlineData("was used")]
    public async Task One_that_went_on_by_the_time_of_the_yes_is_not_closed(string by)
    {
        var (vm, _, ledger) = await OfferingVmAsync();
        await TalksAsync(vm);
        switch (by)
        {
            case "works": _yard.Now("docs", SessionState.Working); break;
            case "gone": _yard.Gone("docs"); break;
            case "in the making": NextTurnIsInTheMaking(); break;
            case "waits on a job": _yard.Now("docs", SessionState.Idle, onJobs: true); break;
            case "was used": _yard.Now("docs", SessionState.Idle, used: _time.GetUtcNow()); break;
            default: await EndsWithAsync(ledger, "docs", "one more page is written"); break;
        }

        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty();
        LastSaid(vm).Text.ShouldBe("In Harbor, Docs pass was not closed. " + (by switch
        {
            "works" or "waits on a job" => "It is at work again.",
            "gone" => "It is not open any more.",
            _ => "It has worked on since I offered it.",
        }));
    }

    [WpfFact]
    public async Task One_that_could_not_be_closed_is_said_so()
    {
        var (vm, _, _) = await OfferingVmAsync();
        _delivery.Failures["docs"] = "The chat host is gone.";
        await TalksAsync(vm);

        await TypesAsync(vm, "yes");

        LastSaid(vm).Text.ShouldBe("In Harbor, Docs pass was not closed. The chat host is gone.");
    }

    [WpfFact]
    public async Task The_oldest_goes_first_and_the_next_not_within_ten_minutes()
    {
        var (vm, _, ledger) = await OfferingVmAsync();
        await PassesAsync(1);
        await EndsWithAsync(ledger, "crane", "the cranes are logged");
        _doneWork!.Done.Add("crane");
        await TalksAsync(vm);
        SendCards(vm).ShouldHaveSingleItem().Orders.ShouldHaveSingleItem().ShouldBeOfType<CloseChatOrder>().Chat.Id.ShouldBe("docs");
        await TypesAsync(vm, "no");

        await PassesAsync(5);
        await TalksAsync(vm);
        SendCards(vm).Count.ShouldBe(1);

        await PassesAsync(5);
        await TalksAsync(vm);
        SendCards(vm).Count.ShouldBe(2);
        SendCards(vm)[^1].Orders.ShouldHaveSingleItem().ShouldBeOfType<CloseChatOrder>().Chat.Id.ShouldBe("crane");
    }

    [WpfFact]
    public async Task What_a_chat_asks_goes_first()
    {
        var (vm, asks, _) = await OfferingVmAsync();
        await TypesAsync(vm, "how far is it");
        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(1);

        Said().ShouldContain("Lamp timer");
        SendCards(vm).ShouldBeEmpty("a yes or a no could be for either");
    }

    /// <summary>The ledger has the turn before; what came of the next one is still to be made out, and may take a minute.</summary>
    private void NextTurnIsInTheMaking()
    {
        _ledgerTeller.Gate = new TaskCompletionSource();
        Changes("docs", SessionState.Working, SessionState.Idle);
    }

    [WpfFact]
    public async Task What_a_chat_asks_while_an_offer_stands_does_not_wait_for_it()
    {
        var (vm, asks, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        var card = SendCards(vm).ShouldHaveSingleItem();
        card.AwaitsYes.ShouldBeTrue();

        _ = asks.HoldAsync(PermittingIn("lamp", "p1") with { RunsHere = true }, CancellationToken.None);
        await PassesAsync(0.5);

        Said().ShouldContain("Lamp timer");
        (card.IsOpen, card.AwaitsYes).ShouldBe((true, false));
        await TypesAsync(vm, "yes");
        _delivery.Given.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task It_is_not_offered_while_something_waits_to_be_sent()
    {
        var (vm, _, _) = await OfferingVmAsync();
        _brain.Answer = _ => Places(vm, [ToLamp()]);
        await TypesAsync(vm, "Have the lamp try again.");
        await PassesAsync(3);
        _brain.Answer = _ => Says("An answer.");

        await TalksAsync(vm);
        await PassesAsync(1);

        SendCards(vm).ShouldHaveSingleItem().IsOffer.ShouldBeFalse();
    }

    /// <summary>What was found after an answer is offered with it, or not at all: later it would come out of the blue.</summary>
    [WpfTheory]
    [InlineData("nothing")]
    [InlineData("muted for a moment")]
    [InlineData("turned off for a moment")]
    [InlineData("more than a minute later")]
    public async Task What_was_found_does_not_wait_for_a_better_time(string why)
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TypesAsync(vm, "how far is it");
        switch (why)
        {
            case "muted for a moment": (vm.IsMuted, vm.IsMuted) = (true, false); break;
            case "turned off for a moment": (vm.OffersToClose, vm.OffersToClose) = (false, true); break;
            case "more than a minute later":
                var gate = _speech.Gate = new TaskCompletionSource();
                Type(vm, "chat three"); // its name is said, and that takes long
                await SettleAsync();
                _time.Advance(RavenPanelViewModel.OfferHolds + TimeSpan.FromSeconds(1));
                await SettleAsync();
                _speech.Gate = null;
                gate.SetResult();
                break;
        }

        await PassesAsync(1);

        SendCards(vm).Count.ShouldBe(why == "nothing" ? 1 : 0);
    }

    [WpfFact]
    public async Task Once_nobody_answered_the_offer_the_app_understands_its_own_words_again()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        await PassesAsync(3);
        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeFalse();

        await TypesAsync(vm, "chat three");

        _brain.Asked.Count.ShouldBe(1, "it is no answer to anything");
        Said().ShouldEndWith("Quay.");
    }

    [WpfFact]
    public async Task A_yes_said_in_time_closes_it_though_its_transcript_comes_late()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        _time.Advance(TimeSpan.FromSeconds(10)); // up to twelve have gone by since the offer
        var transcript = new TaskCompletionSource<LittleGod.Speech.Whisper.WhisperTranscript>();
        Transcribes(transcript.Task);
        vm.PressMic(TalkInput.MicButton);
        await WithinAsync(vm.PendingStart);
        Speak();
        _time.Advance(Hold);
        var release = vm.ReleaseMicAsync(TalkInput.MicButton);
        await SettleAsync();
        _time.Advance(TimeSpan.FromSeconds(20));
        await SettleAsync();
        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeFalse();

        transcript.SetResult(Transcript("Yes.", TimeSpan.FromSeconds(1)));
        await WithinAsync(release);
        await WithinAsync(vm.PendingTranscriptions);
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        _delivery.Given.ShouldHaveSingleItem().ShouldBeOfType<CloseChatOrder>();
    }

    [WpfFact]
    public async Task What_GitHub_took_long_to_tell_is_not_offered_any_more()
    {
        var (vm, _, _) = await OfferingVmAsync();
        var gate = _doneWork!.Gate = new TaskCompletionSource();
        await TypesAsync(vm, "how far is it");
        _time.Advance(RavenPanelViewModel.OfferHolds + TimeSpan.FromSeconds(1));
        gate.SetResult();

        await PassesAsync(1);

        SendCards(vm).ShouldBeEmpty();
    }

    [WpfFact]
    public async Task One_GitHub_takes_too_long_for_does_not_keep_the_others_from_their_turn()
    {
        var (vm, _, ledger) = await OfferingVmAsync();
        await PassesAsync(1);
        await EndsWithAsync(ledger, "crane", "the cranes are logged");
        _doneWork!.Done.Add("crane");
        var gate = _doneWork.Gate = new TaskCompletionSource();
        await TypesAsync(vm, "how far is it");
        _time.Advance(RavenPanelViewModel.OfferHolds + TimeSpan.FromSeconds(1));
        gate.SetResult();
        await PassesAsync(1);
        _doneWork.Asked.ShouldBe(["docs"]);

        await TalksAsync(vm);

        SendCards(vm).ShouldHaveSingleItem().Orders.ShouldHaveSingleItem().ShouldBeOfType<CloseChatOrder>().Chat.Id.ShouldBe("crane");
    }

    [WpfFact]
    public async Task One_the_voice_could_not_say_is_not_tried_again_and_again()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TypesAsync(vm, "how far is it");
        _speech.Fails = new InvalidOperationException("the voice broke");

        await PassesAsync(3);

        SendCards(vm).ShouldBeEmpty();
        _doneWork!.Asked.ShouldBe(["docs"]);
        await TypesAsync(vm, "chat three");
        _brain.Asked.Count.ShouldBe(1, "nobody heard a question");
    }

    [WpfFact]
    public async Task An_offer_that_lies_there_is_not_among_what_is_to_be_sent()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        await PassesAsync(3);
        _brain.Answer = _ => Places(vm, [ToLamp()]);
        await TypesAsync(vm, "Have the lamp try again.");

        await TypesAsync(vm, "send both");

        _delivery.Given.ShouldHaveSingleItem().ShouldBeOfType<MessageOrder>();
        SendCards(vm)[0].IsOpen.ShouldBeTrue();
    }

    [WpfFact]
    public async Task The_brain_that_names_no_card_means_the_one_that_is_to_be_sent()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        await PassesAsync(3);
        _brain.Answer = _ => Places(vm, [ToLamp()]);
        await TypesAsync(vm, "Have the lamp try again.");
        List<Task<string>> dropped = [];
        _brain.Answer = _ => Drops();

        await TypesAsync(vm, "Leave that.");

        (await Task.WhenAll(dropped)).ShouldBe(["Card 2 is gone, and nothing of it was sent.", "Card 1 is gone, and the chat stays open."]);

        IEnumerable<Conductor.BrainEvent> Drops()
        {
            foreach (var id in new[] { "t1", "t2" })
            {
                yield return new Conductor.BrainToolCall(id, "send_card", "{}");
                dropped.Add(vm.SendCardAsync(YardMcp.RavenChat, null, drop: true));
                yield return new Conductor.BrainToolResult(id, false);
            }

            yield return new Conductor.BrainText("Both are gone.");
        }
    }

    [WpfFact]
    public async Task The_look_ends_with_the_app()
    {
        var (vm, _, _) = await OfferingVmAsync();
        _doneWork!.Gate = new TaskCompletionSource();
        Type(vm, "how far is it");
        await Patience.Shared.UntilAsync(() => _doneWork.Asked.Count == 1);

        vm.Dispose();

        await WithinAsync(vm.PendingOfferLooks);
        SendCards(vm).ShouldBeEmpty();
    }

    [WpfFact]
    public async Task One_the_user_talked_over_before_a_sound_of_it_came_was_none()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TypesAsync(vm, "how far is it");
        _speech.Gate = new TaskCompletionSource();
        for (var i = 0; i < 30 && SendCards(vm).Count == 0; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await SettleAsync();
        }

        await Patience.Shared.UntilAsync(() => _speech.Spoken.Count == 2);

        var gate = _speech.Gate;
        _speech.Gate = null;
        Type(vm, "and the lamp?");
        gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        await PassesAsync(0.25);

        SendCards(vm).ShouldHaveSingleItem("the one nobody heard is gone").AwaitsYes.ShouldBeTrue();
        Said().ShouldEndWith(OffersTheDocs);
        vm.Log.ShouldNotContain(e => e.Text.Contains("not read out to its end"));
    }

    [WpfFact]
    public async Task One_whose_chat_was_closed_elsewhere_does_not_wait_any_more()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        await PassesAsync(2);
        var card = SendCards(vm).ShouldHaveSingleItem();
        (card.IsOpen, card.AwaitsYes).ShouldBe((true, false));
        vm.Log.ShouldContain(e => e.Text.EndsWith("nothing was closed. The card stays open for a click."));

        _yard.Gone("docs");
        await TalksAsync(vm);

        (card.IsOpen, card.Outcome).ShouldBe((false, "It is not open any more."));
    }

    [WpfFact]
    public async Task The_brain_that_drops_the_offer_leaves_the_chat_open()
    {
        var (vm, _, _) = await OfferingVmAsync();
        await TalksAsync(vm);
        Task<string>? dropped = null;
        _brain.Answer = _ => Drops();
        await TypesAsync(vm, "I would rather have it around for a while.");

        (await dropped!).ShouldBe("Card 1 is gone, and the chat stays open.");
        OutcomeOf(vm).ShouldBe("Kept open.");

        IEnumerable<Conductor.BrainEvent> Drops()
        {
            yield return new Conductor.BrainToolCall("t1", "send_card", "{}");
            dropped = vm.SendCardAsync(YardMcp.RavenChat, 1, drop: true);
            yield return new Conductor.BrainToolResult("t1", false);
            yield return new Conductor.BrainText("It stays.");
        }
    }
}
