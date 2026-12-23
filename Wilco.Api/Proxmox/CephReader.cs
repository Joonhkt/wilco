using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Parts of Ceph to read (the status is always read).</summary>
[Flags]
internal enum CephParts
{
    /// <summary>Status only (ceph status + health detail): presence of Ceph, choice of the datacenter.</summary>
    Status = 0,
    Pools = 1,
    OsdTree = 2,
    Flags = 4,

    /// <summary>Decompiled CRUSH map: pool rules (OSDs counted per device class).</summary>
    Crush = 8,

    /// <summary>Messenger v2 modes (network encryption): read silently, absent from an old Proxmox.</summary>
    Network = 16,
    All = Pools | OsdTree | Flags | Crush | Network
}

/// <summary>Raw Proxmox responses for Ceph, read from a same node.</summary>
internal sealed record CephSnapshot
{
    /// <summary>Ceph installed and configured by Proxmox (pveceph) on a joined node.</summary>
    public bool Installed { get; init; }

    /// <summary>Reason if Ceph could not be read (rights, datacenter unreachable, Ceph not answering).</summary>
    public string? Error { get; init; }

    /// <summary><see cref="Error" />, rewritten in the language of its rendering (Health in the background).</summary>
    public Entities.Localization.LocalText? ErrorText { get; init; }

    /// <summary>The read failed because Proxmox does not answer (restarting node, 595 / 596): to retry, not a Ceph outage.</summary>
    public bool Unreachable { get; init; }

    public string? Node { get; init; }
    public JsonElement Status { get; init; }
    public IReadOnlyList<PveCephPool>? Pools { get; init; }
    public JsonElement? OsdTree { get; init; }
    public JsonElement? Flags { get; init; }
    public string? CrushMap { get; init; }

    /// <summary>Response of GET …/ceph/cfg/value for the msgr2 modes; null: not requested or unreadable.</summary>
    public JsonElement? NetworkModes { get; init; }

    /// <summary>Parts requested but not read, with the reason: the rest of the view remains useful.</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
}

