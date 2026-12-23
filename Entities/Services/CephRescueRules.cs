using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Classified cause of the failure of a stopped Ceph service (osd, mon, mgr, mds), read from its systemd state and its journal.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<CephFailureCause>))]
public enum CephFailureCause
{
    /// <summary>Cause not recognized: the journal is shown as is.</summary>
    Other,

    /// <summary>Started before the monitor quorum: "failed to fetch mon config".</summary>
    QuorumMissing,

    /// <summary>Blocked by systemd after too many failed starts: "Start request repeated too quickly" (start-limit-hit).</summary>
    SystemdBlocked,

    /// <summary>Disk or volume missing: the service cannot find its data.</summary>
    DiskMissing,

    /// <summary>Key refused or missing: the monitor does not recognize the service.</summary>
    KeyRefused
}

/// <summary>
///     State of a Ceph service read by "ceph-diag": systemd states (ActiveState, SubState, Result) and last lines of its journal.
/// </summary>
public sealed record CephServiceState(string Service, string? ActiveState, string? SubState, string? Result, IReadOnlyList<string> Journal);

/// <summary>Classified cause, and whether the service also started before the monitor quorum (the systemd block then follows from it).</summary>
public sealed record CephFailure(CephFailureCause Cause, bool BeforeQuorum);

/// <summary>Stopped Ceph service of a node ("down" OSD, monitor out of quorum), as the Ceph view shows it.</summary>
public sealed record CephFailingService(string Service, string Kind, string Node);

/// <summary>
///     First-level troubleshooting of a stopped Ceph service (pure core): reading of the "ceph-diag" output, classification
///     of the cause, what an unblock can fix, failed services in the Ceph view, quorum and recovery tracking. Example:
///     osd.4, osd.6 and osd.8 started before the quorum, "failed to fetch mon config", then "Start request repeated too quickly".
/// </summary>
public static partial class CephRescueRules
{
    /// <summary>Health check "OSDs stopped" (<c>HealthCheckIds.CephOsd</c>, a test keeps them equal).</summary>
    public const string OsdHealthCheck = "ceph-osd";

    /// <summary>Health check "monitor out of quorum": Ceph's MON_DOWN alert (<c>HealthCheckIds.CephCheck("MON_DOWN")</c>).</summary>
    public const string MonitorHealthCheck = "ceph.mon_down";

    /// <summary>The Health item is about a stopped Ceph service: the cause and the button are shown below it.</summary>
    public static bool IsRescueCheck(string? check) => check is OsdHealthCheck or MonitorHealthCheck;

    /// <summary>Ceph services the script accepts (osd.N, mon.node, mgr.node, mds.name).</summary>
    public static bool IsService(string? service) => service is not null && ServiceRegex().IsMatch(service);

    /// <summary>Kind of service: "osd", "mon", "mgr" or "mds"; null if the name is not an accepted service.</summary>
    public static string? KindOf(string? service) => service is not null && IsService(service) ? service.Split('.', 2)[0] : null;

    /// <summary>systemd unit of the service: "ceph-osd@4.service".</summary>
    public static string? Unit(string? service) => service is not null && IsService(service) && service.Split('.', 2) is [var kind, var id] ? $"ceph-{kind}@{id}.service" : null;

    /// <summary>The service is running (active, no failure result): there is nothing to unblock ("reset-failed" would be pointless).</summary>
    public static bool NothingToUnblock(CephServiceState? state) =>
        state is { ActiveState: "active" } && (string.IsNullOrEmpty(state.Result) || state.Result == "success");

    /// <summary>
    ///     Reads the "ceph-diag" output: "ActiveState=…", "SubState=…", "Result=…", then the journal between "journal-begin" and
    ///     "journal-end". Unknown lines are ignored; a journal without an end is kept as is.
    /// </summary>
    public static CephServiceState Parse(string service, string? output)
    {
        string? active = null, sub = null, result = null;
        var journal = new List<string>();
        var inJournal = false;
        foreach (var raw in (output ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line == "journal-begin")
                inJournal = true;
            else if (line == "journal-end")
                inJournal = false;
            else if (inJournal)
            {
                if (line.Length > 0 && !line.StartsWith("-- ", StringComparison.Ordinal))
                    journal.Add(line);
            }
            else if (Value(line, "ActiveState=") is { } a)
                active = a;
            else if (Value(line, "SubState=") is { } s)
                sub = s;
            else if (Value(line, "Result=") is { } r)
                result = r;
        }

        return new CephServiceState(service, active, sub, result, journal);
    }

