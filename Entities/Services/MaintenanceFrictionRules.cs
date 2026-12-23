using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Maintenance stops (each stop is limited from the analysis, plan-like, then settled along the way by
///     merely informing the human): pure rules of the plan-time checks and of what wilco settles by itself along the way.
/// </summary>
public static class MaintenanceFrictionRules
{
    /// <summary>Checks whose refusal lifts by itself (backup finishing, another maintenance ending): the wizard rereads.</summary>
    private static readonly HashSet<string> _TransientCodes = new(StringComparer.Ordinal) { BackupsCheckCode, "concurrency" };

    /// <summary>
    ///     Temporary refusal: the cluster operation occupying the datacenter, or the blocking check giving the refusal is temporary.
    ///     Reread delay of the wizard, null when the refusal will not lift by itself (node offline, RAM, nothing to do…).
    /// </summary>
    public static int? RecheckSeconds(string? blocked, IReadOnlyList<MaintenanceCheckDto> checks, bool clusterBusy, int seconds)
    {
        ArgumentNullException.ThrowIfNull(checks);
        if (blocked is null)
            return null;
        if (clusterBusy)
            return seconds;
        var check = checks.FirstOrDefault(c => c.Status == MaintenanceCheckStatus.Blocking && c.Message == blocked);
        return check is not null && _TransientCodes.Contains(check.Code) ? seconds : null;
    }

    /// <summary>
    ///     Evacuate: running VMs that will stay on the node, named in the plan: left by choice, or without room when nothing cuts
    ///     the node (otherwise the maintenance is refused while nothing is chosen); neither those shut down, moved anyway or already taken by HA,
    ///     nor those that fit somewhere without the reserve: the pass tries them then asks the question (<see cref="MaintenanceStuckRules.Tried" />).
    /// </summary>
    public static IReadOnlyList<string> Staying(IReadOnlyList<MaintenanceGuestDto>? guests, MaintenanceOperations effective, bool shutdownAll) =>
        guests is null || !effective.HasFlag(MaintenanceOperations.Evacuate)
            ? []
            : [.. guests.Where(g => g is { Status: "running", HaMoved: false, EjectCd: false, MoveAnyway: false, ShutdownChosen: false } && g.Blocker != MaintenanceBlocker.None
                                    && (g.StayChosen || (!MaintenanceStuckRules.Tried(true, g.Blocker, g.ForceTarget) && !shutdownAll && (effective & (MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) == 0)))
                .Select(g => $"{g.Name} ({g.VmId})")];

    /// <summary>
    ///     "Run when clear": offered only when the only refusal is temporary (reread automatically) and no maintenance is already
    ///     in progress on the node; the person clicks and arms, the request is scheduled and launched by the scheduler as soon as the refusal lifts.
    /// </summary>
    public static bool LaunchWhenClear(string? blocked, int? recheckSeconds, string? activeJobId) =>
        blocked is not null && recheckSeconds is not null && activeJobId is null;

    /// <summary>
    ///     Return refused by the reserve in the plan, reread once the other returns are finished (the "free" read during parallel
    ///     returns would be wrong): no longer expected (came back, deleted), to bring back without a question (there is now enough room), or the question.
    /// </summary>
    public static ReturnReRead AfterReRead(ToolItemDto? fresh) =>
        fresh is null ? ReturnReRead.Gone : fresh.Applicable ? ReturnReRead.Move : ReturnReRead.Ask;

    /// <summary>
    ///     Return refused by the reserve alone ("pve-demo3 at 84%", actually 74% afterwards): the node carried the VM before the
    ///     maintenance; if it now carries less than that earlier load, VM included, it comes back without a question. The VM counts for the RAM
    ///     it uses (rule "VM RAM = used RAM": its whole RAM, 2 GB against 0.45 GB freed, would never pass),
    ///     its whole RAM only if the used RAM is not read.
    /// </summary>
    public static bool ReturnsAsBefore(long usedBefore, long usedNow, long vmUsed, long vmTotal) =>
        (vmUsed > 0 ? vmUsed : vmTotal) is > 0 and var vmMemory && usedBefore > 0 && usedNow > 0 && usedNow + vmMemory <= usedBefore;

    /// <summary>
    ///     VM brought back "as before" (reserve ignored) that the migration still refuses (refusal in 0 s, no question):
    ///     retried while the bound runs, then the question if it fits on the node or if only the reserve refuses it, otherwise left and reported.
    /// </summary>
    public static ReturnReRead AsBeforeRefused(ToolItemDto? fresh, TimeSpan waited, TimeSpan limit) =>
        fresh is null ? ReturnReRead.Gone
        : fresh.Applicable || fresh.ForceTarget is not null ? waited >= limit ? ReturnReRead.Ask : ReturnReRead.Move
        : waited >= limit ? ReturnReRead.GiveUp : ReturnReRead.Wait;

    /// <summary>
    ///     Loop of <see cref="AsBeforeRefused" />: a try, then a reread at each pause since <paramref name="since" /> while the bound runs
    ///     (never a silent failure). Move: came back; Gone: came back in the meantime; Ask: the question; GiveUp: left, to be reported.
    /// </summary>
    public static async Task<(ReturnReRead Verdict, ToolItemDto Item)> RetryAsBeforeAsync(ToolItemDto item, Func<ToolItemDto, Task<bool>> tryMove,
        Func<Task<ToolItemDto?>> reRead, Func<Task> onWait, TimeProvider time, DateTimeOffset since, TimeSpan limit, TimeSpan pause, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tryMove);
        ArgumentNullException.ThrowIfNull(reRead);
        ArgumentNullException.ThrowIfNull(onWait);
        ArgumentNullException.ThrowIfNull(time);
        var (current, verdict, told) = (item, ReturnReRead.Move, false);
        while (true)
        {
            if (verdict == ReturnReRead.Move && await tryMove(current))
                return (ReturnReRead.Move, current);
            if (time.GetUtcNow() - since < limit)
            {
                if (!told)
                {
                    told = true;
                    await onWait();
                }

                await Task.Delay(pause, time, ct);
            }

            var fresh = await reRead();
            verdict = AsBeforeRefused(fresh, time.GetUtcNow() - since, limit);
            if (verdict is ReturnReRead.Gone or ReturnReRead.Ask or ReturnReRead.GiveUp)
                return (verdict, fresh ?? current);
            current = fresh!;
        }
    }

    /// <summary>
    ///     VM that could not come back (physical RAM of the node not yet free), reread: came back, to bring back, refused by the
    ///     reserve alone (the question), or still waiting while the bound runs, then left where it is.
    /// </summary>
    public static ReturnReRead StuckReturn(ToolItemDto? fresh, TimeSpan waited, TimeSpan limit) =>
        fresh is null ? ReturnReRead.Gone
        : fresh.Applicable ? ReturnReRead.Move
        : fresh.ForceTarget is not null ? ReturnReRead.Ask
        : waited >= limit ? ReturnReRead.GiveUp
        : ReturnReRead.Wait;

    /// <summary>
    ///     "Node already empty" on a node that is not, nothing to update: the real reason first, "not empty", instead
    ///     of only "nothing to update… Restart: always". Null: the "nothing to do" reason stays as is.
    /// </summary>
    public static string? NotEmptyFirst(string node, MaintenanceOperations requested, bool inPlace, int running, string? nothingToUpdate) =>
        nothingToUpdate is not null && !inPlace && running > 0 && MaintenancePlanner.NeedsEmptyNode(requested) && !requested.HasFlag(MaintenanceOperations.Evacuate)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NotEmptyNothingToUpdate, node, running)
            : nothingToUpdate;

    /// <summary>
    ///     Expected VMs seen running on the node at the final check of the return: their "does not answer" warning, set at
    ///     the expiry of the post-migration wait, is lifted.
    /// </summary>
    public static IReadOnlyList<GuestSummary> Responding(IEnumerable<GuestSummary> guests, string node, IReadOnlyCollection<int> expected)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(expected);
        return [.. guests.Where(g => g.Node == node && g.IsRunning && expected.Contains(g.VmId))];
    }

    /// <summary>Lock set by a backup (vzdump): it lifts by itself at the end of the backup.</summary>
    public const string BackupLockName = "backup";

    /// <summary>
    ///     VM to migrate locked by a backup: wait for it to end in place (same target, no try to another node), at
    ///     most <paramref name="limit" />, then try anyway. Without a backup lock: migrate right away.
    /// </summary>
    public static BackupLockStep BackupLock(string? lockName, TimeSpan waited, TimeSpan limit) =>
        !string.Equals(lockName, BackupLockName, StringComparison.Ordinal) ? BackupLockStep.Migrate
        : waited >= limit ? BackupLockStep.GiveUp
        : BackupLockStep.Wait;

    /// <summary>Code of the node's "Running backups" check.</summary>
    public const string BackupsCheckCode = "backups";

    /// <summary>
    ///     Start check of the job blocked only by a backup running on the node: "Backup
    ///     running", or VMs that cannot migrate all locked by it. Its end is awaited (at most "attente-sauvegarde"), without a question;
    ///     a lock left without a running backup, or another reason, keeps the question or the refusal.
    /// </summary>
    /// <param name="check">Check.</param>
    /// <param name="runningBackups">Backups (vzdump) running on the node.</param>
    /// <param name="stuckLocks">Locks of the VMs that would not leave ("VMs that cannot migrate" check).</param>
    public static bool WaitsForBackup(MaintenanceCheckDto check, int runningBackups, IReadOnlyCollection<string?> stuckLocks)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(stuckLocks);
        return check.Status == MaintenanceCheckStatus.Blocking && runningBackups > 0
               && (check.Code == BackupsCheckCode
                   || check.Code == MaintenancePlanner.NonMigratableCode && stuckLocks.Count > 0
                   && stuckLocks.All(l => string.Equals(l, BackupLockName, StringComparison.Ordinal)));
    }

    /// <summary>
    ///     Scheduled maintenance refused at the set time: a temporary refusal is retried while the window runs from
    ///     the planned time; a lasting refusal, or the window elapsed, is a refusal.
    /// </summary>
    public static bool RetrySchedule(bool transient, DateTimeOffset runAt, DateTimeOffset now, TimeSpan window) =>
        transient && window > TimeSpan.Zero && now - runAt < window;

    /// <summary>apt messages for an unreachable repository (mirror, DNS, network): nothing is installed yet when they appear.</summary>
    private static readonly string[] _Unreachable =
        ["Temporary failure resolving", "Could not resolve", "Failed to fetch", "Could not connect", "Connection timed out", "Unable to connect", "Network is unreachable", "No route to host"];

    /// <summary>
    ///     Failed update: repositories unreachable, without "Setting up" or "Unpacking" (nothing installed): can be rerun, and
    ///     "Skip" without risk; any other failure (broken package, dpkg) remains a manual action without "Skip".
    /// </summary>
    public static bool UpgradeUnreachable(string? output)
    {
        var text = output ?? "";
        return _Unreachable.Any(u => text.Contains(u, StringComparison.OrdinalIgnoreCase))
               && !text.Contains("Unpacking ", StringComparison.Ordinal) && !text.Contains("Setting up ", StringComparison.Ordinal);
    }

    /// <summary>Wait before try <paramref name="next" /> (2, 3…): the base, doubled on each following try.</summary>
    public static TimeSpan UpgradeBackoff(int next, TimeSpan first) => first * Math.Pow(2, Math.Max(0, next - 2));

    /// <summary>
    ///     Update passed over after unreachable repositories: nothing was installed, the restart brings nothing; it is only done
    ///     if the node was already waiting for one (kernel installed earlier). Update done: the usual decision.
    /// </summary>
    public static bool RebootAfterSkippedUpgrade(bool nothingInstalled, bool? rebootRequired) => !nothingInstalled || rebootRequired == true;

    /// <summary>
    ///     Try <paramref name="attempt" /> of <paramref name="attempts" /> failed (noout at removal): wait before the next one,
    ///     the base doubled on each try; null after the last (the human).
    /// </summary>
    public static TimeSpan? RetryGap(int attempt, int attempts, TimeSpan first) =>
        attempt >= attempts ? null : UpgradeBackoff(attempt + 1, first);

    /// <summary>Ceph alert of a monitor with a skewed clock: lifts by itself once chrony is resynced.</summary>
    public const string ClockSkewCode = "MON_CLOCK_SKEW";

    /// <summary>
    ///     Only new alert at return: MON_CLOCK_SKEW right after a restart by this job; the clock settles in 1 to 2 min,
    ///     wait without a question while the bound runs. Any other alert, or without a restart: the question right away.
    /// </summary>
    public static bool WaitClockSkew(IReadOnlyCollection<string> freshCodes, bool rebooted, TimeSpan waited, TimeSpan limit) =>
        rebooted && freshCodes.Count > 0 && freshCodes.All(c => c == ClockSkewCode) && waited < limit;

    /// <summary>
    ///     Before the forced stop: a Windows VM (ostype win*) that does not shut down is often installing updates; forcing it
    ///     risks breaking them. Wait for it to shut down by itself, at most the configured delay (0: no wait).
    /// </summary>
    public static bool WaitBeforeForcing(string? osType, TimeSpan limit) =>
        limit > TimeSpan.Zero && osType is not null && osType.StartsWith("win", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Restarting or shutting down a node without a hardware console entered on its page: if it does not come back, nothing to see it or
    ///     power it back on remotely; said in the plan, without refusing.
    /// </summary>
    public static bool ConsoleMissing(MaintenanceOperations operations, bool consoleSet) =>
        !consoleSet && (operations & (MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) != 0;

    /// <summary>
    ///     Running Windows VMs of the node that an update launched by wilco is busy with: a running "Windows update" job whose
    ///     origin is the VM page; named in the plan ("vm-windows (120)").
    /// </summary>
    public static IReadOnlyList<string> WindowsUpdating(IEnumerable<GuestSummary> onNode, IReadOnlyCollection<string?> runningOrigins, string datacenterId)
    {
        ArgumentNullException.ThrowIfNull(onNode);
        ArgumentNullException.ThrowIfNull(runningOrigins);
        return
        [
            .. onNode.Where(g => g.IsRunning && WaitBeforeForcing(g.OsType, TimeSpan.MaxValue) && runningOrigins.Contains(AppLinks.Guest(datacenterId, g.VmId)))
                .Select(g => $"{g.Name} ({g.VmId})")
        ];
    }

    /// <summary>Paths whose token permissions are read in the plan.</summary>
    public static IReadOnlyList<string> RightsPaths(string node) => ["/nodes/" + node, "/"];

    /// <summary>
    ///     Permissions required by the planned steps: Sys.PowerMgmt on the node to restart or shut it down,
    ///     Sys.Modify on "/" to set and remove noout (Ceph, "Prepare"). Without them, the step would stop at a manual action, node already emptied.
    /// </summary>
    public static IReadOnlyList<(string Privilege, string Path, string Why)> RequiredRights(string node, MaintenanceOperations operations, bool ceph)
    {
        var rights = new List<(string, string, string)>();
        if ((operations & (MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) != 0)
            rights.Add(("Sys.PowerMgmt", "/nodes/" + node, Messages.Maintenance_Right_Power));
        if (ceph && operations.HasFlag(MaintenanceOperations.Prepare))
            rights.Add(("Sys.Modify", "/", Messages.Maintenance_Right_Noout));
        return rights;
    }

    /// <summary>Required permissions the token does not have, each one stated ("Sys.PowerMgmt on /nodes/pve-demo2 (restart…)"), joined; null: nothing is missing.</summary>
    public static string? MissingRights(IReadOnlyList<(string Privilege, string Path, string Why)> required, IReadOnlyDictionary<string, IReadOnlySet<string>> held)
    {
        ArgumentNullException.ThrowIfNull(required);
        ArgumentNullException.ThrowIfNull(held);
        var missing = required.Where(r => !(held.TryGetValue(r.Path, out var set) && set.Contains(r.Privilege)))
            .Select(r => string.Format(CultureInfo.CurrentCulture, r.Why, r.Privilege, r.Path)).ToList();
        return missing.Count == 0 ? null : string.Join(", ", missing);
    }
}

/// <summary>Migration of a VM possibly locked by a backup.</summary>
public enum BackupLockStep
{
    Migrate,
    Wait,
    GiveUp
}

/// <summary>Outcome of the reread of a return refused in the plan.</summary>
public enum ReturnReRead
{
    Gone,
    Move,
    Ask,
    Wait,
    GiveUp
}
