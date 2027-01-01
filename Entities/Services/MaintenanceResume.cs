using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>What is needed to resume a maintenance: the node, the request, the operations retained at launch and the update mode.</summary>
public sealed record MaintenanceResumeData
{
    public required string Node { get; init; }
    public MaintenanceRequest Request { get; init; } = new();
    public MaintenanceOperations Operations { get; init; }
    public MaintenanceUpdateMode UpdateMode { get; init; }
    public int Parallelism { get; init; } = 1;

    /// <summary>Firmware updated instead of packages ("Empty then update"); null: ordinary maintenance.</summary>
    public FirmwareUpdateRequest? Firmware { get; init; }

    /// <summary>Major version upgrade of Proxmox VE: the starting version (8); null: ordinary maintenance.</summary>
    public int? MajorFrom { get; init; }

    /// <summary>Version upgrade: third-party repositories accepted for the target version.</summary>
    public IReadOnlyList<string> MajorKeep { get; init; } = [];

    /// <summary>
    ///     Permissions of the node member who launched it, for what its progress and emails show them: the VMs they did not see
    ///     remain masked; null: launched on the whole datacenter (nothing is masked).
    /// </summary>
    public IReadOnlyList<AccessGrant>? Viewer { get; init; }

    /// <summary>
    ///     Maintenance of the whole cluster: its servers, in the order followed (<see cref="Node" /> is the first); null: a single node.
    /// </summary>
    public IReadOnlyList<string>? Cluster { get; init; }

    /// <summary>Action of the cluster maintenance: update, restart or move only.</summary>
    public ClusterMaintenanceAction Action { get; init; }

    /// <summary>Rolling restart ("Restart only"): old form of <see cref="Action" />, still read in kept jobs.</summary>
    public bool RebootOnly
    {
        get => Action == ClusterMaintenanceAction.Reboot;
        init
        {
            if (value)
                Action = ClusterMaintenanceAction.Reboot;
        }
    }

    /// <summary>Rolling restart rerun after a failure: start of the first try (a server restarted since then is passed).</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>"Pin and restart": NICs pinned on each server before its restart; null: ordinary maintenance.</summary>
    public IReadOnlyList<NicPinNode>? NicPins { get; init; }

    /// <summary>
    ///     "Zone by zone": the groups of servers restarted together, retained at launch (contiguous in <see cref="Cluster" />);
    ///     null (job launched before, or without the option): one server at a time, the previous subtasks.
    /// </summary>
    public IReadOnlyList<ClusterZoneGroup>? Zones { get; init; }

    /// <summary>
    ///     Machines of the maintenance as they were at launch (name, stable markers): compared before each stop, move and start, also after a restart
    ///     of the API; empty: job launched before.
    /// </summary>
    public IReadOnlyList<GuestIdentity> Guests { get; init; } = [];
}

