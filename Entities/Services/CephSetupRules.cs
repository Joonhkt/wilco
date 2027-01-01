using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Operation of "Configure Ceph", in the order they are done.</summary>
public enum CephSetupActionKind
{
    /// <summary>pveceph install through the node's terminal.</summary>
    Install,

    /// <summary>POST /nodes/{node}/ceph/init (network optional), once for the cluster.</summary>
    Init,

    /// <summary>POST /nodes/{node}/ceph/mon/{node} (the first monitor also creates a manager).</summary>
    Monitor,

    /// <summary>POST /nodes/{node}/ceph/mgr/{node}, skipped if the manager is already there.</summary>
    Manager,

    /// <summary>POST /nodes/{node}/ceph/osd (dev).</summary>
    Osd,

    /// <summary>POST /nodes/{node}/ceph/pool (name, add_storages=1): data pool and its RBD storage.</summary>
    Pool
}

/// <summary>
///     One operation of "Configure Ceph" on a node (disk for an OSD, name for a pool); <paramref name="Wipe" />: disk of an orphan
///     OSD, wiped right before the OSD is created.
/// </summary>
public sealed record CephSetupAction(CephSetupActionKind Kind, string Node, string? Device = null, bool Wipe = false);

/// <summary>Command of an action on an OSD (Ceph page), in the order they are done.</summary>
public enum CephOsdCommand
{
    /// <summary>PUT /cluster/ceph/flags/noout value=1, unless it is already set.</summary>
    SetNoout,

    /// <summary>
    ///     SSH key "ceph-reset osd.N": systemd block ("start-limit-hit") lifted before the restart; without a ready key,
    ///     the step is skipped without failing.
    /// </summary>
    ResetFailed,

    /// <summary>POST /nodes/{node}/ceph/restart service=osd.N, then the OSD is awaited "up" and "in".</summary>
    Restart,

    /// <summary>PUT /cluster/ceph/flags/noout value=0: always attempted, even after a failure.</summary>
    UnsetNoout,

    /// <summary>POST /nodes/{node}/ceph/osd/{id}/out.</summary>
    Out,

    /// <summary>GET /nodes/{node}/ceph/cmd-safety (action=destroy), re-read until "safe" or the timeout from the setting.</summary>
    WaitSafe,

    /// <summary>POST /nodes/{node}/ceph/stop service=osd.N.</summary>
    Stop,

    /// <summary>DELETE /nodes/{node}/ceph/osd/{id}?cleanup=1 (disk wiped).</summary>
    Destroy,

    /// <summary>POST /nodes/{node}/ceph/osd dev=… (same disk): run even after the job is interrupted if the deletion took place.</summary>
    Create,

    /// <summary>
    ///     POST /nodes/{node}/ceph/osd/{id}/in: always attempted, but only if the OSD was taken out and the deletion has not started
    ///     (wait for draining failed, timed out or interrupted).
    /// </summary>
    BackIn,

    /// <summary>POST /nodes/{node}/ceph/osd/{id}/in: "Put back in" an OSD that is out, unconditionally.</summary>
    In,

    /// <summary>POST /nodes/{node}/ceph/start service=osd.N, then the OSD is awaited "up": always attempted, even after a failure.</summary>
    Start
}

/// <summary>
///     Rules of "Configure Ceph" and of the actions on an OSD (pure core, shared by the wizard and the API, which revalidates): state of a node
///     read from Proxmox's response, disks that are free, orphaned or seen on several nodes, choices offered by default (install wherever
///     Ceph is missing, 3 monitors and managers, all free disks, a pool if there is none), validation, order of operations, health
///     required to recreate an OSD.
/// </summary>
public static partial class CephSetupRules
{
    /// <summary>
    ///     Restart an OSD: noout set, systemd block lifted (reset-failed), restart (OSD awaited back), noout cleared (always
    ///     attempted).
    /// </summary>
    public static IReadOnlyList<CephOsdCommand> RestartCommands { get; } =
        [CephOsdCommand.SetNoout, CephOsdCommand.ResetFailed, CephOsdCommand.Restart, CephOsdCommand.UnsetNoout];

    /// <summary>
    ///     Stop an OSD (icon of the Ceph page): the stop alone, without noout; Ceph will take it out of the cluster after its delay
    ///     (mon_osd_down_out_interval) and copy its data again.
    /// </summary>
    public static IReadOnlyList<CephOsdCommand> StopCommands { get; } = [CephOsdCommand.Stop];

    /// <summary>"Take out" an OSD (icon of the Ceph page): it keeps running, Ceph copies its data elsewhere.</summary>
    public static IReadOnlyList<CephOsdCommand> OutCommands { get; } = [CephOsdCommand.Out];

