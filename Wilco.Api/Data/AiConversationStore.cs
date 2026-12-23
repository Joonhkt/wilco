using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Conversations of "Explain": always read and erased by their author only.</summary>
internal interface IAiConversationStore
{
    Task<long> AddAsync(AiConversationRow row, CancellationToken ct);

    /// <summary>The conversation if it belongs to <paramref name="ownerId" />; null otherwise.</summary>
    Task<AiConversationRow?> GetAsync(long id, string ownerId, CancellationToken ct);

    Task UpdateAsync(AiConversationRow row, CancellationToken ct);

    /// <summary>Most recent first, <paramref name="max" /> at most.</summary>
    Task<IReadOnlyList<AiConversationRow>> ListAsync(string ownerId, int max, CancellationToken ct);

    Task<bool> DeleteAsync(long id, string ownerId, CancellationToken ct);

    Task<int> DeleteAllAsync(string ownerId, CancellationToken ct);

    /// <summary>Erases those that have not moved since <paramref name="before" /> (all people).</summary>
    Task<int> PurgeAsync(DateTimeOffset before, CancellationToken ct);
}

internal sealed class AiConversationStore(IDbContextFactory<WilcoDbContext> contexts) : IAiConversationStore
{
    public async Task<long> AddAsync(AiConversationRow row, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.AiConversations.Add(row);
        await db.SaveChangesAsync(ct);
        return row.Id;
    }

    public async Task<AiConversationRow?> GetAsync(long id, string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AiConversations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OwnerId == ownerId, ct);
    }

    public async Task UpdateAsync(AiConversationRow row, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.AiConversations.Update(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AiConversationRow>> ListAsync(string ownerId, int max, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AiConversations.AsNoTracking().Where(x => x.OwnerId == ownerId).OrderByDescending(x => x.CreatedAt).Take(max).ToListAsync(ct);
    }

    public async Task<bool> DeleteAsync(long id, string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AiConversations.Where(x => x.Id == id && x.OwnerId == ownerId).ExecuteDeleteAsync(ct) > 0;
    }

    public async Task<int> DeleteAllAsync(string ownerId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AiConversations.Where(x => x.OwnerId == ownerId).ExecuteDeleteAsync(ct);
    }

    public async Task<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.AiConversations.Where(x => x.UpdatedAt < before).ExecuteDeleteAsync(ct);
    }
}
