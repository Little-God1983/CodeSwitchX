using CodeSwitchX.Chats;
using CodeSwitchX.Chats.Protocol;
using CodeSwitchX.Core.Messaging;
using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Sessions;
using CodeSwitchX.Core.Workspaces;
using CodeSwitchX.Hosting.VsCode;
using CodeSwitchX.Telemetry;
using CodeSwitchX.UI.Raven;
using CodeSwitchX.UI.Yard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace CodeSwitchX.UI.Tests.Yard;

/// <summary>#530: a chat that runs in CodeSwitchX has its row until the user closes it.</summary>
public sealed class HostedTileTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));
    private readonly EventBus _bus = new(NullLogger<EventBus>.Instance);
    private readonly IWorkspaceStore _store = Substitute.For<IWorkspaceStore>();
    private readonly IVsCodeOpenTabs _vsCode = Substitute.For<IVsCodeOpenTabs>();
    private readonly IYardDialogs _dialogs = Substitute.For<IYardDialogs>();
    private readonly FakeHostedChats _hosted = new();
    private readonly Dictionary<string, TabConversation> _conversations = [];
    private readonly Workspace _app = new() { Name = "App", RootPath = @"c:\repo\app" };
    private readonly Workspace _shop = new() { Name = "Shop", RootPath = @"c:\repo\shop" };
    private readonly YardViewModel _yard;

    public HostedTileTests()
    {
        _store.GetTracksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Track>>([]));
        _store.GetAllAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<Workspace>>([_app, _shop]));
        VsCodeLists();
        var resolver = new WorkspaceResolver();
        var engine = new SessionEngine(_bus, resolver, _time, NullLogger<SessionEngine>.Instance);
        var pricing = Substitute.For<IPricingProvider>();
        pricing.Pricing.Returns(PricingTable.Default);
        _yard = new YardViewModel(_store, new WorkspaceRegistry(_store, resolver, _bus), engine, pricing, new GitInspector((_, _, _) => Task.FromResult<string?>(null)),
            _bus, new ImmediateDispatcher(), _time, NullLogger<YardViewModel>.Instance, _vsCode, _conversations.GetValueOrDefault, dialogs: _dialogs, hosted: _hosted);
    }

    private DateTimeOffset Now => _time.GetUtcNow();

    private WorkspaceTileViewModel App => _yard.FindTile(_app.Id)!;

    [Fact]
    public async Task A_hosted_chat_has_a_row_before_a_word_was_said()
    {
        await _yard.InitializeAsync(CancellationToken.None);

        _hosted.Put(Chat("a"));

        var row = App.Chats.ShouldHaveSingleItem();
        (row.SessionId, row.Title, row.State, row.NotRunning, row.IsHosted).ShouldBe(("a", "New chat", SessionState.Idle, false, true));
        _yard.FindTile(_shop.Id)!.Chats.ShouldBeEmpty();

        _hosted.Take("a");
        App.Chats.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_new_one_stands_first()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Says("old", SessionState.Idle, Now - TimeSpan.FromHours(1));

        _hosted.Put(Chat("a"));

        App.Chats.Select(c => c.SessionId).ShouldBe(["a", "old"], "it would be under the fold of a tile that shows few");
    }

    /// <summary>#548: closed by Raven, and opened again: nothing of it is newer than its closing.</summary>
    [Fact]
    public async Task One_that_was_closed_and_goes_on_has_its_title_and_stands_first()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        Says("old", SessionState.Idle, Now - TimeSpan.FromHours(1));
        Says("a", SessionState.Idle, Now - TimeSpan.FromDays(20));
        _yard.ForgetChat("a");
        App.Chats.ShouldHaveSingleItem().SessionId.ShouldBe("old");

        _hosted.Put(Chat("a"));
        Says("a", SessionState.Stale, Now - TimeSpan.FromDays(20));

        App.Chats.Select(c => c.Title).ShouldBe(["Lamp a", "Lamp old"]);
    }

    [Theory]
    [InlineData(SessionState.Idle)]
    [InlineData(SessionState.Stale)]
    [InlineData(SessionState.Ended)]
    [InlineData(SessionState.Errored)]
    public async Task It_has_one_whatever_state_its_process_left_it_in(SessionState state)
    {
        await _yard.InitializeAsync(CancellationToken.None);
        _hosted.Put(Chat("a"));
        Says("a", state, Now - TimeSpan.FromDays(4));
        _yard.HideIdleAfter = TimeSpan.FromHours(1);

        _yard.Tick(Now);

        var row = App.Chats.ShouldHaveSingleItem("nobody else lists it: hidden, it could not be found again");
        row.NotRunning.ShouldBeFalse();
    }

    [Fact]
    public async Task It_has_one_after_a_restart_of_the_app_days_later()
    {
        // The engine takes up the last day's chats only.
        _conversations["a"] = new TabConversation(Now - TimeSpan.FromDays(3), "Fix the lamp");
        _hosted.Put(Chat("a", Now - TimeSpan.FromDays(5)));

        await _yard.InitializeAsync(CancellationToken.None);

        var row = App.Chats.ShouldHaveSingleItem();
        (row.Title, row.State, row.NotRunning, row.LastTurnAt).ShouldBe(("Fix the lamp", SessionState.Idle, false, Now - TimeSpan.FromDays(3)));
    }

    [Fact]
    public async Task One_VS_Code_still_lists_has_one_row_as_a_hosted_one()
    {
        VsCodeLists(new OpenChatTab("a", "Its tab"));
        _hosted.Put(Chat("a"));

        await _yard.InitializeAsync(CancellationToken.None);

        App.Chats.ShouldHaveSingleItem().NotRunning.ShouldBeFalse();
    }

    [Fact]
    public async Task One_that_waits_and_is_not_heard_of_yet_shows_so()
    {
        await _yard.InitializeAsync(CancellationToken.None);

        _hosted.Put(Chat("a") with { Status = FakeHostedChats.Status("a", HostedState.Waiting) });

        App.Chats.ShouldHaveSingleItem().State.ShouldBe(SessionState.Waiting);
    }

    [Fact]
    public async Task A_chat_of_VS_Codes_shows_as_before()
    {
        VsCodeLists(new OpenChatTab("v", "Its tab"));
        _hosted.Put(Chat("a"));

        await _yard.InitializeAsync(CancellationToken.None);

        var row = App.Chats.Single(c => c.SessionId == "v");
        (row.Title, row.NotRunning, row.IsHosted).ShouldBe(("Its tab", true, false));
    }

    [Fact]
    public async Task A_removed_workspace_closes_its_chats()
    {
        await _yard.InitializeAsync(CancellationToken.None);
        _hosted.Put(Chat("a"));

        await _yard.UnregisterAsync(_app.Id);

        _hosted.Asked.ShouldBe(["close a"]);
        _dialogs.DidNotReceiveWithAnyArgs().Confirm(default!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task With_a_chat_at_work_it_is_asked_first(bool yes)
    {
        await _yard.InitializeAsync(CancellationToken.None);
        _hosted.Put(Chat("a") with { Status = FakeHostedChats.Status("a", HostedState.Working) });
        _hosted.Put(Chat("b"));
        Says("a", SessionState.Working, Now);
        _dialogs.Confirm("The \"Lamp a\" chat is still working in CodeSwitchX. Removing App stops it. Remove App anyway?").Returns(yes);

        await _yard.UnregisterAsync(_app.Id);

        _dialogs.ReceivedWithAnyArgs(1).Confirm(default!);
        _hosted.Has("a").ShouldBe(!yes);
        (_yard.FindTile(_app.Id) is null).ShouldBe(yes);
    }

    private HostedChat Chat(string id, DateTimeOffset? addedAt = null) => new(id, _app.Id, _app.RootPath, addedAt ?? Now, null);

    private void Says(string id, SessionState state, DateTimeOffset at) => _bus.Publish(new SessionChanged(null, new SessionSnapshot
    {
        SessionId = id, WorkspaceId = _app.Id, State = state, StartedAt = at, LastEventAt = at, StateSince = at, Title = $"Lamp {id}",
    }));

    private void VsCodeLists(params OpenChatTab[] tabs) => _vsCode.Read(Arg.Any<IReadOnlyList<Workspace>>())
        .Returns(new Dictionary<Guid, OpenChatTabs> { [_app.Id] = new(Now, tabs) });
}
