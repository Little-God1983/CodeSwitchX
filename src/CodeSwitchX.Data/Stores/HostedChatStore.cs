using CodeSwitchX.Core.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CodeSwitchX.Data.Stores;

public sealed class HostedChatStore : IHostedChatStore
{
    private readonly IDbContextFactory<CodeSwitchXDbContext> _factory;

    public HostedChatStore(IDbContextFactory<CodeSwitchXDbContext> factory)
    {
        _factory = factory;
    }

    public async Task<IReadOnlyList<HostedChatRecord>> LoadAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.HostedChats.AsNoTracking().OrderBy(c => c.AddedAt).ToListAsync(ct);
    }

    public async Task SaveAsync(HostedChatRecord chat, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        // A look, then a write: the app's list is the one caller and does one thing with a chat at a time.
        if (await db.HostedChats.AnyAsync(c => c.SessionId == chat.SessionId, ct))
        {
            db.HostedChats.Update(chat).Property(c => c.Draft).IsModified = false;
        }
        else
        {
            db.HostedChats.Add(chat);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task SaveDraftAsync(string sessionId, string? draft, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.HostedChats.Where(c => c.SessionId == sessionId).ExecuteUpdateAsync(set => set.SetProperty(c => c.Draft, draft), ct);
    }

    public async Task RemoveAsync(string sessionId, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        await db.HostedChats.Where(c => c.SessionId == sessionId).ExecuteDeleteAsync(ct);
    }
}
