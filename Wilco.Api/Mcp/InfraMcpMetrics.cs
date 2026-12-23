using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Mcp;

/// <summary>
///     Infrastructure measurements through the MCP server, read-only: load history (rrddata), Ceph, PSI pressure and
///     summary of the peaks, to size a cluster. Same checks as the reads (<see cref="McpMirrorAttribute" />); Proxmox
///     reads through the read client, nothing is modified.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class InfraMcpMetrics(
    InfraMcpGate gate,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    ICephService ceph,
    ILoadAnalysisService analysis,
    ISettingsService settings,
    TimeProvider time,
    ILogger<InfraMcpMetrics> logger)
{
    private const string NodeHelp = "Node name (see list_nodes).";
    private static readonly McpMirrorAttribute _GuestHistory = new(typeof(GuestsController), nameof(GuestsController.GetRrdAsync));

    [McpServerTool(Name = "get_history", Title = "Get the load history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Load history (RRD) of a VM (vmId), node, storage (node + storage) or all VMs (allGuests): CPU in vCPU, RAM, disk and network bytes/s, IO wait, load, PSI, ZFS ARC. Real step.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetRrdAsync))]
    public Task<string> GetHistoryAsync(
        [Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp + " For one VM.")] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int? vmId = null,
        [Description(NodeHelp + " Alone: the node itself; with storage: that storage; with allGuests: its VMs.")] [MaxLength(64)] string? node = null,
        [Description("Storage id on that node (see get_new_vm_options).")] [MaxLength(64)] string? storage = null,
        [Description("true: every VM and container of the node, or of the datacenter without node, one block each.")] bool? allGuests = null,
        [Description(McpMetricsRules.TimeframeHelp + " Default 'day'.")] [AllowedValues("hour", "day", "week", "month", "year")] string? timeframe = null,
        [Description(McpMetricsRules.CfHelp + " Default 'AVERAGE'.")] [AllowedValues("AVERAGE", "MAX")] string? cf = null,
        [Description("Maximum number of VMs with allGuests (default and maximum: setting labo.mcp.historique-max).")] [Range(1, 5000)] int? limit = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            var frame = timeframe ?? "day";
            var consolidation = cf ?? "AVERAGE";
            if (vmId is { } id && allGuests != true)
            {
                await gate.CheckAsync(_GuestHistory, new McpTarget(dc.Id, id), "get_history", false, ct);
                var guest = await gate.GuestAsync(dc.Id, id, ct);
                return McpMetricsRules.History(Label(guest.Guest), HistoryKind.Guest, frame, consolidation,
                    await analysis.ReadAsync(guest.Datacenter, guest.Path, frame, consolidation, ct));
            }

            // The node alone (neither storage nor its VMs): the node's curve, checked on it like the API; otherwise the whole datacenter.
            await CheckAsync(dc.Id, ct, node is { Length: > 0 } && storage is null && allGuests != true ? node.Trim() : null);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var dashboard = await inventory.GetDashboardAsync(dc.Id, false, ct);
            var host = node is { Length: > 0 } ? Node(dashboard.Nodes, dc.Id, node) : null;
            if (allGuests == true)
            {
                var max = Math.Min(limit ?? int.MaxValue, MaxGuests);
                var all = Guests(dashboard.Guests, dc.Id, host?.Name);
                var read = await analysis.ReadGuestsAsync(record, all.Take(max), frame, consolidation, ct);
                var text = new StringBuilder();
                text.AppendJoin("\n\n", read.Where(r => r.Rows is { Count: > 0 })
                    .Select(r => McpMetricsRules.History(Label(r.Guest), HistoryKind.Guest, frame, consolidation, r.Rows!)));
                if (read.Count(r => r.Rows is null) is var unread and > 0)
                    text.Append("\n\n").Append(F(Messages.Mcp_Metrics_Unreadable, unread));
                if (all.Count > max)
                    text.Append("\n\n").Append(F(Messages.Mcp_Metrics_More, all.Count - max, max));
                return text.ToString().Trim();
            }

            if (host is null)
                throw new McpException(Messages.Mcp_History_Target);
            if (storage is not { Length: > 0 })
                return McpMetricsRules.History(Format(Messages.Mcp_Label_Node, host.Name), HistoryKind.Node, frame, consolidation,
                    await analysis.ReadAsync(record, $"nodes/{host.Name}", frame, consolidation, ct));
            if (ProxmoxValidator.StorageId(storage.Trim()) is { } invalid)
                throw new McpException(invalid);
            return McpMetricsRules.History(Format(Messages.Mcp_Label_Storage, storage.Trim(), host.Name), HistoryKind.Storage, frame, consolidation,
                await analysis.ReadAsync(record, $"nodes/{host.Name}/storage/{Uri.EscapeDataString(storage.Trim())}", frame, consolidation, ct));
        });

    [McpServerTool(Name = "get_ceph", Title = "Get Ceph", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Ceph of a datacenter (Ceph page): health and checks, capacity, cluster read/write throughput and IOPS, recovery, commit and " +
                 "apply latency of each OSD (slowest first), pools.")]
    [McpMirror(typeof(CephController), nameof(CephController.GetOverviewAsync))]
    public Task<string> GetCephAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await CheckAsync(dc.Id, ct);
            return CephText(await ceph.GetOverviewAsync(dc.Id, true, ct));
        });

    [McpServerTool(Name = "get_pressure", Title = "Get the node pressure", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("CPU, IO and memory pressure (PSI some / full, % of time) of each node or one: last minute, 5 minutes, hour average and max (PVE 9); ZFS ARC and KSM shared memory.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetRrdAsync))]
    public Task<string> GetPressureAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp + " Omit for all.")] [MaxLength(64)] string? node = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await CheckAsync(dc.Id, ct, node is { Length: > 0 } ? node.Trim() : null);
            var record = await inventory.GetDatacenterAsync(dc.Id, ct);
            var nodes = (await inventory.GetDashboardAsync(dc.Id, false, ct)).Nodes;
            var chosen = node is { Length: > 0 } ? [Node(nodes, dc.Id, node)] : nodes.Where(n => n.DatacenterId == dc.Id).OrderBy(n => n.Name).ToList();
            var lines = new List<string>();
            foreach (var n in chosen)
                lines.Add(n.Online ? await PressureAsync(record, n.Name, ct) : F(Messages.Mcp_Node_Offline, n.Name));
            return string.Join('\n', lines);
        });

    [McpServerTool(Name = "get_peaks", Title = "Get the load peaks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Peaks of a datacenter or node over a period (RRD): simultaneous vCPU peak with p95 / p99, busiest hours, VMs at their vCPU count, RAM allocated vs used, host cores, swap, iowait.")]
    [McpMirror(typeof(NodesController), nameof(NodesController.GetRrdAsync))]
    public Task<string> GetPeaksAsync([Description(InfraMcpTools.DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(NodeHelp + " Omit for the whole datacenter.")] [MaxLength(64)] string? node = null,
        [Description(McpMetricsRules.TimeframeHelp + " Default 'week'.")] [AllowedValues("hour", "day", "week", "month", "year")] string? timeframe = null,
        [Description(McpMetricsRules.CfHelp + " Default 'MAX'.")] [AllowedValues("AVERAGE", "MAX")] string? cf = null,
        [Description("Maximum number of saturated VMs listed (default 20, at most 500).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await gate.DatacenterAsync(datacenter, ct);
            await CheckAsync(dc.Id, ct);
            var frame = timeframe ?? "week";
            var consolidation = cf ?? "MAX";
            var dashboard = await inventory.GetDashboardAsync(dc.Id, false, ct);
            var host = node is { Length: > 0 } ? Node(dashboard.Nodes, dc.Id, node) : null;
            var zone = time.LocalTimeZone;
            var saturation = settings.GetInteger(ApiTokenSettings.McpPeakSaturation) / 100d;
            var result = await analysis.AnalyzeAsync(dc.Id, host?.Name, frame, consolidation, saturation, MaxGuests, zone, ct);
            var text = McpMetricsRules.PeaksText(Format(host is null ? Messages.Mcp_Label_Datacenter : Messages.Mcp_Label_Node, host is null ? dc.Name : host.Name), frame, consolidation, result.Summary, result.Guests,
                result.Unread, limit ?? 20, zone);
            return result.TotalGuests > MaxGuests
                ? text + "\n" + F(Messages.Mcp_Metrics_More, result.TotalGuests - MaxGuests, MaxGuests)
                : text;
        });

    /// <summary>Ceph of the Ceph page in compact text: health, capacity, throughput, OSDs from slowest to fastest, pools.</summary>
    internal static string CephText(CephOverviewDto o)
    {
        if (!o.Installed)
            return Messages.Mcp_Ceph_NotInstalled;
        if (o.Error is { } error)
            return error;
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Ceph {o.Health} · {o.Release} · OSD {o.Osds.Up}/{o.Osds.Total} up, {o.Osds.In} in\n");
        foreach (var check in o.Checks)
            text.Append(Format(Messages.Mcp_Ceph_Check, check.Code, check.Severity, check.Muted ? Messages.Mcp_Ceph_Muted : "", check.Message)).Append('\n');
        if (o.Capacity is { } c)
            // Readable sizes and rates, in the person's language ("542.99 Gio", "34377 o/s").
            text.Append(Readable(Messages.Mcp_Ceph_Capacity, DisplayFormat.Bytes(c.Used), DisplayFormat.Bytes(c.Total), DisplayFormat.Bytes(c.Stored))).Append('\n');
        var p = o.Pgs;
        text.Append(Readable(Messages.Mcp_Ceph_Io, DisplayFormat.Bytes(p.ReadBytesPerSecond), p.ReadOpsPerSecond, DisplayFormat.Bytes(p.WriteBytesPerSecond),
            p.WriteOpsPerSecond, DisplayFormat.Bytes(p.RecoveringBytesPerSecond), p.Total, p.DegradedObjects, p.MisplacedObjects)).Append('\n');
        foreach (var osd in o.Hosts.SelectMany(h => h.Osds).OrderByDescending(d => d.CommitLatencyMs ?? -1).ThenBy(d => d.Id))
        {
            text.Append(Format(Messages.Mcp_Ceph_Osd, osd.Name, osd.Host, osd.DeviceClass ?? "-", osd.Status, osd.In ? "" : ", out", McpMetricsRules.Num(osd.CommitLatencyMs),
                McpMetricsRules.Num(osd.ApplyLatencyMs), McpMetricsRules.Num(osd.UsedRatio * 100), osd.Pgs?.ToString(CultureInfo.InvariantCulture) ?? "-")).Append('\n');
        }

        foreach (var pool in o.Pools)
            text.Append(Format(Messages.Mcp_Ceph_Pool, pool.Name, pool.Type ?? "-", string.Join('/', pool.Applications), pool.Osds)).Append('\n');
        return text.Append(Messages.Mcp_Ceph_PoolIo).ToString();
    }

    private int MaxGuests => (int)Math.Max(1, settings.GetInteger(ApiTokenSettings.McpHistoryMaxGuests));

    /// <summary>Checks of the mirrored action: on <paramref name="node" /> when the read only concerns it (member of an object group), like the API.</summary>
    private Task CheckAsync(string datacenterId, CancellationToken ct, string? node = null, [CallerMemberName] string method = "") =>
        gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(datacenterId, Node: node), McpMirrors.ToolName(GetType(), method), false, ct);

    private async Task<string> PressureAsync(DatacenterRecord record, string node, CancellationToken ct)
    {
        var rows = await analysis.TryReadAsync(record, $"nodes/{node}", "hour", "AVERAGE", ct);
        if (rows is null)
            return F(Messages.Mcp_Metrics_Unreadable, 1) + " " + node;
        double? ksm = null;
        try
        {
            ksm = McpMetricsRules.KsmShared(await clients.CreateReader(record).GetAsync<JsonElement>($"nodes/{node}/status", ct: ct));
        }
        catch (ApiException)
        {
            // KSM: optional, the rest of the line stands without it.
        }

        var text = new StringBuilder(Format(Messages.Mcp_Pressure_Head, node));
        if (McpMetricsRules.Pressure(rows) is { } pressure)
        {
            foreach (var (name, last, avg5, avg60, max60) in pressure)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $" psi_{name} 1min {McpMetricsRules.Num(last)} · 5min {McpMetricsRules.Num(avg5)} · 1h {McpMetricsRules.Num(avg60)} (max {McpMetricsRules.Num(max60)});");
            }
        }
        else
        {
            text.Append(' ').Append(Messages.Mcp_Pressure_Unavailable);
        }

        if (rows.Select(r => r["arcsize"]).LastOrDefault(v => v is not null) is { } arc)
            text.Append(CultureInfo.InvariantCulture, $" zfs_arc_gib {McpMetricsRules.Num(arc / (1024d * 1024 * 1024))};");
        if (ksm is { } shared)
            text.Append(CultureInfo.InvariantCulture, $" ksm_shared_gib {McpMetricsRules.Num(shared / (1024d * 1024 * 1024))};");
        return text.ToString().TrimEnd(';');
    }

    private static List<GuestSummary> Guests(IEnumerable<GuestSummary> guests, string datacenterId, string? node) =>
        [.. guests.Where(g => g.DatacenterId == datacenterId && !g.IsTemplate && (node is null || g.Node == node)).OrderBy(g => g.Node, StringComparer.Ordinal).ThenBy(g => g.VmId)];

    private static NodeSummary Node(IEnumerable<NodeSummary> nodes, string datacenterId, string name) =>
        nodes.FirstOrDefault(n => n.DatacenterId == datacenterId && string.Equals(n.Name, name.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new McpException(F(Messages.Mcp_Node_NotFound, name.Trim()));

    private static string Label(GuestSummary g) =>
        Format(Messages.Mcp_Label_Guest, g.Type == GuestType.Lxc ? "lxc" : "vm", g.VmId, g.Name, g.Node);

    private static string Format(string format, params object?[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    private static string Readable(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);
}
