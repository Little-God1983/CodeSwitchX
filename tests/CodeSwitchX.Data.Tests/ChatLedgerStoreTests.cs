using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchX.Data.Tests;

/// <summary>#486: what every chat's last turn came to, through a restart.</summary>
public class ChatLedgerStoreTests : IAsyncLifetime
{
    private readonly SqliteFixture _db = new();
    private IChatLedgerStore _store = null!;
    private readonly DateTimeOffset _now = new(2026, 12, 22, 12, 0, 0, 123, TimeSpan.Zero);

    public async ValueTask InitializeAsync()
    {
        await _db.InitializeAsync();
        _store = _db.Get<IChatLedgerStore>();
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    private ChatLedgerEntry Entry(string id, DateTimeOffset? at = null) =>
        new(id, Guid.NewGuid(), LedgerKind.Finished, at ?? _now, "add a retry to the upload", "the retry backs off", "it asks whether to merge");

    [Fact]
    public async Task An_entry_comes_back_with_every_field()
    {
        var ct = TestContext.Current.CancellationToken;
        ChatLedgerEntry[] entries =
        [
            Entry("whole") with { Subject = "the upload that breaks overnight" },
            new("bare", null, LedgerKind.Stopped, _now.AddMinutes(1), null, null, null),
            new("failed", Guid.NewGuid(), LedgerKind.Failed, _now.AddMinutes(2), "run the tests", null, "it needs you to log in"),
            new("unseen", Guid.NewGuid(), LedgerKind.Unseen, _now.AddMinutes(-3), "publish the pages", "it is about to publish the pages", null),
        ];
        foreach (var entry in entries)
        {
            await _store.SaveAsync(entry, ct);
        }

        (await _store.LoadAsync(ct)).ShouldBe(entries, ignoreOrder: true);
    }

    [Fact]
    public async Task A_second_save_for_a_chat_replaces_the_first()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.SaveAsync(Entry("a"), ct);
        await _store.SaveAsync(Entry("b"), ct);
        var second = new ChatLedgerEntry("a", null, LedgerKind.Stopped, _now.AddMinutes(5), "write the docs", null, null);

        await _store.SaveAsync(second, ct);

        var kept = await _store.LoadAsync(ct);
        kept.Count.ShouldBe(2);
        kept.Single(e => e.SessionId == "a").ShouldBe(second, "what the first had and the second has not is gone too");
    }

    [Fact]
    public async Task Prune_drops_only_the_entries_of_turns_that_ended_before()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.SaveAsync(Entry("old", _now.AddDays(-31)), ct);
        await _store.SaveAsync(Entry("edge", _now.AddDays(-30)), ct);
        await _store.SaveAsync(Entry("new"), ct);

        await _store.PruneAsync(_now.AddDays(-30), ct);

        (await _store.LoadAsync(ct)).Select(e => e.SessionId).ShouldBe(["edge", "new"], ignoreOrder: true);
    }

    [Fact]
    public async Task A_row_of_a_kind_a_later_version_wrote_is_left_out_and_the_chat_s_next_turn_takes_its_place()
    {
        var ct = TestContext.Current.CancellationToken;
        await _store.SaveAsync(Entry("later"), ct);
        await _store.SaveAsync(Entry("known"), ct);
        await using (var db = await _db.Get<IDbContextFactory<CodeSwitchXDbContext>>().CreateDbContextAsync(ct))
        {
            (await db.Database.ExecuteSqlRawAsync("""UPDATE "ChatLedger" SET "Kind" = 'Paused' WHERE "SessionId" = 'later'""", ct)).ShouldBe(1);
        }

        (await _store.LoadAsync(ct)).Select(e => e.SessionId).ShouldBe(["known"]);

        var next = Entry("later", _now.AddMinutes(1));
        await _store.SaveAsync(next, ct);
        (await _store.LoadAsync(ct)).ShouldContain(next);
    }

    /// <summary>A teller that ran on: the row holds the start of what it said.</summary>
    [Fact]
    public async Task Texts_longer_than_their_columns_are_cut()
    {
        var ct = TestContext.Current.CancellationToken;
        var most = new string('a', LedgerRecord.MaxTextLength);
        await _store.SaveAsync(new ChatLedgerEntry("a", null, LedgerKind.Finished, _now, most, most + "b", new string('c', 5000)), ct);

        var kept = (await _store.LoadAsync(ct)).ShouldHaveSingleItem();

        kept.Asked.ShouldBe(most, "what fits is kept as it is");
        kept.Outcome.ShouldBe(most[..^1] + "…");
        kept.Ask.ShouldNotBeNull().Length.ShouldBe(LedgerRecord.MaxTextLength);
    }
}
