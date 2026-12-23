using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>MCP tools "Sensitive: writes on a PBS": groups and times read from the arguments, arming action of each action.</summary>
public static partial class InfraMcpRules
{
    private static readonly string[] _PbsGroupTypes = ["vm", "ct", "host"];

    /// <summary>
    ///     Identifier of the preview of "Prune" on a datastore (a prune goes through the preview): derived from each
    ///     backup the prune would remove; one backup more or less changes the identifier.
    /// </summary>
    public static string PbsPrunePreviewId(string serverId, string store, PbsPruneSimulationDto simulation)
    {
        ArgumentNullException.ThrowIfNull(simulation);
        var i = CultureInfo.InvariantCulture;
        return McpPreviewRules.Id("prune_pbs", serverId,
            [.. simulation.Groups.SelectMany(g => g.Removed.Select(at => string.Create(i, $"{g.Namespace}/{g.BackupType}/{g.BackupId}@{at}")))], store, false);
    }

    /// <summary>Nothing is pruned: the identifier of the preview (or "has changed"), then the simulation.</summary>
    public static string PbsPruneAsk(string serverId, string store, PbsPruneSimulationDto simulation, bool stale, int limit) =>
        string.Format(CultureInfo.CurrentCulture, stale ? Messages.Mcp_SPbs_PruneStale : Messages.Mcp_SPbs_PrunePreview, PbsPrunePreviewId(serverId, store, simulation))
        + Environment.NewLine + Describe(simulation, limit);

    /// <summary>Groups written "vm/100", "ct/200" or "host/name", all in this namespace; null if one is unreadable or if there is none.</summary>
    public static IReadOnlyList<PbsGroupRef>? PbsGroups(IEnumerable<string>? groups, string ns)
    {
        var refs = new List<PbsGroupRef>();
        foreach (var group in groups ?? [])
        {
            var parts = (group ?? "").Trim().Split('/');
            if (parts is not [var type, var id] || !_PbsGroupTypes.Contains(type, StringComparer.Ordinal) || id.Length == 0 || id.Any(char.IsWhiteSpace))
                return null;
            refs.Add(new PbsGroupRef { Namespace = (ns ?? "").Trim(), BackupType = type, BackupId = id });
        }

        return refs.Count == 0 ? null : refs;
    }

    /// <summary>Groups named in an arming request: "vm/100 ct/200" (namespace in front if there is one).</summary>
    public static string PbsGroupNames(IReadOnlyList<PbsGroupRef> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var names = string.Join(' ', groups.Select(g => $"{g.BackupType}/{g.BackupId}"));
        return groups.Count > 0 && groups[0].Namespace.Length > 0 ? $"{groups[0].Namespace} {names}" : names;
    }

    /// <summary>Time of a PBS backup: ISO 8601 date or Unix seconds (what the lists return); null if unreadable.</summary>
    public static DateTimeOffset? PbsTime(string? text)
    {
        var value = (text ?? "").Trim();
        if (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds <= 253_402_300_799)
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
    }

    /// <summary>Path of a namespace created under its parent ("clients/acme").</summary>
    public static string PbsNamespacePath(string? parent, string name) =>
        string.IsNullOrWhiteSpace(parent) ? name.Trim() : $"{parent.Trim().TrimEnd('/')}/{name.Trim()}";

    /// <summary>Arming action of an operation on groups: the one of the screen for this action.</summary>
    public static string PbsGroupGesture(PbsGroupAction action) => action switch
    {
        PbsGroupAction.Delete => TokenArmingRules.PbsGroupDelete,
        PbsGroupAction.Verify => TokenArmingRules.PbsVerify,
        PbsGroupAction.ChangeOwner => TokenArmingRules.PbsOwner,
        PbsGroupAction.Prune => TokenArmingRules.PbsPrune,
        _ => TokenArmingRules.PbsProtect
    };

    /// <summary>Arming action of an operation on a backup.</summary>
    public static string PbsSnapshotGesture(PbsSnapshotAction action) => action switch
    {
        PbsSnapshotAction.Delete => TokenArmingRules.PbsSnapshotDelete,
        PbsSnapshotAction.Notes => TokenArmingRules.PbsNotes,
        _ => TokenArmingRules.PbsProtect
    };

    /// <summary>Arming action of a job run right away: verify 34, prune 35, sync 89.</summary>
    public static string PbsJobGesture(PbsJobKind kind) => kind switch
    {
        PbsJobKind.Verify => TokenArmingRules.PbsVerify,
        PbsJobKind.Prune => TokenArmingRules.PbsPrune,
        _ => TokenArmingRules.PbsSyncRun
    };
}