    private static string? Value(string line, string key) => line.StartsWith(key, StringComparison.Ordinal) && line.Length > key.Length ? line[key.Length..].Trim() : null;

    /// <summary>
    ///     Classifies the cause. A missing disk and a refused key come before the systemd block (an unblock would change nothing); the
    ///     block comes before the quorum (it often follows from it); the rest is "other".
    /// </summary>
    public static CephFailure Classify(CephServiceState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var journal = state.Journal;
        var quorum = journal.Any(l => QuorumRegex().IsMatch(l));
        if (journal.Any(l => DiskRegex().IsMatch(l)))
            return new CephFailure(CephFailureCause.DiskMissing, quorum);
        if (journal.Any(l => KeyRegex().IsMatch(l)))
            return new CephFailure(CephFailureCause.KeyRefused, quorum);
        if (state.Result == "start-limit-hit" || journal.Any(l => BlockedRegex().IsMatch(l)))
            return new CephFailure(CephFailureCause.SystemdBlocked, quorum);
        return quorum ? new CephFailure(CephFailureCause.QuorumMissing, true) : new CephFailure(CephFailureCause.Other, false);
    }

    /// <summary>An unblock (reset-failed, then restart) can fix the failure: not a missing disk nor a refused key.</summary>
    public static bool CanUnblock(CephFailureCause cause) => cause is CephFailureCause.QuorumMissing or CephFailureCause.SystemdBlocked or CephFailureCause.Other;

    /// <summary>Cause in plain words, one sentence; <paramref name="kind" />: kind of service (an "Other" monitor is simply out of quorum).</summary>
    public static string CauseText(string? kind, CephFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return failure.Cause switch
        {
            CephFailureCause.QuorumMissing => Messages.CephRescue_Cause_Quorum,
            CephFailureCause.SystemdBlocked => failure.BeforeQuorum ? Messages.CephRescue_Cause_BlockedQuorum : Messages.CephRescue_Cause_Blocked,
            CephFailureCause.DiskMissing => Messages.CephRescue_Cause_Disk,
            CephFailureCause.KeyRefused => Messages.CephRescue_Cause_Key,
            _ => kind == "mon" ? Messages.CephRescue_Cause_MonitorOut : Messages.CephRescue_Cause_Other
        };
    }

    /// <summary>What is left to do when an unblock fixes nothing (missing disk, refused key); null otherwise.</summary>
    public static string? AdviceText(CephFailureCause cause) => cause switch
    {
        CephFailureCause.DiskMissing => Messages.CephRescue_Advice_Disk,
        CephFailureCause.KeyRefused => Messages.CephRescue_Advice_Key,
        _ => null
    };

    /// <summary>Button label: "Restart the monitor" for a monitor, "Unblock and restart" for the other services.</summary>
    public static string ButtonText(string? kind) => kind == "mon" ? Messages.CephRescue_Button_Monitor : Messages.CephRescue_Button_Unblock;

    /// <summary>
    ///     Stopped services of the Ceph view: "down" OSDs (a destroyed OSD is not to be restarted) and monitors out of quorum (named after their
    ///     node). Empty if Ceph is unreadable.
    /// </summary>
    public static IReadOnlyList<CephFailingService> Failing(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        if (!overview.Available)
            return [];
        var failing = new List<CephFailingService>();
        foreach (var host in overview.Hosts)
            failing.AddRange(host.Osds.Where(o => o.Status == "down").OrderBy(o => o.Id).Select(o => new CephFailingService(CephSetupRules.OsdName(o.Id), "osd", host.Name)));
        failing.AddRange(overview.Monitors.Where(m => !m.InQuorum).Select(m => new CephFailingService($"mon.{m.Name}", "mon", m.Name)));
        return failing;
    }

    /// <summary>
    ///     Stopped services split by whether their node is under maintenance by the application (it is restarting: its OSDs are "down" as expected,
    ///     nothing has failed) or not: only the latter are diagnosed and offered for troubleshooting.
    /// </summary>
    public static (IReadOnlyList<CephFailingService> Expected, IReadOnlyList<CephFailingService> Others) SplitByMaintenance(
        IReadOnlyList<CephFailingService> failing, IReadOnlyCollection<string> nodesInMaintenance)
    {
        ArgumentNullException.ThrowIfNull(failing);
        ArgumentNullException.ThrowIfNull(nodesInMaintenance);
        return ([.. failing.Where(f => nodesInMaintenance.Contains(f.Node, StringComparer.Ordinal))], [.. failing.Where(f => !nodesInMaintenance.Contains(f.Node, StringComparer.Ordinal))]);
    }

