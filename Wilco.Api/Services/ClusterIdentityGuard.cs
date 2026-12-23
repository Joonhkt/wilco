using Wilco.Api.Data;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services;

/// <summary>A Proxmox cluster is only declared once: the datacenter that already targets it, read from Proxmox on adding or changing the
/// URL.</summary>
public interface IClusterIdentityGuard
{
    /// <summary>
    ///     Reads the main address and each fallback address of the connection: <see cref="ClusterCheck.DeclaredAs" /> = name of the datacenter
    ///     (other than
    ///     <paramref name="selfId" />) that already targets one of these clusters; <see cref="ClusterCheck.OtherClusterUrl" /> = first address that
    ///     answers
    ///     but leads to another cluster than the first one read. Nothing refused on an unreadable address or unknown identity.
    /// </summary>
    Task<ClusterCheck> CheckAsync(ProxmoxConnection connection, string? selfId, CancellationToken ct);
}

/// <summary>Result of <see cref="IClusterIdentityGuard.CheckAsync" />: null = nothing to refuse.</summary>
public sealed record ClusterCheck(string? DeclaredAs, string? OtherClusterUrl)
{
    public static ClusterCheck None { get; } = new(null, null);
}

/// <summary>
///     Identity read from cluster/status (<see cref="ClusterIdentity" />) of the entered connection and of each registered datacenter, in parallel;
///     an unreachable datacenter does not count (the addition does not depend on it).
/// </summary>
internal sealed class ClusterIdentityGuard(IDatacenterRepository repository, IProxmoxClientFactory clients, EndpointUrlRules urls) : IClusterIdentityGuard
{
    public async Task<ClusterCheck> CheckAsync(ProxmoxConnection connection, string? selfId, CancellationToken ct)
    {
        string[] entries = [connection.ApiUrl, .. connection.FallbackUrls];
        var read = await Task.WhenAll(entries.Select(async url => (Url: url, Identity: await ReadAsync(connection with { ApiUrl = url, FallbackUrls = [] }, ct))));
        var mine = read.Where(r => r.Identity is not null).Select(r => (r.Url, Identity: r.Identity!)).ToList();
        if (mine.Count == 0)
            return ClusterCheck.None;
        var others = (await repository.GetAllAsync(ct)).Where(d => d.Id != selfId).ToList();
        var theirs = await Task.WhenAll(others.Select(async d => (d.Name, Identity: await ReadAsync(ProxmoxConnection.From(d), ct))));
        var declared = theirs.FirstOrDefault(t => t.Identity is { } identity && mine.Any(m => m.Identity.SameAs(identity))).Name;
        var different = mine.Skip(1).FirstOrDefault(m => !m.Identity.SameAs(mine[0].Identity)).Url;
        return new ClusterCheck(declared, different);
    }

    private async Task<ClusterIdentity?> ReadAsync(ProxmoxConnection connection, CancellationToken ct)
    {
        var capture = new CertificateCapture();
        try
        {
            var status = await clients.CreateForTest(connection, capture, urls.ConnectGuard).GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct);
            return ClusterIdentity.From(status, capture.Fingerprint);
        }
        catch (ProxmoxApiException)
        {
            return null;
        }
    }
}