/// <summary>
///     Ceph reads of a datacenter (GET only, never a write). The status is requested from the online nodes one after the other:
///     a node without pveceph (compute-only node) answers "binary not installed", another one may have Ceph. The other parts are
///     read in parallel from the node that answered; an unreadable part (right, version) does not prevent the others.
/// </summary>
internal static class CephReader
{
    public static Task<CephSnapshot> ReadAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, CephParts parts, CancellationToken ct) =>
        ReadAsync(reader, nodes, parts, null, ct);

    /// <summary>
    ///     Read that first asks for the status from the node that answered last time (<paramref name="memory" />): a compute node without
    ///     pveceph is no longer queried on each read.
    /// </summary>
    public static async Task<CephSnapshot> ReadAsync(ProxmoxClient reader, IReadOnlyList<NodeSummary> nodes, CephParts parts, CephNodeMemory? memory,
        CancellationToken ct, IReadOnlyCollection<string>? avoid = null, TimeSpan? nodeLimit = null)
    {
        var datacenterId = reader.Connection.DatacenterId;
        var online = Order(nodes, memory?.Preferred(datacenterId), avoid);
        if (online.Count == 0)
            return new CephSnapshot { Error = Messages.Ceph_NoOnlineNode };

        // Each node has its short timeout (setting); a node that does not answer (stopped, restarting, monitor
        // in election) is "silent" at the end of that timeout. The remembered node first, alone (usual case: one call), then the others in parallel.
        Task<JsonElement> Status(string node) => nodeLimit is { } limit
            ? reader.GetAsync<JsonElement>($"nodes/{node}/ceph/status", null, limit, ct)
            : reader.GetAsync<JsonElement>($"nodes/{node}/ceph/status", ct: ct);
        var first = await ProbeAsync(online[0].Name, Status);
        var probes = first.Outcome == Probe.Skipped && online.Count > 1
            ? [first, .. await Task.WhenAll(online.Skip(1).Select(n => ProbeAsync(n.Name, Status)))]
            : new[] { first };

        // Silent node (restarting: 595 / 596 from pveproxy, timeout exceeded): the next one counts; with no answer from any, the read is "to retry".
        (ApiException Error, string Node)? silent = null;
        foreach (var probe in probes)
        {
            switch (probe.Outcome)
            {
                case Probe.Answered:
                    memory?.Remember(datacenterId, probe.Node);
                    return parts == CephParts.Status
                        ? new CephSnapshot { Installed = true, Node = probe.Node, Status = probe.Status }
                        : await ReadPartsAsync(reader, probe.Node, probe.Status, parts, nodeLimit, ct);
                case Probe.Failed:
                    return new CephSnapshot { Error = probe.Error!.Message, ErrorText = probe.Error.Text, Node = probe.Node };
                case Probe.Skipped when probe.Error is not null:
                    silent ??= (probe.Error, probe.Node);
                    break;
            }
        }

        if (silent is { } mute)
            return new CephSnapshot { Error = mute.Error.Message, ErrorText = mute.Error.Text, Node = mute.Node, Unreachable = true };
        memory?.Remember(datacenterId, null);
        return new CephSnapshot { Installed = false };
    }

    private enum Probe
    {
        Answered,
        Skipped,
        Failed
    }

    private sealed record StatusProbe(string Node, Probe Outcome, JsonElement Status, ApiException? Error);

    /// <summary>Status requested from a node: response, node without Ceph or silent (skipped, the next one counts), or error that stops the read (rights).</summary>
    private static async Task<StatusProbe> ProbeAsync(string node, Func<string, Task<JsonElement>> status)
    {
        try
        {
            return new StatusProbe(node, Probe.Answered, await status(node), null);
        }
        catch (ApiException ex) when (IsNotInstalled(ex))
        {
            return new StatusProbe(node, Probe.Skipped, default, null);
        }
        catch (ApiException ex) when (JobWaiter.IsTransient(ex))
        {
            return new StatusProbe(node, Probe.Skipped, default, ex);
        }
        catch (ApiException ex)
        {
            return new StatusProbe(node, Probe.Failed, default, ex);
        }
    }

    /// <summary>Online nodes to query: the one that answered last time first (if it is online), then the others in their order.</summary>
    internal static IReadOnlyList<NodeSummary> Order(IReadOnlyList<NodeSummary> nodes, string? preferred, IReadOnlyCollection<string>? avoid = null) =>
        nodes.Where(n => n.Online)
            // A node in maintenance (it is restarting, the inventory still says it is online) is a last resort: no more ~20 s of waiting on it.
            .OrderBy(n => avoid is { Count: > 0 } && (avoid.Contains(n.Name, StringComparer.Ordinal) || (n.Ip is { Length: > 0 } ip && avoid.Contains(ip, StringComparer.Ordinal))) ? 1 : 0)
            .ThenBy(n => string.Equals(n.Name, preferred, StringComparison.Ordinal) ? 0 : 1).ToList();

    /// <summary>
    ///     "Ceph on the node" probe (GET nodes/{n}/ceph/status): null if it answers, otherwise Proxmox's message, which
    ///     <see cref="Entities.Services.CephSetupRules.StateOf" /> translates into a state (not installed, installed, initialized).
    /// </summary>
    internal static async Task<string?> StatusErrorAsync(ProxmoxClient reader, string node, CancellationToken ct)
    {
        try
        {
            await reader.GetAsync<JsonElement>($"nodes/{node}/ceph/status", ct: ct);
            return null;
        }
        catch (ApiException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>State of Ceph on the node, according to its probe.</summary>
    internal static async Task<CephNodeState> NodeStateAsync(ProxmoxClient reader, string node, CancellationToken ct) =>
        CephSetupRules.StateOf(await StatusErrorAsync(reader, node, ct));

    /// <summary>Proxmox response when Ceph is not installed or not initialized (pveceph) on the node.</summary>
    internal static bool IsNotInstalled(ApiException ex) =>
        ex.Message.Contains("binary not installed", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("not initialized", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("not fully configured", StringComparison.OrdinalIgnoreCase);

    private static async Task<CephSnapshot> ReadPartsAsync(ProxmoxClient reader, string node, JsonElement status, CephParts parts, TimeSpan? nodeLimit,
        CancellationToken ct)
    {
        // Each part has the node's short timeout: a part that does not answer goes into "not read", the rest of the view is displayed without waiting for it.
        Task<T> Get<T>(string path) => nodeLimit is { } limit ? reader.GetAsync<T>(path, null, limit, ct) : reader.GetAsync<T>(path, ct: ct);
        var pools = Optional(parts, CephParts.Pools, () => Get<List<PveCephPool>>($"nodes/{node}/ceph/pool"));
        var tree = Optional(parts, CephParts.OsdTree, () => Get<JsonElement>($"nodes/{node}/ceph/osd"));
        var flags = Optional(parts, CephParts.Flags, () => Get<JsonElement>("cluster/ceph/flags"));
        var crush = Optional(parts, CephParts.Crush, () => Get<string>($"nodes/{node}/ceph/crush"));
        var network = Optional(parts, CephParts.Network, () => nodeLimit is { } limit
            ? reader.GetAsync<JsonElement>($"nodes/{node}/ceph/cfg/value", NetworkQuery, limit, ct)
            : reader.GetAsync<JsonElement>($"nodes/{node}/ceph/cfg/value", NetworkQuery, ct));
        await Task.WhenAll(pools, tree, flags, crush, network);

        var unread = new List<string>();
        void Note<T>(Read<T> read, string part)
        {
            if (read.Error is not null)
                unread.Add(F(Messages.Ceph_Unread, part, read.Error));
        }

        Note(pools.Result, Messages.Ceph_Part_Pools);
        Note(tree.Result, Messages.Ceph_Part_OsdTree);
        Note(flags.Result, Messages.Ceph_Part_Flags);
        Note(crush.Result, Messages.Ceph_Part_Crush);
        return new CephSnapshot
        {
            Installed = true,
            Node = node,
            Status = status,
            Pools = pools.Result.Value,
            OsdTree = tree.Result.Done ? tree.Result.Value : null,
            Flags = flags.Result.Done ? flags.Result.Value : null,
            CrushMap = crush.Result.Value,
            // No "not read" line: a Proxmox without cfg/value (before 7.x) would show it on each read; the page says "not read".
            NetworkModes = network.Result.Done ? network.Result.Value : null,
            Unread = unread
        };
    }

    /// <summary>msgr2 modes from Ceph's configuration database (global section); Proxmox reads ceph.conf and the database, without writing.</summary>
    private static readonly Dictionary<string, string?> NetworkQuery = new() { ["config-keys"] = CephNetworkRules.ConfigKeys };

    /// <summary>Read of a requested part; a Proxmox error or an unreadable response is kept, not thrown.</summary>
    private static async Task<Read<T>> Optional<T>(CephParts parts, CephParts part, Func<Task<T>> read)
    {
        if (!parts.HasFlag(part))
            return new Read<T>(default, false, null);
        try
        {
            return new Read<T>(await read(), true, null);
        }
        catch (ApiException ex)
        {
            return new Read<T>(default, false, ex.Message);
        }
        catch (JsonException ex)
        {
            return new Read<T>(default, false, ex.Message);
        }
    }

    private sealed record Read<T>(T? Value, bool Done, string? Error);
}

/// <summary>Node that answered the Ceph status last time, per datacenter (shared memory of the Ceph reads).</summary>
internal sealed class CephNodeMemory
{
    private readonly ConcurrentDictionary<string, string> _Nodes = new(StringComparer.Ordinal);

    public string? Preferred(string datacenterId) => _Nodes.GetValueOrDefault(datacenterId);

    /// <summary>Remembers the node that answered; null (Ceph absent) forgets it.</summary>
    public void Remember(string datacenterId, string? node)
    {
        if (node is null)
            _Nodes.TryRemove(datacenterId, out _);
        else
            _Nodes[datacenterId] = node;
    }
}
