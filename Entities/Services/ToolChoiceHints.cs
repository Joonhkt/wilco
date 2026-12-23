using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Hints of the choices of a tool's wizard (pure core, tested), shown under each node or storage of step 2: enough to choose
///     without opening another page (running VMs, RAM, VMs to bring back, HA maintenance, disks, free space).
/// </summary>
/// <summary>Maintenance SSH key on a node or a PBS, seen from the test card.</summary>
public enum NodeSshTry
{
    Untested,
    Accepted,
    Failed
}

public static class ToolChoiceHints
{
    /// <summary>Node to empty: "9 of 12 VMs running · RAM 63 % · HA maintenance".</summary>
    /// <param name="running">Running VMs on the node (excluding templates).</param>
    /// <param name="total">VMs of the node (excluding templates).</param>
    /// <param name="memUsed">Used RAM of the node.</param>
    /// <param name="memTotal">RAM of the node (0: unknown, not stated).</param>
    /// <param name="haMaintenance">Node in HA maintenance.</param>
    public static string Evacuate(int running, int total, long memUsed, long memTotal, bool haMaintenance) => Join(
        total == 0 ? Messages.ToolHint_NoGuest : F(Messages.ToolHint_Running, running, total),
        memTotal > 0 ? F(Messages.ToolHint_Ram, DisplayFormat.CompactPercent((double)memUsed / memTotal)) : null,
        haMaintenance ? Messages.ToolHint_HaMaintenance : null);

    /// <summary>Node to bring back in: "3 VMs to bring back · offline · HA maintenance".</summary>
    public static string Return(int pending, bool online, bool haMaintenance) => Join(
        pending > 0 ? F(Messages.ToolHint_Pending, pending) : Messages.ToolHint_NothingPending,
        online ? null : Messages.ToolHint_Offline,
        haMaintenance ? Messages.ToolHint_HaMaintenance : null);

    /// <summary>
    ///     Server to put into maintenance (wizard choice): "12 VMs running · RAM 58 % · 3 VMs to bring back", then offline,
    ///     HA maintenance, maintenance in progress.
    /// </summary>
    public static string Maintenance(NodeMaintenanceStatusDto node, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        return Join(
            node.Online ? F(Messages.ToolHint_RunningOnly, node.Running) : null,
            node.Online && node.MemTotal > 0 ? F(Messages.ToolHint_Ram, DisplayFormat.CompactPercent((double)node.MemUsed / node.MemTotal)) : null,
            Evacuated(node.PendingReturn, node.EvacuatedAt, now ?? DateTimeOffset.Now),
            node.Online ? null : Messages.ToolHint_Offline,
            node.HaMaintenance ? Messages.ToolHint_HaMaintenance : null,
            node.ActiveJobId is null ? null : Messages.ToolHint_InMaintenance);
    }

    /// <summary>
    ///     Evacuated VMs waiting to return, dated: "1 VM evacuated yesterday", "3 VMs evacuated 2 days ago"; null without VMs.
    ///     The date is that of the oldest evacuation; without a known date, "2 VMs evacuated".
    /// </summary>
    public static string? Evacuated(int count, DateTimeOffset? at, DateTimeOffset now)
    {
        if (count <= 0)
            return null;
        var text = Words.N(count, T("VM évacuée"), T("VM évacuées"));
        if (at is not { } since)
            return text;
        var days = (now.ToLocalTime().Date - since.ToLocalTime().Date).Days;
        return $"{text} {days switch { <= 0 => T("aujourd'hui"), 1 => T("hier"), _ => T("il y a {0} jours", days) }}";
    }

    /// <summary>Source storage: "8 disk(s) on 5 VMs".</summary>
    public static string Source(int disks, int guests) => F(Messages.ToolHint_Disks, disks, guests);

    /// <summary>
    ///     Target storage: "rbd · shared · 1.2 TB free". The free space is the smallest of the nodes where it is seen (a local storage
    ///     has one volume per node); unknown, it is not stated.
    /// </summary>
    public static string Target(IReadOnlyCollection<StorageSummary> storage)
    {
        var sized = storage.Where(s => s.Total > 0).ToList();
        return Join(
            storage.Select(s => s.Type).FirstOrDefault(t => !string.IsNullOrEmpty(t)),
            storage.Any(s => s.Shared) ? Messages.ToolHint_Shared : null,
            sized.Count > 0 ? F(Messages.ToolHint_Free, DisplayFormat.Bytes(sized.Min(s => Math.Max(0, s.Total - s.Used)))) : null);
    }

    /// <summary>Datacenter to choose (square): "production · Lyon"; the description omitted if empty.</summary>
    public static string Datacenter(DatacenterProtection protection, string? description) =>
        Join(protection == DatacenterProtection.Production ? Messages.ToolHint_Production : Messages.ToolHint_Test, description);

    /// <summary>
    ///     State of the key on a node or a PBS (test square): the last test of the page (green "Key accepted", red
    ///     "Failed"), otherwise "Key accepted" if its fingerprint is retained, otherwise "not tried yet".
    /// </summary>
    public static NodeSshTry NodeSshState(bool pinned, bool? lastSuccess) => lastSuccess switch
    {
        true => NodeSshTry.Accepted,
        false => NodeSshTry.Failed,
        _ => pinned ? NodeSshTry.Accepted : NodeSshTry.Untested
    };

    public static string NodeSshLabel(NodeSshTry state) => state switch
    {
        NodeSshTry.Accepted => Messages.ToolHint_SshPinned,
        NodeSshTry.Failed => Messages.ToolHint_SshFailed,
        _ => Messages.ToolHint_SshUntested
    };

    /// <summary>
    ///     Why a node cannot be chosen as target (greyed square), null if it can: offline, or node of all the ticked
    ///     VMs (a migration to it would do nothing).
    /// </summary>
    /// <param name="node">Node name.</param>
    /// <param name="online">Node online.</param>
    /// <param name="sourceNodes">Nodes of the VMs to move (distinct).</param>
    public static string? TargetRefusal(string node, bool online, IReadOnlyCollection<string> sourceNodes)
    {
        ArgumentNullException.ThrowIfNull(sourceNodes);
        if (!online)
            return F(Messages.ToolHint_OfflineReason, node);
        return sourceNodes.Count == 1 && sourceNodes.Contains(node, StringComparer.Ordinal) ? F(Messages.ToolHint_SourceReason, node) : null;
    }

    /// <summary>Pieces of a hint joined by "·", empty ones omitted.</summary>
    public static string Join(params string?[] parts) => string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
}
