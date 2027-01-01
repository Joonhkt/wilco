using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>Firewall to read, secret decrypted: never leaves the API nor goes into a log (<see cref="ToString" /> masks it).</summary>
internal sealed record FirewallTarget(
    string Id,
    string Name,
    string GatewayIp,
    FirewallKind Kind,
    FirewallAccessMode Mode,
    string Address,
    int? Port,
    string? Username,
    string? Secret,
    bool SkipTlsVerification,
    string? HostKey)
{
    public override string ToString() =>
        $"{nameof(FirewallTarget)} {{ Id = {Id}, Name = {Name}, GatewayIp = {GatewayIp}, Kind = {Kind}, Mode = {Mode}, Address = {Address}, Port = {Port}, " +
        $"Username = {Username}, Secret = {(string.IsNullOrEmpty(Secret) ? "(vide)" : "***")} }}";
}

/// <summary>UniFi controller to read, key decrypted: never leaves the API nor goes into a log.</summary>
internal sealed record UnifiTarget(string Id, string Name, string Url, string Site, string? ApiKey, bool SkipTlsVerification)
{
    public override string ToString() =>
        $"{nameof(UnifiTarget)} {{ Id = {Id}, Name = {Name}, Url = {Url}, Site = {Site}, ApiKey = {(string.IsNullOrEmpty(ApiKey) ? "(vide)" : "***")} }}";
}

/// <summary>Accesses of the firewalls and UniFi controllers of the Network report (requests already validated by the service),
/// secrets encrypted in the database.</summary>
internal interface INetworkAccessStore
{
    Task<IReadOnlyList<NetworkFirewallDto>> GetFirewallsAsync(CancellationToken ct);
    Task<IReadOnlyList<FirewallTarget>> GetFirewallTargetsAsync(CancellationToken ct);

    /// <summary>Creates (<paramref name="id" /> null) or replaces an access; empty secret: the saved one is kept; null if the access does not exist.</summary>
    Task<NetworkFirewallDto?> SaveFirewallAsync(string? id, NetworkFirewallRequest request, string by, CancellationToken ct);

    Task<NetworkFirewallDto?> DeleteFirewallAsync(string id, CancellationToken ct);

    /// <summary>Remembers the SSH host key seen at the first reading (never over another one).</summary>
    Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct);

    Task<IReadOnlyList<NetworkUnifiControllerDto>> GetUnifiAsync(CancellationToken ct);
    Task<IReadOnlyList<UnifiTarget>> GetUnifiTargetsAsync(CancellationToken ct);
    Task<NetworkUnifiControllerDto?> SaveUnifiAsync(string? id, NetworkUnifiRequest request, string by, CancellationToken ct);
    Task<NetworkUnifiControllerDto?> DeleteUnifiAsync(string id, CancellationToken ct);
}

