using System.Collections.Concurrent;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>A node below the advised value of vhost max_mem_regions: value in place, advised value, running VMs and containers, RAM, persistent
/// setting present or not.</summary>
internal sealed record VhostNode(string Node, int Current, int Recommended, int Vms, int Cts, long RamBytes, bool Configured);

/// <summary>
///     "vhost max_mem_regions" advice: one information item per datacenter for the online nodes whose vhost module value, read
///     by the maintenance SSH key ("vhost-facts", read only), is below what their RAM and VMs ask for. Advice only: the
///     command is given in "Explain", nothing is applied (<see cref="HealthSolutionRules.IsInformationOnly" />). Without a key, node not reached or
///     script older than it: nothing. Reading kept for the duration of the operations.materiel.cache setting.
/// </summary>
internal sealed class VhostHealthContribution(NodeSshService ssh, IInventoryService inventory, ISettingsService settings, TimeProvider time,
    ILogger<VhostHealthContribution> logger) : IHealthContribution
{
    private readonly ConcurrentDictionary<(string Datacenter, string Node), (DateTimeOffset Until, (int? Current, bool Configured)? Value)> _Cache = new();

    public string Name => Messages.Sante_Check_Vhost;

    public async Task CheckDatacenterAsync(DatacenterRecord dc, HealthService.AddFinding add, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(add);
        if (!settings.GetBoolean(VhostSettings.Enabled) || !await ssh.IsReadyAsync(ct))
            return;
        var joined = await ssh.JoinedAsync(dc.Id, ct);
        var nodes = (await inventory.GetNodesAsync(dc, ct)).Where(n => n.Online && joined.TryGetValue(n.Name, out var v) && v >= NodeSshRules.MinVersion(NodeSshCommand.VhostFacts))
            .OrderBy(n => n.Name, StringComparer.Ordinal).ToList();
        if (nodes.Count == 0)
            return;
        var guests = await inventory.GetGuestsAsync(dc, ct);
        var read = new List<(string Node, long RamBytes, int Vms, int Cts, int Current, bool Configured)>();
        foreach (var node in nodes)
        {
            if (await FactsAsync(dc, node.Name, ct) is not { Current: { } current } facts)
                continue;
            var running = guests.Where(g => g.Node == node.Name && g.IsRunning).ToList();
            read.Add((node.Name, node.MemTotal, running.Count(g => g.Type == GuestType.Qemu), running.Count(g => g.Type == GuestType.Lxc), current, facts.Configured));
        }

        var rows = Rows(read);
        if (rows.Count == 0)
            return;
        add(new HealthService.AlertId(HealthCheckIds.HostVhostRegions), HealthSeverity.Info, () => Finding(dc, rows)!.Category, () => Finding(dc, rows)!.Title,
            () => Finding(dc, rows)!.Detail, Finding(dc, rows)!.Link, () => Finding(dc, rows)!.Items);
    }

    /// <summary>The nodes that run VMs and whose value in place is below the need (pure core); those that are fine or without VMs are not in it.</summary>
    internal static IReadOnlyList<VhostNode> Rows(IEnumerable<(string Node, long RamBytes, int Vms, int Cts, int Current, bool Configured)> read) =>
        [.. read.Where(r => VhostRegionsRules.Advise(r.Current, r.RamBytes, r.Vms, r.Cts))
            .Select(r => new VhostNode(r.Node, r.Current, VhostRegionsRules.Recommended(r.RamBytes, r.Vms, r.Cts), r.Vms, r.Cts, r.RamBytes, r.Configured))];

    /// <summary>"vhost memory regions" item of a datacenter (pure core), null if no node is below the advised value.</summary>
    internal static HealthFindingDto? Finding(DatacenterRecord dc, IReadOnlyList<VhostNode> rows)
    {
        if (rows.Count == 0)
            return null;
        return new HealthFindingDto
        {
            Severity = HealthSeverity.Info,
            Check = HealthCheckIds.HostVhostRegions,
            Category = Messages.Sante_Category_Optimizations,
            Title = string.Format(CultureInfo.CurrentCulture, Words.Of(rows.Count, Messages.Health_Vhost_One, Messages.Health_Vhost_Many), rows.Count),
            Detail = Messages.Health_Vhost_Detail,
            DatacenterName = dc.Name,
            Link = AppLinks.Node(dc.Id, rows[0].Node),
            Items = rows.Select(r => new HealthItemDto
            {
                Label = r.Node, Link = AppLinks.Node(dc.Id, r.Node),
                Note = string.Format(CultureInfo.CurrentCulture, Messages.Health_Vhost_Item, r.Current, r.Recommended, r.Vms, r.Cts, DisplayFormat.Bytes(r.RamBytes))
                       + (r.Configured ? ", " + Messages.Health_Vhost_Configured : "")
            }).ToList()
        };
    }

    private async Task<(int? Current, bool Configured)?> FactsAsync(DatacenterRecord dc, string node, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (_Cache.TryGetValue((dc.Id, node), out var hit) && hit.Until > now)
            return hit.Value;
        var value = await ReadAsync(dc, node, ct);
        var minutes = Math.Max(0, settings.GetInteger(MaterielCacheSettings.CacheMinutes));
        if (minutes > 0)
            _Cache[(dc.Id, node)] = (now + TimeSpan.FromMinutes(minutes), value);
        return value;
    }

    /// <summary>Never a first contact: the node is already reached (host key retained by "Try" in Integrations). Failed reading: null, never an
    /// error.</summary>
    private async Task<(int? Current, bool Configured)?> ReadAsync(DatacenterRecord dc, string node, CancellationToken ct)
    {
        try
        {
            var run = await ssh.RunAsync(dc, node, NodeSshCommand.VhostFacts, AppUser.System, static _ => Task.CompletedTask, ct);
            return run.Success ? VhostRegionsRules.Parse(run.Output) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug("vhost max_mem_regions de {Node} illisible : {Message}", node, ex.Message);
            return null;
        }
    }
}