    /// <summary>"Put back in" the cluster an OSD that is out: Ceph gives it data again.</summary>
    public static IReadOnlyList<CephOsdCommand> InCommands { get; } = [CephOsdCommand.In];

    /// <summary>Start a stopped OSD (icon of the Ceph page): systemd block lifted (reset-failed), start (OSD awaited back).</summary>
    public static IReadOnlyList<CephOsdCommand> StartCommands { get; } = [CephOsdCommand.ResetFailed, CephOsdCommand.Start];

    /// <summary>
    ///     Recreate an OSD: take out, wait for Ceph to drain it, stop, deletion (disk wiped), creation on the same disk (never
    ///     separated from the deletion), then, always attempted: put back "in" if the operation stopped before the deletion, start (OSD
    ///     awaited back).
    /// </summary>
    public static IReadOnlyList<CephOsdCommand> RecreateCommands { get; } =
    [
        CephOsdCommand.Out, CephOsdCommand.WaitSafe, CephOsdCommand.Stop, CephOsdCommand.Destroy, CephOsdCommand.Create, CephOsdCommand.BackIn,
        CephOsdCommand.Start
    ];

    /// <summary>
    ///     Remove an OSD (uninstall: an OSD that is out but still running, a disk to give back): take out, wait for Ceph to drain it, stop,
    ///     deletion (disk wiped), then, always attempted: put back "in" and restart if the operation stopped before the deletion.
    /// </summary>
    public static IReadOnlyList<CephOsdCommand> RemoveCommands { get; } =
    [
        CephOsdCommand.Out, CephOsdCommand.WaitSafe, CephOsdCommand.Stop, CephOsdCommand.Destroy, CephOsdCommand.BackIn, CephOsdCommand.Start
    ];

    /// <summary>
    ///     Reasons to refuse "Remove": same as "Recreate" for Ceph (the other OSDs and the PGs healthy, no flag blocking
    ///     recovery, room on the other OSDs), with no condition on the disk, which is no longer used.
    /// </summary>
    public static IReadOnlyList<string> RemoveReasons(IReadOnlyList<string> healthIssues, IEnumerable<string> flags, double? fillAfter, double nearfull)
    {
        var reasons = new List<string>(healthIssues);
        var set = flags.ToHashSet(StringComparer.Ordinal);
        var blocking = RecoveryFlags.Where(set.Contains).ToList();
        if (blocking.Count > 0)
            reasons.Add(F(Messages.CephOsd_RecoveryFlags, string.Join(", ", blocking)));
        if (fillAfter is { } fill && fill > nearfull)
            reasons.Add(F(Messages.CephOsd_Nearfull, Percent(fill), Percent(nearfull)));
        return reasons;
    }

    /// <summary>
    ///     Final command, always attempted (noout cleared, OSD put back "in", OSD restarted), even after a previous step failed or an
    ///     interruption; the others stop at the first failure.
    /// </summary>
    public static bool IsFinal(CephOsdCommand command) => command is CephOsdCommand.UnsetNoout or CephOsdCommand.BackIn or CephOsdCommand.Start;

    /// <summary>Command tied to the previous one: run even after the job is interrupted if the previous one succeeded (creation after deletion).</summary>
    public static bool IsBoundToPrevious(CephOsdCommand command) => command is CephOsdCommand.Create;

    /// <summary>
    ///     Putting back "in" at the end of "Recreate": the OSD was taken out by this job, was "in" before, was not recreated, and is re-read as
    ///     still there (deletion never attempted, failed or never done by hand); Ceph unreadable: put back only if the deletion was not
    ///     attempted.
    /// </summary>
    public static bool NeedsBackIn(bool outAttempted, bool wasIn, bool destroyAttempted, bool created, bool? stillThere) =>
        outAttempted && wasIn && !created && (stillThere ?? !destroyAttempted);

    /// <summary>
    ///     Creation observed after the deletion of <paramref name="oldId" />: an OSD of the cluster on the disk is new (different number,
    ///     or same number on another ceph-… group); groups unreadable: same number accepted only if the old one was seen deleted.
    /// </summary>
    /// <param name="onDisk">OSDs of the cluster read on the disk.</param>
    /// <param name="oldId">Number of the deleted OSD.</param>
    /// <param name="oldGroup">ceph-… group of the disk before the deletion; null: unreadable.</param>
    /// <param name="group">ceph-… group of the disk now; null: unreadable.</param>
    /// <param name="oldGoneSeen">The old OSD was seen absent from the cluster (deletion observed).</param>
    public static bool IsNewOsd(IReadOnlyCollection<int> onDisk, int oldId, string? oldGroup, string? group, bool oldGoneSeen)
    {
        ArgumentNullException.ThrowIfNull(onDisk);
        if (onDisk.Any(id => id != oldId))
            return true;
        if (!onDisk.Contains(oldId))
            return false;
        return oldGroup is not null && group is not null ? !string.Equals(oldGroup, group, StringComparison.Ordinal) : oldGoneSeen;
    }

