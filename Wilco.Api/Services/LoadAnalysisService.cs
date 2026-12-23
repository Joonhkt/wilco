using System.Collections.Concurrent;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Mcp;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Result of a load analysis: the summary, the guests read, those that could not be read and the total of the scope; then (load
///     report) the points read, nodes and guests, and the inventory of the scope.
/// </summary>
internal sealed record LoadAnalysis(PeakSummary Summary, int Guests, int Unread, int TotalGuests, IReadOnlyList<PeakNode>? NodeRows = null,
    IReadOnlyList<PeakGuest>? GuestRows = null, IReadOnlyList<NodeSummary>? InventoryNodes = null, IReadOnlyList<GuestSummary>? InventoryGuests = null, int ClusterNodes = 0);

/// <summary>
///     Load analysis of a datacenter or a node: reads the rrddata of the nodes and guests (same period, same consolidation)
///     and calls <see cref="LoadAnalysisRules" />. Used by <c>get_peaks</c> and by the "Load and optimization" report: a single computation.
///     Read only.
/// </summary>
internal interface ILoadAnalysisService
{
    /// <summary>Peaks and complements per node; <paramref name="node" />: exact name of an online node of the datacenter, or several separated by
    /// commas, null for all.</summary>
    Task<LoadAnalysis> AnalyzeAsync(string datacenterId, string? node, string timeframe, string cf, double saturation, int maxGuests, TimeZoneInfo zone,
        CancellationToken ct);

    /// <summary>rrddata history of a Proxmox path (node, guest, storage).</summary>
    Task<IReadOnlyList<RrdRow>> ReadAsync(DatacenterRecord record, string path, string timeframe, string cf, CancellationToken ct);

    /// <summary>Like <see cref="ReadAsync" />, null if Proxmox does not answer (right, node stopped).</summary>
    Task<IReadOnlyList<RrdRow>?> TryReadAsync(DatacenterRecord record, string path, string timeframe, string cf, CancellationToken ct);

    /// <summary>Memory merged by KSM on a node (bytes), read right now from its status; null if Proxmox does not give it.</summary>
    Task<double?> TryReadKsmAsync(DatacenterRecord record, string node, CancellationToken ct);

    /// <summary>Histories of several guests, read in parallel; an unreadable guest returns null.</summary>
    Task<List<(GuestSummary Guest, IReadOnlyList<RrdRow>? Rows)>> ReadGuestsAsync(DatacenterRecord record, IEnumerable<GuestSummary> guests, string timeframe,
        string cf, CancellationToken ct);
}

internal sealed class LoadAnalysisService(IInventoryService inventory, IProxmoxClientFactory clients, IAuditRepository audit, ISettingsService settings)
    : ILoadAnalysisService
{
    public async Task<LoadAnalysis> AnalyzeAsync(string datacenterId, string? node, string timeframe, string cf, double saturation, int maxGuests,
        TimeZoneInfo zone, CancellationToken ct)
    {
        var record = await inventory.GetDatacenterAsync(datacenterId, ct);
        var dashboard = await inventory.GetDashboardAsync(datacenterId, false, ct);
        var (nodes, all) = Perimeter(datacenterId, node, dashboard.Nodes, dashboard.Guests);
        // Node histories read at the same time as those of the guests (instead of one node after another, following the guests).
        var nodeReads = Task.WhenAll(nodes.Select(async n => new PeakNode(n.Name, await TryReadAsync(record, $"nodes/{n.Name}", timeframe, cf, ct) ?? [])));
        var read = await ReadGuestsAsync(record, all.Take(maxGuests), timeframe, cf, ct);
        // History of the current VM only (Proxmox keeps it per ID): cut at the known creation, like the "Max 24 h".
        var births = await BirthsAsync(record, ct);
        read = [.. read.Select(r => (r.Guest, r.Rows is null ? null
            : GuestCreationRules.SinceCreation(r.Rows, x => DateTimeOffset.FromUnixTimeSeconds(x.Time), births.TryGetValue(r.Guest.VmId, out var at) ? at : null)))];
        var nodeRows = await nodeReads;
        return Compose(datacenterId, nodes, all, dashboard.Nodes, nodeRows, read.ToDictionary(r => r.Guest.VmId, r => r.Rows), saturation, maxGuests, zone);
    }

    /// <summary>
    ///     Same analysis on the current inventory (report served from its snapshot): histories already read are kept; allocation,
    ///     node, name and state of each guest re-read (VM modified or migrated by wilco seen right away). <paramref name="missing" />: a guest or
    ///     an online node absent from the histories read (VM created since), to re-read in the background; it is counted as not read until then.
    /// </summary>
    internal static LoadAnalysis Recompose(LoadAnalysis read, string datacenterId, string? node, IReadOnlyList<NodeSummary> nodesNow, IReadOnlyList<GuestSummary> guestsNow,
        double saturation, int maxGuests, TimeZoneInfo zone, out bool missing)
    {
        var (nodes, all) = Perimeter(datacenterId, node, nodesNow, guestsNow);
        var rows = (read.GuestRows ?? []).ToDictionary(g => g.VmId, g => g.Rows);
        var attempted = (read.InventoryGuests ?? []).Take(maxGuests).Select(g => g.VmId).ToHashSet();
        var nodeRows = (read.NodeRows ?? []).ToDictionary(n => n.Name, StringComparer.Ordinal);
        missing = all.Take(maxGuests).Any(g => !attempted.Contains(g.VmId)) || nodes.Any(n => !nodeRows.ContainsKey(n.Name));
        return Compose(datacenterId, nodes, all, nodesNow, [.. nodes.Select(n => nodeRows.GetValueOrDefault(n.Name) ?? new PeakNode(n.Name, []))],
            attempted.ToDictionary(id => id, id => rows.GetValueOrDefault(id)), saturation, maxGuests, zone);
    }

    /// <summary>Online nodes and guests (excluding templates) of the datacenter, or of the requested nodes; guests by node then number.</summary>
    private static (List<NodeSummary> Nodes, List<GuestSummary> Guests) Perimeter(string datacenterId, string? node, IEnumerable<NodeSummary> nodes, IEnumerable<GuestSummary> guests)
    {
        var wanted = node?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        return ([.. nodes.Where(n => n.DatacenterId == datacenterId && n.Online && (wanted is not { Count: > 0 } || wanted.Contains(n.Name)))],
            [.. guests.Where(g => g.DatacenterId == datacenterId && !g.IsTemplate && (wanted is not { Count: > 0 } || wanted.Contains(g.Node)))
                .OrderBy(g => g.Node, StringComparer.Ordinal).ThenBy(g => g.VmId)]);
    }

    /// <summary>Peak summary: guests read (non-empty history) with their inventory allocation, the others counted as not read.</summary>
    private static LoadAnalysis Compose(string datacenterId, List<NodeSummary> nodes, List<GuestSummary> all, IEnumerable<NodeSummary> allNodes, IReadOnlyList<PeakNode> nodeRows,
        IReadOnlyDictionary<int, IReadOnlyList<RrdRow>?> rows, double saturation, int maxGuests, TimeZoneInfo zone)
    {
        var taken = all.Take(maxGuests).ToList();
        var guests = taken.Where(g => rows.GetValueOrDefault(g.VmId) is not null)
            .Select(g => new PeakGuest(g.VmId, g.Name, g.Node, g.CpuCores, g.MemTotal, rows[g.VmId]!, g.Status, g.Type)).ToList();
        var nodeList = nodeRows.ToList();
        return new LoadAnalysis(LoadAnalysisRules.Peaks(nodeList, guests, saturation, zone), guests.Count, taken.Count - guests.Count, all.Count,
            nodeList, guests, nodes, all, allNodes.Count(n => n.DatacenterId == datacenterId && n.Online));
    }

    /// <summary>Known creations of the datacenter's IDs (audit log, tasks); unreadable: none (whole history, as before).</summary>
    private async Task<IReadOnlyDictionary<int, DateTimeOffset>> BirthsAsync(DatacenterRecord record, CancellationToken ct)
    {
        try
        {
            return await GuestCreationReader.ReadAllAsync(clients.CreateReader(record), record.Id, audit, settings, ct);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            return new Dictionary<int, DateTimeOffset>();
        }
    }

    public async Task<IReadOnlyList<RrdRow>> ReadAsync(DatacenterRecord record, string path, string timeframe, string cf, CancellationToken ct) =>
        McpMetricsRules.Parse(await clients.CreateReader(record).GetAsync<JsonElement>($"{path}/rrddata",
            new Dictionary<string, string?> { ["timeframe"] = timeframe, ["cf"] = cf }, ct));

    public async Task<IReadOnlyList<RrdRow>?> TryReadAsync(DatacenterRecord record, string path, string timeframe, string cf, CancellationToken ct)
    {
        try
        {
            return await ReadAsync(record, path, timeframe, cf, ct);
        }
        catch (ApiException)
        {
            return null;
        }
    }

    public async Task<double?> TryReadKsmAsync(DatacenterRecord record, string node, CancellationToken ct)
    {
        try
        {
            return McpMetricsRules.KsmShared(await clients.CreateReader(record).GetAsync<JsonElement>($"nodes/{node}/status", ct: ct));
        }
        catch (ApiException)
        {
            // KSM: optional, the rest holds without it.
            return null;
        }
    }

    public async Task<List<(GuestSummary Guest, IReadOnlyList<RrdRow>? Rows)>> ReadGuestsAsync(DatacenterRecord record, IEnumerable<GuestSummary> guests,
        string timeframe, string cf, CancellationToken ct)
    {
        var read = new ConcurrentBag<(GuestSummary, IReadOnlyList<RrdRow>?)>();
        await Parallel.ForEachAsync(guests, ct, async (guest, token) =>
            read.Add((guest, await TryReadAsync(record, new GuestContext(record, guest).Path, timeframe, cf, token))));
        return [.. read.OrderBy(r => r.Item1.Node, StringComparer.Ordinal).ThenBy(r => r.Item1.VmId)];
    }
}
