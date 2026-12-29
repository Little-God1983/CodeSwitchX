using CodeSwitchX.Core.Persistence;

namespace CodeSwitchX.Data.Tests;

/// <summary>#530: the chats that run in CodeSwitchX, through a restart.</summary>
public class HostedChatStoreTests : IAsyncLifetime
{
    private readonly SqliteFixture _db = new();
    private IHostedChatStore _store = null!;
    private readonly DateTimeOffset _now = new(2026, 12, 29, 12, 0, 0, 123, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _db.InitializeAsync();
        _store = _db.Get<IHostedChatStore>();
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task A_chat_comes_back_after_a_restart()
    {
        var chat = new HostedChatRecord
        {
            SessionId = "a", WorkspaceId = Guid.NewGuid(), Folder = @"C:\lamp", OtherFolders = """["C:\\shade"]""", Model = "haiku", Effort = "high", AddedAt = _now, Draft = "And then", BeganHere = true,
        };
        await _store.SaveAsync(chat, Ct);
        await _store.SaveAsync(new HostedChatRecord { SessionId = "b", WorkspaceId = Guid.NewGuid(), Folder = @"C:\door", AddedAt = _now.AddMinutes(-1) }, Ct);

        var kept = await _store.LoadAsync(Ct);

        kept.Select(c => c.SessionId).ShouldBe(["b", "a"], "in the order they came");
        kept[1].ShouldBeEquivalentTo(chat);
    }

    [Fact]
    public async Task A_draft_is_kept()
    {
        var chat = new HostedChatRecord { SessionId = "a", Folder = @"C:\lamp", AddedAt = _now };
        await _store.SaveAsync(chat, Ct);

        await _store.SaveDraftAsync("a", "Make it brighter", Ct);
        await _store.SaveAsync(new HostedChatRecord { SessionId = "a", Folder = @"C:\lamp2", AddedAt = _now }, Ct);

        var kept = (await _store.LoadAsync(Ct)).ShouldHaveSingleItem();
        (kept.Draft, kept.Folder).ShouldBe(("Make it brighter", @"C:\lamp2"), "what is said of the chat is new, what the user wrote stays");

        await _store.SaveDraftAsync("a", null, Ct);
        (await _store.LoadAsync(Ct)).Single().Draft.ShouldBeNull();
        await _store.SaveDraftAsync("gone", "x", Ct);
        (await _store.LoadAsync(Ct)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_chat_taken_off_the_list_is_gone()
    {
        await _store.SaveAsync(new HostedChatRecord { SessionId = "a", Folder = @"C:\lamp", AddedAt = _now }, Ct);

        await _store.RemoveAsync("a", Ct);
        await _store.RemoveAsync("a", Ct);

        (await _store.LoadAsync(Ct)).ShouldBeEmpty();
    }
}