    /// <summary>The monitors in quorum are the majority (an OSD can only read the Ceph configuration on that condition).</summary>
    public static bool HasQuorum(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return QuorumMajority.Holds(overview.Monitors.Count(m => m.InQuorum), overview.Monitors.Count);
    }

    /// <summary>Quorum in one sentence: "2 of 3 monitors".</summary>
    public static string QuorumText(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return F(Messages.CephRescue_QuorumCount, overview.Monitors.Count(m => m.InQuorum), overview.Monitors.Count);
    }

    /// <summary>Monitors out of quorum, by name (to restart first when the quorum is missing).</summary>
    public static IReadOnlyList<string> MonitorsOut(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return [.. overview.Monitors.Where(m => !m.InQuorum).Select(m => $"mon.{m.Name}")];
    }

    /// <summary>Share of degraded objects, 0 to 100; 0 when no object is counted.</summary>
    public static double DegradedPercent(CephPgSummaryDto pgs)
    {
        ArgumentNullException.ThrowIfNull(pgs);
        return pgs.DegradedTotal <= 0 ? 0 : Math.Clamp(pgs.DegradedObjects * 100.0 / pgs.DegradedTotal, 0, 100);
    }

    /// <summary>Share of misplaced objects, 0 to 100; 0 when no object is counted.</summary>
    public static double MisplacedPercent(CephPgSummaryDto pgs)
    {
        ArgumentNullException.ThrowIfNull(pgs);
        return pgs.MisplacedTotal <= 0 ? 0 : Math.Clamp(pgs.MisplacedObjects * 100.0 / pgs.MisplacedTotal, 0, 100);
    }

    /// <summary>Recovery progress in one line: "Recovery: 12.3% degraded, 0.4% misplaced".</summary>
    public static string RebuildText(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return F(Messages.CephRescue_Rebuild, DisplayPercent(DegradedPercent(overview.Pgs)), DisplayPercent(MisplacedPercent(overview.Pgs)));
    }

    /// <summary>No degraded or misplaced object left: the recovery is finished, even if Ceph stays in warning for another reason.</summary>
    public static bool NothingToRebuild(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return overview.Pgs.DegradedObjects == 0 && overview.Pgs.MisplacedObjects == 0;
    }

    /// <summary>Ceph is back to HEALTH_OK (or healthy: no stopped OSD and no PG to rebuild any more).</summary>
    public static bool IsRecovered(CephOverviewDto overview)
    {
        ArgumentNullException.ThrowIfNull(overview);
        return overview.Available && (overview.Health == "HEALTH_OK" || CephAlignRules.IsSettled(overview));
    }

    private static string DisplayPercent(double percent) => percent.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture) + " %";

    [GeneratedRegex(@"^(osd\.(0|[1-9][0-9]{0,4})|(mon|mgr|mds)\.[A-Za-z0-9][A-Za-z0-9.-]{0,62})\z", RegexOptions.CultureInvariant)]
    private static partial Regex ServiceRegex();

    /// <summary>The service could not read the Ceph configuration from the monitors.</summary>
    [GeneratedRegex(@"failed to fetch mon config|get_monmap_and_config failed|unable to get monmap|monclient.*authenticate timed out|no monitors? (are )?reachable", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex QuorumRegex();

    /// <summary>systemd has stopped restarting the unit.</summary>
    [GeneratedRegex(@"Start request repeated too quickly|Failed with result 'start-limit-hit'|start-limit-hit", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex BlockedRegex();

    /// <summary>Disk, volume or superblock of the OSD not found.</summary>
    [GeneratedRegex(@"unable to open OSD superblock|_open_bdev.*(No such file|failed)|bluestore.*(_open_path|_open_bdev).*(No such file|Input/output error)|unable to read label|can't open .*/block|No such file or directory.*ceph-[0-9]+/block|ceph-volume.*(Unable to find|no such device)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex DiskRegex();

    /// <summary>Key of the service refused by the monitors, or missing.</summary>
    [GeneratedRegex(@"handle_auth_bad_method|unable to find a keyring|(auth|authenticat).*Permission denied|\(13\) Permission denied.*(monclient|auth)|unable to authenticate|cephx.*(denied|error|failed)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex KeyRegex();
}
