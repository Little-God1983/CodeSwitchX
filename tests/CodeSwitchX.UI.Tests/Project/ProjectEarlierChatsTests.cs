using CodeSwitchX.Chats;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Core.Yard;
using CodeSwitchX.Tests;
using CodeSwitchX.UI.Infrastructure;
using CodeSwitchX.UI.Project;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Project;

/// <summary>"Earlier chats" of the project on screen (#548).</summary>
public sealed class ProjectEarlierChatsTests : IDisposable
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
    private readonly OneAtATimeDispatcher _ui = new();
    private int _posts;
    private ConversationStart? _began = new(Listed: true, @"c:\repo\shop");
    private readonly FakeHostedChats _hosted = new();
    private readonly ISessionStore _store = Substitute.For<ISessionStore>();
    private readonly WorkspaceTileViewModel _shop = new(new Workspace { Name = "Shop", RootPath = @"c:\repo\shop" }, null!);
    private readonly WorkspaceTileViewModel _harbor = new(new Workspace { Name = "Harbor", RootPath = @"c:\repo\harbor" }, null!);
    private readonly ChatAsks _asks;
    private readonly ProjectViewModel _project;

    public ProjectEarlierChatsTests()
    {
        _asks = new ChatAsks(new EventBus(NullLogger<EventBus>.Instance), _time);
        _project = new ProjectViewModel(id => new ChatViewModel(id, new ConversationFile(() => null), _ => false, _ui, _time, NullLogger<ChatViewModel>.Instance), _asks, new Counting(this), _hosted,
            time: _time, move: new ChatMove(Substitute.For<IVsCodeChats>(), _hosted, _ => _began, _ => false, _ => null, NullLogger<ChatMove>.Instance, _ => true),
            earlier: new EarlierChats(_store, _hosted, _ => true)) { IsOnScreen = true };
        Has(_shop, ("lamp", "Fix the lamp that flickers", 1), ("sign", "Paint the sign", 30));
        Has(_harbor, ("boat", "Count the boats", 2));
        _project.Show(_shop, null);
    }

    public void Dispose()
    {
        _ui.Post(_project.Clear);
        _asks.Dispose();
        _ui.Failure?.Throw();
    }

    /// <summary>Counts what the project posted, once it has run.</summary>
    private sealed class Counting(ProjectEarlierChatsTests test) : IUiDispatcher
    {
        public void Post(Action action) => test._ui.Post(() =>
        {
            action();
            Interlocked.Increment(ref test._posts);
        });

        public void Post<T>(Action<T> action, T state) => Post(() => action(state));
    }

    private EarlierChatsViewModel Earlier => _project.Earlier;

    private void Has(WorkspaceTileViewModel tile, params (string Id, string Title, int DaysAgo)[] chats) =>
        _store.GetConversationsOfAsync(tile.Id, Arg.Any<CancellationToken>())
            .Returns([.. chats.Select(c => new EarlierChat(c.Id, c.Title, tile.Id, _time.GetUtcNow().AddDays(-c.DaysAgo), c.Id + ".jsonl"))]);

    private Task ShowsAsync(params string[] ids) => Patience.Shared.UntilAsync(() => Earlier.Rows.Select(r => r.Chat.Id).SequenceEqual(ids) && Earlier.Message != EarlierChatsViewModel.Looking);

    [Fact]
    public async Task Opened_it_lists_the_projects_earlier_chats_by_title_and_age()
    {
        Earlier.Rows.ShouldBeEmpty();
        await _store.DidNotReceive().GetConversationsOfAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());

        _ui.Post(() => Earlier.IsOpen = true);

        await ShowsAsync("lamp", "sign");
        Earlier.Rows.Select(r => (r.Title, r.Age)).ShouldBe([("Fix the lamp that flickers", "1d 0h"), ("Paint the sign", "30d 0h")]);
        Earlier.Message.ShouldBeNull();
    }

    [Fact]
    public async Task It_is_searched_by_words_and_says_when_none_fits()
    {
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("lamp", "sign");

        _ui.Post(() => Earlier.Search = "SIGN paint");
        Earlier.Rows.ShouldHaveSingleItem().Chat.Id.ShouldBe("sign");
        _ui.Post(() => Earlier.Search = "boat");
        Earlier.Rows.ShouldBeEmpty();
        Earlier.Message.ShouldBe(EarlierChatsViewModel.NoneFits);

        _ui.Post(() => Earlier.Search = "");
        Earlier.Rows.Count.ShouldBe(2);
        Earlier.Message.ShouldBeNull();
    }

    [Fact]
    public async Task One_whose_conversation_was_deleted_meanwhile_says_so_and_leaves_the_list()
    {
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("lamp", "sign");
        _ui.Post(() => Earlier.Rows[0].OpenCommand.Execute(null));
        _began = null;
        Has(_shop, ("sign", "Paint the sign", 30));

        _ui.Post(() => _project.ContinueHereCommand.Execute(null));

        await ShowsAsync("sign");
        _project.Footer.ShouldBe("Its conversation could not be found or read on this PC.");
        _hosted.Has("lamp").ShouldBeFalse();
    }

    /// <summary>A click whose press and release fall on either side of a new list would do nothing.</summary>
    [Fact]
    public async Task What_the_chats_of_the_app_do_leaves_the_list_as_it_is()
    {
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("lamp", "sign");
        var rows = Earlier.Rows;
        _store.ClearReceivedCalls();

        _hosted.Put(new HostedChat("crane", _shop.Id, @"c:\repo\shop", _time.GetUtcNow(), FakeHostedChats.Status("crane")));
        _hosted.Show(FakeHostedChats.Status("crane"));
        await _store.DidNotReceive().GetConversationsOfAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>());

        var posts = Volatile.Read(ref _posts);
        _ui.Post(Earlier.Refresh);
        await Patience.Shared.UntilAsync(() => Volatile.Read(ref _posts) > posts);
        Earlier.Rows.ShouldBeSameAs(rows, "nothing came to it or left it");
    }

    [Fact]
    public async Task Typed_into_while_it_still_looks_or_after_it_failed_it_does_not_say_that_there_are_none()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<EarlierChat>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.GetConversationsOfAsync(_shop.Id, Arg.Any<CancellationToken>()).Returns(slow.Task);
        _ui.Post(() => Earlier.IsOpen = true);
        _ui.Post(() => Earlier.Search = "lamp");
        Earlier.Message.ShouldBe(EarlierChatsViewModel.Looking);

        slow.SetException(new InvalidOperationException("locked"));
        await Patience.Shared.UntilAsync(() => Earlier.Message == EarlierChatsViewModel.Failed);
        _ui.Post(() => Earlier.Search = "sign");
        Earlier.Message.ShouldBe(EarlierChatsViewModel.Failed);
    }

    [Fact]
    public async Task What_was_typed_while_it_looked_narrows_what_it_finds()
    {
        _ui.Post(() =>
        {
            Earlier.IsOpen = true;
            Earlier.Search = "sign";
        });

        await ShowsAsync("sign");
    }

    /// <summary>Raven opened it again (#548): the list it is on is the project's own now.</summary>
    [Fact]
    public async Task Shown_at_a_chat_that_runs_here_the_list_of_chats_is_back()
    {
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("lamp", "sign");
        await _hosted.ContinueAsync("lamp", _shop.Id, @"c:\repo\shop", [], TestContext.Current.CancellationToken);

        _ui.Post(() => _project.Show(_shop, "lamp"));

        Earlier.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public async Task A_project_without_any_says_so()
    {
        Has(_shop);

        _ui.Post(() => Earlier.IsOpen = true);

        await Patience.Shared.UntilAsync(() => Earlier.Message == EarlierChatsViewModel.None);
    }

    [Fact]
    public async Task What_cannot_be_read_is_said()
    {
        _store.GetConversationsOfAsync(_shop.Id, Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<EarlierChat>>(new InvalidOperationException("locked")));

        _ui.Post(() => Earlier.IsOpen = true);

        await Patience.Shared.UntilAsync(() => Earlier.Message == EarlierChatsViewModel.Failed);
    }

    [Fact]
    public async Task Another_project_closes_it_and_does_not_get_what_was_still_being_read()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<EarlierChat>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.GetConversationsOfAsync(_shop.Id, Arg.Any<CancellationToken>()).Returns(slow.Task);
        _ui.Post(() => Earlier.IsOpen = true);

        _ui.Post(() => _project.Show(_harbor, null));
        Earlier.IsOpen.ShouldBeFalse();
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("boat");
        var before = Volatile.Read(ref _posts);
        slow.SetResult([new EarlierChat("lamp", "Fix the lamp", _shop.Id, _time.GetUtcNow(), "lamp.jsonl")]);

        await Patience.Shared.UntilAsync(() => Volatile.Read(ref _posts) > before);
        Earlier.Rows.ShouldHaveSingleItem().Chat.Id.ShouldBe("boat");
    }

    [Fact]
    public async Task A_click_shows_the_chat_and_nothing_of_it_runs()
    {
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("lamp", "sign");

        _ui.Post(() => Earlier.Rows[0].OpenCommand.Execute(null));

        _project.ChatId.ShouldBe("lamp");
        Earlier.Rows.Select(r => r.IsShown).ShouldBe([true, false]);
        _hosted.Has("lamp").ShouldBeFalse();
        _project.CanContinueHere.ShouldBeTrue();
        _project.Footer.ShouldBe("This chat is closed. Continue it here to write again.");
        Earlier.IsOpen.ShouldBeTrue("the next one may be the one looked for");
    }

    [Fact]
    public async Task Gone_on_with_it_runs_here_and_the_list_of_chats_is_back()
    {
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("lamp", "sign");
        _ui.Post(() => Earlier.Rows[0].OpenCommand.Execute(null));

        _ui.Post(() => _project.ContinueHereCommand.Execute(null));

        await Patience.Shared.UntilAsync(() => _hosted.Has("lamp") && !Earlier.IsOpen);
        _project.ChatId.ShouldBe("lamp");
    }

    [Fact]
    public async Task A_chat_that_is_closed_or_comes_onto_the_list_meanwhile_moves()
    {
        _ui.Post(() => _shop.Chats.Add(new ChatRowViewModel("lamp")));
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("sign");

        _ui.Post(() => _shop.Chats.RemoveAt(0));
        await ShowsAsync("lamp", "sign");

        _ui.Post(() => _shop.Chats.Add(new ChatRowViewModel("sign")));
        await ShowsAsync("lamp");
    }

    [Fact]
    public async Task A_new_chat_brings_the_list_of_chats_back()
    {
        _ui.Post(() => Earlier.IsOpen = true);
        await ShowsAsync("lamp", "sign");

        _ui.Post(() => _project.NewChatCommand.Execute(null));

        await Patience.Shared.UntilAsync(() => !Earlier.IsOpen);
    }
}
