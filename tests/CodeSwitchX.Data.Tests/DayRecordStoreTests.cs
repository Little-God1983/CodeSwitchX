using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchX.Data.Tests;

/// <summary>#536: the record of the days in the database.</summary>
public sealed class DayRecordStoreTests : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 30, 9, 14, 0, TimeSpan.Zero);

    private readonly SqliteFixture _db = new();
    private IDayRecordStore _store = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _db.InitializeAsync();
        _store = _db.Get<IDayRecordStore>();
    }

    public ValueTask DisposeAsync() => _db.DisposeAsync();

    [Fact]
    public async Task Lines_come_back_whole_and_in_the_order_of_the_day()
    {
        var turn = new DayLine(At, DayLineKind.Turn, Guid.NewGuid(), "Atlas", "a1", "the fix is in") { About = "the lamp", Asked = "Fix it" };
        var decided = new DayLine(At.AddHours(-1), DayLineKind.Decided, null, "", null, "the old timer goes\nfor good " + new string('x', 5000));

        await _store.AddAsync(turn, Ct);
        await _store.AddAsync(decided, Ct);

        (await _store.LoadAsync(Ct)).ShouldBe([decided, turn]);
    }

    [Fact]
    public async Task Old_lines_go()
    {
        var line = new DayLine(At, DayLineKind.Sent, null, "Atlas", "a1", "Go.");
        await _store.AddAsync(line with { At = At.AddDays(-31) }, Ct);
        await _store.AddAsync(line, Ct);

        await _store.PruneAsync(At.AddDays(-30), Ct);

        (await _store.LoadAsync(Ct)).ShouldBe([line]);
    }

    [Fact]
    public async Task A_day_is_deleted_from_its_beginning_to_the_next_one_s()
    {
        var line = new DayLine(At, DayLineKind.Sent, null, "Atlas", "a1", "Go.");
        DayLine[] all = [line with { At = At.AddDays(-1).AddTicks(-1) }, line with { At = At.AddDays(-1) }, line with { At = At.AddTicks(-1) }, line];
        foreach (var one in all)
        {
            await _store.AddAsync(one, Ct);
        }

        await _store.DeleteAsync(At.AddDays(-1), At, Ct);

        (await _store.LoadAsync(Ct)).ShouldBe([all[0], all[3]]);
    }

    /// <summary>In another time zone the days overlap: the mark of the one before may stand in this one (#537).</summary>
    [Fact]
    public async Task The_mark_of_a_deleted_day_is_not_deleted_with_another()
    {
        var mark = new DayLine(At.AddHours(-3), DayLineKind.Deleted, null, "", null, "2026-12-28");
        await _store.AddAsync(mark, Ct);

        await _store.DeleteAsync(At.AddDays(-1), At, Ct);

        (await _store.LoadAsync(Ct)).ShouldBe([mark]);
    }

    [Fact]
    public async Task A_kind_of_a_later_version_is_left_out()
    {
        await _store.AddAsync(new DayLine(At, DayLineKind.Sent, null, "Atlas", "a1", "Go."), Ct);
        await _store.AddAsync(new DayLine(At, DayLineKind.Open, null, "Atlas", null, "which"), Ct);
        await using (var db = await _db.Get<IDbContextFactory<CodeSwitchXDbContext>>().CreateDbContextAsync(Ct))
        {
            await db.Database.ExecuteSqlRawAsync("UPDATE DayLines SET Kind = 'Dreamt' WHERE Text = 'Go.'", Ct);
        }

        (await _store.LoadAsync(Ct)).ShouldHaveSingleItem().Text.ShouldBe("which");
    }
}
