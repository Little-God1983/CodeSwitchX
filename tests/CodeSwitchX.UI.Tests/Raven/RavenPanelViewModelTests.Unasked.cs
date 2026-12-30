using CodeSwitchX.Conductor;
using CodeSwitchX.UI.Raven;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>What a brain says in a turn of its own, started by a chat's message to it (#181), is shown in the log.</summary>
public sealed partial class RavenPanelViewModelTests
{
    private async Task<(RavenPanelViewModel Vm, UnaskedTurns Unasked)> UnaskedVmAsync()
    {
        var unasked = new UnaskedTurns();
        var vm = new RavenPanelViewModel(_catalog, _recorder, _dictation, _models, _vocabulary, _brain, _voice, _speech, new PanelThreadDispatcher(), _time,
            NullLogger<RavenPanelViewModel>.Instance, unasked: unasked);
        await WithinAsync(vm.RefreshMicrophonesAsync());
        vm.SetWorkspaces([(CodeSwitchX, 1, "CodeSwitchX"), (ContentAutomatorX, 3, "ContentAutomatorX")]);
        return (vm, unasked);
    }

    [WpfFact]
    public async Task What_Raven_says_in_a_turn_of_its_own_is_written_as_the_Yard_s_and_not_said()
    {
        var (vm, unasked) = await UnaskedVmAsync();
        vm.Shows(ChatNumbered(vm, 1).WorkspaceId);

        unasked.Report(new UnaskedTurn("The bug report chat asks which F keys fail.", [], null));

        var entry = vm.Log.ShouldHaveSingleItem();
        entry.Kind.ShouldBe(RavenLogKind.Raven);
        entry.Text.ShouldBe("The bug report chat asks which F keys fail.");
        entry.Chat.ShouldBe(vm.YardChat);
        await SettleVoiceAsync();
        entry.Said.ShouldBeFalse("it comes unasked: only written");
        _speech.Spoken.ShouldBeEmpty();
    }

    [WpfFact]
    public async Task A_tool_Raven_called_in_a_turn_of_its_own_gets_its_card()
    {
        var (vm, unasked) = await UnaskedVmAsync();

        unasked.Report(new UnaskedTurn("", [new UnaskedCall(new BrainToolCall("toolu_9", "stop_chat", """{"chat":"issues"}"""), Failed: true)], null));

        await SettleAsync();
        var card = vm.Log.ShouldHaveSingleItem("it said nothing: no empty line");
        (card.Kind, card.Text, card.Chat).ShouldBe((RavenLogKind.Action, "stop_chat", vm.YardChat));
        card.Detail.ShouldNotBeNull();
        card.Failed.ShouldBeTrue("the tool failed: the card says so, as in an answer");
    }

    [WpfFact]
    public async Task A_turn_of_its_own_that_failed_is_a_warning_after_what_it_said_so_far()
    {
        var (vm, unasked) = await UnaskedVmAsync();

        unasked.Report(new UnaskedTurn("I've told the issues chat to", [], "API Error: 529 Overloaded"));

        vm.Log.Select(e => (e.Kind, e.Text)).ShouldBe([
            (RavenLogKind.Raven, "I've told the issues chat to"),
            (RavenLogKind.Warning, "Raven could not answer a message from another chat: API Error: 529 Overloaded."),
        ]);
        vm.Log.ShouldAllBe(e => e.Chat == vm.YardChat);
    }
}
