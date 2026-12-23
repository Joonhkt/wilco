using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     What the tool reads from a VM: its state, its lock, HA, CPU hot-plug, its CPU (raw config of "cpu" kept) and the cores of its node.
///     <paramref name="Unreadable" />: the reason its configuration could not be read (node offline…), only that VM is refused;
///     null: read.
/// </summary>
public sealed record CpuBulkFacts(
    int VmId,
    string Name,
    string Node,
    string Status,
    bool IsTemplate,
    string? Lock,
    bool Ha,
    bool CpuHotplug,
    string? RawCpu,
    CpuShape Current,
    int NodeCores,
    string? Unreadable = null);

/// <summary>Decision for a VM: the preview row and the config keys to write (empty: nothing).</summary>
public sealed record CpuBulkDecision(CpuBulkItemDto Item, IReadOnlyDictionary<string, string> Form)
{
    /// <summary>Launched: neither refused, nor already so.</summary>
    public bool Launched => Item.Outcome is not (CpuBulkOutcome.Refused or CpuBulkOutcome.Unchanged);

    /// <summary>Restarted after the write ("Restart now").</summary>
    public bool Reboots => Item.Outcome is CpuBulkOutcome.Restarted or CpuBulkOutcome.ViaHa;
}

/// <summary>
///     "Change the CPU" of several VMs, pure core. Proxmox only hot-plugs the active vCPUs ("vcpus", "cpu" hot-plug) up to the current
///     maximum (sockets × cores); sockets, cores and type stay pending until the next restart; limit and weight always apply
///     live. Refusals: template, locked VM, more vCPUs than cores on the node.
/// </summary>
public static class CpuBulkRules
{
    /// <summary>Proxmox CPU weight when the config says nothing (cgroup v2).</summary>
    public const int DefaultUnits = 100;

