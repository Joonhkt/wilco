using Microsoft.EntityFrameworkCore;
using Wilco.Contrats;

namespace Wilco.Api.Data;

/// <summary>Passkey scopes revoked by the core, pending for a remote connector: in the database, until they end.</summary>
public interface IPasskeyRemoteRevocationStore
{
    /// <summary>Keeps these scopes for <paramref name="connecteur" /> (an already kept scope does not change).</summary>
    Task KeepAsync(string connecteur, IReadOnlyList<PorteeRevoquee> portees, CancellationToken ct);

    /// <summary>Scopes still to revoke on <paramref name="connecteur" />; those past their end are removed.</summary>
    Task<IReadOnlyList<PorteeRevoquee>> PendingAsync(string connecteur, CancellationToken ct);
}

/// <summary>In-memory store (tests, and core without a database): same contract as the database, lost on restart.</summary>
public sealed class PasskeyRemoteRevocationMemory(TimeProvider time) : IPasskeyRemoteRevocationStore
{
    private readonly Lock _Lock = new();
    private readonly Dictionary<(string Connecteur, string Id), DateTimeOffset> _Rows = [];

    public Task KeepAsync(string connecteur, IReadOnlyList<PorteeRevoquee> portees, CancellationToken ct)
    {
        lock (_Lock)
            foreach (var portee in portees)
                _Rows.TryAdd((connecteur, portee.Id), portee.Fin);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PorteeRevoquee>> PendingAsync(string connecteur, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        lock (_Lock)
        {
            foreach (var past in _Rows.Where(r => r.Value <= now).Select(r => r.Key).ToList())
                _Rows.Remove(past);
            return Task.FromResult<IReadOnlyList<PorteeRevoquee>>(
                [.. _Rows.Where(r => r.Key.Connecteur == connecteur).Select(r => new PorteeRevoquee(r.Key.Id, r.Value))]);
        }
    }
}

internal sealed class PasskeyRemoteRevocationStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IPasskeyRemoteRevocationStore
{
    /// <summary>
    ///     One row per scope, each inserted alone with "ON CONFLICT DO NOTHING": an already kept scope (even by a simultaneous call)
    ///     is ignored, the others of the batch are kept (one duplicate used to lose the whole batch).
    /// </summary>
    public async Task KeepAsync(string connecteur, IReadOnlyList<PorteeRevoquee> portees, CancellationToken ct)
    {
        if (portees.Count == 0)
            return;
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow().ToUniversalTime();
        foreach (var portee in portees.DistinctBy(p => p.Id))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO passkey_remote_revocations (connector_id, scope_id, ends_at, created_at)
                VALUES ({connecteur}, {portee.Id}, {portee.Fin.ToUniversalTime()}, {now})
                ON CONFLICT (connector_id, scope_id) DO NOTHING
                """, ct);
    }

    public async Task<IReadOnlyList<PorteeRevoquee>> PendingAsync(string connecteur, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.PasskeyRemoteRevocations.Where(r => r.EndsAt <= now).ExecuteDeleteAsync(ct);
        return await db.PasskeyRemoteRevocations.AsNoTracking().Where(r => r.ConnectorId == connecteur)
            .Select(r => new PorteeRevoquee(r.ScopeId, r.EndsAt)).ToListAsync(ct);
    }
}
