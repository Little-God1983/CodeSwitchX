using System.Text.Json;
using CodeSwitchX.Conductor;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>Steps the user ordered in advance (#535): "and when that is done, have it run the tests".</summary>
public sealed partial class RavenPanelViewModelTests
{
    /// <summary>The docs are told to publish the pages, and after that these, on the user's yes. The brain says of each report that the docs are done.</summary>
    private async Task<(RavenPanelViewModel Vm, ChatLedger Ledger)> StepsVmAsync(params string[] then)
    {
        var (vm, ledger) = await OrdersVmAsync();
        await AskedToSendAsync(vm, [ToDocs("Publish the pages.", then)]);
        await TypesAsync(vm, "yes");
        _brain.Answer = _ => Says("The docs are done.");
        return (vm, ledger);
    }

    private IEnumerable<string> SentToDocs() => _delivery.Given.Cast<MessageOrder>().Select(o => $"{o.Chat.Id}: {o.Message}");

    [WpfFact]
    public async Task The_step_ordered_in_advance_goes_out_once_the_turn_has_ended_and_then_the_one_after_it()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.", "Check the links.");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages.", "docs: Run the tests."]);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The user had ordered in advance what comes next, and the app has sent it to that chat: \"Run the tests.\" "
            + "After that it gets: \"Check the links.\" Say so.");

        await EndsAskedAsync(ledger, "docs", "Run the tests.", "the tests pass");
        await TellsAllAsync(vm);

        SentToDocs().Last().ShouldBe("docs: Check the links.");
        Reports(_brain)[1].ShouldContain("has sent it to that chat: \"Check the links.\" Say so.");

        await EndsAskedAsync(ledger, "docs", "Check the links.", "all links work");
        await TellsAllAsync(vm);

        _delivery.Given.Count.ShouldBe(3);
        Reports(_brain).Count.ShouldBe(3);
        Reports(_brain)[2].ShouldNotContain("in advance");
    }

    [WpfFact]
    public async Task A_step_is_not_sent_when_the_turn_failed()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        _askedOf["docs.jsonl"] = "Publish the pages.";
        _ledgerTeller.Answer = _ => [new BrainText("the upload broke off")];
        _time.Advance(TimeSpan.FromSeconds(60));
        var ended = _time.GetUtcNow();
        Changes("docs", SessionState.Working, SessionState.Errored);
        _time.Advance(ChatLedger.Settle);
        await Until(() => ledger.Of("docs")?.At == ended);
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages."]);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The user had ordered in advance that it is told next: \"Run the tests.\" The app has not sent that, as the turn failed: say so,");
    }

    [WpfFact]
    public async Task A_step_is_not_sent_to_a_chat_that_asks_something()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are ready | it asks whether to publish them now");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages."]);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The app has not sent that, as the chat asks something: say so,");
    }

    /// <summary>"Forget the tests" goes with the follow-up: the app cannot tell what of the steps it leaves.</summary>
    [WpfFact]
    public async Task A_step_is_not_sent_once_the_user_has_said_more_about_it()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        IEnumerable<BrainEvent> Changes()
        {
            _changes.Add(vm.ChangeFollowUpAsync(YardMcp.RavenChat, "docs", drop: false));
            yield return new BrainText("Noted.");
        }

        _brain.Answer = _ => Changes();
        await TypesAsync(vm, "forget the tests");
        (await _changes[^1])!.ShouldEndWith(" The app does not send by itself any more what it was to be told after that: \"Run the tests.\" What of it still holds goes on a card once it is due.");
        _brain.Answer = _ => Says("The docs are done.");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages."]);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The app has not sent that, as the user has said more about it since: say so,");
    }

    /// <summary>The user typed on in the chat, or it goes on by itself: the step would land in other work.</summary>
    [WpfFact]
    public async Task A_step_is_not_sent_into_another_turn()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        _time.Advance(TimeSpan.FromSeconds(1));
        IsInAnotherTurn("docs");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages."]);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The app has not sent that, as something else goes on in the chat: say so,");
    }

    [WpfFact]
    public async Task A_step_that_does_not_go_out_is_told()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        _delivery.Failures["docs"] = "It is not open any more.";

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The app could not send that. It is not open any more. Say so,");
        Following(vm).ShouldHaveSingleItem();
    }

    /// <summary>The user talks as the report is to be told: it is told later, and the step does not go out twice.</summary>
    [WpfFact]
    public async Task A_step_goes_out_once_though_its_report_is_told_later()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        _delivery.Gate = new TaskCompletionSource();
        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellingBeginsAsync(vm, () => _delivery.Given.Count == 2);

        Type(vm, "what time is it?"); // takes the floor
        _delivery.Gate.SetResult();
        _delivery.Gate = null;
        await WithinAsync(vm.PendingAnswers);
        _time.Advance(TimeSpan.FromSeconds(1));
        IsInAnotherTurn("docs"); // the step's own
        await TellsAllAsync(vm);

        _delivery.Given.Count.ShouldBe(2);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("the app has sent it to that chat: \"Run the tests.\"");
    }

    /// <summary>What a chat in VS Code is to get, only Claude Code can write there: the brain sends it in the report's turn, and what comes after it is kept.</summary>
    [WpfFact]
    public async Task A_step_for_a_chat_in_VS_Code_is_the_brain_s_to_send()
    {
        var (vm, _, ledger) = await MissionsVmAsync();
        await AskedToSendAsync(vm, [ToDocs("Publish the pages.", "Run the tests.", "Check the links.")]);
        _brain.Answer = Answers(Gives("docs", "Publish the pages.", "Sent."), Gives("docs", "Run the tests.", "The docs are online, and the tests run."));
        await TypesAsync(vm, "yes");
        _brain.Asked[^1].ShouldContain("to \"docs-1a\" with SendMessage, letter for letter and with nothing added: <<Publish the pages.>>");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The user had ordered in advance what comes next: send it now, to \"docs-1a\" with SendMessage, letter for letter and with nothing "
            + "added: <<Run the tests.>>. Say so.");
        Following(vm).Count.ShouldBe(2);
        _brain.Answer = _ => Says("Done.");
        await EndsAskedAsync(ledger, "docs", "Run the tests.", "the tests pass");
        await TellsAllAsync(vm);
        Reports(_brain)[1].ShouldContain("<<Check the links.>>");
        vm.Log.Last(e => e.Kind == RavenLogKind.Warning).Text // it only said that it was done
            .ShouldBe("In Harbor, Docs pass did not get \"Check the links.\": Raven was to send it, and did not. Ask for it again.");
    }

    /// <summary>The user said yes, and the brain never sent it: they would wait for nothing.</summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_the_brain_did_not_send_after_the_yes_is_told(bool failed)
    {
        var (vm, _, _) = await MissionsVmAsync();
        await AskedToSendAsync(vm, [ToDocs()]);
        _brain.Answer = _ => failed ? Gives("docs", "Publish the pages.", "Sent.", failed: true) : Says("Sent.");

        await TypesAsync(vm, "yes");

        vm.Log.Last(e => e.Kind == RavenLogKind.Warning).Text.ShouldBe("In Harbor, Docs pass did not get \"Publish the pages.\": Raven was to send it, and did not. Ask for it again.");
    }

    [WpfFact]
    public void Steps_are_kept_over_a_restart_and_are_told_then_and_not_sent()
    {
        var mission = Missions.Mission.Of(new FollowUpRecord(null, "docs", Guid.NewGuid(), "Docs pass", "Harbor", null, null, ["publish them"], "Publish the pages.",
            _time.GetUtcNow(), 1, Aloud: false, OnlyWritten: false, WasWorking: false, LetGo: null, Replaced: null, Then: ["Run the tests."]));
        var read = JsonSerializer.Deserialize<FollowUpRecord>(JsonSerializer.Serialize(mission.ToRecord()))!;

        read.Then.ShouldBe(["Run the tests."]);
        Missions.WhyNotSent(mission, Entry("docs", _time.GetUtcNow(), "online"), begunSince: false).ShouldBe("CodeSwitchX was restarted in between");
    }

    /// <summary>One turn answers both, so what was to come after the first still does.</summary>
    [WpfFact]
    public async Task What_the_chat_gets_in_between_leaves_its_steps()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        await AskedToSendAsync(vm, [ToDocs("Mend the header too.")]);
        await TypesAsync(vm, "yes");
        _brain.Answer = _ => Says("The docs are done.");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages.", "docs: Mend the header too.", "docs: Run the tests."]);
    }

    private IEnumerable<BrainEvent> CallsOff(RavenPanelViewModel vm)
    {
        _changes.Add(vm.ChangeFollowUpAsync(YardMcp.RavenChat, "docs", drop: false));
        yield return new BrainText("Noted.");
    }

    private IEnumerable<BrainEvent> Watches(RavenPanelViewModel vm)
    {
        vm.Watch(YardMcp.RavenChat, _yard.Find("docs")!);
        yield return new BrainText("Noted.");
    }

    /// <summary>What takes the place of the follow-up takes its steps along, and that the user has said more about them (review of #535).</summary>
    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_step_the_user_called_off_does_not_come_back_with_the_next_follow_up(bool byWatching)
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        _brain.Answer = _ => CallsOff(vm);
        await TypesAsync(vm, "forget the tests");
        if (byWatching)
        {
            _brain.Answer = _ => Watches(vm);
            await TypesAsync(vm, "tell me when it is done");
        }
        else
        {
            await AskedToSendAsync(vm, [ToDocs("Mend the header too.")]);
            await TypesAsync(vm, "yes");
        }

        _brain.Answer = _ => Says("The docs are done.");
        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "the pages are online");
        await TellsAllAsync(vm);

        SentToDocs().ShouldNotContain("docs: Run the tests.");
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("The app has not sent that, as the user has said more about it since");
    }

    [WpfFact]
    public void A_step_from_before_a_restart_is_not_sent_for_a_later_follow_up_either()
    {
        var missions = new Missions(_time);
        var old = Missions.Mission.Of(new FollowUpRecord(null, "docs", Guid.NewGuid(), "Docs pass", "Harbor", null, null, ["publish them"], "Publish the pages.",
            _time.GetUtcNow(), 1, Aloud: false, OnlyWritten: false, WasWorking: false, LetGo: null, Replaced: null, Then: ["Run the tests."]));
        missions.Note(old);

        var now = missions.Note(new Missions.Mission(null, "docs", old.WorkspaceId, "Docs pass", "Harbor", [new UserLine("tell me when it is done", null)], null, _time.GetUtcNow(), 1, false, true));

        now.Then.ShouldBe(["Run the tests."]);
        Missions.WhyNotSent(now, Entry("docs", _time.GetUtcNow(), "online"), begunSince: false).ShouldBe("CodeSwitchX was restarted in between");
    }

    /// <summary>The chat may have ended with a question (review of #535).</summary>
    [WpfFact]
    public async Task A_step_is_not_sent_when_nobody_can_say_how_the_turn_ended()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        _askedOf["docs.jsonl"] = "Publish the pages.";
        _ledgerTeller.Answer = _ => [new BrainFailed("no")];
        _time.Advance(TimeSpan.FromSeconds(60));

        await EndsNowAsync(ledger, "docs");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages."]);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("as what came of the turn is not known");
    }

    /// <summary>With Esc in VS Code, or Stop in the chat (review of #535).</summary>
    [WpfFact]
    public async Task A_step_is_not_sent_once_the_user_stopped_the_turn()
    {
        var (vm, ledger) = await StepsVmAsync("Run the tests.");
        _stoppedByUser.Add("docs.jsonl");

        await EndsAskedAsync(ledger, "docs", "Publish the pages.", "it began to build the pages");
        await TellsAllAsync(vm);

        SentToDocs().ShouldBe(["docs: Publish the pages."]);
        Reports(_brain).ShouldHaveSingleItem().ShouldContain("it was stopped by the user just now");
        Reports(_brain)[0].ShouldContain("as the user stopped that turn");
    }
}
