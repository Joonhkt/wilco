using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     MCP tools "Writes: firewall, disks, HA and moves of a VM": tool responses, one line per kept VM.
/// </summary>
public static partial class InfraMcpRules
{
    /// <summary>VMs kept stopped after "Keep 7 more days": one line per VM, its datacenter and the reminder date.</summary>
    public static string KeptLines(IReadOnlyList<RelocationDto> kept)
    {
        ArgumentNullException.ThrowIfNull(kept);
        return kept.Count == 0
            ? "—"
            : string.Join("\n", kept.Select(r => string.Format(C, Messages.Mcp_EcrVm_Kept, $"{r.Name} ({r.KeptVmId.ToString(C)})", r.KeptDatacenterName,
                r.ReminderAt is { } at ? at.ToString("yyyy-MM-dd", C) : "—")));
    }

    /// <summary>VMs of a move, by their name and number: "web1 (101), web2 (102)".</summary>
    public static string RelocationNames(IEnumerable<RelocationDto> rows) =>
        Join(rows.Select(r => $"{r.Name} ({r.VmId.ToString(C)})").Distinct(StringComparer.Ordinal));

    /// <summary>Firewall options of a VM changed by a tool: like the card, which starts from the current options; an omitted value keeps its own.</summary>
    public static GuestFirewallOptionsRequest FirewallOptionsEdit(GuestFirewallDto current, bool? enabled, string? policyIn, string? policyOut, bool? macFilter,
        bool? ipFilter, string? logLevelIn, string? logLevelOut)
    {
        ArgumentNullException.ThrowIfNull(current);
        return new GuestFirewallOptionsRequest
        {
            Enabled = enabled ?? current.Enabled,
            PolicyIn = TextRules.NullIfBlank(policyIn) ?? current.PolicyIn,
            PolicyOut = TextRules.NullIfBlank(policyOut) ?? current.PolicyOut,
            MacFilter = macFilter ?? current.MacFilter,
            IpFilter = ipFilter ?? current.IpFilter,
            LogLevelIn = TextRules.NullIfBlank(logLevelIn) ?? current.LogLevelIn,
            LogLevelOut = TextRules.NullIfBlank(logLevelOut) ?? current.LogLevelOut
        };
    }

    /// <summary>
    ///     Firewall rule of a VM modified by a tool: like the window, which starts from the current rule; an omitted value (null) keeps its own,
    ///     empty text removes it.
    /// </summary>
    public static FirewallRuleRequest FirewallRuleEdit(FirewallRuleDto current, string? type, string? action, bool? enabled, string? macro, string? source,
        string? dest, string? proto, string? dport, string? iface, string? comment, int? moveTo, string? digest)
    {
        ArgumentNullException.ThrowIfNull(current);
        static string? Kept(string? wanted, string? now) => wanted is null ? now : TextRules.NullIfBlank(wanted);
        return new FirewallRuleRequest
        {
            Type = TextRules.NullIfBlank(type) ?? current.Type,
            Action = TextRules.NullIfBlank(action) ?? current.Action,
            Enabled = enabled ?? current.Enabled,
            Macro = Kept(macro, current.Macro),
            Source = Kept(source, current.Source),
            Dest = Kept(dest, current.Dest),
            Proto = Kept(proto, current.Proto),
            Dport = Kept(dport, current.Dport),
            Iface = Kept(iface, current.Iface),
            Comment = Kept(comment, current.Comment),
            MoveTo = moveTo,
            Digest = TextRules.NullIfBlank(digest)
        };
    }

    /// <summary>
    ///     Disk moves written "disque=stockage" ("scsi1=ceph"): the list, or the first badly written one (null if all is well). A disk mentioned
    ///     twice is refused: it can only go to one storage.
    /// </summary>
    public static (IReadOnlyList<DiskMoveItem> Moves, string? Wrong) DiskMoves(IEnumerable<string>? pairs)
    {
        var moves = new List<DiskMoveItem>();
        foreach (var pair in pairs ?? [])
        {
            var parts = (pair ?? "").Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0 || moves.Any(m => m.Disk == parts[0]))
                return ([], pair ?? "");
            moves.Add(new DiskMoveItem { Disk = parts[0], TargetStorage = parts[1] });
        }

        return (moves, null);
    }
}
