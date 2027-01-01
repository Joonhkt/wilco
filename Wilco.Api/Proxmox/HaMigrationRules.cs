using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>Where a migration of a VM under HA stands, seen at a given moment.</summary>
/// <param name="Source">Starting node.</param>
/// <param name="Target">Requested node.</param>
/// <param name="Elapsed">Time elapsed since the request.</param>
/// <param name="MigrationSeen">A migration task or a "migrate" / "relocate" HA state has already been seen.</param>
/// <param name="MigrationTask">State of the qmigrate / vzmigrate task started by HA, null if it is not (yet) found.</param>
/// <param name="MigrationExitStatus">Exit status of that task.</param>
/// <param name="HaState">State of the resource as seen by the HA manager (crm_state), null if unknown.</param>
/// <param name="HaNode">Node of the resource as seen by the HA manager.</param>
/// <param name="GuestNode">Node that holds the VM (cluster/resources).</param>
internal sealed record HaMigrationObservation(
    string Source,
    string Target,
    TimeSpan Elapsed,
    bool MigrationSeen,
    TaskState? MigrationTask,
    string? MigrationExitStatus,
    string? HaState,
    string? HaNode,
    string? GuestNode);

/// <summary>Limits of the tracking ("HA migration" settings of the Settings page).</summary>
/// <param name="Timeout">Beyond it, the tracking stops as failed (a live migration of several hundred GB stays well under one hour).</param>
/// <param name="Grace">With no sign of migration after this delay (the CRM processes requests every ~10 s), HA has refused.</param>
internal sealed record HaMigrationLimits(TimeSpan Timeout, TimeSpan Grace);

internal enum HaMigrationOutcome
{
    Waiting,
    Succeeded,
    Failed,

    /// <summary>Migration done, then HA moved the VM somewhere other than the target (often given back to its source): finished, with a warning.</summary>
    TakenBack
}

/// <summary>
///     Tracking of a migration of a VM under HA (pure core, tested). For such a VM, POST .../migrate only forwards a request
///     to the HA manager ("hamigrate" task, finished right away); the real migration is a "qmigrate" task ("vzmigrate"
///     for a container) that the local agent (LRM) of the source node then starts, or not, if HA refuses. The step only succeeds
///     when the VM really runs on the target node.
/// </summary>
internal static class HaMigrationRules
{
    private static readonly string[] _Moving = ["migrate", "relocate"];
    private static readonly string[] _Broken = ["error", "fence", "recovery"];

    /// <summary>Migration task proper (VM, container).</summary>
    public static bool IsMigrationTask(string? taskType) => taskType is "qmigrate" or "vzmigrate";

    /// <summary>The migration task of this VM started after the request (the first one that follows), or null.</summary>
    public static PveTaskListItem? FindMigrationTask(IEnumerable<PveTaskListItem> tasks, int vmId, DateTimeOffset requestedAt)
    {
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        // A few seconds of margin: the task timestamp is accurate to the second.
        var since = requestedAt.AddSeconds(-5).ToUnixTimeSeconds();
        return tasks
            .Where(t => IsMigrationTask(t.Type) && t.Id == id && t.Upid is not null && (t.StartTime ?? 0) >= since)
            .OrderBy(t => t.StartTime)
            .FirstOrDefault();
    }

    /// <summary>
    ///     Reason of a failed migration, read from its log: the last "ERROR:" line (without the timestamp nor "migration aborted
    ///     (duration …):"), for example "cannot migrate from storage type 'zfspool' to 'nfs'"; without an error line, the exit status.
    /// </summary>
    public static string? FailureReason(IEnumerable<string> log, string? exitStatus) => ErrorText.Short(ReasonIn(log, exitStatus));

    private static string? ReasonIn(IEnumerable<string> log, string? exitStatus)
    {
        const string Error = "ERROR: ";
        // "TASK ERROR:" (last line) only repeats the exit status.
        var lines = log as IReadOnlyList<string> ?? [.. log];
        var line = lines.LastOrDefault(l => l.Contains(Error, StringComparison.Ordinal) && !l.StartsWith("TASK ", StringComparison.Ordinal));
        var reason = line?[(line.IndexOf(Error, StringComparison.Ordinal) + Error.Length)..].Trim() ?? "";
        if (reason.StartsWith("migration aborted", StringComparison.Ordinal) && reason.IndexOf("): ", StringComparison.Ordinal) is > 0 and var cut)
            reason = reason[(cut + 3)..].Trim();
        // "migration finished with problems" says nothing: the target refused to start the VM, its output
        // ("[pve3] KVM virtualisation configured, but not available") is in the source's log.
        if (NodeKvmRules.IsGenericMigrationFailure(reason.Length > 0 ? reason : exitStatus) && NodeKvmRules.RemoteCause(lines) is { } remote)
            return remote;
        // "Problem found while scanning volumes - can't migrate VM - check log": the reason of each disk is in lines without "ERROR:".
        const string Refused = "can't migrate local ";
        if ((reason.Length > 0 ? reason : exitStatus)?.EndsWith("check log", StringComparison.Ordinal) == true
            && lines.Where(l => l.Contains(Refused, StringComparison.Ordinal)).Select(l => l[l.IndexOf(Refused, StringComparison.Ordinal)..].Trim())
                .Distinct(StringComparer.Ordinal).ToList() is { Count: > 0 } refused)
            return string.Join(Words.Semicolon, refused);
        return reason.Length > 0 ? reason : exitStatus;
    }

