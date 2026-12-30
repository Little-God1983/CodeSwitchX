using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Ingest.Mcp;
using ModelContextProtocol;

namespace CodeSwitchX.Ingest.Tests.Mcp;

/// <summary>What Raven has sent goes on a card first (#535): the tools only say what, and to whom.</summary>
public sealed partial class YardActionToolsTests
{
    private T Placed<T>()
        where T : RavenOrder => _actions.Placed.ShouldNotBeNull().ShouldHaveSingleItem().ShouldBeOfType<T>();

    private void InATab() => _yard.Chats[0] = _yard.Chats[0] with { SendName = "codeswitchx-ea" };

    private async Task RefusedAsync(string why, params ChatOrder[] orders)
    {
        (await Should.ThrowAsync<McpException>(Tools.TellChat(orders, Ct))).Message.ShouldBe(why + " Nothing was put on a card.");
        _actions.Placed.ShouldBeNull();
    }

    [Fact]
    public async Task A_message_is_placed_word_for_word()
    {
        RunsHere();

        (await Tools.TellChat([new ChatOrder(" Fix the lamp.\n\nThen the switch. ", Chat: "aaaaaaaa", Then: [" Run the tests "])], Ct)).ShouldBe("placed");

        Placed<MessageOrder>().ShouldSatisfyAllConditions(o => o.Chat.Title.ShouldBe("Speech gate"), o => o.Message.ShouldBe("Fix the lamp.\n\nThen the switch."),
            o => o.Then.ShouldBe(["Run the tests"]), o => o.NeedsYes.ShouldBeFalse());
    }

    [Fact]
    public async Task One_in_a_VS_Code_tab_is_placed_as_well()
    {
        InATab();
        await Tools.TellChat([new ChatOrder("Fix the lamp", Chat: "aaaaaaaa", NeedsYes: true)], Ct);

        Placed<MessageOrder>().NeedsYes.ShouldBeTrue();
    }

    [Fact]
    public async Task A_project_is_a_new_chat_with_its_task()
    {
        await Tools.TellChat([new ChatOrder("Fix the lamp", Project: "Diffusion Full", Folder: "DiffusionNexus", Model: "Opus", Effort: "high")], Ct);

        Placed<NewChatOrder>().ShouldSatisfyAllConditions(o => o.Workspace.Name.ShouldBe("Diffusion-Full"), o => o.Folder.ShouldNotBeNull().Path.ShouldBe(@"E:\Repos\DiffusionNexus"),
            o => o.Model.ShouldBe("Opus"), o => o.Effort.ShouldBe("high"), o => o.Message.ShouldBe("Fix the lamp"));
    }

    [Fact]
    public async Task Several_orders_are_placed_together()
    {
        InATab();
        await Tools.TellChat([new ChatOrder("One", Chat: "aaaaaaaa"), new ChatOrder("Two", Project: "Diffusion Full")], Ct);

        _actions.Placed.ShouldNotBeNull().Select(o => o.GetType()).ShouldBe([typeof(MessageOrder), typeof(NewChatOrder)]);
    }

    [Fact]
    public async Task With_one_that_does_not_fit_none_is_placed()
    {
        InATab();
        await RefusedAsync("Give at least one order: whom it is for, and the message.");
        await RefusedAsync("An order is for one chat or for a new one in a project: give chat or project.", new ChatOrder("One", Chat: "aaaaaaaa"), new ChatOrder("Two"));
        await RefusedAsync("An order is for one chat or for a new one in a project: give chat or project.", new ChatOrder("Two", Chat: "aaaaaaaa", Project: "Diffusion Full"));
        await RefusedAsync("Say what to send: a message is empty.", new ChatOrder(" ", Chat: "aaaaaaaa"));
        await RefusedAsync("The Yard shows no chat '99999999'.", new ChatOrder("One", Chat: "aaaaaaaa"), new ChatOrder("Two", Chat: "99999999"));
        await RefusedAsync("At most 2 steps can follow a message. Leave the later ones out, and say so.", new ChatOrder("One", Chat: "aaaaaaaa", Then: ["a", "b", "c"]));
        _yard.Chats[0] = _yard.Chats[0] with { SendName = null };
        await RefusedAsync("The Speech gate chat is not open in a VS Code tab and does not run in CodeSwitchX, so nothing can be told to it.", new ChatOrder("One", Chat: "aaaaaaaa"));
    }

