using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>A chat of VS Code's goes on in CodeSwitchX (#530): never in both.</summary>
public sealed class ChatMoveTests
{
    private static readonly string[] Folders = [@"C:\shop", @"C:\shelf"];

    private readonly Workspace _shop = new() { Name = "Shop", RootPath = @"C:\shop" };
    private readonly IVsCodeChats _vsCode = Substitute.For<IVsCodeChats>();
    private readonly FakeHostedChats _hosted = new();
    private readonly ListLogger<ChatMove> _log = new();
    private readonly ChatMove _move;
    private ConversationStart? _start = new(Listed: true, @"C:\shop");
    private ChatTabStatus? _tab = ChatTabStatus.Idle;
    private bool _inTerminal;
    private Exception? _closeFails;
    private string? _gone;

    public ChatMoveTests()
    {
        _vsCode.CloseAsync(default!, default, TestContext.Current.CancellationToken).ReturnsForAnyArgs(call =>
        {
            if (_closeFails is { } failure)
            {
                return Task.FromException(failure);
            }

            _hosted.Asked.Add($"close {call.ArgAt<string>(0)} in {call.ArgAt<Workspace?>(1)?.Name ?? "no window"}");
            return Task.CompletedTask;
        });
        _move = new ChatMove(_vsCode, _hosted, _ => _start, _ => _inTerminal, _ => _tab is { } status ? new ChatTab(status, null) : null, _log, folder => folder != _gone);
    }

    private Task MoveAsync(bool hasTab = true) => _move.ContinueAsync("a", _shop, hasTab, Folders, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Continue_here_closes_the_tab_then_starts_the_chat_with_its_conversation()
    {
        await MoveAsync();

        _hosted.Asked.ShouldBe(["close a in Shop", @"continue a in C:\shop [C:\shelf]"]);
    }

    [Fact]
    public async Task A_chat_started_in_a_worktree_is_continued_in_the_folder_it_began_in()
    {
        _start = new ConversationStart(Listed: true, @"C:\shop-worktree");

        await MoveAsync();

        _hosted.Asked[^1].ShouldBe(@"continue a in C:\shop-worktree [C:\shop, C:\shelf]");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_a_tab_to_close_it_is_only_started(bool vsCodeIsClosed)
    {
        _closeFails = vsCodeIsClosed
            ? new VsCodeNotOpenException("Shop's VS Code is not open.")
            : new ChatNotInTabException("That chat is not open in a VS Code tab.");

        await MoveAsync(hasTab: vsCodeIsClosed);

        _hosted.Asked.ShouldBe([@"continue a in C:\shop [C:\shelf]"]);
        await _vsCode.Received(1).CloseAsync("a", vsCodeIsClosed ? _shop : null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_tab_that_does_not_close_leaves_all_as_it_was()
    {
        _closeFails = new YardActionException("VS Code did not close the chat: no.");

        (await Should.ThrowAsync<YardActionException>(MoveAsync())).Message.ShouldBe("VS Code did not close the chat: no.");

        _hosted.Asked.ShouldBeEmpty();
        _hosted.Has("a").ShouldBeFalse();
    }

    [Theory]
    [InlineData(ChatTabStatus.Busy, false, "This chat is at work in VS Code. You can continue it here once it is done.")]
    [InlineData(ChatTabStatus.Waiting, false, "This chat waits for your answer in VS Code.")]
    [InlineData(null, true, "This chat runs in a terminal. Close it there to continue it here.")]
    public async Task A_chat_that_began_to_work_meanwhile_is_not_cut_off(ChatTabStatus? tab, bool inTerminal, string why)
    {
        (_tab, _inTerminal) = (tab, inTerminal);

        (await Should.ThrowAsync<YardActionException>(MoveAsync())).Message.ShouldBe(why);

        _hosted.Asked.ShouldBeEmpty();
    }

    /// <summary>#548: a worktree is taken away once its work is merged. Taken over all the same, the chat stood on the list and never ran.</summary>
    [Fact]
    public async Task One_whose_folder_is_gone_stays_where_it_is()
    {
        (_start, _gone) = (new ConversationStart(Listed: true, @"C:\shop-worktree"), @"C:\shop-worktree");

        (await Should.ThrowAsync<YardActionException>(MoveAsync())).Message.ShouldBe(@"The folder it worked in, C:\shop-worktree, no longer exists, so it can only be read.");

        _hosted.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task One_whose_conversation_was_deleted_is_not_begun_anew_but_one_nothing_was_said_in_yet_is()
    {
        (_start, _tab) = (null, null);
        (await Should.ThrowAsync<YardActionException>(MoveAsync(hasTab: false))).Message.ShouldBe("Its conversation could not be found or read on this PC.");
        _hosted.Asked.ShouldBeEmpty();

        await MoveAsync(hasTab: true);
        _hosted.Asked[^1].ShouldBe(@"continue a in C:\shop [C:\shelf]");
    }

    [Fact]
    public async Task What_nobody_expected_is_logged_and_said()
    {
        _hosted.On = _ => throw new IOException("disk full");

        (await Should.ThrowAsync<YardActionException>(MoveAsync())).Message.ShouldBe("The chat could not be moved. The log says why.");

        _log.Entries.ShouldNotBeEmpty();
    }
}
