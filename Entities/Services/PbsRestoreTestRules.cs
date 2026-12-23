using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Test restore, pure core. Invariants: the original VM is never touched (distinct and free temporary number), no
///     network card plugged at startup, the temporary VM (recognized by its marked name) always deleted.
/// </summary>
public static class PbsRestoreTestRules
{
    /// <summary>Start of the name of any temporary test VM.</summary>
    public const string MarkerPrefix = "wilco-test-restau-";

    /// <summary>Marked name of the temporary VM of a test: "wilco-test-restau-1a2b3c4d" (valid DNS name).</summary>
    public static string MarkerName(string testId) =>
        MarkerPrefix + new string([.. testId.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).Take(12)]);

    /// <summary>Reads of the source to observe the disappearance of the temporary VM: one every <paramref name="poll" />, for <paramref
    /// name="seconds" /> (at least one).</summary>
    public static int GoneAttempts(long seconds, TimeSpan poll) => (int)Math.Max(1, Math.Ceiling(seconds / poll.TotalSeconds));

    /// <summary>The machine does carry the marked name of this test: the only condition to stop or delete it.</summary>
    public static bool IsOurs(string? name, string marker) =>
        marker.StartsWith(MarkerPrefix, StringComparison.Ordinal) && marker.Length > MarkerPrefix.Length && string.Equals(name, marker, StringComparison.Ordinal);

    /// <summary>
    ///     Name of a machine: that of its configuration when we have it (always up to date), otherwise that of the cluster list (which keeps
    ///     "qemu-&lt;n°&gt;" for a moment after a creation).
    /// </summary>
    public static string? FreshName(string? listed, string? configured) => string.IsNullOrEmpty(configured) ? listed : configured;

    /// <summary>
    ///     Leftovers of past trials: machines of the list with the marked name ("wilco-test-restau-…"), except those already handled and except the
    ///     number of the
    ///     test that is starting. A machine without this prefix never appears there.
    /// </summary>
    public static IReadOnlyList<(int VmId, string Name)> Orphans(IEnumerable<(int VmId, string? Name)> listed, IEnumerable<int> handled, int newVmId)
    {
        var known = handled.ToHashSet();
        return
        [
            .. listed.Where(g => g.Name is { } name && name.StartsWith(MarkerPrefix, StringComparison.Ordinal) && name.Length > MarkerPrefix.Length
                                 && g.VmId != newVmId && !known.Contains(g.VmId))
                .Select(g => (g.VmId, g.Name!))
        ];
    }

    /// <summary>Safe temporary number: positive, distinct from that of the backup and of any known machine of the datacenter.</summary>
    public static bool IsSafeVmId(int candidate, string backupId, IEnumerable<int> taken) =>
        candidate >= 100
        && !(int.TryParse(backupId, NumberStyles.None, CultureInfo.InvariantCulture, out var origin) && origin == candidate)
        && !taken.Contains(candidate);

    /// <summary>Network cards (netN) still plugged in a configuration: any netN line without "link_down=1".</summary>
    public static IReadOnlyList<string> LinkedNets(IReadOnlyDictionary<string, string?> config) =>
    [
        .. config.Where(kv => IsNet(kv.Key) && !(kv.Value ?? "").Split(',', StringSplitOptions.TrimEntries).Contains("link_down=1", StringComparer.Ordinal))
            .Select(kv => kv.Key).Order(StringComparer.Ordinal)
    ];

    /// <summary>
    ///     Order of the actions that unplug the copy: protection first (otherwise a network failure leaves it in place and the deletion of the temporary
    ///     VM is refused), then each card still plugged.
    /// </summary>
    public static IReadOnlyList<string> UnplugPlan(IReadOnlyDictionary<string, string?> config) =>
        [.. (IsProtected(config) ? new[] { "protection" } : []), .. LinkedNets(config)];

    /// <summary>QEMU agent enabled in the configuration ("1" or "enabled=1,…").</summary>
    public static bool AgentEnabled(IReadOnlyDictionary<string, string?> config) =>
        config.TryGetValue("agent", out var agent) && agent is { } value
                                                   && value.Split(',', StringSplitOptions.TrimEntries) is { Length: > 0 } parts
                                                   && (parts[0] is "1" || parts.Contains("enabled=1", StringComparer.Ordinal));

    /// <summary>Proxmox protection set (the deletion would fail).</summary>
    public static bool IsProtected(IReadOnlyDictionary<string, string?> config) => config.TryGetValue("protection", out var p) && p == "1";

    /// <summary>Node and storage of the test: the first offered node; original storages if it has them all, otherwise its storage with the most
    /// free space.</summary>
    public static (string Node, string Storage)? Target(PbsRestoreOptionsDto options)
    {
        if (options.Nodes.Count == 0)
            return null;
        var node = options.Nodes[0];
        var onNode = options.Storages.Where(s => s.Node == node).ToList();
        if (options.OriginStorages.Count > 0 && options.OriginStorages.All(o => onNode.Any(s => s.Storage == o)))
            return (node, "");
        return onNode.Count > 0 ? (node, onNode[0].Storage) : null;
    }

    /// <summary>Outcome of the test according to the steps passed.</summary>
    public static PbsRestoreTestStatus Status(bool restored, bool unplugged, bool started, bool answered) =>
        restored && unplugged && started && answered ? PbsRestoreTestStatus.Ok : PbsRestoreTestStatus.Failed;

    /// <summary>Step where the test stopped: "restore", "network", "start", "agent"; null if everything passed.</summary>
    public static string? FailedStage(bool restored, bool unplugged, bool started, bool answered) =>
        !restored ? "restore" : !unplugged ? "network" : !started ? "start" : !answered ? "agent" : null;

    /// <summary>Readable duration: "45 s", "2 min 05 s".</summary>
    public static string Took(TimeSpan duration) =>
        duration.TotalMinutes >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalMinutes} min {duration.Seconds:00} s")
            : string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, (int)duration.TotalSeconds)} s");

    private static bool IsNet(string key) =>
        key.Length > 3 && key.StartsWith("net", StringComparison.Ordinal) && key[3..].All(char.IsAsciiDigit);
}