    [Fact]
    public async Task An_answer_in_the_user_s_own_words_is_placed()
    {
        var (asks, held) = Asking();

        (await new YardActionTools(_yard, _actions, asks).AnswerQuestion(["A pear", "Red"], "bbbbbbbb", Ct)).ShouldBe("placed");

        Placed<AnswerOrder>().ShouldSatisfyAllConditions(o => o.Chat.Id.ShouldStartWith("bbbbbbbb"), o => o.AskId.ShouldBe("toolu_1"), o => o.Answers.ShouldBe(["A pear", "Red"]),
            o => o.Asks.ShouldBe("Which fruit? Which colours?"));
        held.IsCompleted.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("read", false)]
    [InlineData("Drop", true)]
    public async Task A_card_is_read_again_or_dropped(string? what, bool drop)
    {
        (await Tools.SendCard(3, what ?? "read", Ct)).ShouldBe("card");

        _actions.SendCard.ShouldBe((3, drop));
    }

    [Fact]
    public async Task Anything_else_is_not_done_with_a_card() =>
        (await Should.ThrowAsync<McpException>(() => Tools.SendCard(3, "send", Ct))).Message.ShouldBe("what is \"read\" or \"drop\", not 'send'. A card is sent by the user's yes alone.");

    [Fact]
    public async Task An_issue_is_looked_up_by_the_chat_that_is_there_for_them()
    {
        RunsHere();
        _yard.Chats[0] = _yard.Chats[0] with { ForIssues = true, State = SessionState.Idle };

        await Tools.LookUpIssue(_yard.Chats[0].Workspace, 12, cancellationToken: Ct);

        Placed<MessageOrder>().ShouldSatisfyAllConditions(o => o.IsLookUp.ShouldBeTrue(), o => o.Chat.Title.ShouldBe("Speech gate"),
            o => o.Message.ShouldBe("Run gh issue view 12 --comments here and tell me in two sentences what it is about and where it stands."));
    }

    [Theory]
    [InlineData(SessionState.Working, true)]
    [InlineData(SessionState.Idle, false)]
    public async Task With_none_at_rest_a_new_one_does_it(SessionState state, bool forIssues)
    {
        _yard.Chats[0] = _yard.Chats[0] with { ForIssues = forIssues, State = state };

        await Tools.LookUpIssue(_yard.Chats[0].Workspace, words: "tray", cancellationToken: Ct);

        Placed<NewChatOrder>().ShouldSatisfyAllConditions(o => o.IsLookUp.ShouldBeTrue(), o => o.Workspace.Name.ShouldBe(_yard.Chats[0].Workspace),
            o => o.Message.ShouldBe("Run gh issue list --state all --search \"tray\" here and name what you find, with its number and whether it is open."));
    }

    [Theory]
    [InlineData("tray\" ; rm -rf /\nand `then` $(this)", "tray rm -rf and then this")]
    [InlineData("--web größe", "web größe")]
    public async Task Of_the_words_to_look_for_only_words_go_into_the_command(string words, string looked)
    {
        await Tools.LookUpIssue("CodeSwitchX", words: words, cancellationToken: Ct);

        Placed<NewChatOrder>().Message.ShouldStartWith($"Run gh issue list --state all --search \"{looked}\" here");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(12, "tray")]
    [InlineData(null, " $ ")]
    [InlineData(0, null)]
    public async Task An_issue_is_looked_up_by_its_number_or_by_words(int? number, string? words) =>
        (await Should.ThrowAsync<McpException>(Tools.LookUpIssue("CodeSwitchX", number, words, Ct))).Message.ShouldBe("Give the issue's number, or words to look for, and not both. Nothing was looked up.");
}
