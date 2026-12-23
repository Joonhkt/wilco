using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Node that no longer virtualises (pure core, tested; never proposed as the best target while no VM
///     starts on it). Two readings, never a write: <c>cpuinfo.hvm</c> from GET /nodes/{node}/status (0: neither VT-x nor AMD-V, or disabled in the
///     BIOS), and the last "Start" task finished since the node booted ("KVM virtualisation configured, but not available").
///     Such a node is never a target, the reason is stated; an impossible reading never removes a node.
/// </summary>
public static partial class NodeKvmRules
{
    /// <summary>Start of the Proxmox (qemu-server) refusal when /dev/kvm is missing.</summary>
    public const string ErrorMarker = "KVM virtualisation configured, but not available";

    [GeneratedRegex(@"\[(?<node>[A-Za-z0-9][A-Za-z0-9.\-]*)\]\s+(?<text>\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex RemoteLinePattern();

    /// <summary>Is the text (end status of a task, log line) the Proxmox "KVM unavailable" refusal?</summary>
    public static bool IsKvmError(string? text) => text is not null && text.Contains(ErrorMarker, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     The node cannot start any VM: <paramref name="hvm" /> read as false, or its last "Start" task finished since it booted
    ///     (<paramref name="lastStartStatus" />) refused for lack of KVM. Nothing read (null, null): it virtualises, nothing is removed on a doubt.
    /// </summary>
    public static bool Unavailable(bool? hvm, string? lastStartStatus) => hvm == false || IsKvmError(lastStartStatus);

    /// <summary>"1", "0", "yes", "no" of <c>cpuinfo.hvm</c> (text or number depending on the version); null if absent or unreadable.</summary>
    public static bool? ParseHvm(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "1" or "yes" or "true" => true,
        "0" or "no" or "false" => false,
        _ => null
    };

    /// <summary>Reason stated everywhere the node is refused as a target.</summary>
    public static string Reason => Messages.Placement_NodeNoKvm;

    /// <summary>
    ///     Refusal of a destination node chosen by hand (<paramref name="reason" />: that of <c>UnavailableTargetsAsync</c>): without KVM,
    ///     "pve2 has no KVM: a VM does not start on it"; other reason (maintenance), the common sentence.
    /// </summary>
    public static string TargetRefusal(string node, string reason) =>
        reason == Reason
            ? string.Format(CultureInfo.CurrentCulture, Messages.Placement_NodeNoKvmChosen, node)
            : string.Format(CultureInfo.CurrentCulture, Messages.Error_Node_InMaintenance, node, reason);

    /// <summary>
    ///     Choice of the destination node of a VM (<paramref name="qemu" />) among the online nodes (<paramref name="online" />): chosen node without KVM,
    ///     or nothing chosen and no node with KVM, the reason before sending; otherwise null. A container starts without KVM: never refused here.
    /// </summary>
    public static string? ChoiceRefusal(string? chosen, IReadOnlyCollection<string> online, IReadOnlySet<string> noKvm, bool qemu)
    {
        ArgumentNullException.ThrowIfNull(online);
        ArgumentNullException.ThrowIfNull(noKvm);
        if (!qemu)
            return null;
        if (!string.IsNullOrEmpty(chosen))
            return noKvm.Contains(chosen) ? TargetRefusal(chosen, Reason) : null;
        return online.Count > 0 && online.All(noKvm.Contains)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Placement_NoNodeWithKvm, ObjectList.Block(online.Order(StringComparer.Ordinal)))
            : null;
    }

    /// <summary>
    ///     Nodes that receive nothing, plus those without KVM (<paramref name="noKvm" />), except the source node; the reason "KVM unavailable"
    ///     takes precedence over a maintenance (it outlasts it).
    /// </summary>
    public static IReadOnlyDictionary<string, string> Merge(IEnumerable<KeyValuePair<string, string>> unavailable, IEnumerable<string> noKvm, string? source)
    {
        ArgumentNullException.ThrowIfNull(unavailable);
        ArgumentNullException.ThrowIfNull(noKvm);
        var merged = unavailable.ToDictionary(u => u.Key, u => u.Value, StringComparer.Ordinal);
        foreach (var node in noKvm.Where(n => !string.Equals(n, source, StringComparison.Ordinal)))
            merged[node] = Reason;
        return merged;
    }

    /// <summary>
    ///     Cause of a failed migration when the target could not start the VM: the last "[node] text" line of the source log
    ///     (the output of the remote command), "KVM unavailable on pve3" said in plain words; null if the log has none.
    /// </summary>
    public static string? RemoteCause(IEnumerable<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        Match? found = null;
        foreach (var line in log)
        {
            if (RemoteLinePattern().Match(line) is { Success: true } match && (found is null || !IsKvmError(found.Groups["text"].Value)))
                found = match;
        }

        if (found is null)
            return null;
        var (node, text) = (found.Groups["node"].Value, found.Groups["text"].Value.Trim());
        return IsKvmError(text)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Migration_TargetNoKvm, node)
            : Words.Labeled(node, text);
    }

    /// <summary>End status too general to be a cause ("migration finished with problems", "remote command failed").</summary>
    public static bool IsGenericMigrationFailure(string? reason) =>
        string.IsNullOrWhiteSpace(reason)
        || reason.Contains("migration finished with problems", StringComparison.OrdinalIgnoreCase)
        || reason.Contains("migration problems", StringComparison.OrdinalIgnoreCase)
        || reason.Contains("remote command failed", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     "Virtualization" check of the node without KVM: "its VMs will not be able to come back to it" only if they leave it
    ///     (<paramref name="guestsLeave" />); in place ("Update only", nothing leaves), no VM can start on it, nothing more.
    /// </summary>
    public static string SelfCheck(string node, bool guestsLeave) =>
        string.Format(CultureInfo.CurrentCulture, guestsLeave ? Messages.Maintenance_Check_KvmSelf : Messages.Maintenance_Check_KvmSelfInPlace, node);

    /// <summary>End-of-maintenance warning: the node is back, but no VM will start on it; null if it virtualises.</summary>
    public static string? ReturnWarning(string node, bool unavailable) =>
        unavailable ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Online_NoKvm, node) : null;
}