/// <summary>
///     Resume of a node maintenance (pure core, tested): its data kept with the job, and what the subtasks already done
///     had set, reread from their steps (noout, HA maintenance left, VMs off to be restarted).
/// </summary>
public static partial class MaintenanceResume
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    ///     Ceph alerts that a maintenance causes itself (noout flag, OSD or monitor of the node stopped, degraded PGs): on resume, they
    ///     do not count in the earlier baseline, the check waits for them to disappear.
    /// </summary>
    public static IReadOnlySet<string> InducedCephChecks { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "OSDMAP_FLAGS", "OSD_DOWN", "OSD_HOST_DOWN", "MON_DOWN", "PG_DEGRADED", "PG_AVAILABILITY", "OBJECT_DEGRADED", "OBJECT_MISPLACED"
    };

    /// <summary>Resume refused: the operation is older than the allowed delay.</summary>
    public const string RefusedOld = "old";

    /// <summary>Resume refused: a more recent maintenance touched the same node (the state read at launch is no longer that of the node).</summary>
    public const string RefusedNewer = "newer";

    /// <summary>
    ///     Resume allowed? Null if so, otherwise the reason (<see cref="RefusedNewer" /> before <see cref="RefusedOld" />): a more recent maintenance
    ///     on a same node, or an operation finished more than <paramref name="maxAge" /> ago. <paramref name="others" />: the other maintenances
    ///     (start, targeted nodes) of the datacenter.
    /// </summary>
    public static string? ResumeRefusal(JobDto job, MaintenanceResumeData data, IEnumerable<(string Id, DateTimeOffset StartedAt, IReadOnlyCollection<string> Nodes)> others,
        TimeSpan maxAge, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(others);
        var nodes = data.Cluster is { Count: > 0 } servers ? servers : [data.Node];
        if (others.Any(o => o.Id != job.Id && o.StartedAt > job.StartedAt && o.Nodes.Any(n => nodes.Contains(n, StringComparer.Ordinal))))
            return RefusedNewer;
        return now - (job.EndedAt ?? job.StartedAt) > maxAge ? RefusedOld : null;
    }

    /// <summary>Nodes targeted by a kept maintenance (only one, or those of the cluster).</summary>
    public static IReadOnlyCollection<string> NodesOf(MaintenanceResumeData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Cluster is { Count: > 0 } servers ? servers : [data.Node];
    }

    /// <summary>
    ///     Subtasks to redo in addition to the resume: the checks (the first subtask) when the resume restarts further on, never
    ///     reused; unless the node shutdown or restart has already been sent (<paramref name="powerSent" />: it is off, nothing new
    ///     is written before its return). Single-node maintenance; empty for a job without subtasks.
    /// </summary>
    public static IReadOnlyCollection<int> ChecksToRedo(JobDto job, bool powerSent)
    {
        ArgumentNullException.ThrowIfNull(job);
        return !powerSent && job.Phases.Count > 0 && JobResume.FirstToRedo(job) is > 0 ? [job.Phases.Min(p => p.Index)] : [];
    }

    public static string Serialize(MaintenanceResumeData data) => JsonSerializer.Serialize(data, _Json);

    /// <summary>Data of a maintenance kept with its job; null if absent or unreadable.</summary>
    public static MaintenanceResumeData? Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<MaintenanceResumeData>(json, _Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Ceph baseline of the resume: the active alerts, minus those the maintenance causes itself.</summary>
    public static IReadOnlySet<string> Baseline(IEnumerable<string> activeChecks) =>
        activeChecks.Where(c => !InducedCephChecks.Contains(c)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    ///     Share of a server in the cluster maintenance: only its subtasks (group <paramref name="node" />) and their steps, to reread
    ///     what its actions set, as for the maintenance of a single node.
    /// </summary>
    public static JobDto OfServer(JobDto job, string node)
    {
        ArgumentNullException.ThrowIfNull(job);
        return OfPhases(job, job.Phases.Where(p => p.Group == node).Select(p => p.Index).ToHashSet());
    }

    /// <summary>
    ///     Share of a server of a "Zone by zone" group: its subtasks by their rank (they do not follow one another and carry the
    ///     group name; the group restart is part of it: its steps name each server), and their steps.
    /// </summary>
    public static JobDto OfPhases(JobDto job, IReadOnlySet<int> phases)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(phases);
        return job with { Phases = [.. job.Phases.Where(p => phases.Contains(p.Index))], Steps = [.. job.Steps.Where(s => phases.Contains(s.Phase))] };
    }

    /// <summary>noout set by this maintenance ("set noout" step succeeded with its message), to be removed at the check.</summary>
    public static bool NooutSetByUs(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        // Only the result of the setting (or the manual action done): the information step "no Ceph" / "guards lifted" has the same label.
        return job.Steps.Any(s => LanguageScope.InAnyLanguage(() => MaintenanceCleanup.Done(s, Messages.Maintenance_Step_NooutSet, Messages.Maintenance_NooutSet)));
    }

    /// <summary>
    ///     "Set noout" step stopped before its result (failure, interruption) after sending its order: the mark written just before the order
    ///     (<paramref name="marked" />) falls within the step. A mark written later is someone else's noout, never taken as this job's.
    /// </summary>
    public static bool NooutOrdered(JobDto job, DateTimeOffset? marked)
    {
        ArgumentNullException.ThrowIfNull(job);
        return marked is { } at && job.Steps.Any(s => s.State is JobState.Error or JobState.Interrupted or JobState.Cancelled
                                                      && s.StartedAt <= at && (s.EndedAt ?? job.EndedAt ?? at) >= at
                                                      && LanguageScope.InAnyLanguage(() => s.Label == Messages.Maintenance_Step_NooutSet));
    }

    /// <summary>
    ///     Result of "set noout" when the flag is already there: set by this maintenance before a resume (it remains its own: same result
    ///     as the setting, reread by <see cref="NooutSetByUs" />), otherwise "already set" (it will remain at the end).
    /// </summary>
    public static string NooutFoundMessage(bool setByUs) => setByUs ? Messages.Maintenance_NooutSet : Messages.Maintenance_NooutAlready;

    /// <summary>The node was already in HA maintenance before it (information step of "Put in maintenance"): it remains at the end.</summary>
    public static bool HaMaintenanceKept(JobDto job, string node)
    {
        ArgumentNullException.ThrowIfNull(job);
        // Set by this maintenance then found in place by a resume (subtask replayed): it is its own, not "already there".
        return job.Steps.Any(s => HaKept(s, node)) && !HaEnabledByUs(job, node);
    }

    /// <summary>
    ///     HA maintenance set by this maintenance: its "Maintenance HA de {0}" step succeeded otherwise than with "already in maintenance"
    ///     (command passed, manual action confirmed or observed). A resume that finds it in place therefore lifts it at the end.
    /// </summary>
    public static bool HaEnabledByUs(JobDto job, string node)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Steps.Any(s => s.State is JobState.Ok or JobState.Warning && !HaKept(s, node)
                                  && LanguageScope.InAnyLanguage(() => s.Label == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_HaEnable, node)));
    }

    /// <summary>"Already in HA maintenance" message of this node, in the language that wrote it.</summary>
    private static bool HaKept(JobStepDto step, string node) =>
        LanguageScope.InAnyLanguage(() => step.Message == string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_HaAlreadyOn, node));

    /// <summary>
    ///     Node restart or shutdown already sent (step "Redémarrer pve1" or "Arrêter pve1" succeeded): the resume does not send it
    ///     again, it only waits for the node to come back. Time of sending (end of the step), null if it has not been sent.
    /// </summary>
    public static DateTimeOffset? PowerSentAt(JobDto job, string node, bool shutdown)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Steps.Where(s => s.State is JobState.Ok or JobState.Warning && LanguageScope.InAnyLanguage(() =>
                s.Label == string.Format(CultureInfo.CurrentCulture, shutdown ? Messages.Maintenance_Step_NodeShutdown : Messages.Maintenance_Step_Reboot, node)))
            .Select(s => s.EndedAt ?? s.StartedAt).Where(at => at is not null).Max();
    }

    /// <summary>
    ///     Same step, started but not known as succeeded (answer lost, API stopped while sending): start of the last attempt, null if there is none.
    ///     The request may have gone through all the same: <see cref="PowerWentThrough" /> tells it from the node.
    /// </summary>
    public static DateTimeOffset? PowerTriedAt(JobDto job, string node, bool shutdown)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.Steps.Where(s => s.State is not (JobState.Ok or JobState.Warning or JobState.Skipped) && LanguageScope.InAnyLanguage(() =>
                s.Label == string.Format(CultureInfo.CurrentCulture, shutdown ? Messages.Maintenance_Step_NodeShutdown : Messages.Maintenance_Step_Reboot, node)))
            .Select(s => s.StartedAt).Where(at => at is not null).Max();
    }

    /// <summary>
    ///     The request tried at <paramref name="triedAt" /> went through: the node is off, or it started since (uptime shorter than the time elapsed).
    ///     Online with a longer uptime, or unknown: nothing proves it, the step is done again.
    /// </summary>
    public static bool PowerWentThrough(DateTimeOffset triedAt, bool online, long uptimeSeconds, DateTimeOffset now) =>
        !online || (uptimeSeconds > 0 && uptimeSeconds < (now - triedAt).TotalSeconds);

    /// <summary>VMs shut down during the maintenance (succeeded "Éteindre X (101)" steps): restarted at bring-back, by identifier.</summary>
    public static IReadOnlyDictionary<int, string> ShutDown(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        var prefix = Messages.Maintenance_Step_Shutdown.Split("{0}")[0];
        var result = new Dictionary<int, string>();
        foreach (var step in job.Steps.Where(s => s.State is JobState.Ok or JobState.Warning && s.Label.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var match = ShutdownLabel().Match(step.Label[prefix.Length..]);
            if (match.Success && int.TryParse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                result[id] = match.Groups["name"].Value;
        }

        return result;
    }

    /// <summary>
    ///     "Restart the VMs shut down" of a maintenance that ended before completion (interrupted, cancelled, failed): its shut-down VMs (succeeded
    ///     "Éteindre" steps), not powered back on by it, still noted off on their node and still stopped (<paramref name="noted" />:
    ///     open rows of maintenance_shutdowns whose VM is stopped). Powered back on by hand, by a "Bring back" or by this button: empty.
    ///     Those noted by this very job count too: the step of a VM whose shutdown was cut did not succeed, and a VM shut down on an answer has none.
    /// </summary>
    public static IReadOnlyDictionary<int, string> ShutDownLeft(JobDto job, IReadOnlyList<ShutDownGuestDto> noted)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(noted);
        if (job.Tool != ToolIds.Maintenance || !job.IsFinished || job.State is not (JobState.Interrupted or JobState.Cancelled or JobState.Error))
            return new Dictionary<int, string>();
        var restarted = job.Steps.Where(s => s.State is JobState.Ok or JobState.Warning).Select(s => s.Label).ToHashSet(StringComparer.Ordinal);
        var stillStopped = noted.Select(n => n.VmId).ToHashSet();
        var shutDown = new Dictionary<int, string>(ShutDown(job));
        foreach (var guest in noted.Where(n => n.JobId == job.Id))
            shutDown.TryAdd(guest.VmId, guest.Name);
        return shutDown.Where(v => stillStopped.Contains(v.Key)
                                        && !restarted.Contains(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Step_Restart, v.Value, v.Key))
                                        // Old label ("Redémarrer nom (n°)"): a job finished before the update reads the same.
                                        && !restarted.Contains($"Redémarrer {v.Value} ({v.Key})"))
            .ToDictionary(v => v.Key, v => v.Value);
    }

    /// <summary>
    ///     Evacuation migrations launched but not seen finished (API restarted or job stopped while following them): the Proxmox task may have
    ///     succeeded without the job, the VM is then no longer on the node and the resume plan no longer sees it. By VM number, to be noted for the return.
    /// </summary>
    public static IReadOnlyList<int> LaunchedMoves(JobDto job, string node)
    {
        ArgumentNullException.ThrowIfNull(job);
        return [.. job.Steps
            .Where(s => s.State is not (JobState.Ok or JobState.Warning or JobState.Skipped))
            .Select(s => JobRules.StepTask(job, s))
            .Where(t => t is { Type: "qmigrate" or "vzmigrate" } && string.Equals(t.Node, node, StringComparison.Ordinal))
            .Select(t => int.TryParse(t!.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 0)
            .Distinct()];
    }

    [GeneratedRegex(@"^(?<name>.+?) \((?<id>\d{1,9})\)", RegexOptions.CultureInvariant)]
    private static partial Regex ShutdownLabel();
}