    /// <summary>Flags that suspend recovery: an OSD cannot be recreated as long as they are set.</summary>
    public static IReadOnlyList<string> RecoveryFlags { get; } = ["nobackfill", "norecover", "norebalance"];

    /// <summary>Flags that prevent a restarted daemon from coming back (noup) or hide its stop (nodown): any restart is refused.</summary>
    public static IReadOnlyList<string> RestartFlags { get; } = ["noup", "nodown"];

    /// <summary>Flags that leave a created OSD "down" (noup) or outside the cluster (noin): adding any is refused.</summary>
    public static IReadOnlyList<string> AddFlags { get; } = ["noup", "noin"];

    /// <summary>Refusal when one of the <paramref name="which" /> flags is set (null: none): to be cleared in Ceph first.</summary>
    public static string? StuckFlags(IEnumerable<string> flags, IReadOnlyList<string> which)
    {
        ArgumentNullException.ThrowIfNull(flags);
        ArgumentNullException.ThrowIfNull(which);
        var set = flags.ToHashSet(StringComparer.Ordinal);
        return which.Where(set.Contains).ToList() is { Count: > 0 } stuck ? F(Messages.CephOsd_StuckFlags, ObjectList.Below(stuck)) : null;
    }

    /// <summary>
    ///     Tools that touch Ceph (action on an OSD, Configure Ceph, maintenance of a node that sets noout and restarts it, adding or removing
    ///     a node, which changes the hosts of the CRUSH map): only one at a time per datacenter, all categories combined.
    /// </summary>
    public static bool TouchesCeph(string tool) =>
        tool is ToolIds.CephOsd or ToolIds.CephSites or ToolIds.CephAlign or ToolIds.CephRestart or ToolIds.CephSetup or ToolIds.CephPoolCreate or ToolIds.CephFsCreate
            or ToolIds.CephPoolEdit or ToolIds.CephPoolDestroy or ToolIds.CephFsDestroy or ToolIds.CephCrushRuleCreate or ToolIds.CephCrushRuleEdit
            or ToolIds.CephCrushRuleDelete or ToolIds.CephCleanup or ToolIds.Maintenance or ToolIds.ClusterPower
            or ToolIds.NodeAdd or ToolIds.NodeRemove;

    /// <summary>Running job that touches Ceph on this datacenter (<see cref="TouchesCeph" />), otherwise null.</summary>
    public static JobDto? RunningCephJob(IEnumerable<JobDto> jobs, string datacenterId) =>
        jobs.FirstOrDefault(j => j.DatacenterId == datacenterId && !j.IsFinished && TouchesCeph(j.Tool));

