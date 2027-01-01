using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Is a node that the cluster sees offline really powered off? The cluster only knows that it no longer hears it: cut from the cluster network
///     alone, it goes on running its VMs. Its known addresses (cluster/status, corosync links) are tried (ping, 8006, 22) and its management card,
///     if it has one, is read. Read-only, nothing is sent.
/// </summary>
internal sealed class NodeOffProbe(INodeReachability reach, INodeHardwareService hardware, IProxmoxClientFactory clients, ISettingsService settings,
    ILogger<NodeOffProbe> logger)
{
    private static readonly int[] _Ports = [8006, 22];

    /// <summary>Links of a corosync cluster, at most (ring0 to ring7).</summary>
    private const int MaxLinks = 8;

    /// <param name="datacenter">Datacenter.</param>
    /// <param name="nodes">Nodes just read again.</param>
    /// <param name="node">Node to try.</param>
    /// <param name="card">Management card read too; false: network only (node that wilco has just shut down, its card may be late).</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<NodeOffReading> ReadAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, string node, bool card, CancellationToken ct)
    {
        var power = card ? await PowerAsync(datacenter, node, ct) : HostPowerState.Unknown;
        // Datacenter reached through a remote connector: a try from here says nothing about its network.
        if (clients.IsRemote(datacenter))
            return NodeOffRules.Read([], power);
        var networks = await NetworksAsync(datacenter, nodes, ct);
        var answers = await Task.WhenAll(networks.Where(n => n.ContainsKey(node)).Select(n => n[node]).Distinct(StringComparer.OrdinalIgnoreCase).Select(a => AnswersAsync(a, ct)));
        return NodeOffRules.Read([.. answers.SelectMany(a => a)], power);
    }

    /// <summary>Address of each node, one dictionary per network: the one of cluster/status, then one per corosync link.</summary>
    private async Task<List<IReadOnlyDictionary<string, string>>> NetworksAsync(DatacenterRecord datacenter, IReadOnlyList<NodeSummary> nodes, CancellationToken ct)
    {
        var networks = new List<IReadOnlyDictionary<string, string>>
        {
            nodes.Where(n => !string.IsNullOrWhiteSpace(n.Ip)).ToDictionary(n => n.Name, n => n.Ip!, StringComparer.Ordinal)
        };
        try
        {
            var corosync = await clients.CreateReader(datacenter).GetAsync<JsonElement>("cluster/config/nodes", ct: ct);
            networks.AddRange(Enumerable.Range(0, MaxLinks).Select(link => CorosyncLinkRules.Addresses(corosync, link)).Where(a => a.Count > 0));
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Liens corosync de {Datacenter} illisibles : seules les adresses de cluster/status sont essayées ({Message})", datacenter.Name, ex.Message);
        }

        return networks;
    }

    /// <summary>What answers at this address: "10.0.0.3 (ping)", "10.0.0.3:22". A refused connection is an answer too: a running system refused it.</summary>
    private async Task<List<string>> AnswersAsync(string address, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(MaintenanceSettings.ReturnProbeTimeoutSeconds)));
        var ping = reach.PingAsync(address, timeout, ct);
        var ports = await Task.WhenAll(_Ports.Select(async p => (Port: p, Result: await reach.ConnectAsync(address, p, timeout, ct))));
        return
        [
            .. (await ping).Reached ? [$"{address} (ping)"] : Array.Empty<string>(),
            .. ports.Where(p => p.Result.Reached || p.Result.Refused).Select(p => FormattableString.Invariant($"{address}:{p.Port}"))
        ];
    }

    /// <summary>Power according to the management card; unknown without a card or if it does not answer.</summary>
    private async Task<HostPowerState> PowerAsync(DatacenterRecord datacenter, string node, CancellationToken ct)
    {
        if (!(await hardware.NodesWithCardAsync(datacenter.Id, ct)).Contains(node))
            return HostPowerState.Unknown;
        try
        {
            return await hardware.GetAsync(datacenter.Id, node, ct) is { Card: not null, Read: true } read ? read.Power : HostPowerState.Unknown;
        }
        catch (ApiException ex)
        {
            logger.LogInformation("Carte de gestion de {Node} illisible : {Message}", node, ex.Message);
            return HostPowerState.Unknown;
        }
    }
}
