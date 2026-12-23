using Entities.Models;
using Entities.Resources;

namespace Wilco.Api.Services;

/// <summary>
///     Limiting factors and node indicators (pure core): one row per crossed rule, with finding,
///     measure, threshold, action, time and those concerned, sorted by severity. Ceph (p95 latency of the readings, otherwise instantaneous) and
///     power (Redfish) included.
/// </summary>
internal static class LoadLimitRules
{
    private const double Mib = 1024d * 1024;

    public static IReadOnlyList<LoadLimitDto> Limits(IReadOnlyList<LoadNodeFacts> facts, IReadOnlyList<LoadSaturatedVmDto> saturated, LoadN1Dto? n1,
        LoadCapacityThresholds t, LoadTraceDto trace, LoadCephDto? ceph = null)
    {
        var lines = new List<LoadLimitDto>();
        var nodeTrace = trace with { Sources = [LoadSource.NodeRrd] };
        foreach (var f in facts)
        {
            if (f.ThreadsPercent is { } cpu && cpu > t.CpuPercent)
                lines.Add(Node(LoadLimitKind.HostCpu, f.Node, cpu, t.CpuPercent, "%", LoadWhen.Immediate, LoadSeverity.High, nodeTrace));
            if (f.PsiP95 is { } psi && psi > t.ContentionPercent)
                lines.Add(Node(LoadLimitKind.Contention, f.Node, psi, t.ContentionPercent, "%", LoadWhen.Immediate, LoadSeverity.High, nodeTrace));
            if (f.RamAllocatedPercent is { } ram && ram > 100)
                lines.Add(Node(LoadLimitKind.RamOvercommit, f.Node, ram, 100, "%", LoadWhen.Immediate, LoadSeverity.Critical,
                    trace with { Sources = [LoadSource.Inventory, LoadSource.NodeRrd] }));
            if (f.SwapPeak is { } swap && swap / Mib > t.SwapMib)
                lines.Add(Node(LoadLimitKind.Swap, f.Node, swap / Mib, t.SwapMib, "MiB", LoadWhen.Immediate, LoadSeverity.High, nodeTrace));
            if (f.IowaitP95 is { } io && io > t.IowaitPercent)
                lines.Add(Node(LoadLimitKind.LocalDisk, f.Node, io, t.IowaitPercent, "%", LoadWhen.Purchase, LoadSeverity.Medium, nodeTrace));
            if (f.PowerPercent is { } power && power > t.PowerPercent)
                lines.Add(Node(LoadLimitKind.Power, f.Node, power, t.PowerPercent, "%", LoadWhen.Purchase, LoadSeverity.High, f.PowerTrace ?? trace with { Sources = [LoadSource.Redfish] }));
        }

        var vmTrace = trace with { Sources = [LoadSource.GuestRrd] };
        Vms(lines, saturated, LoadSaturation.Anomaly, LoadLimitKind.VmAnomaly, v => v.LongestFullSeconds / 3600d, t.AnomalyHours, "h", LoadWhen.Immediate,
            LoadSeverity.High, vmTrace);
        Vms(lines, saturated, LoadSaturation.Undersized, LoadLimitKind.VmUndersized, v => v.BusyHoursPerMonth, t.UndersizedHours, "h", LoadWhen.VmRestart,
            LoadSeverity.Medium, vmTrace);
        Vms(lines, saturated, LoadSaturation.Burst, LoadLimitKind.VmBurst, v => v.PeakPercent, t.BurstPercent, "%", LoadWhen.Purchase, LoadSeverity.Low, vmTrace);
        if (Ceph(ceph, t, trace) is { } slow)
            lines.Add(slow);
        if (n1 is { Fits: false })
        {
            lines.Add(new LoadLimitDto
            {
                Kind = LoadLimitKind.N1, Finding = Messages.Load_Limit_N1_Finding, Action = N1Action(n1),
                Measure = Math.Max(n1.RamPercent ?? 0, n1.CpuPercent ?? 0), Threshold = 100, Unit = "%", When = LoadWhen.Purchase, Severity = LoadSeverity.Critical,
                Nodes = [n1.Node], Concerned = [n1.Node], Trace = n1.Trace
            });
        }

        return [.. lines.OrderBy(l => l.Severity).ThenByDescending(l => l.Threshold > 0 ? l.Measure / l.Threshold : l.Measure).ThenBy(l => l.Kind)];
    }