internal sealed class NetworkAccessStore(IDbContextFactory<WilcoDbContext> contexts, SecretsIntegrations secrets, TimeProvider time) : INetworkAccessStore
{
    public async Task<IReadOnlyList<NetworkFirewallDto>> GetFirewallsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NetworkFirewalls.AsNoTracking().ToListAsync(ct)).Select(ToDto).OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<FirewallTarget>> GetFirewallTargetsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NetworkFirewalls.AsNoTracking().ToListAsync(ct)).Select(r =>
        {
            var dto = ToDto(r);
            return new FirewallTarget(r.Id, r.Name, r.GatewayIp, dto.Kind, dto.Mode, r.Address, r.Port, r.Username, Decrypt(SecretsIntegrations.Firewalls, r.Id, r.Secret), r.SkipTlsVerification, r.HostKey);
        }).ToList();
    }

    public async Task<NetworkFirewallDto?> SaveFirewallAsync(string? id, NetworkFirewallRequest request, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = id is null ? null : await db.NetworkFirewalls.FindAsync([id], ct);
        if (id is not null && row is null)
            return null;
        if (row is null)
        {
            row = new NetworkFirewallRow { Id = Guid.NewGuid().ToString("N"), Name = "", GatewayIp = "", Kind = "", Mode = "", Address = "" };
            db.NetworkFirewalls.Add(row);
        }

        var address = request.Address.Trim();
        var username = TextRules.NullIfBlank(request.Username);
        // Other box (address, port, account or mode changed): its host key will be retained again at the next reading.
        if (row.Address != address || row.Port != request.Port || row.Username != username || row.Mode != request.Mode.ToString())
            (row.HostKey, row.HostKeyPinnedAt) = (null, null);
        row.Name = request.Name.Trim();
        row.GatewayIp = NetworkAddress.Ip(request.GatewayIp)!.ToString();
        row.Kind = request.Kind.ToString();
        row.Mode = request.Mode.ToString();
        row.Address = address;
        row.Port = request.Mode == FirewallAccessMode.Ssh ? request.Port : null;
        row.Username = username;
        row.SkipTlsVerification = request.Mode == FirewallAccessMode.Api && request.SkipTlsVerification;
        // Secret in the connector vault: empty column, except in rollback to a version without a vault.
        Action? vault = null;
        if (request.Mode == FirewallAccessMode.Ssh)
        {
            vault = () => secrets.Effacer(SecretsIntegrations.Firewalls, row.Id);
            row.Secret = null;
        }
        else if (!string.IsNullOrEmpty(request.Secret))
        {
            vault = () => secrets.Ecrire(SecretsIntegrations.Firewalls, row.Id, request.Secret);
            row.Secret = secrets.Colonne(request.Secret);
        }
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = by;
        await db.SaveWithVaultAsync(vault, ct);
        return ToDto(row);
    }

    public async Task<NetworkFirewallDto?> DeleteFirewallAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NetworkFirewalls.FindAsync([id], ct);
        if (row is null)
            return null;
        db.NetworkFirewalls.Remove(row);
        await db.SaveChangesAsync(ct);
        secrets.Effacer(SecretsIntegrations.Firewalls, row.Id);
        return ToDto(row);
    }

    public async Task PinHostKeyAsync(string id, string fingerprint, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var now = time.GetUtcNow();
        // Only while empty, in one statement: of two first connections at once, the first key stays.
        await db.NetworkFirewalls.Where(r => r.Id == id && r.HostKey == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.HostKey, fingerprint).SetProperty(r => r.HostKeyPinnedAt, now), ct);
    }

    public async Task<IReadOnlyList<NetworkUnifiControllerDto>> GetUnifiAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NetworkUnifiControllers.AsNoTracking().ToListAsync(ct)).Select(ToDto).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<UnifiTarget>> GetUnifiTargetsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.NetworkUnifiControllers.AsNoTracking().ToListAsync(ct))
            .Select(r => new UnifiTarget(r.Id, r.Name, r.Url, r.Site, Decrypt(SecretsIntegrations.Unifi, r.Id, r.ApiKey), r.SkipTlsVerification)).ToList();
    }

    public async Task<NetworkUnifiControllerDto?> SaveUnifiAsync(string? id, NetworkUnifiRequest request, string by, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = id is null ? null : await db.NetworkUnifiControllers.FindAsync([id], ct);
        if (id is not null && row is null)
            return null;
        if (row is null)
        {
            row = new NetworkUnifiRow { Id = Guid.NewGuid().ToString("N"), Name = "", Url = "", Site = "" };
            db.NetworkUnifiControllers.Add(row);
        }

        row.Name = request.Name.Trim();
        row.Url = request.Url.Trim().TrimEnd('/');
        row.Site = request.Site.Trim();
        row.SkipTlsVerification = request.SkipTlsVerification;
        if (!string.IsNullOrEmpty(request.ApiKey))
            row.ApiKey = secrets.Colonne(request.ApiKey);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = by;
        await db.SaveWithVaultAsync(string.IsNullOrEmpty(request.ApiKey) ? null : () => secrets.Ecrire(SecretsIntegrations.Unifi, row.Id, request.ApiKey), ct);
        return ToDto(row);
    }

    public async Task<NetworkUnifiControllerDto?> DeleteUnifiAsync(string id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.NetworkUnifiControllers.FindAsync([id], ct);
        if (row is null)
            return null;
        db.NetworkUnifiControllers.Remove(row);
        await db.SaveChangesAsync(ct);
        secrets.Effacer(SecretsIntegrations.Unifi, row.Id);
        return ToDto(row);
    }

    /// <summary>Decrypted secret; cannot be decrypted (master key changed): none, the reading will say so.</summary>
    private string? Decrypt(string colonne, string id, string? secret)
    {
        try
        {
            return secrets.Lire(colonne, id, secret);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }


    private static NetworkFirewallDto ToDto(NetworkFirewallRow row) => new()
    {
        Id = row.Id, Name = row.Name, GatewayIp = row.GatewayIp, Kind = Enum.TryParse<FirewallKind>(row.Kind, out var kind) ? kind : FirewallKind.PfSense,
        Mode = Enum.TryParse<FirewallAccessMode>(row.Mode, out var mode) ? mode : FirewallAccessMode.Api, Address = row.Address, Port = row.Port,
        Username = row.Username, HasSecret = row.Secret is not null, SkipTlsVerification = row.SkipTlsVerification, HostKey = row.HostKey, UpdatedAt = row.UpdatedAt
    };

    private static NetworkUnifiControllerDto ToDto(NetworkUnifiRow row) => new()
    {
        Id = row.Id, Name = row.Name, Url = row.Url, Site = row.Site, HasApiKey = row.ApiKey is not null, SkipTlsVerification = row.SkipTlsVerification,
        UpdatedAt = row.UpdatedAt
    };
}
