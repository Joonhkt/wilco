using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Proxy to read, password decrypted: never leaves the API nor goes into a log (<see cref="ToString" /> masks it).</summary>
internal sealed record ReverseProxyTarget(ReverseProxyDto Proxy, string? Secret)
{
    public override string ToString() =>
        $"{nameof(ReverseProxyTarget)} {{ Id = {Proxy.Id}, Name = {Proxy.Name}, Kind = {Proxy.Kind}, Address = {Proxy.Address}, " +
        $"Username = {Proxy.Username}, Secret = {(string.IsNullOrEmpty(Secret) ? "(vide)" : "***")} }}";
}

/// <summary>Proxies of the Reverse proxy page (requests already validated by the service), password encrypted in the database.</summary>
internal interface IReverseProxyStore
{
    Task<IReadOnlyList<ReverseProxyDto>> GetAllAsync(CancellationToken ct);
    Task<IReadOnlyList<ReverseProxyTarget>> GetTargetsAsync(CancellationToken ct);

    /// <summary>
    ///     Creates (<paramref name="id" /> null) or replaces a proxy; empty password: the saved one is kept; null if the proxy does not exist. The host key of
    ///     the request takes the place of the retained one: the service gives only one that was compared.
    /// </summary>
    Task<ReverseProxyDto?> SaveAsync(string? id, ReverseProxyRequest request, string by, CancellationToken ct);

    Task<ReverseProxyDto?> DeleteAsync(string id, CancellationToken ct);

    /// <summary>Its password leaves the vault and the database, the rest stays.</summary>
    Task ForgetSecretAsync(string id, CancellationToken ct);

    /// <summary>Remembers the SSH host key seen at the first reading (never over another one).</summary>
    Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct);
}

internal sealed class ReverseProxyStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, TimeProvider time) : IReverseProxyStore
{
    public async Task<IReadOnlyList<ReverseProxyDto>> GetAllAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return Ordered((await db.ReverseProxies.AsNoTracking().ToListAsync(ct)).Select(ToDto));
    }

    public async Task<IReadOnlyList<ReverseProxyTarget>> GetTargetsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.ReverseProxies.AsNoTracking().ToListAsync(ct);
        return rows.Select(r => new ReverseProxyTarget(ToDto(r), Decrypt(r.Id, r.Secret)))
            .OrderBy(t => t.Proxy.Kind).ThenBy(t => t.Proxy.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<ReverseProxyDto?> SaveAsync(string? id, ReverseProxyRequest request, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = id is null ? null : await db.ReverseProxies.FindAsync([id], ct);
        if (id is not null && row is null)
            return null;
        if (row is null)
        {
            row = new ReverseProxyRow { Id = Guid.NewGuid().ToString("N"), Name = "", Kind = "", Address = "" };
            db.ReverseProxies.Add(row);
        }

        var haProxy = request.Kind == ReverseProxyKind.HaProxy;
        var address = request.Address.Trim();
        var username = TextRules.NullIfBlank(request.Username);
        var port = haProxy ? request.Port : null;
        // Other server (address, port, account or type changed): its host key will be retained again at the next reading.
        if (row.Address != address || row.Port != port || row.Username != username || row.Kind != request.Kind.ToString())
            (row.HostKey, row.HostKeyPinnedAt) = (null, null);
        if (request.HostKey is { } compared)
            (row.HostKey, row.HostKeyPinnedAt) = (compared, time.GetUtcNow());
        row.Name = request.Name.Trim();
        row.Kind = request.Kind.ToString();
        row.Address = address;
        row.Port = port;
        row.Username = username;
        row.ConfigPath = haProxy ? TextRules.NullIfBlank(request.ConfigPath) ?? ReverseProxySites.DefaultConfigPath : null;
        row.Note = TextRules.NullIfBlank(request.Note);
        row.SkipTlsVerification = !haProxy && request.SkipTlsVerification;
        // Password in the connector vault: empty column, except in rollback to a version without a vault.
        Action? vault = null;
        if (haProxy || username is null)
        {
            vault = () => secrets.Effacer(SecretsIntegrations.ReverseProxies, row.Id);
            row.Secret = null;
        }
        else if (!string.IsNullOrEmpty(request.Secret))
        {
            vault = () => secrets.Ecrire(SecretsIntegrations.ReverseProxies, row.Id, request.Secret);
            row.Secret = secrets.Colonne(request.Secret);
        }
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = by;
        await db.SaveWithVaultAsync(vault, ct);
        return ToDto(row);
    }

    public async Task<ReverseProxyDto?> DeleteAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ReverseProxies.FindAsync([id], ct);
        if (row is null)
            return null;
        db.ReverseProxies.Remove(row);
        await db.SaveChangesAsync(ct);
        secrets.Effacer(SecretsIntegrations.ReverseProxies, row.Id);
        return ToDto(row);
    }

    public async Task ForgetSecretAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.ReverseProxies.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Secret, (string?)null), ct) > 0)
            secrets.Effacer(SecretsIntegrations.ReverseProxies, id);
    }

    public async Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        // Only while empty, in one statement: of two first connections at once, the first key stays.
        await db.ReverseProxies.Where(r => r.Id == id && r.HostKey == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.HostKey, fingerprint).SetProperty(r => r.HostKeyPinnedAt, now), ct);
    }

    /// <summary>Traefik first, then HAProxy, each by name.</summary>
    private static List<ReverseProxyDto> Ordered(IEnumerable<ReverseProxyDto> proxies) =>
        proxies.OrderBy(p => p.Kind).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Decrypted password; null if there is none or if it can no longer be decrypted (master key changed).</summary>
    private string? Decrypt(string id, string? secret)
    {
        try
        {
            return secrets.Lire(SecretsIntegrations.ReverseProxies, id, secret);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }


    private static ReverseProxyDto ToDto(ReverseProxyRow row) => new()
    {
        Id = row.Id, Name = row.Name, Kind = Enum.TryParse<ReverseProxyKind>(row.Kind, out var kind) ? kind : ReverseProxyKind.Traefik, Address = row.Address,
        Port = row.Port, Username = row.Username, HasSecret = row.Secret is not null, ConfigPath = row.ConfigPath, Note = row.Note,
        SkipTlsVerification = row.SkipTlsVerification, HostKey = row.HostKey, UpdatedAt = row.UpdatedAt, UpdatedBy = row.UpdatedBy
    };
}