    /// <summary>CPU of a VM read from its raw config (sockets and cores 1 by default, Proxmox default type).</summary>
    public static CpuShape Shape(IReadOnlyDictionary<string, string> raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        return new CpuShape(CpuTypeRules.TypeOf(raw.GetValueOrDefault("cpu")), Int(raw, "sockets") ?? 1, Int(raw, "cores") ?? 1, Int(raw, "vcpus"),
            double.TryParse(raw.GetValueOrDefault("cpulimit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) ? limit : 0, Int(raw, "cpuunits"));
    }

    /// <summary>CPU hot-plug of the VM: "cpu" in "hotplug" ("1": network, disk, usb only; "0": nothing).</summary>
    public static bool CpuHotplug(string? hotplug) =>
        hotplug is { Length: > 0 } h && h != "0" && h != "1" && h.Split(',', StringSplitOptions.TrimEntries).Contains("cpu", StringComparer.Ordinal);

    /// <summary>What will happen to a VM, and what needs to be written.</summary>
    public static CpuBulkDecision Decide(CpuBulkFacts facts, CpuBulkRequest request)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(request);
        var cur = facts.Current;
        var after = cur with
        {
            Type = string.IsNullOrEmpty(request.CpuType) ? cur.Type : request.CpuType, Sockets = request.Sockets ?? cur.Sockets, Cores = request.Cores ?? cur.Cores,
            Limit = request.CpuLimit ?? cur.Limit, Units = request.CpuUnits ?? cur.Units
        };
        var running = facts.Status == GuestStatuses.Running;

        CpuBulkDecision Of(CpuBulkOutcome outcome, string reason, IReadOnlyDictionary<string, string>? form = null, CpuShape? shown = null) =>
            new(new CpuBulkItemDto(facts.VmId, facts.Name, facts.Node, facts.Status, facts.Ha, cur, shown ?? after, outcome, reason),
                form ?? new Dictionary<string, string>());

        if (facts.Unreadable is { } unreadable)
            return Of(CpuBulkOutcome.Refused, F(Messages.CpuBulk_Refused_Unreadable, unreadable), shown: cur);
        if (facts.IsTemplate)
            return Of(CpuBulkOutcome.Refused, Messages.CpuBulk_Refused_Template);
        if (!string.IsNullOrEmpty(facts.Lock))
            return Of(CpuBulkOutcome.Refused, F(Messages.CpuBulk_Refused_Locked, facts.Lock == "backup" ? Messages.CpuBulk_Lock_Backup : facts.Lock));
        if (facts.NodeCores > 0 && after.Total > facts.NodeCores)
            return Of(CpuBulkOutcome.Refused, F(Messages.CpuBulk_Refused_NodeCores, after.Total, facts.Node, facts.NodeCores));

        var typeChanged = after.Type != cur.Type;
        var topologyChanged = after.Sockets != cur.Sockets || after.Cores != cur.Cores;
        var limitChanged = Math.Abs(after.Limit - cur.Limit) > 0.001;
        var unitsChanged = after.Units != cur.Units && !(after.Units == DefaultUnits && cur.Units is null);
        if (!typeChanged && !topologyChanged && !limitChanged && !unitsChanged)
            return Of(CpuBulkOutcome.Unchanged, Messages.CpuBulk_Unchanged, shown: cur);

        var form = new Dictionary<string, string>(StringComparer.Ordinal);
        if (typeChanged)
            form["cpu"] = CpuTypeRules.WithType(facts.RawCpu, after.Type);
        if (after.Sockets != cur.Sockets)
            form["sockets"] = Num(after.Sockets);
        if (after.Cores != cur.Cores)
            form["cores"] = Num(after.Cores);
        if (limitChanged)
            form["cpulimit"] = after.Limit.ToString("0.##", CultureInfo.InvariantCulture);
        if (unitsChanged && after.Units is { } units)
            form["cpuunits"] = Num(units);

        // Active vCPUs hot-plugged ("cpu" hot-plug, up to the current maximum): sockets and cores stay pending, with no visible effect.
        // Otherwise a set "vcpus" is removed (all vCPUs at startup): if kept, it could exceed the new maximum and block the startup.
        var hotVcpus = running && topologyChanged && facts.CpuHotplug && after.Total <= cur.Total;
        if (hotVcpus)
            form["vcpus"] = Num(after.Total);
        else if (topologyChanged && cur.Vcpus is not null)
            form["delete"] = "vcpus";
        after = after with { Vcpus = hotVcpus ? after.Total : topologyChanged ? null : cur.Vcpus };

        if (!running)
            return Of(CpuBulkOutcome.AtStart, Messages.CpuBulk_AtStart, form);
        var needsRestart = typeChanged || (topologyChanged && !hotVcpus);
        if (!needsRestart)
            return Of(CpuBulkOutcome.Hot, topologyChanged ? Messages.CpuBulk_Hot : Messages.CpuBulk_HotLimit, form);
        if (request.Mode == CpuBulkMode.RestartNow)
            return facts.Ha
                ? Of(CpuBulkOutcome.ViaHa, F(Messages.CpuBulk_ViaHa, facts.Node), form)
                : Of(CpuBulkOutcome.Restarted, Messages.CpuBulk_Restarted, form);
        var reason = !topologyChanged || hotVcpus ? Messages.CpuBulk_TypeAtRestart
            : !facts.CpuHotplug ? after.Total < cur.Total ? Messages.CpuBulk_NoHotplugDecrease : Messages.CpuBulk_NoHotplug
            : F(Messages.CpuBulk_OverMax, cur.Total);
        return Of(CpuBulkOutcome.AtRestart, reason, form);
    }

    /// <summary>Step message once the VM is done (dialog result).</summary>
    public static string DoneMessage(CpuBulkItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Outcome switch
        {
            CpuBulkOutcome.Hot when item.After.Total != item.Current.Total => F(Messages.CpuBulk_Done_Hot, item.After.Total),
            CpuBulkOutcome.Hot => Messages.CpuBulk_Done_HotLimit,
            CpuBulkOutcome.AtStart => Messages.CpuBulk_Done_AtStart,
            CpuBulkOutcome.Restarted => Messages.CpuBulk_Done_Restarted,
            CpuBulkOutcome.ViaHa => Messages.CpuBulk_Done_ViaHa,
            _ => Messages.CpuBulk_Done_Pending
        };
    }

    /// <summary>Summary written to the audit: "cores=6; cpu=x86-64-v3".</summary>
    public static string Detail(IReadOnlyDictionary<string, string> form)
    {
        ArgumentNullException.ThrowIfNull(form);
        return string.Join("; ", form.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));
    }

    /// <summary>Counts of the preview badges: changed (launched), already so, refused.</summary>
    public static (int Changed, int Unchanged, int Refused) Counts(IEnumerable<CpuBulkItemDto> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var list = items.ToList();
        var unchanged = list.Count(i => i.Outcome == CpuBulkOutcome.Unchanged);
        var refused = list.Count(i => i.Outcome == CpuBulkOutcome.Refused);
        return (list.Count - unchanged - refused, unchanged, refused);
    }

    /// <summary>Label of a job step: "web-01 (101)".</summary>
    public static string StepLabel(string name, int vmId) => string.Create(CultureInfo.InvariantCulture, $"{name} ({vmId})");

    private static int? Int(IReadOnlyDictionary<string, string> raw, string key) =>
        int.TryParse(raw.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string Num(int n) => n.ToString(CultureInfo.InvariantCulture);
}
