using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Reports › Load and optimization, recommendations computed without AI: tested pure core. Each rule reads the
///     block of a datacenter and its thresholds (catalog parameters, carried by the report); a rule whose data is missing produces
///     nothing. Sorted by importance, the recommendations already done last.
/// </summary>
public static class LoadRecommendationRules
{
    public const string SectionVcpu = "vcpu";
    public const string SectionMemory = "memory";
    public const string SectionHosts = "hosts";
    public const string SectionCeph = "ceph";

    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>The recommendations of all the datacenters of the report: to do first, from the most important to the least important.</summary>
    public static IReadOnlyList<LoadRecommendation> Compute(LoadReportDto report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return
        [
            .. report.Datacenters.SelectMany(dc => Compute(dc, report.Recommend, report.Node is null))
                .OrderBy(r => r.State).ThenByDescending(r => r.Weight).ThenBy(r => r.DatacenterName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r => r.Id, StringComparer.Ordinal)
        ];
    }

    /// <summary>
    ///     The recommendations of a datacenter. <paramref name="allNodes" />: the report covers all the nodes; otherwise, the rules that
    ///     compare the nodes with each other (RAM gap, node without OSD) stay silent.
    /// </summary>
    public static IReadOnlyList<LoadRecommendation> Compute(LoadDatacenterDto dc, LoadRecommendationThresholds thresholds, bool allNodes = true)
    {
        ArgumentNullException.ThrowIfNull(dc);
        ArgumentNullException.ThrowIfNull(thresholds);
        if (dc.Error is not null)
            return [];
        return
        [
            .. new[]
            {
                CephFull(dc, thresholds, allNodes), CephCopies(dc, allNodes), Iowait(dc, thresholds), Vcpu(dc, thresholds),
                RamSpread(dc, thresholds, allNodes), MixedClasses(dc), OsdLatency(dc, thresholds)
            }.OfType<LoadRecommendation>()
        ];
    }

    /// <summary>"to do" and "done" count.</summary>
    public static (int Todo, int Done) Counts(IReadOnlyList<LoadRecommendation> items) =>
        (items.Count(r => r.State == LoadRecState.Todo), items.Count(r => r.State == LoadRecState.Done));

    /// <summary>Axes in display order, with the number of recommendations of each (axes without a recommendation omitted).</summary>
    public static IReadOnlyList<(LoadRecAxis Axis, int Count)> ByAxis(IEnumerable<LoadRecommendation> items) =>
        [.. items.GroupBy(r => r.Axis).OrderBy(g => g.Key).Select(g => (g.Key, g.Count()))];

    /// <summary>Short name of an axis, as the report displays it.</summary>
    public static string AxisLabel(LoadRecAxis axis) => axis switch
    {
        LoadRecAxis.Configuration => T("Configuration"),
        LoadRecAxis.Cpu => T("CPU"),
        LoadRecAxis.Ram => T("RAM"),
        LoadRecAxis.Storage => T("Stockage"),
        LoadRecAxis.Network => T("Réseau"),
        _ => T("Matériel")
    };

    /// <summary>Bootstrap Icons icon of an axis.</summary>
    public static string AxisIcon(LoadRecAxis axis) => axis switch
    {
        LoadRecAxis.Configuration => "bi-sliders",
        LoadRecAxis.Cpu => "bi-cpu",
        LoadRecAxis.Ram => "bi-memory",
        LoadRecAxis.Storage => "bi-hdd",
        LoadRecAxis.Network => "bi-ethernet",
        _ => "bi-motherboard"
    };

    // --- Ceph ---

