using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>wilco's access to a node read again after a firewall change: through the API (8006) and through the maintenance key (22).</summary>
public sealed record FirewallReach(string Node, bool Api, bool Key);

/// <summary>Decision after the check: keep the change (all nodes reached), or undo it (access lost, said in Lost).</summary>
public sealed record FirewallGuardVerdict(bool Keep, string? Lost);

/// <summary>Why a node still holds the firewall of an earlier change.</summary>
public enum FirewallHeld
{
    /// <summary>That change still waits for its end.</summary>
    Waiting,

    /// <summary>/etc/pve cannot be written yet: the node tries again by itself.</summary>
    Retry,

    /// <summary>Newer rules are in place: the node never covers them.</summary>
    Newer
}

/// <summary>
///     Automatic firewall rollback (a change that cuts access is cancelled):
///     before writing, each targeted node keeps its firewall and sets a timer ("fw-guard" verb); afterwards, wilco reads its access again
///     (API and key) and keeps the change only if everything answers; otherwise, or without news from wilco, the node puts the old firewall back.
///     Security groups (unreadable: read only): an unreadable node firewall freezes them.
/// </summary>
public static class FirewallGuardRules
{
    /// <summary>Margin between the check (wait + readings) and the node timer.</summary>
    public const int CheckMarginSeconds = 30;

    /// <summary>
    ///     Reason why the automatic rollback cannot be set on these nodes (the change is then refused), null if it can:
    ///     maintenance key absent, no node, node without a placed key (unknown version), script too old to update itself.
    /// </summary>
    public static string? Blocked(bool keyReady, IReadOnlyDictionary<string, int?> joined, IReadOnlyCollection<string> nodes)
    {
        ArgumentNullException.ThrowIfNull(joined);
        ArgumentNullException.ThrowIfNull(nodes);
        if (!keyReady)
            return Messages.FwGuard_NoKey;
        if (nodes.Count == 0)
            return Messages.FwGuard_NoNode;
        foreach (var node in nodes.Order(StringComparer.Ordinal))
        {
            if (!joined.TryGetValue(node, out var version) || version is not { } seen)
                return F(Messages.FwGuard_NotJoined, node);
            if (NodeSshRules.ScriptState(seen) == NodeSshScriptState.Reinstall)
                return F(Messages.FwGuard_OldScript, node, seen);
        }

        return null;
    }

    /// <summary>"held=seconds waiting|retry|newer" line of a refused "fw-guard": since when, and why; null: refused for another reason.</summary>
    public static (DateTimeOffset Since, FirewallHeld Why)? Held(string output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var line = output.Split('\n', StringSplitOptions.TrimEntries).FirstOrDefault(l => l.StartsWith("held=", StringComparison.Ordinal));
        if (line?["held=".Length..].Split(' ') is not [var since, var why]
            || !long.TryParse(since, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            return null;
        FirewallHeld? held = why switch
        {
            "waiting" => FirewallHeld.Waiting,
            "retry" => FirewallHeld.Retry,
            "newer" => FirewallHeld.Newer,
            _ => null
        };
        return held is { } known ? (DateTimeOffset.FromUnixTimeSeconds(seconds), known) : null;
    }

    /// <summary>Delay of the timer set on the node: the setting, raised at least to the wait plus the margin, within the script bounds.</summary>
    public static int GuardSeconds(long setting, long waitSeconds) =>
        (int)Math.Clamp(Math.Max(setting, Math.Max(0, waitSeconds) + CheckMarginSeconds), NodeSshRules.NetRevertMinSeconds, NodeSshRules.NetRevertMaxSeconds);

    /// <summary>Keep only if each node answers through the API and through the key; otherwise undo, naming what is lost.</summary>
    public static FirewallGuardVerdict Decide(IReadOnlyList<FirewallReach> reach)
    {
        ArgumentNullException.ThrowIfNull(reach);
        if (reach.Count == 0)
            return new FirewallGuardVerdict(false, Messages.FwGuard_NoNode);
        var lost = reach.SelectMany(r => new[]
        {
            r.Api ? null : F(Messages.FwGuard_LostApi, r.Node),
            r.Key ? null : F(Messages.FwGuard_LostKey, r.Node)
        }).OfType<string>().ToList();
        return lost.Count == 0 ? new FirewallGuardVerdict(true, null) : new FirewallGuardVerdict(false, string.Join(", ", lost));
    }

    /// <summary>
    ///     Deletion of a group refused (null: allowed): read only, still referenced, or partial usage (unreadable VM firewalls
    ///     might reference it).
    /// </summary>
    public static string? GroupDeleteRefusal(FirewallGroupUsageDto? usage, string group, string usageText) =>
        usage?.ReadOnly is { } readOnly ? readOnly
        : usage is { Used: true } ? F(Messages.Firewall_GroupInUse, group, usageText)
        : usage is { Partial: true } ? F(Messages.Firewall_GroupPartial, group)
        : null;

    /// <summary>Security groups read only as long as a node firewall is unreadable (it might reference the group); null otherwise.</summary>
    public static string? GroupReadOnly(IReadOnlyCollection<string> unreadable)
    {
        ArgumentNullException.ThrowIfNull(unreadable);
        return unreadable.Count == 0 ? null : F(Messages.Firewall_GroupReadOnly, ObjectList.Block(unreadable.Order(StringComparer.Ordinal)));
    }
}
