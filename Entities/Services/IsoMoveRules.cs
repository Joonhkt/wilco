using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;

namespace Entities.Services;

/// <summary>How an ISO reaches the target: node script ("iso-move"), download again from its original address, refusal or nothing to do.</summary>
public enum IsoMoveRoute
{
    /// <summary>Copy by "iso-move" on a node that sees both storages.</summary>
    Script,

    /// <summary>Only on another node, original address kept: Proxmox downloads it again on the target (download-url).</summary>
    Download,

    /// <summary>Only on another node, without an original address: refused, command to copy.</summary>
    Refused,

    /// <summary>Ignored: name already taken on the target (never overwritten) or already on this storage.</summary>
    Skipped
}

/// <summary>Reason for an ignored or refused ISO.</summary>
public enum IsoMoveReason
{
    None,
    NameTaken,
    SameStorage,

    /// <summary>Same ISO (same name) already planned in this move from another node: nothing exists on the target yet.</summary>
    SameBatch,
    OtherNode
}

/// <summary>Target of "Move to": a shared storage (without a node), or a local storage of a node.</summary>
public sealed record IsoMoveTarget(string Storage, string? Node, bool Shared, long Total, long Used)
{
    public long Free => Math.Max(0, Total - Used);
}

/// <summary>An ISO of the plan: its route, the node that carries it out, the reason for a refusal,
/// the VMs whose drive is emptied before the removal.</summary>
public sealed record IsoMoveStep(IsoFileDto File, IsoMoveRoute Route, string? RunOn, IsoMoveReason Reason, IReadOnlyList<IsoUseDto> Eject, string? PlannedFrom = null)
{
    public bool Runs => Route is IsoMoveRoute.Script or IsoMoveRoute.Download;
}

/// <summary>Plan of a move: one step per ISO (smallest first), bytes to copy, what is missing on the target (margin included).</summary>
public sealed record IsoMovePlan(IsoMoveTarget Target, bool Copy, IReadOnlyList<IsoMoveStep> Steps, long Bytes, long Missing)
{
    public bool Fits => Missing == 0;
    public IReadOnlyList<IsoMoveStep> Running => [.. Steps.Where(s => s.Runs)];
    public IReadOnlyList<IsoUseDto> Ejects => [.. Steps.SelectMany(s => s.Eject).DistinctBy(v => v.VmId)];
}

/// <summary>
///     Pure core of "Move to", shared by the window and the API that redoes it: possible targets, route of
///     each ISO, space, ejections, script argument, command to copy in case of refusal, reading of the progress.
/// </summary>
public static partial class IsoMoveRules
{
    /// <summary>Targets: a shared storage once, a local storage once per node; shared ones first, then by name and node.</summary>
    public static IReadOnlyList<IsoMoveTarget> Targets(IReadOnlyList<IsoStorageDto> storages) =>
    [
        .. storages.Where(s => s.Shared).GroupBy(s => s.Storage, StringComparer.Ordinal)
            .Select(g => new IsoMoveTarget(g.Key, null, true, g.First().Total, g.First().Used)),
        .. storages.Where(s => !s.Shared).Select(s => new IsoMoveTarget(s.Storage, s.Node, false, s.Total, s.Used))
    ];

    /// <summary>Requested target (storage, and node for a local storage) among the possible ones; null if it is not one.</summary>
    public static IsoMoveTarget? FindTarget(IReadOnlyList<IsoStorageDto> storages, string storage, string? node) =>
        Targets(storages).FirstOrDefault(t => t.Storage == storage && (t.Shared || t.Node == node));

    /// <summary>"All" the ISOs of the datacenter chosen (at least two): the name of the target has to be typed again.</summary>
    public static bool NeedsRetype(int selected, int total) => total > 1 && selected >= total;

    /// <summary>Is the retyped name that of the target (surrounding spaces ignored, case included)?</summary>
    public static bool Retyped(string? typed, IsoMoveTarget target) => string.Equals(typed?.Trim(), target.Storage, StringComparison.Ordinal);

    /// <summary>
    ///     Plan: one step per chosen copy, the smallest first. Same storage: ignored; name already taken on the target (or already
    ///     planned by a previous ISO): ignored, never overwritten; a node sees the source and the target: script; otherwise original address
    ///     kept (and its checksum for "Move"): download again; otherwise refusal. With "Move", the VMs that have it in a drive are emptied
    ///     before the original is removed.
    /// </summary>
    public static IsoMovePlan Plan(IReadOnlyList<IsoFileDto> chosen, IReadOnlyList<IsoFileDto> library, IReadOnlyList<IsoStorageDto> storages,
        IsoMoveTarget target, bool copy, int marginPercent)
    {
        var sees = storages.GroupBy(s => s.Storage, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Node).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var targetNodes = target.Shared ? sees.GetValueOrDefault(target.Storage) ?? [] : [target.Node!];
        var taken = library.Where(f => f.Storage == target.Storage && (target.Shared || f.Node == target.Node))
            .Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Name planned earlier in this same move: from which node (the target does not have it yet).
        var planned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var steps = new List<IsoMoveStep>();
        foreach (var file in chosen.OrderBy(f => f.Size).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Node, StringComparer.Ordinal))
        {
            if (file.Storage == target.Storage && (target.Shared || file.Node == target.Node))
            {
                steps.Add(new IsoMoveStep(file, IsoMoveRoute.Skipped, null, IsoMoveReason.SameStorage, []));
                continue;
            }

            if (planned.TryGetValue(file.Name, out var from))
            {
                steps.Add(new IsoMoveStep(file, IsoMoveRoute.Skipped, null, IsoMoveReason.SameBatch, [], from));
                continue;
            }

            if (!taken.Add(file.Name))
            {
                steps.Add(new IsoMoveStep(file, IsoMoveRoute.Skipped, null, IsoMoveReason.NameTaken, []));
                continue;
            }

            planned[file.Name] = file.Node;

            // Nodes that see the copy: all those of the shared storage, otherwise its own.
            var sourceNodes = file.Shared ? sees.GetValueOrDefault(file.Storage) ?? [] : [file.Node];
            var both = sourceNodes.Where(targetNodes.Contains).Order(StringComparer.Ordinal).ToList();
            var eject = copy ? [] : file.UsedBy;
            if (both.Count > 0)
            {
                steps.Add(new IsoMoveStep(file, IsoMoveRoute.Script, both.Contains(file.Node) ? file.Node : both[0], IsoMoveReason.None, eject));
            }
            // Downloaded again: with "Move", only with its kept checksum (Proxmox verifies it before the original is removed).
            else if (file.SourceUrl is not null && (copy || file.SourceChecksum is not null) && targetNodes.Count > 0)
            {
                steps.Add(new IsoMoveStep(file, IsoMoveRoute.Download, targetNodes.Order(StringComparer.Ordinal).First(), IsoMoveReason.OtherNode, eject));
            }
            else
            {
                taken.Remove(file.Name);
                steps.Add(new IsoMoveStep(file, IsoMoveRoute.Refused, null, IsoMoveReason.OtherNode, []));
            }
        }