    /// <summary>
    ///     Cluster busy for <paramref name="job" /> (rerun of a step, resume): another running job of the same datacenter that touches Ceph
    ///     when this one touches it too (<see cref="TouchesCeph" />), or another cluster operation when this one is one
    ///     (<see cref="ClusterNodeOpsRules.Conflicts" />). The same guard as at launch, never bypassed by "Resume" or "Rerun".
    /// </summary>
    public static JobDto? ClusterBusyFor(IEnumerable<JobDto> jobs, JobDto job)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(job);
        return jobs.FirstOrDefault(j => j.Id != job.Id && j.DatacenterId == job.DatacenterId && !j.IsFinished
                                        && ((TouchesCeph(job.Tool) && TouchesCeph(j.Tool)) || (ClusterNodeOpsRules.Conflicts(job.Tool) && ClusterNodeOpsRules.Conflicts(j.Tool))));
    }

    /// <summary>
    ///     Key of the base data kept for the Ceph page: the datacenter's last job that touches Ceph and its state, a re-read
    ///     as soon as such a job starts there or changes state; null (no cache) during a Ceph job, which the page follows. Other
    ///     jobs (migrations, backups…) no longer change the key, otherwise the page would re-read the base data on every opening.
    /// </summary>
    public static string? PlanCacheKey(IReadOnlyList<JobDto> recent, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(recent);
        if (RunningCephJob(recent, datacenterId) is not null)
            return null;
        var last = recent.FirstOrDefault(j => j.DatacenterId == datacenterId && TouchesCeph(j.Tool));
        return $"{datacenterId}|{last?.Id}|{last?.State}";
    }

    /// <summary>"Ready", or "Not ready:" followed by all the reasons.</summary>
    public static string Readiness(IReadOnlyList<string> reasons) =>
        reasons.Count == 0 ? Messages.CephOsd_Ready : F(Messages.CephOsd_NotReady, string.Join(Words.Semicolon, reasons));

    /// <summary>Name of an OSD ("osd.5"): the one to retype before recreating it.</summary>
    public static string OsdName(int id) => "osd." + id.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    ///     OSD back after a restart: "up", and "in" when it should be (an OSD left out by a failure is only expected to be
    ///     "up"). A successful srvrestart task does not prove it: the old process may still hold the disk.
    /// </summary>
    public static bool IsBack(CephOsdDto? osd, bool wantIn) => osd is { Up: true } && (!wantIn || osd.In);

    /// <summary>State of Ceph on an online node from GET /nodes/{node}/ceph/status: null (response read) = ready, otherwise the error message.</summary>
    public static CephNodeState StateOf(string? error) => error switch
    {
        null => CephNodeState.Ready,
        _ when error.Contains("binary not installed", StringComparison.OrdinalIgnoreCase) => CephNodeState.NotInstalled,
        _ when error.Contains("not initialized", StringComparison.OrdinalIgnoreCase) => CephNodeState.Installed,
        _ when error.Contains("not fully configured", StringComparison.OrdinalIgnoreCase) => CephNodeState.Initialized,
        _ => CephNodeState.Unknown
    };

    /// <summary>Ceph installed (packages present) on a node in this state.</summary>
    public static bool HasPackages(CephNodeState state) => state is CephNodeState.Installed or CephNodeState.Initialized or CephNodeState.Ready;

    /// <summary>Ceph cluster initialized (shared ceph.conf): at least one node says so.</summary>
    public static bool IsInitialized(IEnumerable<CephNodeState> states) => states.Any(s => s is CephNodeState.Initialized or CephNodeState.Ready);

    /// <summary>Disk free for an OSD: no usage known to Proxmox (LVM, ZFS, partitions, mount…) and no OSD.</summary>
    public static bool IsFreeDisk(string? used, int? osdId) => string.IsNullOrWhiteSpace(used) && osdId is null or < 0;

    /// <summary>OSDs carried by a disk (osdid-list, otherwise osdid), without the "-1" values.</summary>
    public static IReadOnlyList<int> OsdsOn(int? osdId, IReadOnlyList<int>? osdIds) =>
        (osdIds is { Count: > 0 } ? osdIds : osdId is { } id ? [id] : []).Where(i => i >= 0).Distinct().ToList();

    /// <summary>
    ///     Orphan OSD of a disk: marked osd.N although that OSD is not in the cluster (<paramref name="clusterOsds" />, empty for a
    ///     cluster not yet initialized; null if it is unreadable: nothing is said). Null: none.
    /// </summary>
    public static int? OrphanOsd(int? osdId, IReadOnlyList<int>? osdIds, IReadOnlySet<int>? clusterOsds) =>
        clusterOsds is null ? null : OsdsOn(osdId, osdIds).Where(i => !clusterOsds.Contains(i)).Select(i => (int?)i).FirstOrDefault();

    /// <summary>Identifiers of a disk (serial number, WWN), without empty or "unknown" values.</summary>
    public static IEnumerable<string> DiskIds(string? serial, string? wwn)
    {
        static bool Known(string? value) => !string.IsNullOrWhiteSpace(value) && !value.Trim().Equals("unknown", StringComparison.OrdinalIgnoreCase);
        if (Known(serial))
            yield return "serial:" + serial!.Trim();
        if (Known(wwn))
            yield return "wwn:" + wwn!.Trim();
    }

    /// <summary>Identifiers seen on several nodes (same shared LUN, multipath): these disks are never offered.</summary>
    public static IReadOnlySet<string> SharedDiskIds(IEnumerable<(string Node, string? Serial, string? Wwn)> disks) =>
        disks.SelectMany(d => DiskIds(d.Serial, d.Wwn).Select(id => (d.Node, Id: id)))
            .Distinct()
            .GroupBy(d => d.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Disk seen on several nodes (<see cref="SharedDiskIds" />).</summary>
    public static bool IsShared(string? serial, string? wwn, IReadOnlySet<string> shared) => DiskIds(serial, wwn).Any(shared.Contains);

    /// <summary>
    ///     Disk of an OSD: the one GET /nodes/{node}/disks/list ties to this OSD (osdid or osdid-list), otherwise the bluestore device
    ///     of the tree (blfsdev) if it designates a whole disk (never a /dev/dm-…). Null: not found, the OSD is not recreated automatically.
    /// </summary>
    public static string? OsdDisk(IEnumerable<(string DevPath, int? OsdId, IReadOnlyList<int>? OsdIds)> disks, int osdId, string? blfsdev) =>
        disks.FirstOrDefault(d => OsdsOn(d.OsdId, d.OsdIds).Contains(osdId) && !string.IsNullOrEmpty(d.DevPath)).DevPath
        ?? (blfsdev is not null && WholeDisk().IsMatch(blfsdev) ? blfsdev : null);

    /// <summary>
    ///     What makes Ceph "not healthy" for recreating <paramref name="osdId" />, all the reasons: Ceph unreadable, PGs not healthy, other OSDs
    ///     down. Only the target OSD down (typical case of an OSD to recreate): its degraded but active PGs are expected. Empty: healthy.
    /// </summary>
    public static IReadOnlyList<string> HealthIssues(CephOverviewDto overview, int osdId)
    {
        if (!overview.Available)
            return [Messages.CephOsd_Health_Unreadable];
        var osds = overview.Hosts.SelectMany(h => h.Osds).ToList();
        var others = osds.Where(o => o.Id != osdId && !(o.Up && o.In)).OrderBy(o => o.Id).Select(o => o.Name).ToList();
        var alone = others.Count == 0 && osds.FirstOrDefault(o => o.Id == osdId) is { } target && !(target.Up && target.In);
        var notSane = overview.Pgs.States.Where(s => !CephPgStates.IsClean(s.State) && !(alone && CephPgStates.IsActiveDegraded(s.State))).Sum(s => s.Count);
        var reasons = new List<string>();
        if (notSane > 0)
            reasons.Add(F(Messages.CephOsd_Health_Pgs, notSane));
        if (others.Count > 0)
            reasons.Add(F(Messages.CephOsd_Health_Osd, ObjectList.Block(others)));
        return reasons;
    }

    /// <summary>
    ///     Reasons to refuse "Restart": Ceph says the stop is not safe (cmd-safety action=stop) or does not answer, unless the target OSD is
    ///     itself down (restarting it is then the goal). Empty: possible.
    /// </summary>
    /// <param name="targetDown">The target OSD is down.</param>
    /// <param name="stopSafe">cmd-safety response: safe, not safe, or null if unreadable.</param>
    /// <param name="status">Ceph's explanation (in English).</param>
    public static IReadOnlyList<string> RestartReasons(bool targetDown, bool? stopSafe, string? status) =>
        targetDown || stopSafe == true ? []
        : stopSafe is null ? [Messages.CephOsd_StopSafetyUnreadable]
        : [F(Messages.CephOsd_StopUnsafe, string.IsNullOrWhiteSpace(status) ? "?" : status.Trim())];

    /// <summary>
    ///     Reasons to refuse "Stop": OSD already stopped, or Ceph says the stop is not safe (cmd-safety action=stop: PGs degraded or
    ///     unavailable) or does not answer. Empty: possible.
    /// </summary>
    /// <param name="targetDown">The target OSD is down.</param>
    /// <param name="stopSafe">cmd-safety response: safe, not safe, or null if unreadable.</param>
    /// <param name="status">Ceph's explanation (in English).</param>
    public static IReadOnlyList<string> StopReasons(bool targetDown, bool? stopSafe, string? status) =>
        targetDown ? [Messages.CephOsd_AlreadyStopped] : RestartReasons(false, stopSafe, status);

    /// <summary>
    ///     Reasons to refuse "Take out": OSD already out, a pool would keep fewer OSDs running and in the cluster than its minimum
    ///     (min_size), counted in its disk class if it has one, Health's copy rule (<see cref="CephHealthFixRules.OutShortfall" />),
    ///     or the other OSDs would exceed <paramref name="nearfull" /> once this one is out. Pools unreadable: refused (nothing is decided
    ///     without them). Empty: possible.
    /// </summary>
    public static IReadOnlyList<string> OutReasons(int osdId, IReadOnlyCollection<CephOsdDto> osds, IReadOnlyCollection<CephPoolDto> pools, bool poolsRead,
        double nearfull)
    {
        ArgumentNullException.ThrowIfNull(osds);
        ArgumentNullException.ThrowIfNull(pools);
        if (osds.FirstOrDefault(o => o.Id == osdId) is { In: false })
            return [Messages.CephOsd_AlreadyOut];
        if (!poolsRead)
            return [Messages.CephOsd_PoolsUnread];
        var reasons = new List<string>();
        foreach (var pool in pools.Where(p => p.MinSize > 0).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var left = osds.Count(o => o.Id != osdId && o.Up && o.In && (pool.DeviceClass is null || o.DeviceClass == pool.DeviceClass));
            if (left < pool.MinSize)
                reasons.Add(string.Format(CultureInfo.CurrentCulture, Messages.CephOsd_OutMinSize, pool.Name, left, pool.MinSize));
        }

        if (CephHealthFixRules.OutShortfall([.. pools], osds, osdId) is var (poor, lost))
            reasons.Add(F(Messages.CephOsd_OutCopies, poor.Name, poor.Size, poor.MinSize, lost));
        if (FillAfterOut(osds, osdId) is { } fill && fill > nearfull)
            reasons.Add(F(Messages.CephOsd_Nearfull, Percent(fill), Percent(nearfull)));
        return reasons;
    }

    /// <summary>Reasons to refuse "Put back in": OSD already in the cluster. Empty: possible.</summary>
    public static IReadOnlyList<string> InReasons(bool isIn) => isIn ? [Messages.CephOsd_AlreadyIn] : [];

    /// <summary>Reasons to refuse "Start": OSD already running. Empty: possible.</summary>
    /// <param name="targetDown">The target OSD is down.</param>
    public static IReadOnlyList<string> StartReasons(bool targetDown) => targetDown ? [] : [Messages.CephOsd_AlreadyRunning];

    /// <summary>
    ///     All the reasons to refuse "Recreate": Ceph not healthy, flags that suspend recovery, not enough room on the other
    ///     OSDs once this one is out (above the nearfull threshold), disk not found, disk carrying several OSDs, separate DB or WAL or
    ///     unreadable metadata (recreating it on the disk alone would change its layout). Empty: possible.
    /// </summary>
    /// <param name="osdId">Target OSD.</param>
    /// <param name="healthIssues">What makes Ceph not healthy (<see cref="HealthIssues" />).</param>
    /// <param name="device">Disk of the OSD, null if it is not found.</param>
    /// <param name="osdsOnDisk">OSDs carried by this disk.</param>
    /// <param name="separateDbWal">DB or WAL on another device; null: metadata unreadable.</param>
    /// <param name="flags">Flags set on the cluster.</param>
    /// <param name="fillAfter">Usage of the other OSDs once this one is out (<see cref="FillAfterOut" />), null: unknown.</param>
    /// <param name="nearfull">Ceph's nearfull threshold (fraction).</param>
    public static IReadOnlyList<string> RecreateReasons(int osdId, IReadOnlyList<string> healthIssues, string? device, IReadOnlyList<int> osdsOnDisk,
        bool? separateDbWal, IEnumerable<string> flags, double? fillAfter, double nearfull)
    {
        // Same refusals as for removal (health, flags, room), then those of the disk to recreate.
        var reasons = new List<string>(RemoveReasons(healthIssues, flags, fillAfter, nearfull));
        if (device is null)
            reasons.Add(F(Messages.CephOsd_NoDisk, OsdName(osdId)));
        else if (osdsOnDisk.Count > 1)
            reasons.Add(F(Messages.CephOsd_MultiOsdDisk, device));
        if (separateDbWal is null)
            reasons.Add(F(Messages.CephOsd_MetadataUnreadable, OsdName(osdId)));
        else if (separateDbWal.Value)
            reasons.Add(F(Messages.CephOsd_SeparateDb, OsdName(osdId)));
        return reasons;
    }

    /// <summary>
    ///     Usage of the other OSDs once <paramref name="osdId" /> is out: all the used space (including that of the target OSD; if unknown, the
    ///     average of the others) over the size of the other OSDs in service. Simple: the whole cluster, not CRUSH rule by rule. Null: sizes
    ///     unknown; no other OSD in service: infinity.
    /// </summary>
    public static double? FillAfterOut(IEnumerable<CephOsdDto> osds, int osdId)
    {
        var all = osds.ToList();
        var others = all.Where(o => o.Id != osdId && o is { Up: true, In: true, Total: > 0, Used: not null }).ToList();
        if (others.Count == 0)
            return all.Any(o => o.Total is > 0) ? double.PositiveInfinity : null;
        var otherUsed = others.Sum(o => (double)o.Used!.Value);
        var targetUsed = all.FirstOrDefault(o => o.Id == osdId)?.Used is { } used ? used : otherUsed / others.Count;
        return (otherUsed + targetUsed) / others.Sum(o => (double)o.Total!.Value);
    }

    /// <summary>
    ///     Size and minimum size of the pool created by "Configure Ceph": as many copies as hosts with OSDs (in place or ticked),
    ///     at most 3, at least 1; min_size 2, or 1 with a single host. Avoids a permanent HEALTH_WARN (copies impossible to place).
    /// </summary>
    public static (int Size, int MinSize) PoolSize(CephSetupRequest request, CephSetupPlanDto plan)
    {
        var hosts = plan.Nodes.Where(n => n.Osds > 0).Select(n => n.Name).Concat(request.Disks.Select(d => d.Node)).Distinct(StringComparer.Ordinal).Count();
        var size = Math.Clamp(hosts, 1, 3);
        return (size, size == 1 ? 1 : 2);
    }

    private static string Percent(double fraction) =>
        double.IsInfinity(fraction) ? "∞" : (fraction * 100).ToString("0", CultureInfo.CurrentCulture) + DisplayFormat.PercentSign;

    /// <summary>
    ///     Plan completed with the boxes ticked by default: install where Ceph is missing, monitors and managers up to <paramref name="wanted" />.
    /// </summary>
    public static CephSetupPlanDto WithProposals(CephSetupPlanDto plan, int wanted)
    {
        var monitors = Proposed(plan.Nodes, n => n.Monitor, wanted);
        var managers = Proposed(plan.Nodes, n => n.Manager, wanted);
        return plan with
        {
            Nodes = plan.Nodes.Select(n => n with
            {
                ProposeInstall = n.State == CephNodeState.NotInstalled,
                ProposeMonitor = monitors.Contains(n.Name),
                ProposeManager = managers.Contains(n.Name)
            }).ToList()
        };
    }

    /// <summary>
    ///     Nodes offered for a role: those that do not have it yet, usable, by name, until there are <paramref name="wanted" /> in
    ///     total (those in place count).
    /// </summary>
    public static IReadOnlySet<string> Proposed(IReadOnlyList<CephSetupNodeDto> nodes, Func<CephSetupNodeDto, bool> has, int wanted) =>
        nodes.Where(n => Usable(n.State) && !has(n))
            .OrderBy(n => n.Name, StringComparer.Ordinal)
            .Take(Math.Max(0, wanted - nodes.Count(has)))
            .Select(n => n.Name)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Pool requested and useful: the cluster has no data pool yet.</summary>
    public static bool WantsPool(CephSetupRequest request, CephSetupPlanDto plan) => request.CreatePool && !plan.HasDataPool;

    /// <summary>Pool name accepted by Ceph and Proxmox (letters, digits, dot, hyphen, underscore).</summary>
    public static bool IsPoolName(string? name) => name is not null && PoolNameRegex().IsMatch(name);

    /// <summary>Disks ticked, therefore wiped.</summary>
    public static int ErasedDisks(CephSetupRequest request) => request.Disks.DistinctBy(d => (d.Node, d.DevPath)).Count();

    /// <summary>Reason for refusing the request against the re-read plan, null if it is valid.</summary>
    public static string? Validate(CephSetupRequest request, CephSetupPlanDto plan)
    {
        var pool = WantsPool(request, plan);
        if (request.Install.Count + request.Monitors.Count + request.Managers.Count + request.Disks.Count == 0 && !pool)
            return Messages.CephSetup_Nothing;
        if (!plan.Initialized && !string.IsNullOrWhiteSpace(request.Network) && !CloudInitRules.IsCidr(request.Network))
            return Messages.CephSetup_Network;

        var nodes = plan.Nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);
        var installing = request.Install.ToHashSet(StringComparer.Ordinal);
        foreach (var name in request.Install.Concat(request.Monitors).Concat(request.Managers).Concat(request.Disks.Select(d => d.Node)))
        {
            if (!nodes.TryGetValue(name, out var node) || !Usable(node.State))
                return F(Messages.CephSetup_Node, name);
        }

        foreach (var name in request.Monitors.Concat(request.Managers).Concat(request.Disks.Select(d => d.Node)))
        {
            if (!HasPackages(nodes[name].State) && !installing.Contains(name))
                return F(Messages.CephSetup_NotInstalled, name);
        }

        foreach (var disk in request.Disks)
        {
            if (nodes[disk.Node].FreeDisks.All(d => d.DevPath != disk.DevPath) && !IsWipeable(nodes[disk.Node], disk.DevPath))
                return F(Messages.CephSetup_DiskNotFree, disk.DevPath, disk.Node);
            if (CephOsdBatchRules.IsAnother(disk, nodes[disk.Node]))
                return F(Messages.CephOsd_DiskChanged, NodePlanRules.ShortDevice(disk.DevPath), disk.Node);
        }

        // Manager, OSD and pool require a monitor, in place or ticked.
        var monitor = plan.Nodes.Any(n => n.Monitor) || request.Monitors.Count > 0;
        if (request.Managers.Count > 0 && !monitor)
            return Messages.CephSetup_ManagerNoMonitor;
        if (request.Disks.Count > 0 && !monitor)
            return Messages.CephSetup_NoMonitor;
        if (pool && !monitor)
            return Messages.CephSetup_PoolNoMonitor;
        return pool && !IsPoolName(plan.PoolName) ? F(Messages.CephSetup_PoolName, plan.PoolName) : null;
    }

    /// <summary>
    ///     Operations of a valid request, in order: installs, initialization (cluster not yet initialized, on the first monitor
    ///     chosen), monitors, managers, OSDs node by node, then the pool (on a monitor). What is already in place is not redone.
    /// </summary>
    public static IReadOnlyList<CephSetupAction> Actions(CephSetupRequest request, CephSetupPlanDto plan)
    {
        var order = plan.Nodes.Select(n => n.Name).ToList();
        var byName = plan.Nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);
        IEnumerable<string> InOrder(IEnumerable<string> names)
        {
            var wanted = names.ToHashSet(StringComparer.Ordinal);
            return order.Where(wanted.Contains);
        }

        var actions = new List<CephSetupAction>();
        actions.AddRange(InOrder(request.Install).Where(n => byName[n].State == CephNodeState.NotInstalled)
            .Select(n => new CephSetupAction(CephSetupActionKind.Install, n)));
        var monitors = InOrder(request.Monitors).Where(n => !byName[n].Monitor).ToList();
        if (!plan.Initialized && monitors.Count > 0)
            actions.Add(new CephSetupAction(CephSetupActionKind.Init, monitors[0]));
        actions.AddRange(monitors.Select(n => new CephSetupAction(CephSetupActionKind.Monitor, n)));
        actions.AddRange(InOrder(request.Managers).Where(n => !byName[n].Manager).Select(n => new CephSetupAction(CephSetupActionKind.Manager, n)));
        actions.AddRange(request.Disks.DistinctBy(d => (d.Node, d.DevPath))
            .OrderBy(d => order.IndexOf(d.Node)).ThenBy(d => d.DevPath, StringComparer.Ordinal)
            .Select(d => new CephSetupAction(CephSetupActionKind.Osd, d.Node, d.DevPath,
                byName.TryGetValue(d.Node, out var node) && node.FreeDisks.All(f => f.DevPath != d.DevPath) && IsWipeable(node, d.DevPath))));
        if (WantsPool(request, plan) && (order.FirstOrDefault(n => byName[n].Monitor) ?? monitors.FirstOrDefault()) is { } poolNode)
            actions.Add(new CephSetupAction(CephSetupActionKind.Pool, poolNode, plan.PoolName));
        return actions;
    }

    /// <summary>Disk of an orphan OSD that the API can wipe before creating an OSD on it (no reason to refuse).</summary>
    public static bool IsWipeable(CephSetupNodeDto node, string devPath) =>
        node.OrphanDisks.Any(o => o.DevPath == devPath && o.VolumeGroup is not null && o.Reasons.Count == 0);

    /// <summary>
    ///     Create or delete an OSD through the maintenance SSH key (the Proxmox API reserves it for root@pam, a token gets 403): key created,
    ///     node reached (fingerprint remembered: never a first contact here) and a script able to update itself; otherwise, a manual step.
    /// </summary>
    public static bool OsdBySsh(bool hasKey, bool joined, int? scriptVersion) =>
        hasKey && joined && NodeSshRules.ScriptState(scriptVersion) != NodeSshScriptState.Reinstall;

    /// <summary>
    ///     Sentence of "Configure Ceph" on OSD creation, shown before launch: through the SSH key, or by hand on nodes without a key
    ///     (command to copy). Null: no OSD requested.
    /// </summary>
    public static string? OsdWayNote(IReadOnlyList<CephSetupAction> actions, CephSetupPlanDto plan)
    {
        var nodes = actions.Where(a => a.Kind == CephSetupActionKind.Osd).Select(a => a.Node).Distinct(StringComparer.Ordinal).ToList();
        if (nodes.Count == 0)
            return null;
        var manual = nodes.Where(n => plan.Nodes.FirstOrDefault(p => p.Name == n) is not { OsdBySsh: true }).ToList();
        return manual.Count == 0 ? Messages.CephOsd_Way_Ssh : F(Messages.CephOsd_Way_Manual, ObjectList.Block(manual));
    }

    /// <summary>Sentence of "Recreate" on the deletion and creation of the OSD: through the SSH key, or by hand on the node.</summary>
    public static string OsdWayText(bool bySsh, string node) => bySsh ? Messages.CephOsd_Way_RecreateSsh : F(Messages.CephOsd_Way_RecreateManual, node);

    /// <summary>Node on which the wizard can act: online and readable.</summary>
    private static bool Usable(CephNodeState state) => state is not (CephNodeState.Offline or CephNodeState.Unknown);

    /// <summary>Whole disk (sdb, nvme1n1, vdc…), not a partition nor a device-mapper volume.</summary>
    [GeneratedRegex(@"^/dev/(sd[a-z]+|vd[a-z]+|xvd[a-z]+|hd[a-z]+|nvme\d+n\d+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex WholeDisk();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PoolNameRegex();
}
