using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>"Check rights" of a Proxmox node: datacenter token on this node, then the maintenance key.</summary>
public interface IHostRightsService
{
    Task<HostRightsDto> NodeAsync(string datacenterId, string node, AppUser user, CancellationToken ct);
}

/// <summary>
///     Reads only, without arming: effective rights of the token on /nodes/&lt;node&gt; and on / (datacenter reader, "Check rights"
///     timeout), then the key: "check" through the script (traced by the key's service) only if the node's fingerprint is
///     already recorded (never a first connection from here). The token secret and the private key never leave.
/// </summary>
internal sealed class HostRightsService(IDatacenterService datacenters, IProxmoxClientFactory clients, INodeSshService ssh, ISettingsService settings,
    TimeProvider time, ILogger<HostRightsService> logger) : IHostRightsService
{
    public async Task<HostRightsDto> NodeAsync(string datacenterId, string node, AppUser user, CancellationToken ct)
    {
        var record = await datacenters.GetRecordAsync(datacenterId, ct);
        var reader = clients.CreateReader(record);
        var timeout = TimeSpan.FromSeconds(settings.GetInteger(ProxmoxSettings.TokenRightsTimeoutSeconds));
        var nodePath = "/nodes/" + node;
        var onNode = ReadAsync(reader, nodePath, timeout, ct);
        var onRoot = ReadAsync(reader, "/", timeout, ct);
        var acl = ReadAclAsync(reader, timeout, ct);

        var status = await ssh.GetStatusAsync(ct);
        bool joined(NodeSshStatusDto s) => s.Hosts.Any(h => h.DatacenterId == record.Id && string.Equals(h.Node, node, StringComparison.Ordinal));
        var key = new NodeKeyProbe { HasKey = status.HasKey || clients.IsRemote(record), Pinned = joined(status), InstallCommand = status.InstallCommand };
        if (key is { HasKey: true, Pinned: true })
        {
            var test = await ssh.TestAsync(record.Id, node, user, ct);
            var version = test.Success
                ? (await ssh.GetStatusAsync(ct)).Hosts.FirstOrDefault(h => h.DatacenterId == record.Id && string.Equals(h.Node, node, StringComparison.Ordinal))?.ScriptVersion
                : null;
            key = key with { Accepted = test.Success, ScriptVersion = version };
        }

        return HostRightsRules.Node(record.TokenId, node, await onNode, await onRoot, key, time.GetUtcNow(), await acl);
    }

    /// <summary>Cluster ACL: role of the token on / targeted by the catch-up command (null: unreadable, "&lt;role&gt;").</summary>
    private static Task<IReadOnlyList<PveAclEntry>?> ReadAclAsync(ProxmoxClient reader, TimeSpan timeout, CancellationToken ct) =>
        TokenRightsService.ReadAclOrNullAsync(reader, timeout, ct);

    private async Task<IReadOnlySet<string>?> ReadAsync(ProxmoxClient reader, string path, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            var query = new Dictionary<string, string?> { ["path"] = path };
            return PermissionsParser.At(PermissionsParser.Parse(await reader.GetAsync<JsonElement>("access/permissions", query, timeout, ct)), path);
        }
        catch (Exception ex) when (ex is ProxmoxApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug("Vérifier les droits d'un nœud : {Path} illisible ({Reason})", path, ex.Message);
            return null;
        }
    }
}
