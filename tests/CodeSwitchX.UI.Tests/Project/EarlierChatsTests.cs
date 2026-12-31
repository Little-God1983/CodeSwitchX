using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.UI.Project;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>The conversations of a project that are on no list any more (#548).</summary>
public class EarlierChatsTests
{
    private static readonly Guid Shop = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private readonly ISessionStore _store = Substitute.For<ISessionStore>();
    private readonly FakeHostedChats _hosted = new();

    private static EarlierChat Chat(string id, string title = "The lamp") => new(id, title, Shop, Now, id + ".jsonl");

    [Fact]
    public async Task What_is_on_the_list_or_runs_here_or_has_no_file_any_more_is_left_out()
    {
        _store.GetConversationsOfAsync(Shop, Arg.Any<CancellationToken>()).Returns([Chat("closed"), Chat("shown"), Chat("here"), Chat("deleted"), Chat("older")]);
        await _hosted.ContinueAsync("here", Shop, @"c:\repo\shop", [], TestContext.Current.CancellationToken);
        var earlier = new EarlierChats(_store, _hosted, path => path != "deleted.jsonl");

        var chats = await earlier.OfAsync(Shop, ["SHOWN"], TestContext.Current.CancellationToken);

        chats.Select(c => c.Id).ShouldBe(["closed", "older"]);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("  ", true)]
    [InlineData("lamp", true)]
    [InlineData("FLICKERS lamp", true)]
    [InlineData("the lamp that", true)]
    [InlineData("lamp shade", false)]
    public void It_is_found_by_the_words_of_its_title_in_any_order(string? words, bool fits) =>
        EarlierChats.Fits(Chat("a", "Fix the lamp that flickers"), words).ShouldBe(fits);
}