    /// <summary>Action for the loss of a node: what is really short (RAM, cores, or both); a node without measure keeps "RAM" as before.</summary>
    private static string N1Action(LoadN1Dto n1)
    {
        var ram = n1.RamPercent > 100 || n1.RamMissing > 0;
        var cpu = n1.CpuPercent > 100 || n1.CpuMissing > 0;
        return ram && cpu ? Messages.Load_Limit_N1_ActionBoth : cpu ? Messages.Load_Limit_N1_ActionCpu : Messages.Load_Limit_N1_Action;
    }

    /// <summary>OSD commit latency beyond the threshold: the p95 of the period's readings, otherwise the instantaneous value (then from/to = the
    /// time of the reading).</summary>
    private static LoadLimitDto? Ceph(LoadCephDto? ceph, LoadCapacityThresholds t, LoadTraceDto trace)
    {
        if (ceph is not { Installed: true })
            return null;
        var slow = ceph.Osds.Select(o => (Osd: o, Ms: o.CommitP95Ms ?? o.CommitLatencyMs)).Where(o => o.Ms > t.CephLatencyMs).OrderByDescending(o => o.Ms)
            .ThenBy(o => o.Osd.Name, StringComparer.Ordinal).ToList();
        if (slow.Count == 0)
            return null;
        var sampled = slow.Any(o => o.Osd.CommitP95Ms is not null);
        return new LoadLimitDto
        {
            Kind = LoadLimitKind.Ceph, Finding = Finding(LoadLimitKind.Ceph), Action = Action(LoadLimitKind.Ceph), Measure = slow[0].Ms!.Value, Threshold = t.CephLatencyMs,
            Unit = "ms", When = LoadWhen.Watch, Severity = LoadSeverity.Medium,
            Nodes = [.. slow.Select(o => o.Osd.Host).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Concerned = [.. slow.Select(o => o.Osd.Name)],
            Trace = trace with
            {
                Sources = [LoadSource.Ceph], From = sampled ? ceph.LatencyFrom ?? ceph.ReadAt : ceph.ReadAt, To = ceph.ReadAt, StepSeconds = null
            }
        };
    }

    private static LoadLimitDto Node(LoadLimitKind kind, string node, double measure, double threshold, string unit, LoadWhen when, LoadSeverity severity,
        LoadTraceDto trace) => new()
    {
        Kind = kind, Finding = Finding(kind), Action = Action(kind), Measure = measure, Threshold = threshold, Unit = unit, When = when, Severity = severity,
        Nodes = [node], Concerned = [node], Trace = trace
    };

    private static void Vms(List<LoadLimitDto> lines, IReadOnlyList<LoadSaturatedVmDto> saturated, LoadSaturation category, LoadLimitKind kind,
        Func<LoadSaturatedVmDto, double> measure, double threshold, string unit, LoadWhen when, LoadSeverity severity, LoadTraceDto trace)
    {
        var vms = saturated.Where(v => v.Category == category).ToList();
        if (vms.Count == 0)
            return;
        lines.Add(new LoadLimitDto
        {
            Kind = kind, Finding = Finding(kind), Action = Action(kind), Measure = vms.Max(measure), Threshold = threshold, Unit = unit, When = when,
            Severity = severity, Nodes = [.. vms.Select(v => v.Node).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Concerned = [.. vms.Select(v => v.Name)], Trace = trace
        });
    }

    private static string Finding(LoadLimitKind kind) => kind switch
    {
        LoadLimitKind.HostCpu => Messages.Load_Limit_HostCpu_Finding,
        LoadLimitKind.Contention => Messages.Load_Limit_Contention_Finding,
        LoadLimitKind.VmUndersized => Messages.Load_Limit_VmUndersized_Finding,
        LoadLimitKind.VmAnomaly => Messages.Load_Limit_VmAnomaly_Finding,
        LoadLimitKind.VmBurst => Messages.Load_Limit_VmBurst_Finding,
        LoadLimitKind.RamOvercommit => Messages.Load_Limit_RamOvercommit_Finding,
        LoadLimitKind.Swap => Messages.Load_Limit_Swap_Finding,
        LoadLimitKind.LocalDisk => Messages.Load_Limit_LocalDisk_Finding,
        LoadLimitKind.Ceph => Messages.Load_Limit_Ceph_Finding,
        LoadLimitKind.Power => Messages.Load_Limit_Power_Finding,
        _ => Messages.Load_Limit_N1_Finding
    };

    private static string Action(LoadLimitKind kind) => kind switch
    {
        LoadLimitKind.HostCpu => Messages.Load_Limit_HostCpu_Action,
        LoadLimitKind.Contention => Messages.Load_Limit_Contention_Action,
        LoadLimitKind.VmUndersized => Messages.Load_Limit_VmUndersized_Action,
        LoadLimitKind.VmAnomaly => Messages.Load_Limit_VmAnomaly_Action,
        LoadLimitKind.VmBurst => Messages.Load_Limit_VmBurst_Action,
        LoadLimitKind.RamOvercommit => Messages.Load_Limit_RamOvercommit_Action,
        LoadLimitKind.Swap => Messages.Load_Limit_Swap_Action,
        LoadLimitKind.LocalDisk => Messages.Load_Limit_LocalDisk_Action,
        LoadLimitKind.Ceph => Messages.Load_Limit_Ceph_Action,
        LoadLimitKind.Power => Messages.Load_Limit_Power_Action,
        _ => Messages.Load_Limit_N1_Action
    };

    /// <summary>Indicators of a node: red beyond the threshold, orange beyond the targeted fill (CPU) or half the threshold (contention, disk); RAM:
    /// orange beyond the threshold, red halfway between the threshold and 100 %.</summary>
    public static IReadOnlyList<LoadNodeHealthDto> Health(IReadOnlyList<LoadNodeFacts> facts, LoadN1Dto? n1, IReadOnlyDictionary<string, NodeHardwareSpecs?> specs,
        LoadCapacityThresholds t) =>
    [
        .. facts.Select(f => new LoadNodeHealthDto
        {
            Node = f.Node, CpuModel = specs.GetValueOrDefault(f.Node)?.Cpu?.Model, Cpu = Light(f.ThreadsPercent, t.CpuPercent, t.TargetPercent),
            Contention = Light(f.PsiP95, t.ContentionPercent, t.ContentionPercent / 2d),
            Ram = f.RamAllocatedPercent > 100 || f.SwapPeak / Mib > t.SwapMib ? LoadLight.Bad : Light(f.RamP95, (t.RamPercent + 100) / 2d, t.RamPercent),
            Disk = Light(f.IowaitP95, t.IowaitPercent, t.IowaitPercent / 2d), Power = Light(f.PowerPercent, t.PowerPercent, t.TargetPercent),
            N1 = n1 is null ? LoadLight.Unknown : n1.Fits ? LoadLight.Ok : LoadLight.Bad
        })
    ];

    internal static LoadLight Light(double? value, double bad, double warning) => value switch
    {
        null => LoadLight.Unknown,
        { } v when v > bad => LoadLight.Bad,
        { } v when v > warning => LoadLight.Warning,
        _ => LoadLight.Ok
    };
}