    /// <summary>Ceph host(s) above the usage threshold, with the margin before "nearfull".</summary>
    private static LoadRecommendation? CephFull(LoadDatacenterDto dc, LoadRecommendationThresholds thresholds, bool allNodes)
    {
        if (!CephReadable(dc.Ceph))
            return null;
        var full = dc.Ceph.Hosts.Where(h => h.Total > 0).Select(h => (h.Name, Ratio: (double)h.Used / h.Total))
            .Where(h => h.Ratio * 100 >= thresholds.CephFullPercent).OrderByDescending(h => h.Ratio).ThenBy(h => h.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (full.Count == 0)
            return null;
        var top = full[0].Ratio;
        var withoutOsd = allNodes ? NodesWithoutOsd(dc) : [];
        var near = dc.Ceph.NearfullRatio;
        var finding = T("Ceph : {0} à {1}, alerte à {2}", Names(full.Select(h => h.Name)), Whole(top), Whole(near));
        var gesture = withoutOsd.Count > 0 ? T("Ajouter des OSD sur {0}", Names(withoutOsd)) : T("Ajouter des OSD ou libérer de la place");
        return Make(dc, "ceph-full", LoadRecAxis.Storage, finding, gesture, Section(SectionCeph, T("Voir Ceph")),
            Math.Clamp(50 + (int)Math.Round((top * 100 - thresholds.CephFullPercent) * 2) + (top >= near - 0.05 ? 20 : 0), 0, 100));
    }

    /// <summary>3 copies on exactly 3 OSD hosts while one node has none; done when 4 hosts or more carry some.</summary>
    private static LoadRecommendation? CephCopies(LoadDatacenterDto dc, bool allNodes)
    {
        if (!CephReadable(dc.Ceph) || !dc.Ceph.Pools.Any(p => p.Size == 3))
            return null;
        var osdHosts = dc.Ceph.Hosts.Count(h => h.Osds > 0);
        if (osdHosts == 3 && allNodes && NodesWithoutOsd(dc) is { Count: > 0 } without)
        {
            return Make(dc, "ceph-copies", LoadRecAxis.Storage, T("Ceph : 3 copies sur 3 hôtes seulement"),
                T("Ajouter des OSD sur {0} : une panne d'hôte pourra être reconstruite", Names(without)), Section(SectionCeph, T("Voir Ceph")), 55);
        }

        return osdHosts >= 4
            ? Make(dc, "ceph-copies", LoadRecAxis.Storage, T("Ceph : 3 copies sur {0} hôtes", osdHosts), T("Une panne d'hôte peut être reconstruite"),
                Section(SectionCeph, T("Voir Ceph")), 0, LoadRecState.Done)
            : null;
    }

    /// <summary>Pools on OSDs of mixed classes (nvme and ssd…); done when each pool has its class.</summary>
    private static LoadRecommendation? MixedClasses(LoadDatacenterDto dc)
    {
        if (!CephReadable(dc.Ceph))
            return null;
        var classes = dc.Ceph.Osds.Select(o => o.DeviceClass?.Trim().ToLowerInvariant()).Where(c => !string.IsNullOrEmpty(c)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (classes.Count < 2 || dc.Ceph.Pools.Count == 0)
            return null;
        var mixed = dc.Ceph.Pools.Where(p => string.IsNullOrEmpty(p.DeviceClass)).Select(p => p.Name).ToList();
        if (mixed.Count == 0)
        {
            return Make(dc, "ceph-classes", LoadRecAxis.Configuration, T("Ceph : un pool par classe de disque ({0})", Names(classes!)),
                T("Chaque pool reste sur des disques de même vitesse"), Section(SectionCeph, T("Voir Ceph")), 0, LoadRecState.Done);
        }

        var pools = mixed.Count == 1 ? T("pool {0}", mixed[0]) : T("{0} pools", mixed.Count);
        return Make(dc, "ceph-classes", LoadRecAxis.Configuration, T("Ceph : {0} sur des OSD {1} mélangés", pools, Names(classes!)),
            T("Une règle CRUSH par classe de disque : chaque pool reste sur des disques de même vitesse"), Section(SectionCeph, T("Voir Ceph")), 45);
    }

    /// <summary>OSD commit latency above the threshold (snapshot of the reading).</summary>
    private static LoadRecommendation? OsdLatency(LoadDatacenterDto dc, LoadRecommendationThresholds thresholds)
    {
        if (!CephReadable(dc.Ceph))
            return null;
        var slow = dc.Ceph.Osds.Where(o => o.CommitLatencyMs is { } ms && ms >= thresholds.OsdLatencyMs).OrderByDescending(o => o.CommitLatencyMs).ToList();
        if (slow.Count == 0)
            return null;
        var worst = slow[0];
        var ms = worst.CommitLatencyMs!.Value;
        var finding = slow.Count == 1
            ? T("Ceph : {0}{1}, latence de commit {2} ms", worst.Name, worst.Host is null ? "" : $" ({worst.Host})", Number(ms))
            : T("Ceph : {0} OSD avec une latence de commit jusqu'à {1} ms", slow.Count, Number(ms));
        return Make(dc, "ceph-latency", LoadRecAxis.Storage, finding, T("Vérifier l'état du disque (SMART) et le réseau Ceph"), Section(SectionCeph, T("Voir Ceph")),
            Math.Clamp(40 + (int)Math.Round(ms / Math.Max(thresholds.OsdLatencyMs, 1) * 5), 0, 90));
    }

    // --- Hosts, CPU, RAM ---

    /// <summary>I/O wait of a node above the threshold (peak; the RRD wait is a share from 0 to 1).</summary>
    private static LoadRecommendation? Iowait(LoadDatacenterDto dc, LoadRecommendationThresholds thresholds)
    {
        var waits = dc.Hosts.Where(h => h.IowaitPeak is { } w && w * 100 >= thresholds.IowaitPercent).OrderByDescending(h => h.IowaitPeak).ToList();
        if (waits.Count == 0)
            return null;
        var peak = waits[0].IowaitPeak!.Value * 100;
        var finding = waits.Count == 1
            ? T("{0} : attente E/S jusqu'à {1}", waits[0].Node, Whole(peak / 100))
            : T("{0} : attente E/S jusqu'à {1} ({2} nœuds)", waits[0].Node, Whole(peak / 100), waits.Count);
        return Make(dc, "iowait", LoadRecAxis.Storage, finding, T("Déplacer les disques les plus actifs vers un stockage plus rapide ou vers Ceph"),
            Section(SectionHosts, T("Voir les hôtes")), Math.Clamp(50 + (int)Math.Round(peak - thresholds.IowaitPercent), 0, 100));
    }

    /// <summary>Running VM with more vCPUs than the cores used at peak (plus a margin).</summary>
    private static LoadRecommendation? Vcpu(LoadDatacenterDto dc, LoadRecommendationThresholds thresholds)
    {
        var oversized = dc.CpuGuests.Where(g => g.VCpus >= 2).Select(g => (Guest: g, Needed: NeededVcpus(g.PeakCores, thresholds.VcpuHeadroomPercent)))
            .Where(g => g.Guest.VCpus > g.Needed).OrderByDescending(g => g.Guest.VCpus - g.Needed).ThenBy(g => g.Guest.VmId).ToList();
        if (oversized.Count == 0)
            return null;
        var top = oversized[0];
        var finding = T("{0} VM avec plus de vCPU que les cœurs utilisés au pic", oversized.Count);
        return Make(dc, "vcpu", LoadRecAxis.Cpu, finding, T("Réduire les vCPU, par exemple {0} de {1} à {2}", top.Guest.Name, top.Guest.VCpus, top.Needed),
            Section(SectionVcpu, T("Voir les vCPU")), Math.Clamp(30 + Math.Min(oversized.Count, 20), 0, 100));
    }

    /// <summary>vCPUs sufficient for a peak of used cores, margin included (at least 1).</summary>
    public static int NeededVcpus(double peakCores, int headroomPercent) =>
        Math.Max(1, (int)Math.Ceiling(Math.Max(peakCores, 0) * (1 + Math.Max(headroomPercent, 0) / 100.0) - 1e-9));

    /// <summary>Gap in used RAM (host peak) between the most and the least loaded node, beyond the Health threshold.</summary>
    private static LoadRecommendation? RamSpread(LoadDatacenterDto dc, LoadRecommendationThresholds thresholds, bool allNodes)
    {
        if (!allNodes)
            return null;
        var nodes = dc.MemoryNodes.Where(n => n is { HostTotal: > 0, HostPeak: not null }).Select(n => (n.Node, Ratio: n.HostPeak!.Value / n.HostTotal!.Value)).ToList();
        if (nodes.Count < 2)
            return null;
        var high = nodes.MaxBy(n => n.Ratio);
        var low = nodes.MinBy(n => n.Ratio);
        var spread = high.Ratio - low.Ratio;
        if (spread * 100 <= thresholds.RamSpreadPoints)
            return null;
        return Make(dc, "ram-spread", LoadRecAxis.Ram, T("Écart de RAM de {0} entre nœuds", DisplayFormat.Points(spread, false)), T("Migrer des VM de {0} vers {1}", high.Node, low.Node),
            new LoadRecLink(LoadRecLinkKind.Tool, ToolIds.Rebalance, T("Rééquilibrer la RAM")), Math.Clamp(35 + (int)Math.Round(spread * 100 - thresholds.RamSpreadPoints), 0, 100));
    }

    // --- Aides ---

    private static bool CephReadable(LoadCephDto ceph) => ceph is { Installed: true, Error: null } && ceph.Hosts.Count > 0;

    /// <summary>Nodes of the report that have no OSD.</summary>
    private static List<string> NodesWithoutOsd(LoadDatacenterDto dc)
    {
        var withOsd = dc.Ceph.Hosts.Where(h => h.Osds > 0).Select(h => h.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. dc.Nodes.Select(n => n.Node).OfType<string>().Where(n => !withOsd.Contains(n)).Order(StringComparer.CurrentCultureIgnoreCase)];
    }

    private static LoadRecommendation Make(LoadDatacenterDto dc, string id, LoadRecAxis axis, string finding, string gesture, LoadRecLink link, int weight,
        LoadRecState state = LoadRecState.Todo) => new()
    {
        Id = id, DatacenterId = dc.DatacenterId, DatacenterName = dc.DatacenterName, Axis = axis, Finding = finding, Gesture = gesture, Link = link,
        Weight = weight, State = state
    };

    private static LoadRecLink Section(string target, string label) => new(LoadRecLinkKind.Section, target, label);

    /// <summary>"pve-node-11", "pve-node-11 and pve-node-13", "pve-node-11, pve-node-12 and pve-node-13".</summary>
    public static string Names(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => "",
            1 => list[0],
            _ => T("{0} et {1}", string.Join(", ", list.Take(list.Count - 1)), list[^1])
        };
    }

    private static string Whole(double fraction) => Math.Round(fraction * 100, MidpointRounding.AwayFromZero).ToString("0", _Culture) + DisplayFormat.PercentSign;

    private static string Number(double value) => value.ToString("0.#", _Culture);
}
