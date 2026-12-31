using System.Text.Json;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>Raven reads back what it is about to send, and the app sends that on the user's yes (#535).</summary>
public sealed partial class RavenPanelViewModelTests
{
    private readonly FakeDelivery _delivery = new();

    /// <summary>What the tools were answered.</summary>
    private readonly List<Task<string>> _placed = [];

    private const string AskedOfTheDocs = "In Harbor, Docs pass: \"Publish the pages.\" Shall I send it?";

    /// <summary>Takes what the panel hands it to send, and sends nothing.</summary>
    private sealed class FakeDelivery : IOrderDelivery
    {
        public List<RavenOrder> Given { get; } = [];

        /// <summary>The chats that do not get theirs, by id, and why.</summary>
        public Dictionary<string, string> Failures { get; } = [];

        public TaskCompletionSource? Gate { get; set; }

        public async Task<Delivery> DeliverAsync(RavenOrder order, CancellationToken ct)
        {
            Given.Add(order);
            if (Gate is { } gate)
            {
                await gate.Task;
            }

            return order switch
            {
                MessageOrder o when Failures.TryGetValue(o.Chat.Id, out var why) => throw new YardActionException(why),
                MessageOrder o => new Delivery(o, o.Chat, SendTo: o.Chat.RunsHere ? null : o.Chat.SendName),
                NewChatOrder o => new Delivery(o, new YardChat("new", "New", o.Workspace.Id, o.Workspace.Name, SessionState.Idle, false, default, "", null, null, 0, null, null,
                    Voice: true, RunsHere: true)),
                CloseChatOrder o when Failures.TryGetValue(o.Chat.Id, out var why) => throw new YardActionException(why),
                CloseChatOrder o => new Delivery(o, o.Chat),
                _ => throw new InvalidOperationException("The panel does this itself."),
            };
        }
    }

    /// <summary>As <see cref="MissionsVmAsync"/>, with every chat running in CodeSwitchX.</summary>
    private async Task<(RavenPanelViewModel Vm, ChatLedger Ledger)> OrdersVmAsync(bool muted = false)
    {
        var (vm, _, ledger) = await MissionsVmAsync(muted);
        foreach (var id in new[] { "lamp", "docs", "crane" })
        {
            _yard.RunsHere(id);
        }

        return (vm, ledger);
    }

    private MessageOrder ToDocs(string message = "Publish the pages.", params string[] then) => new(_yard.Find("docs")!, message, then);

    private MessageOrder ToLamp(string message = "Try again.") => new(_yard.Find("lamp")!, message, []);

