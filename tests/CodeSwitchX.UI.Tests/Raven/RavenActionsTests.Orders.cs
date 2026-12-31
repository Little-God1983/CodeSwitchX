using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.UI.Raven;

namespace CodeSwitchX.UI.Tests.Raven;

/// <summary>What the user said yes to goes out as the card has it (#535).</summary>
public sealed partial class RavenActionsTests
{
    private static NewChatOrder NewChat(string task) => new(Diffusion, Folder: null, "Fable", "high", task, Then: []);

    [Fact]
    public async Task What_is_sent_to_a_chat_that_runs_here_goes_there_marked_as_Ravens()
    {
        var chat = Hosted() with { RunsHere = true };

        var sent = await _actions.DeliverAsync(new MessageOrder(chat, "Fix the lamp", []), Ct);

        (sent.Chat, sent.Failure, sent.SendTo).ShouldBe((chat, null, null));
        _hosted.Asked.ShouldBe([$"send here: {CrossSessionMessage.OfRaven("Fix the lamp")}"]);
    }

    [Fact]
    public async Task What_a_chat_in_VS_Code_is_to_get_is_the_brains_to_send()
    {
        var chat = Chat("tab", "Docs") with { SendName = "docs-1a", HasTab = true };

        var sent = await _actions.DeliverAsync(new MessageOrder(chat, "Fix the lamp", []), Ct);

        (sent.Chat, sent.Failure, sent.SendTo).ShouldBe((chat, null, "docs-1a"));
        _hosted.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_chat_closed_since_the_card_was_read_gets_nothing()
    {
        (await Should.ThrowAsync<YardActionException>(() => _actions.DeliverAsync(new MessageOrder(Chat("gone", "Docs") with { RunsHere = true }, "Fix the lamp", []), Ct)))
            .Message.ShouldBe("It is not open any more.");

        _hosted.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_new_chat_that_runs_here_starts_with_its_task()
    {
        _shell.Here.Add(Diffusion.Id);

        var sent = await _actions.DeliverAsync(NewChat("Fix the lamp"), Ct);

        var id = _hosted.LastNew!;
        _hosted.Asked.ShouldBe([@"new E:\Repos\DiffusionNexus []", $"wake {id}", $"send {id}: {CrossSessionMessage.OfRaven("Fix the lamp")}"]);
        sent.SendTo.ShouldBeNull();
        var chat = sent.Chat.ShouldNotBeNull();
        (chat.Id, chat.Title, chat.Workspace, chat.Voice, chat.RunsHere).ShouldBe((id, "Fix the lamp", "Diffusion-Full", true, true));
        _shell.About.ShouldBe([(Diffusion.Id, id)]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_chat_whose_task_does_not_get_there_does_not_stay_empty(bool foreseen)
    {
        Exception failure = foreseen ? new YardActionException("The chat host is gone.") : new System.IO.IOException("The chat host is gone.");
        _shell.Here.Add(Diffusion.Id);
        _hosted.On = what => what.StartsWith("send", StringComparison.Ordinal) ? throw failure : Task.CompletedTask;

        (await Should.ThrowAsync<Exception>(() => _actions.DeliverAsync(NewChat("Fix the lamp"), Ct))).Message.ShouldBe("The chat host is gone.");

        _hosted.Of(Diffusion.Id).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_new_chat_in_VS_Code_gets_its_task_from_the_brain()
    {
        var sent = await _actions.DeliverAsync(NewChat("Fix the lamp"), Ct);

        sent.SendTo.ShouldBe("diffusionnexus-4f");
        (sent.Chat!.Id, sent.Chat.RunsHere, sent.Chat.SendName).ShouldBe(("new-chat", false, "diffusionnexus-4f"));
    }

    /// <summary>#539.</summary>
    [Fact]
    public async Task A_chat_that_is_done_is_closed()
    {
        var chat = Hosted() with { RunsHere = true };

        var closed = await _actions.DeliverAsync(new CloseChatOrder(chat, default), Ct);

        (closed.Chat, closed.Failure, closed.SendTo).ShouldBe((chat, null, null));
        _hosted.Has(chat.Id).ShouldBeFalse();
    }

    [Fact]
    public async Task Orders_and_cards_are_the_panels()
    {
        (await _actions.PlaceOrdersAsync([NewChat("Fix the lamp")], YardMcp.RavenChat, Ct)).ShouldBe("On a card.");
        (await _actions.SendCardAsync(2, drop: true, YardMcp.RavenChat, Ct)).ShouldBe("Read again.");

        _shell.Orders.ShouldBe([$"{YardMcp.RavenChat}: A new chat in Diffusion-Full", $"{YardMcp.RavenChat}: card 2, dropped"]);
    }
}
