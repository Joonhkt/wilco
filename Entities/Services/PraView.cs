using System.Globalization;
using Entities.Models;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>VM that would stay stopped if its host went down: no room elsewhere, or not relocatable; Known: known risk ("Ignore" decision in
/// force).</summary>
public sealed record PraStoppedGuest(int VmId, string Name, long Mem, bool NoRoom, string? Reason, HealthDecisionDto? Known);

/// <summary>State of a datacenter in DR Capacity: to handle first, then known risks, then what comes back entirely.</summary>
public enum PraStatus
{
    /// <summary>The cluster no longer has quorum: less than the strict majority of votes is online.</summary>
    QuorumLost,

    /// <summary>Quorum holds, but losing one more host would lose it (2 nodes out of 3 online, 2 nodes without QDevice).</summary>
    QuorumAtRisk,

    /// <summary>VMs would stay stopped without a decision: to handle.</summary>
    Partial,

    /// <summary>No VM to handle, but the quorum could not be read: nobody knows whether the VMs come back.</summary>
    Unknown,

    /// <summary>Only ignored VMs (known risks) would stay stopped.</summary>
    KnownRisks,

    /// <summary>All running VMs come back, whichever host is lost.</summary>
    AllRestart
}

/// <summary>
///     DR Capacity (pure core, tested): for each lost host, the VMs that would stay stopped and those already accepted as a known risk
///     ("Ignore" decisions of Health, check <see cref="Check" />, key per VM), the state of a datacenter and the host simulated by default.
/// </summary>
public static class PraView
{
    /// <summary>Check of the "Ignore" decisions of DR Capacity (table of the Health decisions).</summary>
    public const string Check = "pra-stopped";

    /// <summary>
    ///     Title of the Quorum tile: lost, "Quorum" without simulated loss; with a loss, kept, lost, or uncertain when the effect depends
    ///     on an unreadable QDevice (never "kept" without knowing it).
    /// </summary>
    public static string QuorumLabel(QuorumDto quorum, bool lossSimulated)
    {
        ArgumentNullException.ThrowIfNull(quorum);
        return quorum.HasQuorum == false ? T("Quorum perdu")
            : !lossSimulated ? T("Quorum")
            : quorum.NodeLossBreaksQuorum switch { true => T("Quorum perdu"), null => T("Quorum incertain"), _ => T("Quorum gardé") };
    }

    /// <summary>Tooltip of the Quorum tile, with the same rule as <see cref="QuorumLabel" />.</summary>
    public static string QuorumTip(QuorumDto quorum)
    {
        ArgumentNullException.ThrowIfNull(quorum);
        return quorum.HasQuorum == false ? T("Moins de la moitié des voix du cluster en ligne : le quorum est perdu")
            : quorum.NodeLossBreaksQuorum switch
            {
                true => T("Perdre un nœud de plus ferait perdre le quorum"),
                null => T("QDevice illisible : effet de la perte inconnu"),
                _ => T("Nœuds en ligne sur le total")
            };
    }

    /// <summary>Key of a VM of the datacenter: "dc/pra-stopped/101".</summary>
    public static string Key(string datacenterId, int vmId) => HealthAlertRules.Key(datacenterId, Check, vmId.ToString(CultureInfo.InvariantCulture));

    /// <summary>VMs that would stay stopped if <paramref name="lost" /> went down: without room first, then not relocatable, each with its decision
    /// in force.</summary>
    public static IReadOnlyList<PraStoppedGuest> Stopped(string datacenterId, NodeCapacityDto lost, IReadOnlyList<HealthDecisionDto> decisions)
    {
        ArgumentNullException.ThrowIfNull(lost);
        ArgumentNullException.ThrowIfNull(decisions);
        var open = decisions.Where(d => d.Active && d.Check == Check && d.Key is not null).ToDictionary(d => d.Key!, StringComparer.Ordinal);
        HealthDecisionDto? Known(int vmId) => open.GetValueOrDefault(Key(datacenterId, vmId));
        var noRoom = lost.Placements.Where(p => p.Target is null).Select(p => new PraStoppedGuest(p.VmId, p.Name, p.Mem, true, null, Known(p.VmId)));
        var pinned = lost.NotRelocatable.Select(g => new PraStoppedGuest(g.VmId, g.Name, g.MemUsed > 0 ? g.MemUsed : g.MemMax, false, g.ReasonTexts?.GetValueOrDefault(HealthTexts.Current) ?? g.Reason, Known(g.VmId)));
        return [.. noRoom.Concat(pinned)];
    }

    /// <summary>State of the datacenter, all online hosts combined.</summary>
    public static PraStatus Status(CapacityReportDto report, IReadOnlyList<HealthDecisionDto> decisions)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Quorum.HasQuorum == false)
            return PraStatus.QuorumLost;
        if (report.Quorum.NodeLossBreaksQuorum == true)
            return PraStatus.QuorumAtRisk;
        var stopped = report.Nodes.Where(n => n.Online).SelectMany(n => Stopped(report.Datacenter.Id, n, decisions)).ToList();
        if (stopped.Any(g => g.Known is null))
            return PraStatus.Partial;
        if (report.Quorum.HasQuorum is null || report.Quorum.NodeLossBreaksQuorum is null)
            return PraStatus.Unknown;
        return stopped.Count > 0 ? PraStatus.KnownRisks : PraStatus.AllRestart;
    }

    /// <summary>
    ///     To handle: quorum lost, unread or at the mercy of one more host, or VMs would stay stopped without a decision ("Only items to
    ///     handle" filter, sorting of the sections).
    /// </summary>
    public static bool ToTreat(CapacityReportDto report, IReadOnlyList<HealthDecisionDto> decisions) =>
        Status(report, decisions) is PraStatus.QuorumLost or PraStatus.QuorumAtRisk or PraStatus.Partial or PraStatus.Unknown;

    /// <summary>
    ///     The last reading no longer tells the state of the hosts: a host turned off, turned back on, added or removed since (according to the
    ///     inventory). The page
    ///     then reads Proxmox again instead of serving a reading that would still show the host online and the quorum whole.
    /// </summary>
    public static bool HostsChanged(CapacityReportDto report, IEnumerable<NodeSummary> nodes)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(nodes);
        var now = nodes.ToDictionary(n => n.Name, n => n.Online, StringComparer.Ordinal);
        return now.Count != report.Nodes.Count || report.Nodes.Any(n => !now.TryGetValue(n.Node, out var online) || online != n.Online);
    }

    /// <summary>RAM used by the host (0 to 1), offline host included (0 if unknown).</summary>
    public static double Ram(NodeCapacityDto node) => DisplayFormat.Ratio(node.MemUsed, node.MemTotal);

    /// <summary>
    ///     Received share of a host bar (0 to 1 each): placed on the current usage, never above the top of the bar; beyond 100% the bar
    ///     stays full and the real figure (225%) is read as text.
    /// </summary>
    public static (double Bottom, double Height) ReceivedSegment(double before, double after)
    {
        var bottom = Math.Clamp(before, 0, 1);
        return (bottom, Math.Max(0, Math.Clamp(after, 0, 1) - bottom));
    }
}
