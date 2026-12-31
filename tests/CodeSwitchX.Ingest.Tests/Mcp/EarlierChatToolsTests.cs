using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Ingest.Mcp;
using ModelContextProtocol;

namespace CodeSwitchX.Ingest.Tests.Mcp;

/// <summary>What Raven does with the chats that have no row any more (#548).</summary>
public sealed class EarlierChatToolsTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeYard _yard = new();
    private readonly FakeActions _actions = new();

    private YardTools Tools => new(_yard);
    private YardActionTools Acting => new(_yard, _actions);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public EarlierChatToolsTests()
    {
        _yard.Earlier.Add(Chat("eeeeeeee-0005", "Fix the lamp that flickers", FakeYard.DiffusionId, Day));
        _yard.Earlier.Add(Chat("ffffffff-0006", "Lamp colours", FakeYard.CodeSwitchXId, Day.AddDays(-1)));
        _yard.Earlier.Add(Chat("ffffffff-0007", "Boats", FakeYard.DiffusionId, Day.AddDays(-2)));
    }

    private static EarlierChat Chat(string id, string title, Guid workspace, DateTimeOffset used) => new(id, title, workspace, used, id + ".jsonl");

    [Theory]
    [InlineData(null, "lamp", "Fix the lamp that flickers,Lamp colours")]
    [InlineData("all", "lamp", "Fix the lamp that flickers,Lamp colours")]
    [InlineData("Diffusion Full", "lamp", "Fix the lamp that flickers")]
    [InlineData("Diffusion Full", null, "Fix the lamp that flickers,Boats")]
    [InlineData(null, "submarine", "")]
    public async Task They_are_found_by_words_of_their_title_in_one_project_or_in_all(string? workspace, string? words, string titles)
    {
        var found = await Tools.FindEarlierChats(workspace, words, Ct);

        string.Join(",", found.Chats.Select(c => c.Title)).ShouldBe(titles);
        found.More.ShouldBe(0);
    }

    [Fact]
    public async Task Each_says_where_it_was_and_when_it_was_last_used()
    {
        var one = (await Tools.FindEarlierChats(null, "flickers", Ct)).Chats.ShouldHaveSingleItem();

        (one.Id, one.Workspace, one.WorkspaceNumber).ShouldBe(("eeeeeeee-0005", "Diffusion-Full", 4));
        one.LastUsed.ShouldBe(Day.ToLocalTime());
    }

    [Fact]
    public async Task Of_many_the_ten_used_last_are_told_and_how_many_there_are_beside_them()
    {
        _yard.Earlier.AddRange(Enumerable.Range(0, 12).Select(n => Chat($"many-{n:00}", $"Crane {n}", FakeYard.DiffusionId, Day.AddDays(-3 - n))));

        var found = await Tools.FindEarlierChats(null, "crane", Ct);

        found.Chats.Select(c => c.Title).ShouldBe(Enumerable.Range(0, 10).Select(n => $"Crane {n}"));
        found.More.ShouldBe(2);
    }

    [Fact]
    public async Task One_is_opened_again_by_the_start_of_its_id()
    {
        (await Acting.ReopenChat("eeeeeeee", Ct)).ShouldBe("reopened");

        var (workspace, chat) = _actions.Reopened.ShouldNotBeNull();
        (workspace.Name, chat.Id).ShouldBe(("Diffusion-Full", "eeeeeeee-0005"));
    }

    [Fact]
    public async Task One_that_is_on_the_Yard_already_is_only_shown()
    {
        await Acting.ReopenChat("cccccccc", Ct);

        _actions.Calls.ShouldBe(["open_workspace"]);
        _actions.OpenedChat!.Id.ShouldBe("cccccccc-0003");
        _actions.Reopened.ShouldBeNull();
    }

    /// <summary>"Keep a closed chat" has its row stay for a while (#164): opened again it is to run, not only to be looked at.</summary>
    [Fact]
    public async Task One_that_is_closed_and_only_kept_on_the_Yard_goes_on()
    {
        _yard.Chats.Add(_yard.Chats[0] with { Id = "dddddddd-0004", Title = "Boats", State = SessionState.Ended });

        (await Acting.ReopenChat("dddddddd", Ct)).ShouldBe("reopened");

        _actions.Reopened.ShouldNotBeNull().Chat.Id.ShouldBe("dddddddd-0004");
    }

    [Theory]
    [InlineData("ffffffff", "'ffffffff' fits more than one chat. Give more of its id.")]
    [InlineData("zzzz", "There is no chat 'zzzz'. find_earlier_chats finds the earlier ones.")]
    [InlineData(" ", "Give the id of the chat, from find_earlier_chats.")]
    public async Task What_is_none_or_more_than_one_is_said_and_nothing_is_opened(string id, string why)
    {
        (await Should.ThrowAsync<McpException>(() => Acting.ReopenChat(id, Ct))).Message.ShouldBe(why);

        _actions.Calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Why_one_cannot_be_opened_is_for_Raven_to_say()
    {
        _actions.Refusal = "This chat runs in a terminal. Close it there to continue it here.";

        (await Should.ThrowAsync<McpException>(() => Acting.ReopenChat("eeeeeeee", Ct))).Message.ShouldBe(_actions.Refusal);
    }
}