    /// <summary>The brain places the orders, a call for each group, and then goes on talking.</summary>
    private IEnumerable<BrainEvent> Places(RavenPanelViewModel vm, params RavenOrder[][] calls)
    {
        yield return new BrainText("One moment.");
        foreach (var (orders, i) in calls.Select((c, i) => (c, i)))
        {
            yield return new BrainToolCall($"t{i}", "tell_chat", "{}");
            _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, orders));
            yield return new BrainToolResult($"t{i}", false);
        }

        yield return new BrainText("Shall I do more? Say yes.");
    }

    private static List<OrderCard> SendCards(RavenPanelViewModel vm) => [.. vm.Log.Where(e => e.Kind == RavenLogKind.Send).Select(e => e.Order!)];

    /// <summary>The user asks for it, the brain puts it on a card, and that was read to them, or shown.</summary>
    private async Task<OrderCard> AskedToSendAsync(RavenPanelViewModel vm, params RavenOrder[][] calls)
    {
        _brain.Answer = _ => Places(vm, calls);
        Type(vm, "go with that");
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        return SendCards(vm)[^1];
    }

    private async Task TypesAsync(RavenPanelViewModel vm, string words)
    {
        Type(vm, words);
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
    }

    [WpfFact]
    public async Task What_is_to_be_sent_is_read_back_and_a_yes_sends_it_word_for_word()
    {
        var (vm, _) = await OrdersVmAsync();

        var card = await AskedToSendAsync(vm, [ToDocs()], [ToLamp()]);

        SendCards(vm).Count.ShouldBe(1, "the orders of one turn are one card, however often the tool was called");
        card.AwaitsYes.ShouldBeTrue();
        _delivery.Given.ShouldBeEmpty();
        Said().ShouldBe("One moment. Two things to send. In Harbor, Docs pass: \"Publish the pages.\" And in Lighthouse, Lamp timer: \"Try again.\" Shall I send both?");
        Lines(vm).ShouldNotContain(l => l.Text.Contains("Say yes"), "what the brain says after it is not shown");
        _placed.Select(p => p.Result).ShouldAllBe(r => r == RavenPanelViewModel.OnACardReply);

        await TypesAsync(vm, "Yes, send it.");

        _delivery.Given.ShouldBe([ToDocs(), ToLamp()], ignoreOrder: true);
        (card.IsOpen, card.AwaitsYes, card.Outcome).ShouldBe((false, false, "Both are sent."));
        LastSaid(vm).Text.ShouldBe("Done. Both are sent.");
        _brain.Asked.Count.ShouldBe(1, "the yes is the app's to find");
        Following(vm).Count.ShouldBe(2);
    }

    [WpfFact]
    public async Task What_is_to_be_sent_is_said_to_be_for_the_work_and_not_for_a_title()
    {
        var (vm, ledger) = await OrdersVmAsync();
        await EndsAskedAsync(ledger, "docs", "rewrite the pages", "1. the pages are rewritten | asks: whether to publish them | about: the pages about the upload");
        ledger.Of("docs")!.Subject.ShouldBe("the pages about the upload");
        await TellsAllAsync(vm);
        _speech.Spoken.Clear();

        await AskedToSendAsync(vm, [ToDocs()]);

        Said().ShouldContain("In Harbor, the pages about the upload: \"Publish the pages.\"");
    }

    [WpfFact]
    public async Task What_was_sent_is_followed_with_what_the_user_said_for_it()
    {
        var (vm, ledger) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        await TypesAsync(vm, "yes");
        _brain.Answer = _ => Says("The pages are online.");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        var report = Reports(_brain).ShouldHaveSingleItem();
        UserSaid(report).ShouldContain("\"go with that\"");
        report.ShouldContain("You gave the chat \"Docs pass\" in Harbor this task: \"Publish the pages.\".");
    }

    [WpfFact]
    public async Task A_turn_that_is_over_before_the_sending_is_back_is_told_all_the_same()
    {
        var (vm, ledger) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        _delivery.Gate = new TaskCompletionSource();
        await TypesAsync(vm, "yes");
        _brain.Answer = _ => Says("The pages are online.");
        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");

        _delivery.Gate.SetResult();
        await SettleAsync();
        await TellsAllAsync(vm);

        Reports(_brain).ShouldHaveSingleItem();
    }

    [WpfTheory]
    [InlineData("No.")]
    [InlineData("No, don't send it.")]
    public async Task A_no_drops_it_and_goes_to_no_brain(string no)
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);

        await TypesAsync(vm, no);

        _delivery.Given.ShouldBeEmpty();
        (card.IsOpen, card.Outcome).ShouldBe((false, "Not sent."));
        LastSaid(vm).Text.ShouldBe("Not sent.");
        _brain.Asked.Count.ShouldBe(1);

        await TypesAsync(vm, "what else?");
        _brain.Asked[^1].ShouldContain("the user said no to card 1 (In Harbor, Docs pass): nothing was sent");
    }

    [WpfFact]
    public async Task Other_words_go_to_the_brain_and_a_new_proposal_takes_the_card_s_place()
    {
        var (vm, _) = await OrdersVmAsync();
        var first = await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => Places(vm, [ToLamp()]);

        await TypesAsync(vm, "No, the other one.");

        _delivery.Given.ShouldBeEmpty();
        _brain.Asked[^1].ShouldContain("[You had put on card 1: to Docs pass in Harbor: \"Publish the pages.\" The user was read it, and what they say now is no plain yes: nothing was sent.");
        _brain.Words[^1].ShouldBe("No, the other one.");
        (first.IsOpen, first.Outcome).ShouldBe((false, "Replaced by the next one."));

        await TypesAsync(vm, "yes");
        _delivery.Given.ShouldHaveSingleItem().ShouldBe(ToLamp());
    }

    [WpfFact]
    public async Task Other_words_that_change_nothing_leave_it_open_for_a_click_and_a_later_yes_sends_nothing()
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => Says("Lighthouse is quiet.");

        await TypesAsync(vm, "what does Lighthouse do?");
        await TypesAsync(vm, "yes");

        _delivery.Given.ShouldBeEmpty("that yes was said to something else");
        (card.IsOpen, card.AwaitsYes).ShouldBe((true, false));

        vm.SendOrdersCommand.Execute(card);
        await SettleVoiceAsync();
        _delivery.Given.ShouldHaveSingleItem();
        card.Outcome.ShouldBe("Sent.");
    }

    [WpfFact]
    public async Task Dont_is_a_no_by_click()
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);

        vm.DropOrdersCommand.Execute(card);

        (card.IsOpen, card.Outcome).ShouldBe((false, "Not sent."));
        vm.SendOrdersCommand.Execute(card);
        await SettleAsync();
        _delivery.Given.ShouldBeEmpty("a closed card takes no more clicks");
    }

    [WpfFact]
    public async Task After_thirty_seconds_a_yes_is_none_and_the_card_waits_for_a_click()
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);

        _time.Advance(TimeSpan.FromSeconds(31));
        await SettleAsync();

        Lines(vm).ShouldContain((RavenLogKind.Note, "No yes within 30 seconds: nothing was sent. The card stays open for a click."));
        await TypesAsync(vm, "yes");
        _delivery.Given.ShouldBeEmpty();
        card.IsOpen.ShouldBeTrue();
    }

    [WpfFact]
    public async Task One_that_did_not_get_it_is_said_and_the_other_is_followed()
    {
        var (vm, _) = await OrdersVmAsync();
        _delivery.Failures["lamp"] = "The chat was closed.";
        var card = await AskedToSendAsync(vm, [ToDocs(), ToLamp()]);

        await TypesAsync(vm, "yes");

        LastSaid(vm).Text.ShouldBe("In Lighthouse, Lamp timer did not get it. The chat was closed. The rest is sent.");
        card.Outcome.ShouldBe("In Lighthouse, Lamp timer did not get it. The chat was closed. The rest is sent.");
        Following(vm).ShouldHaveSingleItem().Text.ShouldContain("Docs pass");
        await TypesAsync(vm, "what now?");
        _brain.Asked[^1].ShouldContain("the user said yes to card 1 (In Harbor, Docs pass; In Lighthouse, Lamp timer): In Lighthouse, Lamp timer did not get it. The chat was closed. The rest is sent");
    }

    [WpfFact]
    public async Task A_new_chat_is_started_with_its_task_and_followed()
    {
        var (vm, _) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [new NewChatOrder(new YardWorkspace(Harbor, "Harbor", "General", @"C:\Harbor", [], []), null, null, null, "Add a dark mode.", [])]);

        await TypesAsync(vm, "yes");

        LastSaid(vm).Text.ShouldBe("Done. A new chat in Harbor is on it.");
        Following(vm).ShouldHaveSingleItem();
    }

    /// <summary>Into a VS Code tab only Claude Code can write: the brain is given the exact words, in a turn that is the user's.</summary>
    [WpfFact]
    public async Task What_a_VS_Code_tab_is_to_get_the_brain_sends_once_the_user_has_said_yes()
    {
        var (vm, _, _) = await MissionsVmAsync();
        _yard.RunsHere("lamp");
        await AskedToSendAsync(vm, [ToDocs("Publish the pages.\nAll of them."), ToLamp()]);
        _brain.Answer = _ => Gives("docs", "Publish the pages.\nAll of them.", "Both have it.");

        await TypesAsync(vm, "yes");

        _brain.Asked.Count.ShouldBe(2);
        _brain.Reported.ShouldBeEmpty();
        _brain.Asked[^1].ShouldContain("[The user has said yes to what the app read to them. Still to be sent, by you, now: to \"docs-1a\" with SendMessage, letter for letter and with nothing added: "
            + "<<Publish the pages.\nAll of them.>>. Sent by the app: In Lighthouse, Lamp timer. Then say in one short sentence that it is sent.]\nyes");
        LastSaid(vm).Text.ShouldBe("Both have it.");
        Following(vm).Count.ShouldBe(2);
    }

    [WpfFact]
    public async Task Muted_it_is_only_shown_and_a_typed_yes_sends_it()
    {
        var (vm, _) = await OrdersVmAsync(muted: true);
        await AskedToSendAsync(vm, [ToDocs()]);

        await TypesAsync(vm, "yes");

        _speech.Spoken.ShouldBeEmpty();
        _delivery.Given.ShouldHaveSingleItem();
    }

    [WpfFact]
    public async Task Words_said_into_the_read_back_send_nothing()
    {
        var (vm, _) = await OrdersVmAsync();
        _speech.Gate = new TaskCompletionSource();
        _brain.Answer = _ => Places(vm, [ToDocs()]);
        Type(vm, "go with that");
        await WithinAsync(vm.PendingAnswers);
        _brain.Answer = _ => Says("Fine.");

        Type(vm, "yes");
        _speech.Gate.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldHaveSingleItem().IsOpen.ShouldBeTrue();
    }

    [WpfFact]
    public async Task Of_a_long_message_the_teller_says_what_it_comes_to()
    {
        var (vm, _) = await OrdersVmAsync();
        _teller.Answer = _ => [new BrainText("it is to rewrite the page about downloads.")];

        var card = await AskedToSendAsync(vm, [ToDocs(string.Join(' ', Enumerable.Repeat("word", 41)))]);

        Said().ShouldBe("One moment. In Harbor, Docs pass, in short: it is to rewrite the page about downloads. The card has all of it. Shall I send it?");
        card.Lines.ShouldHaveSingleItem().Text.Split(' ').Length.ShouldBe(41);
    }

    [WpfFact]
    public async Task Open_cards_stand_in_front_of_the_next_question_and_one_can_be_read_again()
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        _time.Advance(TimeSpan.FromSeconds(31));
        await SettleAsync();
        IEnumerable<BrainEvent> ReadsAgain()
        {
            _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, 1, drop: false));
            yield return new BrainText("Here it is.");
        }

        _brain.Answer = _ => ReadsAgain();

        await TypesAsync(vm, "what did you want to send?");

        _brain.Asked[^1].ShouldContain("[Cards not sent yet, each waiting for the user's yes: card 1, to Docs pass in Harbor: \"Publish the pages.\"]\n");
        Said().ShouldEndWith(AskedOfTheDocs);
        card.AwaitsYes.ShouldBeTrue();
        await TypesAsync(vm, "yes");
        _delivery.Given.ShouldHaveSingleItem();
    }

    [WpfFact]
    public async Task A_card_is_dropped_on_the_user_s_word()
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        IEnumerable<BrainEvent> Drops()
        {
            _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, null, drop: true));
            yield return new BrainText("Dropped.");
        }

        _brain.Answer = _ => Drops();
        await TypesAsync(vm, "forget that message, it is done already");

        (await _placed[^1]).ShouldBe("Card 1 is gone, and nothing of it was sent.");
        card.Outcome.ShouldBe("Not sent.");
    }

    [WpfTheory]
    [InlineData(7, "There is no open card 7. Open now: 1.")]
    [InlineData(null, "There is no open card.")]
    public async Task A_card_that_is_not_there_is_an_error(int? number, string says)
    {
        var (vm, _) = await OrdersVmAsync();
        if (number is not null)
        {
            await AskedToSendAsync(vm, [ToDocs()]);
        }

        Task<string>? asked = null;
        IEnumerable<BrainEvent> Reads()
        {
            asked = vm.SendCardAsync(YardMcp.RavenChat, number, drop: false);
            yield break;
        }

        _brain.Answer = _ => Reads();
        await TypesAsync(vm, "read it to me");

        (await Should.ThrowAsync<YardActionException>(asked!)).Message.ShouldBe(says);
    }

    [WpfFact]
    public async Task Nothing_is_placed_but_in_a_turn_of_Raven_s()
    {
        var (vm, _) = await OrdersVmAsync();

        (await Should.ThrowAsync<YardActionException>(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]))).Message.ShouldBe("The user has gone on meanwhile. Nothing was put on a card.");
        (await Should.ThrowAsync<YardActionException>(vm.PlaceOrdersAsync(null, [ToDocs()]))).Message.ShouldBe("Only Raven has something sent. Nothing was put on a card.");
        SendCards(vm).ShouldBeEmpty();
    }

    [WpfFact]
    public async Task A_look_up_is_sent_at_once()
    {
        var (vm, _) = await OrdersVmAsync();
        var lookUp = ToDocs("Run gh issue view 12 here.") with { IsLookUp = true };
        _brain.Answer = _ => Places(vm, [lookUp]).SkipLast(1).Append(new BrainText("I am looking."));

        await TypesAsync(vm, "what is issue 12 about?");

        SendCards(vm).ShouldBeEmpty();
        _delivery.Given.ShouldHaveSingleItem();
        (await _placed.Single()).ShouldBe("Done. In Harbor, Docs pass: it is sent. What comes of it is told once its turn has ended: say in one short sentence that it is under way.");
        LastSaid(vm).Text.ShouldBe("I am looking.");
        Following(vm).ShouldHaveSingleItem();
    }

    /// <summary>One yes at a time: an allow is asked for first, and what is to be sent once that is through.</summary>
    [WpfFact]
    public async Task With_an_allow_standing_the_card_is_read_after_its_yes()
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        _yard.RunsHere("docs");
        var prompt = Permitting();
        var held = asks.HoldAsync(prompt with { Step = prompt.Step with { SessionId = "lamp" } }, CancellationToken.None);
        await SettleAsync();
        IEnumerable<BrainEvent> Both()
        {
            yield return new BrainToolCall("t1", "tell_chat", "{}");
            _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]));
            asks.Propose("p1", true);
            yield return new BrainToolResult("t1", false);
        }

        _brain.Answer = _ => Both();
        await TypesAsync(vm, "allow that, and have the pages published");

        Said().ShouldNotContain("Publish the pages");
        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeFalse();

        await TypesAsync(vm, "yes");
        (await held).ShouldNotBeNull().Permit!.Allow.ShouldBeTrue();
        await SettleVoiceAsync();
        Said().ShouldEndWith(AskedOfTheDocs);
        _delivery.Given.ShouldBeEmpty();

        await TypesAsync(vm, "yes");
        _delivery.Given.ShouldHaveSingleItem();
    }

    [WpfFact]
    public async Task An_answer_in_the_user_s_own_words_reaches_the_question()
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        _yard.RunsHere("docs");
        var ask = new ChatAsk("q1", new HookEvent { SessionId = "docs", EventName = "PreToolUse", At = _time.GetUtcNow(), ToolName = "AskUserQuestion" },
            [new ChatQuestion("Which database?", null, [new ChatQuestionOption("SQLite", null)], false)]);
        var held = asks.HoldAsync(ask, CancellationToken.None);
        var answer = new AnswerOrder(_yard.Find("docs")!, "q1", "Which database?", ["Postgres"]);

        await AskedToSendAsync(vm, [answer]);
        await TypesAsync(vm, "yes");

        (await held).ShouldNotBeNull().Answers.ShouldBe(["Postgres"]);
        LastSaid(vm).Text.ShouldBe("Done. In Harbor, Docs pass: the answer is given.");

        _brain.Answer = _ => Places(vm, [answer]);
        await TypesAsync(vm, "once more");
        await TypesAsync(vm, "yes");
        LastSaid(vm).Text.ShouldBe("In Harbor, Docs pass did not get it. It no longer waits for that.");
    }

    /// <summary>The short form: what the user ordered goes out as the tool is called, and Raven says so.</summary>
    [WpfFact]
    public async Task With_asking_off_what_the_user_ordered_goes_at_once()
    {
        var (vm, _) = await OrdersVmAsync();
        vm.AskBeforeSending = false;
        _brain.Answer = _ => Places(vm, [ToDocs(), ToLamp()]).SkipLast(1).Append(new BrainText("Both have it."));

        await TypesAsync(vm, "have the pages published, and the lamp tried again");

        SendCards(vm).ShouldBeEmpty();
        _delivery.Given.Count.ShouldBe(2);
        (await _placed.Single()).ShouldStartWith("Done. ");
        LastSaid(vm).Text.ShouldBe("Both have it.");
        Following(vm).Count.ShouldBe(2);
    }

    /// <summary>What changes something on GitHub is asked for all the same, by the order's own mark or by how it begins; and so is a step of that kind.</summary>
    [WpfTheory]
    [InlineData("Merge PR 12.", true, null)]
    [InlineData("Run gh issue close 12.", false, null)]
    [InlineData("Fix it.", false, "Run gh issue close 12.")]
    public async Task With_asking_off_what_needs_a_yes_is_still_asked_for(string message, bool needsYes, string? then)
    {
        var (vm, _) = await OrdersVmAsync();
        vm.AskBeforeSending = false;

        var card = await AskedToSendAsync(vm, [ToDocs(message, then is null ? [] : [then]) with { NeedsYes = needsYes }, ToLamp()]);

        card.Orders.ShouldHaveSingleItem().ShouldBeOfType<MessageOrder>().Message.ShouldBe(message);
        card.AwaitsYes.ShouldBeTrue();
        _delivery.Given.ShouldHaveSingleItem().ShouldBeOfType<MessageOrder>().Chat.Id.ShouldBe("lamp");
        (await _placed.Single()).ShouldContain(" The rest is on a card, and not sent: ");
    }

    /// <summary>A report started the turn, and no word of the user's.</summary>
    [WpfFact]
    public async Task With_asking_off_a_step_Raven_takes_from_a_report_is_still_asked_for()
    {
        var (vm, ledger) = await OrdersVmAsync();
        vm.AskBeforeSending = false;
        _brain.Answer = text => Places(vm, [text.Contains("[Report from CodeSwitchX") ? ToLamp() : ToDocs()]).SkipLast(1);
        await TypesAsync(vm, "have the pages published, and then try the lamp again");
        _delivery.Given.Count.ShouldBe(1);

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeTrue();
        _delivery.Given.Count.ShouldBe(1);
    }

    /// <summary>A lock is taken away: the app asks for the yes itself, and nothing changes before.</summary>
    [WpfFact]
    public async Task Asking_is_turned_off_by_voice_only_after_a_yes()
    {
        var (vm, _) = await OrdersVmAsync();
        var off = 0;
        vm.StopsAsking += () => off++;
        string? told = null;
        IEnumerable<BrainEvent> Asks()
        {
            told = vm.AskToStopAsking();
            yield return new BrainText("Done.");
        }

        _brain.Answer = _ => Asks();
        await TypesAsync(vm, "stop asking me before you send something");

        told.ShouldStartWith("Not changed yet. On a card");
        off.ShouldBe(0);
        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeTrue();
        Said().ShouldBe("From now on I send at once and tell you so, without asking first. Shall I?");

        await TypesAsync(vm, "yes");
        off.ShouldBe(1);
        LastSaid(vm).Text.ShouldBe("Done. I send at once from now on.");
    }

    [WpfFact]
    public async Task A_card_the_log_has_let_go_is_there_again_as_it_is_read_again()
    {
        var (vm, _) = await OrdersVmAsync();
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        vm.Log.Remove(vm.Log.Single(e => e.Order == card));
        IEnumerable<BrainEvent> ReadsAgain()
        {
            _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, null, drop: false));
            yield break;
        }

        _brain.Answer = _ => ReadsAgain();
        await TypesAsync(vm, "what did you want to send?");

        SendCards(vm).ShouldBe([card]);
    }

    [WpfFact]
    public void What_a_tool_was_given_reads_as_words() =>
        RavenPanelViewModel.ActionDetail("""{"orders":[{"chat":"a1","message":"Publish it","then":["Run the tests"]},{"project":"Harbor","message":"Fix it"}]}""")
            .ShouldBe("a1, Publish it, Run the tests, Harbor, Fix it");

    /// <summary>The brain has the docs told, and wants the asking off, in one turn.</summary>
    private IEnumerable<BrainEvent> PlacesAndStopsAsking(RavenPanelViewModel vm, bool settingFirst)
    {
        if (settingFirst)
        {
            vm.AskToStopAsking();
        }

        _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]));
        if (!settingFirst)
        {
            vm.AskToStopAsking();
        }

        yield break;
    }

    /// <summary>It takes a lock away: unheard, one yes to a message did (review of #535).</summary>
    [WpfTheory]
    [InlineData(false, "Two things. In Harbor, Docs pass: \"Publish the pages.\" And from now on I send at once and tell you so, without asking first. Shall I do both?")]
    [InlineData(true, "Two things. From now on I send at once and tell you so, without asking first. And in Harbor, Docs pass: \"Publish the pages.\" Shall I do both?")]
    public async Task That_nothing_is_asked_any_more_is_read_out_beside_a_message_too(bool settingFirst, string read)
    {
        var (vm, _) = await OrdersVmAsync();
        var off = 0;
        vm.StopsAsking += () => off++;
        _brain.Answer = _ => PlacesAndStopsAsking(vm, settingFirst);

        await TypesAsync(vm, "have the pages published, and from now on send at once");

        Said().ShouldBe(read);

        await TypesAsync(vm, "yes");

        (_delivery.Given.Count, off).ShouldBe((1, 1));
        LastSaid(vm).Text.ShouldBe("Done. Both are done.");
    }

    /// <summary>The one before it may still have a call on its way as the user goes on (review of #535).</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_a_turn_that_was_cut_off_still_orders_is_not_taken_for_the_next_one_s(bool asks)
    {
        var (vm, _) = await OrdersVmAsync();
        vm.AskBeforeSending = asks;
        _brain.Gate = new TaskCompletionSource();
        Type(vm, "have the docs published");
        await SettleAsync();
        _brain.Gate = null;
        _brain.BeforeSent = new TaskCompletionSource(); // the brain has the next words once it has stopped the turn before
        _brain.Answer = _ => Says("Fine, not the docs.");
        Type(vm, "no wait, not the docs");
        await SettleAsync();

        await Should.ThrowAsync<YardActionException>(() => vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]));

        _brain.BeforeSent.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();
        _delivery.Given.ShouldBeEmpty();
        SendCards(vm).ShouldBeEmpty();
    }

    /// <summary>One yes at a time: it was for the command, and nothing said so (review of #535).</summary>
    [WpfFact]
    public async Task A_card_that_is_to_be_read_again_waits_for_an_allow_too()
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        _yard.RunsHere("docs");
        var card = await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => Says("Hm.");
        await TypesAsync(vm, "what is up?");
        var prompt = Permitting();
        var held = asks.HoldAsync(prompt with { Step = prompt.Step with { SessionId = "lamp" } }, CancellationToken.None);
        await SettleAsync();
        IEnumerable<BrainEvent> Both()
        {
            asks.Propose("p1", true);
            _placed.Add(vm.SendCardAsync(YardMcp.RavenChat, 1, drop: false));
            yield break;
        }

        _brain.Answer = _ => Both();
        await TypesAsync(vm, "allow that, and send that card now");
        card.AwaitsYes.ShouldBeFalse();

        await TypesAsync(vm, "yes");
        await SettleVoiceAsync();

        (held.IsCompleted, _delivery.Given.Count, card.AwaitsYes).ShouldBe((true, 0, true));

        await TypesAsync(vm, "yes");
        _delivery.Given.ShouldBe([ToDocs()]);
    }

    /// <summary>What was to be read behind an allow is not read behind another one, later (review of #535).</summary>
    [WpfFact]
    public async Task A_card_behind_an_allow_that_got_no_yes_is_not_read_behind_the_next_one()
    {
        var (vm, _, asks, _) = await BriefedVmAsync(news: true);
        _yard.RunsHere("docs");
        var prompt = Permitting();
        _ = asks.HoldAsync(prompt with { Step = prompt.Step with { SessionId = "lamp" } }, CancellationToken.None);
        await SettleAsync();
        IEnumerable<BrainEvent> Allows(bool andPlaces)
        {
            if (andPlaces)
            {
                _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]));
            }

            asks.Propose("p1", true);
            yield break;
        }

        _brain.Answer = _ => Allows(andPlaces: true);
        await TypesAsync(vm, "allow that, and have the pages published");
        _brain.Answer = _ => Says("It builds.");
        await TypesAsync(vm, "what does it do?");
        _brain.Answer = _ => Allows(andPlaces: false);
        await TypesAsync(vm, "then allow it");

        await TypesAsync(vm, "yes");

        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeFalse();
    }

    /// <summary>They are for a permission prompt that came as the card stood (review of #535).</summary>
    [WpfTheory]
    [InlineData("allow it")]
    [InlineData("run it")]
    [InlineData("approved")]
    public async Task Words_for_a_permission_prompt_send_nothing(string words)
    {
        var (vm, _) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => Says("Hm.");

        await TypesAsync(vm, words);

        _delivery.Given.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task Two_messages_to_one_chat_that_the_brain_sends_both_went_out()
    {
        var (vm, _, _) = await MissionsVmAsync();
        await AskedToSendAsync(vm, [ToDocs("Publish the pages.")], [ToDocs("Mend the header.")]);
        _brain.Answer = _ =>
        [
            new BrainToolCall("s1", "SendMessage", JsonSerializer.Serialize(new { to = "docs-1a", message = "Mend the header." })), new BrainToolResult("s1", false),
            new BrainToolCall("s2", "SendMessage", JsonSerializer.Serialize(new { to = "docs-1a", message = "Publish the pages!" })), new BrainToolResult("s2", false),
            new BrainText("Both sent."),
        ];

        await TypesAsync(vm, "yes");

        vm.Log.Where(e => e.Kind == RavenLogKind.Warning).ShouldBeEmpty();
    }

    /// <summary>Its yes had not reached the brain as the user said yes to another card (review of #535).</summary>
    [WpfFact]
    public async Task What_the_brain_was_to_send_is_not_forgotten_over_the_next_yes()
    {
        var (vm, _, _) = await MissionsVmAsync();
        _yard.RunsHere("lamp");
        var toDocs = await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => Says("Quiet.");
        await TypesAsync(vm, "what does the lamp do?");
        await AskedToSendAsync(vm, [ToLamp()]);
        _brain.Answer = _ => Says("Sent.");
        var before = _brain.BeforeSent = new TaskCompletionSource();
        vm.SendOrdersCommand.Execute(toDocs);
        await SettleAsync();

        Type(vm, "yes"); // to the lamp's
        await SettleAsync();
        _brain.BeforeSent = null;
        before.SetResult();
        await WithinAsync(vm.PendingAnswers);
        await SettleVoiceAsync();

        vm.Log.Where(e => e.Kind == RavenLogKind.Warning).ShouldHaveSingleItem().Text.ShouldStartWith("In Harbor, Docs pass did not get \"Publish the pages.\"");
    }

    /// <summary>With the asking off, it is looked where to send it as the brain waits, and the user may go on meanwhile.</summary>
    [WpfFact]
    public async Task What_the_brain_was_given_to_send_after_its_turn_was_over_is_told_as_not_sent()
    {
        var (vm, _, _) = await MissionsVmAsync();
        vm.AskBeforeSending = false;
        _delivery.Gate = new TaskCompletionSource();
        _brain.Answer = _ => Places(vm, [ToDocs()]);
        await TypesAsync(vm, "have the pages published");

        _delivery.Gate.SetResult();
        await SettleAsync();

        vm.Log.Where(e => e.Kind == RavenLogKind.Warning).ShouldHaveSingleItem().Text.ShouldStartWith("In Harbor, Docs pass did not get \"Publish the pages.\"");
    }

    [WpfFact]
    public async Task What_was_placed_is_on_its_card_though_the_brain_failed_after_it()
    {
        var (vm, _) = await OrdersVmAsync();
        IEnumerable<BrainEvent> Fails()
        {
            _placed.Add(vm.PlaceOrdersAsync(YardMcp.RavenChat, [ToDocs()]));
            yield return new BrainText("One moment.");
            throw new InvalidOperationException("the pipe broke");
        }

        _brain.Answer = _ => Fails();
        await TypesAsync(vm, "publish them");

        SendCards(vm).ShouldHaveSingleItem().AwaitsYes.ShouldBeTrue();
    }

    [WpfFact]
    public async Task The_brain_is_not_told_that_there_is_no_card_when_there_is_one()
    {
        var (vm, _) = await OrdersVmAsync();
        _teller.Gate = new TaskCompletionSource();
        _brain.Answer = _ => Places(vm, [ToDocs(string.Join(' ', Enumerable.Repeat("word", 41)))]);
        Type(vm, "go with that");
        await Until(() => SendCards(vm).Count == 1); // what its message comes to is not known yet
        _brain.Answer = _ => Says("Fine.");

        await TypesAsync(vm, "and what does the lamp do?");

        SendCards(vm).Count.ShouldBe(1);
        _brain.Asked[^1].ShouldContain("[Cards not sent yet");
        _brain.Asked[^1].ShouldNotContain("nothing was sent");
    }

    /// <summary>Which of the two is meant is what the reading back is for.</summary>
    [WpfFact]
    public async Task Two_chats_of_a_project_with_the_same_work_are_named_by_their_titles()
    {
        var (vm, ledger) = await OrdersVmAsync();
        _yard.Show("links", "Harbor", "Link check");
        _yard.RunsHere("links");
        await EndsAskedAsync(ledger, "docs", "go", "1. it is done | about: the pages about the upload");
        await EndsAskedAsync(ledger, "links", "go", "1. it is done | about: the pages about the upload");
        await TellsAllAsync(vm);
        _speech.Spoken.Clear();

        await AskedToSendAsync(vm, [ToDocs()]);

        Said().ShouldContain("In Harbor, Docs pass: \"Publish the pages.\"");
    }

    /// <summary>The record of the day (#536).</summary>
    private readonly FakeDayRecord _day = new();

    private IEnumerable<string> Recorded() => _day.Lines.Where(l => l.Kind == DayLineKind.Sent).Select(l => $"{l.Project}/{l.About}: {l.Text}");

    [WpfFact]
    public async Task What_was_sent_is_in_the_record_of_the_day_word_for_word()
    {
        var (vm, _) = await OrdersVmAsync();
        _delivery.Failures["lamp"] = "It was closed.";
        await AskedToSendAsync(vm, [ToDocs("Publish the pages,\nand keep the old ones.")], [ToLamp(), new NewChatOrder(new YardWorkspace(Harbor, "Harbor", "General", @"C:\Harbor", [], []), null, null, null, "Check the links.", [])]);
        Recorded().ShouldBeEmpty("nothing went out yet");

        await TypesAsync(vm, "yes");

        Recorded().ShouldBe(["Harbor/Docs pass: Publish the pages,\nand keep the old ones.", "Harbor/New: Check the links."], ignoreOrder: true);
        _day.Lines.ShouldContain(l => l.SessionId == "docs" && l.WorkspaceId == Harbor && l.At == _time.GetUtcNow());
    }

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_the_brain_sent_for_the_app_is_there_once_it_went_out(bool failed)
    {
        var (vm, _, _) = await MissionsVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => [new BrainToolCall("s1", "SendMessage", JsonSerializer.Serialize(new { to = "docs-1a", message = "Publish the pages." })), new BrainToolResult("s1", failed), new BrainText("Sent.")];

        await TypesAsync(vm, "yes");

        Recorded().ShouldBe(failed ? [] : ["Harbor/Docs pass: Publish the pages."]);
    }

    /// <summary>The app knew the chat as the user said yes: that another has its name by the time the message goes out leaves nothing out.</summary>
    [WpfFact]
    public async Task So_it_is_when_another_chat_has_the_same_name_by_then()
    {
        var (vm, _, _) = await MissionsVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ =>
        {
            _yard.Show("other", "Harbor", "Other", "docs-1a");
            return [new BrainToolCall("s1", "SendMessage", JsonSerializer.Serialize(new { to = "docs-1a", message = "Publish the pages." })), new BrainToolResult("s1", false), new BrainText("Sent.")];
        };

        await TypesAsync(vm, "yes");

        Recorded().ShouldBe(["Harbor/Docs pass: Publish the pages."]);
    }

    /// <summary>A brain that begins anew has forgotten the day (#536).</summary>
    [WpfFact]
    public async Task A_new_conversation_begins_with_what_was_done_today()
    {
        var (vm, _) = await OrdersVmAsync();
        _day.Add(new DayLine(_time.GetUtcNow().AddDays(-2), DayLineKind.Decided, Harbor, "Harbor", null, "The banner goes."));
        _day.Add(new DayLine(_time.GetUtcNow().AddMinutes(-20), DayLineKind.Decided, Harbor, "Harbor", null, "The banner stays."));
        await TypesAsync(vm, "hello");
        _brain.Asked[^1].ShouldNotContain("The banner", customMessage: "it goes on with its conversation, which has it");

        _brain.Anew = true;
        await TypesAsync(vm, "what did we decide?");

        var asked = _brain.Asked[^1];
        asked.ShouldContain("In the talk, about Harbor, the user decided: The banner stays.");
        asked.ShouldNotContain("The banner goes.");
        asked.IndexOf("[Today so far", StringComparison.Ordinal).ShouldBeInRange(0, asked.IndexOf("[You begin a new conversation here", StringComparison.Ordinal));
    }

    private readonly IDayReports _reports = Substitute.For<IDayReports>();

    [WpfFact]
    public async Task And_with_the_reports_of_the_days_before()
    {
        var (vm, _) = await OrdersVmAsync();
        var today = WorkDay.Of(_time.GetUtcNow(), _time.LocalTimeZone);
        _reports.All.Returns([new DayReport(ReportSpan.Day, today.AddDays(-1), [new("Harbor", "The banner hangs.", "", "")], 1, default)]);
        _day.Add(new DayLine(_time.GetUtcNow().AddMinutes(-20), DayLineKind.Decided, Harbor, "Harbor", null, "The banner stays."));
        await TypesAsync(vm, "hello");
        _brain.Asked[^1].ShouldNotContain("The banner");

        _brain.Anew = true;
        await TypesAsync(vm, "how was yesterday?");

        _brain.Asked[^1].ShouldContain("Harbor: The banner hangs.]\n[Today so far");
    }

    /// <summary>The answer stands in the talk, which the page is in the place of.</summary>
    [WpfFact]
    public async Task A_question_brings_the_talk_back_from_the_reports()
    {
        _reports.All.Returns([]);
        var (vm, _) = await OrdersVmAsync();
        vm.Reports.ShouldNotBeNull().ToggleCommand.Execute(null);

        await TypesAsync(vm, "how was my week?");

        vm.Reports.IsOpen.ShouldBeFalse();
    }

    /// <summary>The docs chat was asked one thing and had finished it, was asked another at night, and stops on a prompt in its VS Code tab in the morning.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task News_that_a_chat_needs_the_user_repeats_nothing_it_was_asked_before_that(bool byRaven)
    {
        var (vm, _, _, ledger) = await BriefedVmAsync(news: true);
        _askedOf["docs.jsonl"] = "paint the old banner";
        await EndsWithAsync(ledger, "docs", "the banner is painted");
        await TellsAllAsync(vm);
        _time.Advance(TimeSpan.FromDays(2));
        _yard.Asked("docs", _time.GetUtcNow());
        if (byRaven)
        {
            _day.Add(new DayLine(_time.GetUtcNow(), DayLineKind.Sent, Harbor, "Harbor", "docs", "Publish the pages."));
        }

        _time.Advance(TimeSpan.FromHours(9));
        var before = _speech.Spoken.Count;
        Changes("docs", SessionState.Working, SessionState.Waiting, "Claude needs your permission to use Bash");
        await TellsAllAsync(vm);

        var said = SpokenSince(before);
        said.ShouldNotContain("paint the old banner");
        (said.Contains("Publish the pages.", StringComparison.OrdinalIgnoreCase), said.Contains("had asked", StringComparison.Ordinal)).ShouldBe((byRaven, byRaven));
    }

    /// <summary>What was said before a restart; null for the panel's own, which forgets.</summary>
    private RavenTalk? _talk;

    /// <summary>The app was closed and started again, or it is another day: the talk goes on, and the brain knows how old it is.</summary>
    [WpfTheory]
    [InlineData(1, "What the two of you said last, oldest first:")]
    [InlineData(14, "What the two of you said last, yesterday evening, oldest first:")]
    public async Task A_new_conversation_goes_on_with_the_talk_from_before_a_restart(int hours, string begins)
    {
        _talk = new RavenTalk(null, null, null, _time, NullLogger<RavenTalk>.Instance);
        _time.SetUtcNow(new DateTimeOffset(2026, 12, 30, 20, 0, 0, TimeSpan.Zero));
        _talk.Add("keep the banner green", "I leave it.");
        _time.Advance(TimeSpan.FromHours(hours));
        var (vm, _) = await OrdersVmAsync();
        _brain.Anew = true;
        _brain.Answer = _ => Says("Yes.");

        await TypesAsync(vm, "and the other one?");

        _brain.Asked[^1].ShouldContain($"{begins}\nUser: keep the banner green\nYou: I leave it.]\n");
        _talk.Recent.Select(e => (e.User, e.Raven)).Last().ShouldBe(("and the other one?", "Yes."));
    }

    /// <summary>The user comes back to a prompt hours later: what the chat had been sent last says what it is about (#536). Not what was sent before its last turn: that is done.</summary>
    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_prompt_read_out_hours_later_says_what_its_chat_was_sent_last(bool since)
    {
        var (vm, _, asks, ledger) = await BriefedVmAsync(news: true);
        _day.Add(new DayLine(_time.GetUtcNow(), DayLineKind.Sent, Harbor, "Harbor", "docs", "Write the pages."));
        _time.Advance(TimeSpan.FromMinutes(1));
        await EndsWithAsync(ledger, "docs", "the pages are online");
        await TellsAllAsync(vm);
        _time.Advance(TimeSpan.FromMinutes(1));
        var sent = _time.GetUtcNow();
        if (since)
        {
            _day.Add(new DayLine(sent, DayLineKind.Sent, Harbor, "Harbor", "docs", "Take the old banner out."));
        }

        _time.Advance(TimeSpan.FromHours(20));
        var before = _speech.Spoken.Count;
        _ = asks.HoldAsync(PermittingIn("docs", "p1"), CancellationToken.None);
        await SettleVoiceAsync();
        await TellsAllAsync(vm);

        var said = SpokenSince(before);
        said.ShouldContain("In Harbor, you were working on ");
        if (since)
        {
            said.ShouldContain($"{WorkDay.When(sent, _time.GetUtcNow(), TimeZoneInfo.Utc)} you had asked: Take the old banner out.");
        }
        else
        {
            said.ShouldNotContain("you had asked", Case.Insensitive);
        }
    }

    /// <summary>The page Reports is in the place of the talk as a warning comes: nobody has seen it.</summary>
    [WpfFact]
    public async Task A_warning_that_comes_behind_the_reports_is_still_news()
    {
        _reports.All.Returns([]);
        var (vm, _) = await OrdersVmAsync();
        vm.IsOpen = true;
        vm.Reports.ShouldNotBeNull().ToggleCommand.Execute(null);
        vm.Warn("Raven could not send it.");
        vm.Reports.IsOpen.ShouldBeTrue();
        vm.WhatsNewForBrain(null, null).ShouldContain("a warning, in the panel");
    }
}
