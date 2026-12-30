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
