using CodeSwitchX.Core.Persistence;
using CodeSwitchX.Core.Yard;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchX.Data.Stores;

public sealed class ChatLedgerStore : IChatLedgerStore
{
    /// <summary>The kinds this version knows.</summary>
    private static readonly LedgerKind[] Kinds = Enum.GetValues<LedgerKind>();

    private readonly IDbContextFactory<CodeSwitchXDbContext> _factory;

    public ChatLedgerStore(IDbContextFactory<CodeSwitchXDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<IReadOnlyList<ChatLedgerEntry>> LoadAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        // A kind a later version wrote is none of these, and reading its row would throw: the database leaves it out.
        var rows = await db.ChatLedger.AsNoTracking().Where(r => Kinds.Contains(r.Kind)).ToListAsync(ct);
        return [.. rows.Select(r => r.ToEntry())];
    }

    public async Task SaveAsync(ChatLedgerEntry entry, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var row = LedgerRecord.FromEntry(entry);
        // A look, then a write: the ledger is the one caller and saves one entry after another, so no two first saves of a chat
        // race for its row, as two of a setting could (SettingsStore.SetAsync). The row there is not read: its kind may be a
        // later version's.
        if (await db.ChatLedger.AnyAsync(r => r.SessionId == row.SessionId, ct))
        {
            db.ChatLedger.Update(row);
        }
        else
        {
            db.ChatLedger.Add(row);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task PruneAsync(DateTimeOffset olderThan, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.ChatLedger.Where(r => r.At < olderThan).ExecuteDeleteAsync(ct);
    }
}
