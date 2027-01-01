using System.Text.Json;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Installed packages of the nodes, for host vulnerabilities: through the SSH key ("host-packages", read only, full list),
///     otherwise through the Proxmox API (apt/versions, reader without arming: Proxmox packages only). Stored with the VMs, under a negative ID.
/// </summary>
public interface IHostSoftwareReader
{
    Task ReadAsync(DatacenterRecord datacenter, IReadOnlyList<string> nodes, CancellationToken ct);
}

internal sealed class HostSoftwareReader(
    NodeSshService ssh,
    IProxmoxClientFactory clients,
    IGuestSoftwareStore store,
    TimeProvider time,
    ILogger<HostSoftwareReader> logger) : IHostSoftwareReader
{
    public async Task ReadAsync(DatacenterRecord datacenter, IReadOnlyList<string> nodes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(datacenter);
        ArgumentNullException.ThrowIfNull(nodes);
        var hasKey = await ssh.IsReadyAsync(ct);
        var joined = hasKey ? await ssh.JoinedAsync(datacenter.Id, ct) : new Dictionary<string, int?>();
        foreach (var node in nodes)
            await ReadNodeAsync(datacenter, node, hasKey && joined.ContainsKey(node), ct);
    }

    private async Task ReadNodeAsync(DatacenterRecord datacenter, string node, bool bySsh, CancellationToken ct)
    {
        GuestSoftwareRead? read = null;
        string? error = null;
        if (bySsh)
        {
            var lines = new List<string>();
            Task Keep(IReadOnlyList<string> received)
            {
                lock (lines)
                    lines.AddRange(received);
                return Task.CompletedTask;
            }

            try
            {
                var run = await ssh.RunAsync(datacenter, node, NodeSshCommand.HostPackages, AppUser.System, Keep, ct);
                lock (lines)
                    read = run.Success ? SoftwareProbeParser.Parse(string.Join('\n', lines)) : null;
                error = run.Success ? null : run.Error;
            }
            catch (ApiException ex)
            {
                error = ex.Message;
            }
        }

        if (read is not { Packages.Count: > 0 })
        {
            try
            {
                read = HostSoftwareRules.FromAptVersions(await clients.CreateReader(datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(node)}/apt/versions", ct: ct)) ?? read;
            }
            catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                logger.LogDebug("Failles : paquets du nœud {Node} illisibles ({Message})", node, ex.Message);
                error ??= ex.Message;
            }
        }

        store.Record(new GuestSoftwareRecord(datacenter.Id, HostSoftwareRules.NodeKey(node), node, null, read, [], new HashSet<int>(), time.GetUtcNow(),
            read is null ? error ?? Messages.Software_Unreadable : null, read?.Os?.Pretty, null, node));
    }
}