        var bytes = steps.Where(s => s.Runs).Sum(s => s.File.Size);
        return new IsoMovePlan(target, copy, steps, bytes, Missing(bytes, target, marginPercent));
    }

    /// <summary>Bytes missing on the target to copy <paramref name="bytes" /> while leaving the margin; 0 if everything fits or if the size is unknown.</summary>
    public static long Missing(long bytes, IsoMoveTarget target, int marginPercent)
    {
        if (target.Total <= 0 || bytes <= 0)
            return 0;
        var room = target.Free - target.Total / 100 * Math.Clamp(marginPercent, 0, 100);
        return Math.Max(0, bytes - room);
    }

    /// <summary>
    ///     Argument of "iso-move": "source:name:target"; null if one is invalid or if source and target are the same storage (nothing is
    ///     sent; the script redoes the same checks).
    /// </summary>
    public static string? Argument(string source, string name, string target) =>
        ProxmoxValidator.IsoFileName(name) is null && StorageRegex().IsMatch(source) && StorageRegex().IsMatch(target) && source != target
            ? $"{source}:{name}:{target}"
            : null;

    /// <summary>
    ///     Command to run by hand on the node that holds the ISO when wilco can neither copy it nor download it again: copy to the
    ///     target node (paths given by pvesm), then the two checksums to compare.
    /// </summary>
    public static string ManualCommand(IsoFileDto file, IsoMoveTarget target, string targetNode)
    {
        // File name and node read from Proxmox: never interpreted by the shell once pasted.
        var node = TokenCommands.Word("root@" + targetNode);
        var from = $"\"$(pvesm path {TokenCommands.Word(file.VolId)})\"";
        var to = $"$(ssh {node} pvesm path {TokenCommands.Word(IsoRules.VolId(target.Storage, file.Name))})";
        return $"scp {from} {TokenCommands.Word("root@" + targetNode + ":")}\"{to}\"\n"
               + $"sha256sum {from}; ssh {node} sha256sum \"{to}\"";
    }

    /// <summary>Progress line of the script ("progress=copied/total"); null for any other line.</summary>
    public static (long Done, long Total)? Progress(string line)
    {
        if (!line.StartsWith("progress=", StringComparison.Ordinal) || line[9..].Split('/') is not [var done, var total])
            return null;
        return long.TryParse(done, NumberStyles.None, CultureInfo.InvariantCulture, out var d) && long.TryParse(total, NumberStyles.None, CultureInfo.InvariantCulture, out var t) && t > 0
            ? (Math.Min(d, t), t)
            : null;
    }

    /// <summary>sha256 checksum of the verified copy ("moved=… sha256=…", last line of the script); null if the script did not say it.</summary>
    public static string? MovedChecksum(string? output) =>
        output?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.StartsWith("moved=", StringComparison.Ordinal)) is { } line && line.IndexOf(" sha256=", StringComparison.Ordinal) is var at and > 0
            && line[(at + 8)..] is { Length: 64 } sum
            ? sum
            : null;

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,63}\\z")]
    private static partial System.Text.RegularExpressions.Regex StorageRegex();

    /// <summary>
    ///     VMs that still have the ISO in their drive, read again just before removing the original of a move (after the ejection planned in the
    ///     plan): a single one is enough to keep the original. File gone from the library read again: none.
    /// </summary>
    public static IReadOnlyList<string> StillUsedBy(IsoLibraryDto fresh, IsoFileDto moved)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        ArgumentNullException.ThrowIfNull(moved);
        return
        [
            .. fresh.Files.Where(f => f.VolId == moved.VolId && (f.Shared || string.Equals(f.Node, moved.Node, StringComparison.Ordinal)))
                .SelectMany(f => f.UsedBy).Select(v => v.Name).Distinct(StringComparer.Ordinal)
        ];
    }

    /// <summary>Failed copy: "Copy of a.iso failed on pve1: reason. Original kept.", the reason without its final period (never "..").</summary>
    public static string CopyFailed(string name, string node, string? reason) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Iso_Move_CopyFailed, name, node, (reason ?? "").Trim().TrimEnd('.'));
}