    /// <summary>
    ///     Message of a VM taken back by HA (<see cref="HaMigrationOutcome.TakenBack" />): migration done to <paramref name="target" />,
    ///     VM now on <paramref name="node" />, with the HA rule (or group) that wanted it when it sends the VM away from the target.
    /// </summary>
    public static string TakenBackMessage(string target, string node, HaAffinity? affinity) =>
        affinity is not null && HaAffinityRules.SendsAwayFrom(affinity, target) is not null
            ? F(Messages.N3_HaMigration_TakenBackByRule, target, node, affinity.Label)
            : F(Messages.N3_HaMigration_TakenBack, target, node);

    /// <summary>
    ///     Next step of the tracking: keep waiting, success (the VM is on the target), VM taken back by HA after the migration (to its source or
    ///     elsewhere), or explicit failure with its reason.
    /// </summary>
    public static (HaMigrationOutcome Outcome, string? Message) Decide(HaMigrationObservation o, HaMigrationLimits limits)
    {
        if (o.MigrationTask == TaskState.Error || TaskExitRules.IsInterrupted(o.MigrationExitStatus))
            return (HaMigrationOutcome.Failed, F(Messages.N3_HaMigration_Failed, o.MigrationExitStatus ?? "?"));
        if (o.HaState is { } broken && _Broken.Contains(broken, StringComparer.Ordinal))
            return (HaMigrationOutcome.Failed, F(Messages.N3_HaMigration_HaError, broken));

        var moving = o.MigrationTask == TaskState.Running || (o.HaState is { } state && _Moving.Contains(state, StringComparer.Ordinal));
        if (string.Equals(o.GuestNode, o.Target, StringComparison.Ordinal) && !moving)
            return (HaMigrationOutcome.Succeeded, null);
        // Gone from the source, placed on a node other than the target (HA placed it again, preferred node of its group): the migration is
        // finished, not a wait until the timeout (steps left "running", VM already elsewhere).
        if (o.MigrationSeen && !moving && o.GuestNode is { } elsewhere && !string.Equals(elsewhere, o.Source, StringComparison.Ordinal)
            && (o.MigrationTask is TaskState.Ok or TaskState.Warning || string.Equals(o.HaNode, elsewhere, StringComparison.Ordinal)))
            return (HaMigrationOutcome.TakenBack, null);
        // Migration succeeded, then HA gave the VM back to its starting node (non-strict rule with return to the preferred node): finished too,
        // not a wait until the timeout. HA and the inventory must both see it on the source.
        if (o.MigrationTask is TaskState.Ok or TaskState.Warning && !moving && string.Equals(o.GuestNode, o.Source, StringComparison.Ordinal)
            && string.Equals(o.HaNode, o.Source, StringComparison.Ordinal))
            return (HaMigrationOutcome.TakenBack, null);
        if (o.Elapsed > limits.Timeout)
            return (HaMigrationOutcome.Failed, F(Messages.N3_HaMigration_Timeout, (int)limits.Timeout.TotalMinutes));
        if (moving)
            return (HaMigrationOutcome.Waiting, null);

        var guestOnSource = string.Equals(o.GuestNode, o.Source, StringComparison.Ordinal);
        var haOnSource = string.Equals(o.HaNode, o.Source, StringComparison.Ordinal);
        // The migration started, then HA gave the VM back to the source node without a successful task: it failed (the HA manager
        // and the inventory must both say so, as the inventory may be a few seconds late).
        if (o.MigrationSeen && guestOnSource && haOnSource && o.MigrationTask is not (TaskState.Ok or TaskState.Warning))
            return (HaMigrationOutcome.Failed, F(Messages.N3_HaMigration_StillOnSource, o.Source));
        if (!o.MigrationSeen && guestOnSource && (o.HaNode is null || haOnSource) && o.Elapsed > limits.Grace)
            return (HaMigrationOutcome.Failed, F(Messages.N3_HaMigration_Refused, o.Target, (int)limits.Grace.TotalMinutes));
        return (HaMigrationOutcome.Waiting, null);
    }
}
