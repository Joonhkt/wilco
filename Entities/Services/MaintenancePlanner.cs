using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>Current facts about the node, useful to describe what the maintenance will do.</summary>
/// <param name="CephPresent">Ceph is installed on the cluster.</param>
/// <param name="CephNooutAlready">noout is already set (it will remain so at the end, unless an unfinished maintenance left it).</param>
/// <param name="HaManaged">VMs of the node are managed by HA.</param>
/// <param name="Migratable">VMs / CTs that will leave.</param>
/// <param name="ToShutdown">Running VMs that cannot migrate, shut down during the maintenance.</param>
/// <param name="PendingReturn">VMs evacuated earlier that are waiting to return.</param>
/// <param name="UpdateMode">Retained update mode.</param>
/// <param name="Reboot">Restart requested.</param>
/// <param name="RebootRequired">A kernel newer than the running one is installed.</param>
/// <param name="KernelUpdatePending">A new kernel is among the pending packages.</param>
/// <param name="Parallelism">Migrations run at the same time.</param>
/// <param name="HaMaintenanceAlready">The node is already in HA maintenance (it is left in place at the end).</param>
/// <param name="SshReady">The application's SSH key exists: HA maintenance goes through it.</param>
/// <param name="HaMoved">VMs under HA that the plan leaves but that HA maintenance will move (excluded hosts included).</param>
/// <param name="NooutSetByUnfinishedMaintenance">noout was set by an unfinished maintenance of this node (and never removed): only that noout is removed.</param>
/// <param name="UpdateInPlace">"Update only": packages in place, the VMs stay (neither migration nor node shutdown).</param>
/// <param name="EjectCd">VMs whose local CD is removed before their migration ("Remove the CD then migrate").</param>
/// <param name="HostBackup">Verdict of "Back up the host" (copy made or not needed, and why); null: not read.</param>
/// <param name="ShutDownNoted">VMs left off by an interrupted maintenance of this node, still stopped: "Bring back" powers them back on.</param>
/// <param name="AskCeiling">RAM (%) beyond which we ask for a VM that the plan does not place ("maintenance.ram.plafond-question").</param>
/// <param name="Retried">Non-HA VMs without room in the plan, "shut them down": tried when the time comes, shut down only if there is no room.</param>
/// <param name="NoKvm">KVM unavailable on the node: "Bring back" brings nothing back, the VMs stay where they are.</param>
/// <param name="Restarted">Running containers that will leave: Proxmox restarts them on the other node.</param>
/// <param name="Packages">"Update only" of these packages alone; null or empty: all of them.</param>
public sealed record MaintenanceFacts(
    bool CephPresent,
    bool CephNooutAlready,
    bool HaManaged,
    int Migratable,
    int ToShutdown,
    int PendingReturn,
    MaintenanceUpdateMode UpdateMode,
    MaintenanceRebootMode Reboot,
    bool RebootRequired,
    bool KernelUpdatePending,
    int Parallelism,
    bool HaMaintenanceAlready = false,
    bool SshReady = false,
    int HaMoved = 0,
    bool NooutSetByUnfinishedMaintenance = false,
    bool UpdateInPlace = false,
    IReadOnlyList<string>? EjectCd = null,
    MaintenanceHostBackupDto? HostBackup = null,
    int ShutDownNoted = 0,
    int AskCeiling = 95,
    int Retried = 0,
    bool NoKvm = false,
    IReadOnlyList<string>? Restarted = null,
    IReadOnlyList<string>? Packages = null);

/// <summary>
///     Rules of the "Node maintenance" wizard (pure core, tested): retained operations and imposed dependencies, presets,
///     title, order and description of the subtasks, choice of the update mode, load fitting on the other nodes, Ceph health
///     before and after.
/// </summary>
public static partial class MaintenancePlanner
{
    /// <summary>VMs that the evacuation moves according to the launch preview: those that have a target node.</summary>
    public static int ExpectedEvacuations(MaintenancePreviewDto preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return preview.Guests.Count(g => g.Target is not null);
    }

    /// <summary>
    ///     VMs that "Bring back" brings back according to the launch preview (weight of the return in the bar): those evacuated earlier and noted
    ///     (same source as the return), excluding "left where they are", plus those the maintenance evacuates itself.
    /// </summary>
    public static int ExpectedReturns(MaintenancePreviewDto preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        return preview.PendingReturn.Count(r => !r.Stays) + (preview.Operations.HasFlag(MaintenanceOperations.Evacuate) ? ExpectedEvacuations(preview) : 0);
    }

    /// <summary>
    ///     Operations in the order they follow one another (after the checks, always first). HA maintenance follows the evacuation
    ///     ("Evacuate, then HA"): wilco empties the node according to the plan, then HA has nothing left to move.
    /// </summary>
    public static IReadOnlyList<MaintenanceOperations> Order { get; } =
    [
        MaintenanceOperations.Prepare, MaintenanceOperations.Evacuate, MaintenanceOperations.HaMaintenance, MaintenanceOperations.BackupHost,
        MaintenanceOperations.Update, MaintenanceOperations.Reboot, MaintenanceOperations.Shutdown, MaintenanceOperations.Control, MaintenanceOperations.HaExit, MaintenanceOperations.Return
    ];

    /// <summary>
    ///     Timeline columns of the wizard, after "Check": one per operation, except Reboot and Stop which share theirs (one
    ///     or the other, or neither).
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<MaintenanceOperations>> Columns { get; } = Order
        .Where(o => o != MaintenanceOperations.Shutdown)
        .Select(o => o == MaintenanceOperations.Reboot
            ? (IReadOnlyList<MaintenanceOperations>)[MaintenanceOperations.Reboot, MaintenanceOperations.Shutdown]
            : [o])
        .ToList();

    /// <summary>Timeline positions: "Check", then one per column.</summary>
    public static int ColumnCount => Columns.Count + 1;

    /// <summary>At most this many circles per timeline row; beyond, it wraps to the next line.</summary>
    public const int FriseMaxPerRow = 10;

    /// <summary>
    ///     Blocking subtask (a failed step suspends the rest until a decision): all of them, except "Bring back" (a VM that does not come
    ///     back does not prevent the others) and "Evacuate" when neither update nor restart follow ("Evacuate only" ends like
    ///     the evacuation tool, with partial failures).
    /// </summary>
    public static bool Blocking(MaintenanceOperations operation, MaintenanceOperations operations) => operation switch
    {
        MaintenanceOperations.Return => false,
        MaintenanceOperations.Evacuate => NeedsEmptyNode(operations),
        _ => true
    };

    /// <summary>
    ///     A VM may have to be shut down on an answer given during these actions while "Bring back" is not among them: the job then keeps a last
    ///     subtask to start it again. Not when the node is shut down: its VMs wait for its power-on.
    /// </summary>
    public static bool MayShutGuestsDown(MaintenanceOperations operations) =>
        !operations.HasFlag(MaintenanceOperations.Return) && !operations.HasFlag(MaintenanceOperations.Shutdown)
        && (operations.HasFlag(MaintenanceOperations.Evacuate) || NeedsEmptyNode(operations));

    /// <summary>
    ///     "By hand" steps sent: those marked among the displayed operations, ticked or imposed by the preview ("Evacuate" added
    ///     by an update, "Check" by "Prepare"); an unticked, non-imposed operation does not keep its mark.
    /// </summary>
    /// <param name="manual">Operations marked "by hand" in the wizard.</param>
    /// <param name="requested">Ticked operations.</param>
    /// <param name="effective">Operations retained by the last preview (dependencies included).</param>
    public static MaintenanceOperations ManualSent(MaintenanceOperations manual, MaintenanceOperations requested, MaintenanceOperations effective) =>
        manual & (requested | effective);

    /// <summary>The node must be empty (no running VM) for these operations: it goes down (update, restart, shutdown).</summary>
    public static bool NeedsEmptyNode(MaintenanceOperations operations) =>
        (operations & (MaintenanceOperations.Update | MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown)) != 0;

    /// <summary>
    ///     The node goes down during the maintenance: like <see cref="NeedsEmptyNode" />, except the "in place" update ("Update
    ///     only": the VMs stay, nothing migrates); a restart or a shutdown always takes it down.
    /// </summary>
    /// <param name="operations">Retained operations.</param>
    /// <param name="updateInPlace">Packages updated in place (never for firmware).</param>
    public static bool NodeGoesDown(MaintenanceOperations operations, bool updateInPlace) =>
        NeedsEmptyNode(updateInPlace ? operations & ~MaintenanceOperations.Update : operations);

    /// <summary>
    ///     Retained operations, dependencies imposed and explained: Reboot and Stop are mutually exclusive (Stop kept; the API refuses both
    ///     upstream); no update, restart or shutdown of a node carrying running VMs without evacuating them first; noout
    ///     set by "Prepare" is removed by "Check"; the HA maintenance of "Put in maintenance" is lifted by "Exit
    ///     maintenance"; "Bring back" only makes sense if VMs are waiting to return (or leave during this maintenance), and it is
    ///     imposed when the evacuation shuts down VMs: only it powers them back on. After a shutdown, "Check" is imposed: it starts by
    ///     waiting for the node to be powered back on (confirmed by itself at its return), in the same job.
    /// </summary>
    /// <param name="requested">Ticked operations.</param>
    /// <param name="nodeEmpty">No running VM on the node.</param>
    /// <param name="pendingReturn">VMs evacuated earlier that are waiting to return.</param>
    /// <param name="shutDownByEvacuation">Running VMs that the evacuation will shut down (chosen, or unable to migrate and to be shut down).</param>
    /// <param name="shutDownNoted">VMs left off by an interrupted maintenance of this node, still stopped: "Bring back" powers them back on.</param>
    public static (MaintenanceOperations Operations, IReadOnlyList<string> Adjustments) Normalize(MaintenanceOperations requested, bool nodeEmpty,
        int pendingReturn, int shutDownByEvacuation = 0, int shutDownNoted = 0)
    {
        var operations = requested & MaintenanceOperations.Known;
        var adjustments = new List<string>();
        if (operations.HasFlag(MaintenanceOperations.Reboot) && operations.HasFlag(MaintenanceOperations.Shutdown))
        {
            operations &= ~MaintenanceOperations.Reboot;
            adjustments.Add(Messages.Maintenance_Adjust_RebootOrShutdown);
        }

        if (NeedsEmptyNode(operations) && !operations.HasFlag(MaintenanceOperations.Evacuate) && !nodeEmpty)
        {
            operations |= MaintenanceOperations.Evacuate;
            // Update or restart a node carrying VMs: they leave, then come back at the end, as in the full wizard
            // (a shutdown keeps its own sequence on power-on).
            if (!operations.HasFlag(MaintenanceOperations.Shutdown) && !operations.HasFlag(MaintenanceOperations.Return))
            {
                operations |= MaintenanceOperations.Return;
                adjustments.Add(Messages.Maintenance_Adjust_EvacuateReturnAdded);
            }
            else
                adjustments.Add(Messages.Maintenance_Adjust_EvacuateAdded);
        }

        if (operations.HasFlag(MaintenanceOperations.Shutdown) && !operations.HasFlag(MaintenanceOperations.Control))
        {
            operations |= MaintenanceOperations.Control;
            adjustments.Add(Messages.Maintenance_Adjust_AfterShutdown);
        }

        if (operations.HasFlag(MaintenanceOperations.Prepare) && !operations.HasFlag(MaintenanceOperations.Control))
        {
            operations |= MaintenanceOperations.Control;
            adjustments.Add(Messages.Maintenance_Adjust_ControlAdded);
        }

        if (operations.HasFlag(MaintenanceOperations.HaMaintenance) && !operations.HasFlag(MaintenanceOperations.HaExit))
        {
            operations |= MaintenanceOperations.HaExit;
            adjustments.Add(Messages.Maintenance_Adjust_HaExitAdded);
        }

        if (operations.HasFlag(MaintenanceOperations.Evacuate) && shutDownByEvacuation > 0 && !operations.HasFlag(MaintenanceOperations.Return))
        {
            operations |= MaintenanceOperations.Return;
            adjustments.Add(Messages.Maintenance_Adjust_ReturnAdded);
        }

        // "Back up the host" only makes sense before an update: removed without a note (the greyed circle says it).
        if (!operations.HasFlag(MaintenanceOperations.Update))
            operations &= ~MaintenanceOperations.BackupHost;

        // Nothing is waiting to return but VMs remain off from an interrupted maintenance: "Bring back" powers them back on, it remains offered.
        if (operations.HasFlag(MaintenanceOperations.Return) && !operations.HasFlag(MaintenanceOperations.Evacuate) && pendingReturn == 0 && shutDownNoted == 0)
        {
            operations &= ~MaintenanceOperations.Return;
            adjustments.Add(Messages.Maintenance_Adjust_ReturnRemoved);
        }

        return (operations, adjustments);
    }

    /// <summary>
    ///     Nothing to do: the update is the goal (ticked, without shutdown or firmware), the node is read as up to date (no package, no
    ///     restart needed) and the restart is not requested as "always": the maintenance would empty the node for nothing.
    ///     Refusal message, null otherwise (unreadable packages: we do not refuse). Without restart or evacuation ("Update only"): no package
    ///     is enough, and the message does not refer to the "Restart: always" setting, absent in this mode.
    /// </summary>
    public static string? NothingToUpdate(string node, MaintenanceOperations operations, MaintenanceRebootMode reboot, NodeUpdatesDto? updates,
        bool firmware)
    {
        var withReboot = operations.HasFlag(MaintenanceOperations.Reboot);
        var rebootAnyway = withReboot && reboot == MaintenanceRebootMode.Always;
        return operations.HasFlag(MaintenanceOperations.Update) && !operations.HasFlag(MaintenanceOperations.Shutdown) && !firmware && !rebootAnyway
               && updates is { Online: true, Error: null, Packages.Count: 0 }
               && (withReboot ? !updates.RebootRequired : !operations.HasFlag(MaintenanceOperations.Evacuate))
            ? string.Format(CultureInfo.CurrentCulture, withReboot ? Messages.Maintenance_NothingToUpdate : Messages.Maintenance_NothingToUpdateInPlace, node)
            : null;
    }

    /// <summary>
    ///     Evacuate alone (no update, restart, shutdown or return) of a node without VMs or containers: the operation would be empty and
    ///     would end in "Partial failures". Refusal message, null otherwise.
    /// </summary>
    public static string? NothingToEvacuate(string node, MaintenanceOperations operations, int guestsOnNode, int? guestsLeaving = null) =>
        operations.HasFlag(MaintenanceOperations.Evacuate) && (guestsOnNode == 0 || guestsLeaving == 0)
        && (operations & (MaintenanceOperations.Update | MaintenanceOperations.Reboot | MaintenanceOperations.Shutdown | MaintenanceOperations.Return)) == 0
            ? string.Format(CultureInfo.CurrentCulture, guestsOnNode == 0 ? Messages.Maintenance_NothingToEvacuate : Messages.Maintenance_NothingToEvacuateAllStay, node)
            : null;

    /// <summary>
    ///     How many VMs and containers of the node move or await a decision before departure: those that leave, those that the evacuation
    ///     shuts down or HA moves, and every running VM not left in place (blocked: its question is still to be asked). A stopped VM left
    ///     in place is not one of them.
    /// </summary>
    public static int GuestsLeaving(IEnumerable<MaintenanceGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Count(g => g.Migratable || g.ShutdownChosen || g.HaMoved || g.Tried || g.ChoiceAsked || (GuestStatuses.IsRunning(g.Status) && !g.StayChosen));
    }

    /// <summary>
    ///     "Bring back" requested alone while no evacuated VM is waiting to return, no VM remained off and the node is not in
    ///     HA maintenance: normalisation removed the return and only the check remains. Refusal message, null otherwise.
    /// </summary>
    public static string? NothingToReturn(string node, MaintenanceOperations asked, MaintenanceOperations effective, bool haMaintenanceAlready) =>
        asked.HasFlag(MaintenanceOperations.Return) && !effective.HasFlag(MaintenanceOperations.Return) && !haMaintenanceAlready
        && (effective & ~(MaintenanceOperations.Control | MaintenanceOperations.HaExit)) == 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NothingToRecover, node)
            : null;

    /// <summary>Label of an operation (subtask): "Prepare", "Evacuate"…</summary>
    public static string Label(MaintenanceOperations operation) => operation switch
    {
        MaintenanceOperations.Prepare => Messages.Maintenance_Op_Prepare,
        MaintenanceOperations.HaMaintenance => Messages.Maintenance_Op_HaMaintenance,
        MaintenanceOperations.Evacuate => Messages.Maintenance_Op_Evacuate,
        MaintenanceOperations.BackupHost => Messages.Maintenance_Op_BackupHost,
        MaintenanceOperations.Update => Messages.Maintenance_Op_Update,
        MaintenanceOperations.Reboot => Messages.Maintenance_Op_Reboot,
        MaintenanceOperations.Shutdown => Messages.Maintenance_Op_Shutdown,
        MaintenanceOperations.Control => Messages.Maintenance_Op_Control,
        MaintenanceOperations.HaExit => Messages.Maintenance_Op_HaExit,
        MaintenanceOperations.Return => Messages.Maintenance_Op_Return,
        _ => operation.ToString()
    };

    /// <summary>The operations that read as verbs (evacuate, update, restart, bring back), in order, without the settings.</summary>
    public static IReadOnlyList<MaintenanceOperations> Verbs(MaintenanceOperations operations) =>
    [
        .. Order.Where(o => operations.HasFlag(o)
                            && o is not (MaintenanceOperations.Prepare or MaintenanceOperations.Control or MaintenanceOperations.HaMaintenance
                                or MaintenanceOperations.HaExit or MaintenanceOperations.BackupHost))
    ];

    /// <summary>Job title: "Maintenance de pve-node-01 : évacuer, mettre à jour, redémarrer, récupérer" (or "arrêter").</summary>
    public static string Title(string node, MaintenanceOperations operations, IReadOnlyList<string>? packages = null)
    {
        if (packages is { Count: > 0 })
            return F(Messages.Maintenance_Title_Packages, node, ObjectList.Values(packages));
        var verbs = Verbs(operations).Select(o => Label(o).ToLower(CultureInfo.CurrentCulture)).ToList();
        return verbs.Count == 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Title_Short, node)
            : string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Title, node, string.Join(", ", verbs));
    }

    /// <summary>Retained update mode: the requested one if available, otherwise the first available (Semaphore, console, by hand).</summary>
    public static MaintenanceUpdateMode UpdateMode(MaintenanceUpdateMode? requested, IReadOnlyCollection<MaintenanceUpdateModeDto> modes)
    {
        if (requested is { } wanted && modes.Any(m => m.Mode == wanted && m.Available))
            return wanted;
        return modes.Where(m => m.Available).OrderBy(m => m.Mode).Select(m => (MaintenanceUpdateMode?)m.Mode).FirstOrDefault() ?? MaintenanceUpdateMode.Manual;
    }

    /// <summary>Proxmox account of an API token ("wilco@pve" for "wilco@pve!wilco").</summary>
    public static string TokenUser(string? tokenId)
    {
        var value = tokenId?.Trim() ?? "";
        var bang = value.IndexOf('!', StringComparison.Ordinal);
        return bang < 0 ? value : value[..bang];
    }

    /// <summary>
    ///     Is the update through the Proxmox console allowed to this identity? Proxmox only runs pveupgrade via termproxy (cmd=upgrade)
    ///     for root@pam in a session, like its "Upgrade" button, greyed out for other accounts. With an API token, the identity seen by
    ///     Proxmox is the token identifier ("root@pam!nom"), never "root@pam": even a root@pam token gets /bin/login
    ///     instead, without an error. Since the application only connects with tokens, this mode is never open to it.
    /// </summary>
    /// <param name="authId">Proxmox identity: identifier of a token ("utilisateur@realm!nom") or of a user.</param>
    public static bool ConsoleUpgradeAllowed(string? authId) => ConsoleUpgradeAllowedCore(authId);

    /// <summary>
    ///     A single count of the VMs leaving the node, for the timeline, "Bring back" and the detail list (never 6 against 9, nor "3
    ///     remain" next to "node already empty"): a migratable VM leaves, and a VM that HA maintenance moves leaves too, even if the plan leaves it.
    /// </summary>
    public static int MovingCount(IReadOnlyCollection<MaintenanceGuestDto> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.Count(g => g.Migratable || g.HaMoved);
    }

    /// <summary>
    ///     Wizard timeline, "Evacuate" step: "3 VM", "0 VM, 1 remains", "2 VM, 3 remain", "empty node" only
    ///     when nothing remains (a VM that cannot migrate, or whose target is excluded, stays on the node).
    /// </summary>
    public static string EvacuateSummary(IReadOnlyCollection<MaintenanceGuestDto> guests, int hidden = 0, int hiddenMoving = 0)
    {
        ArgumentNullException.ThrowIfNull(guests);
        // Node member: the VMs they do not see count as in the plan, never named.
        var moving = MovingCount(guests) + hiddenMoving;
        var staying = guests.Count + hidden - moving;
        return staying == 0
            ? moving == 0 ? Messages.Maintenance_Evacuate_Empty : string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Evacuate_Moves, moving)
            : string.Format(CultureInfo.CurrentCulture, Words.Of(staying, Messages.Maintenance_Evacuate_MovesStay, Messages.Maintenance_Evacuate_MovesStayMany),
                moving, staying);
    }

    private static bool ConsoleUpgradeAllowedCore(string? authId) =>
        authId is not null && !authId.Contains('!', StringComparison.Ordinal) && string.Equals(authId.Trim(), "root@pam", StringComparison.Ordinal);

    /// <summary>
    ///     Does the RAM of the running VMs to move (<see cref="ArrivalMemory" />: used, as in the evacuation plan and the diagram) fit on
    ///     the other online nodes? Room of a node: its RAM minus the reserve kept free, minus what it already uses.
    /// </summary>
    public static (bool Fits, long Needed, long Available) LoadFits(IEnumerable<MaintenanceNodeLoad> nodes, string node, long neededRam,
        int reservePercent)
    {
        var available = nodes.Where(n => n.Online && n.Name != node && n.MemTotal > 0)
            .Sum(n => Math.Max(0, (long)(n.MemTotal * (100 - Math.Clamp(reservePercent, 0, 100)) / 100.0) - n.MemUsed));
        return (neededRam <= available, neededRam, available);
    }

    /// <summary>
    ///     Operations that include a manual action (the job waits for "Done", or observes by itself that it is done): putting into
    ///     HA maintenance when VMs of the node are under HA and taking it out (Proxmox does not expose it in its API), the update done by
    ///     hand. In the order of the operations.
    /// </summary>
    /// <param name="operations">Retained operations.</param>
    /// <param name="haManaged">VMs of the node are under HA.</param>
    /// <param name="updateMode">Retained update mode.</param>
    /// <param name="haMaintenanceAlready">The node is already in HA maintenance.</param>
    /// <param name="sshReady">The application's SSH key exists: HA maintenance goes through it (manual action only if it fails).</param>
    public static IReadOnlyList<MaintenanceOperations> ManualActions(MaintenanceOperations operations, bool haManaged, MaintenanceUpdateMode updateMode,
        bool haMaintenanceAlready = false, bool sshReady = false)
    {
        var manual = new List<MaintenanceOperations>();
        if (operations.HasFlag(MaintenanceOperations.HaMaintenance) && haManaged && !haMaintenanceAlready && !sshReady)
            manual.Add(MaintenanceOperations.HaMaintenance);
        if (operations.HasFlag(MaintenanceOperations.Update) && updateMode == MaintenanceUpdateMode.Manual)
            manual.Add(MaintenanceOperations.Update);
        if (operations.HasFlag(MaintenanceOperations.HaExit) && !sshReady && HaExitAsked(operations, haManaged, haMaintenanceAlready))
            manual.Add(MaintenanceOperations.HaExit);
        return manual;
    }

    /// <summary>
    ///     "Leave maintenance" asks for the command: the node will have been put there by this maintenance ("Put in maintenance" ticked,
    ///     VMs under HA), or it is already there without this maintenance putting it there ("Bring back" preset after a shutdown). An HA maintenance
    ///     found in place by "Put in maintenance" is left, like noout already set.
    /// </summary>
    public static bool HaExitAsked(MaintenanceOperations operations, bool haManaged, bool haMaintenanceAlready) =>
        operations.HasFlag(MaintenanceOperations.HaMaintenance) ? haManaged && !haMaintenanceAlready : haMaintenanceAlready;

    /// <summary>
    ///     Curve of an arrow of the "Where the VMs go" diagram, in a 100 × 100 frame: from the middle of the left edge to row
    ///     <paramref name="index" /> (of <paramref name="count" />, centres spread out) of the right edge, or the reverse when the VMs come back
    ///     (several nodes on the left, the node on the right). Also gives the middle, where the number of VMs is placed.
    /// </summary>
    public static (string Path, double MidY) FlowCurve(int index, int count, bool fanIn)
    {
        var row = count <= 0 ? 50 : (Math.Clamp(index, 0, count - 1) + 0.5) * 100 / count;
        var (from, to) = fanIn ? (row, 50d) : (50d, row);
        var (a, b) = (InvariantNumber.Hundredths(from), InvariantNumber.Hundredths(to));
        return ($"M0 {a} C50 {a} 50 {b} 100 {b}", (from + to) / 2);
    }

    /// <summary>
    ///     Ceph before the maintenance. If the node is going to stop (update, restart), refusal when an OSD is already out of service, when
    ///     placement groups are not "active+clean" or in HEALTH_ERR: losing one more node would make data inaccessible.
    ///     The other alerts are information, neither warning nor refusal (noout set, MON_DISK_LOW…): they serve as the baseline for the
    ///     final check.
    /// </summary>
    public static (MaintenanceCheckStatus Status, string Message) CephPrecheck(string? health, IReadOnlyList<CephCheckDto> checks, CephPgSummaryDto pgs,
        CephOsdCountsDto osds, bool nodeGoesDown)
    {
        var problems = new List<string>();
        if (osds.Up < osds.Total)
            problems.Add(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_OsdDown, osds.Total - osds.Up, osds.Total));
        if (pgs.Total > 0 && pgs.Clean < pgs.Total)
            problems.Add(string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_PgNotClean, pgs.Clean, pgs.Total, PgStates(pgs)));
        if (health == CephHealth.Err)
            problems.Add(Messages.Maintenance_Ceph_HealthErr);
        // noup / nodown (alert OSDMAP_FLAGS "noup,nodown flag(s) set"): the OSDs of the restarted node would not come back.
        var flags = checks.Where(c => c.Code == FlagsCheck).SelectMany(c => c.Message.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries));
        if (CephSetupRules.StuckFlags(flags, CephSetupRules.RestartFlags) is { } stuck)
            problems.Add(stuck);
        if (problems.Count > 0)
            return (nodeGoesDown ? MaintenanceCheckStatus.Blocking : MaintenanceCheckStatus.Warning, string.Join(Words.Semicolon, problems));

        var others = ActiveCodes(checks).Where(c => c != FlagsCheck).ToList();
        return others.Count > 0
            ? (MaintenanceCheckStatus.Info, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_Warnings, health ?? "?", string.Join(", ", others)))
            : (MaintenanceCheckStatus.Ok, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_Healthy, health ?? "?", pgs.Total));
    }

    /// <summary>
    ///     Ceph after the node returns: healthy when all OSDs are back, all placement groups are "active+clean" and
    ///     no new alert has appeared compared with before the maintenance (that of the flags set, noout included, is expected).
    /// </summary>
    public static (bool Healthy, string Message) CephSettled(IReadOnlyList<CephCheckDto> checks, CephPgSummaryDto pgs, CephOsdCountsDto osds,
        IReadOnlySet<string> baseline)
    {
        if (osds.Up < osds.Total)
            return (false, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_OsdDown, osds.Total - osds.Up, osds.Total));
        if (pgs.Total > 0 && pgs.Clean < pgs.Total)
            return (false, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_PgNotClean, pgs.Clean, pgs.Total, PgStates(pgs)));
        var fresh = ActiveCodes(checks).Where(c => c != FlagsCheck && !baseline.Contains(c)).ToList();
        return fresh.Count > 0
            ? (false, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_NewAlerts, ObjectList.Block(fresh)))
            : (true, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Ceph_Settled, pgs.Total));
    }

    /// <summary>
    ///     Quorum while the node is down: refusal (if the node stops) when losing it would lose quorum, warning when it cannot
    ///     be known (unreadable QDevice), otherwise the quorum kept and its votes (without "during the shutdown" when the node does not stop:
    ///     reintegration).
    /// </summary>
    public static (MaintenanceCheckStatus Status, string Message) QuorumCheck(string node, QuorumDto quorum, bool nodeGoesDown)
    {
        var qdevice = quorum.QDevice == QDeviceState.Connected ? $" + QDevice {quorum.QDeviceHost}".TrimEnd() : "";
        return quorum.NodeLossBreaksQuorum switch
        {
            true => (nodeGoesDown ? MaintenanceCheckStatus.Blocking : MaintenanceCheckStatus.Info, quorum.TwoNodesWithoutQDevice
                ? F(Messages.Maintenance_Check_QuorumTwoNodes, node)
                : F(Messages.Maintenance_Check_QuorumLost, node, quorum.OnlineNodes, quorum.Nodes, qdevice)),
            null => (nodeGoesDown ? MaintenanceCheckStatus.Warning : MaintenanceCheckStatus.Info, F(Messages.Maintenance_Check_QuorumUnknown, quorum.QDeviceError ?? "?")),
            _ => (MaintenanceCheckStatus.Ok, F(nodeGoesDown ? Messages.Maintenance_Check_QuorumKept : Messages.Maintenance_Check_QuorumHeld, node, quorum.OnlineNodes, quorum.Nodes, qdevice))
        };
    }

    /// <summary>
    ///     The same right before a node stops: a quorum whose hold cannot be checked refuses too (the plan, made before, only warns). A
    ///     maintenance waits for it like an unreadable Ceph, then asks.
    /// </summary>
    public static (MaintenanceCheckStatus Status, string Message) QuorumStopCheck(string node, QuorumDto quorum)
    {
        var check = QuorumCheck(node, quorum, nodeGoesDown: true);
        return check.Status == MaintenanceCheckStatus.Warning ? check with { Status = MaintenanceCheckStatus.Blocking } : check;
    }

    /// <summary>
    ///     Only one node at a time per cluster: refusal while a maintenance is in progress on another node of the same datacenter (two nodes
    ///     stopped together can cost the quorum or Ceph data, and each one checks the cluster as if the other did not exist).
    /// </summary>
    /// <param name="node">Node to put into maintenance.</param>
    /// <param name="active">Maintenances in progress on the datacenter: node → job title.</param>
    /// <param name="inOwnJob">
    ///     Checks redone in the node's job: its own maintenance does not count. Preview (false): a maintenance of the node in progress,
    ///     even suspended on a question, refuses.
    /// </param>
    /// <param name="ownGroup">
    ///     "Zone by zone", checks redone in the job: the servers of this node's group, noted as in maintenance by this
    ///     same job (they restart with it), do not count; any other node in maintenance still refuses.
    /// </param>
    public static (MaintenanceCheckStatus Status, string Message) ConcurrencyCheck(string node, IReadOnlyDictionary<string, string> active, bool inOwnJob = true,
        IReadOnlyCollection<string>? ownGroup = null)
    {
        ArgumentNullException.ThrowIfNull(active);
        if (!inOwnJob && active.TryGetValue(node, out var own))
            return (MaintenanceCheckStatus.Blocking, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_AlreadyRunning, node, own));
        var other = active.Where(a => !string.Equals(a.Key, node, StringComparison.Ordinal) && !(inOwnJob && ownGroup?.Contains(a.Key, StringComparer.Ordinal) == true))
            .OrderBy(a => a.Key, StringComparer.Ordinal).FirstOrDefault();
        return other.Key is null
            ? (MaintenanceCheckStatus.Ok, Messages.Maintenance_Check_ConcurrencyNone)
            : (MaintenanceCheckStatus.Blocking, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_OtherNodeRunning, other.Key, other.Value, node));
    }

    /// <summary>
    ///     Leftover locks of the node VMs (as in Health): lock set, except "suspended", without a running task holding it (crashed backup or
    ///     migration). Such a VM does not leave: the evacuation would wait for it until the deadline.
    /// </summary>
    /// <param name="guests">VMs of the node (excluding templates) and their lock read from the inventory.</param>
    /// <param name="node">Node to put into maintenance.</param>
    /// <param name="tasks">Cluster tasks (running and recent).</param>
    public static IReadOnlyList<MaintenanceLockDto> StaleLocks(IEnumerable<GuestSummary> guests, string node, IReadOnlyList<TaskDto> tasks) =>
        guests.Where(g => !g.IsTemplate && GuestLockRules.IsStale(g.VmId, node, g.Lock, tasks))
            .OrderBy(g => g.VmId)
            .Select(g => new MaintenanceLockDto(g.VmId, g.Name, g.Lock!))
            .ToList();

    /// <summary>Code of the "VMs that cannot migrate" check (<see cref="MaintenanceCheckDto.Code" />).</summary>
    public const string NonMigratableCode = "non-migratable";

    /// <summary>Code of the "Tried when their turn comes" check (non-HA VMs without room in the plan: tried, shut down only if there is no room).</summary>
    public const string RetriedCode = "retried";

    /// <summary>
    ///     The maintenance is blocked only because running VMs cannot leave the node: the first blocking check is
    ///     "VMs that cannot migrate" and states the reason for the block (<paramref name="blocked" />). The job then does not refuse it: it asks, at that
    ///     moment, the three-choice question (move anyway, shut down, stop the update) instead of failing.
    /// </summary>
    public static bool BlockedByStuckGuests(IEnumerable<MaintenanceCheckDto> checks, string? blocked)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return blocked is not null
               && checks.FirstOrDefault(c => c.Status == MaintenanceCheckStatus.Blocking) is { Code: NonMigratableCode } first
               && string.Equals(first.Message, blocked, StringComparison.Ordinal);
    }

    /// <summary>"Locks" check: null without a leftover lock; otherwise a warning that names them (to be removed before running).</summary>
    public static (MaintenanceCheckStatus Status, string Message)? LockCheck(IReadOnlyList<MaintenanceLockDto> stale) =>
        stale.Count == 0
            ? null
            : (MaintenanceCheckStatus.Warning, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Check_LocksStale,
                ObjectList.Block(stale.Select(l => $"{l.Name} ({l.VmId}) {string.Format(CultureInfo.CurrentCulture, Messages.Ui_MigSnap_Named, l.Lock)}"))));

    /// <summary>
    ///     Guard just before the update and the restart: the quorum must hold without the node, and Ceph (if present) must withstand its
    ///     shutdown (<see cref="CephPrecheck" /> with the node going down). Blocking if either refuses, if the hold of the quorum cannot be
    ///     checked, or if Ceph, present at the start of the maintenance, has become unreadable: we do not restart blind.
    /// </summary>
    /// <param name="node">Node that is going down.</param>
    /// <param name="quorum">Quorum reread just now.</param>
    /// <param name="cephPresent">Ceph was installed at the start of the maintenance.</param>
    /// <param name="ceph">Outcome of <see cref="CephPrecheck" /> on the reread state, null if it could not be read.</param>
    /// <param name="cephError">Reason why Ceph could not be read.</param>
    /// <param name="stop">
    ///     Ceph's answer to "can these daemons stop", requested only when the node is going to stop; null: not requested,
    ///     the previous guard, to the letter.
    /// </param>
    /// <param name="stays">Node that stays on (update in place): the same guard, without "during the shutdown".</param>
    public static (MaintenanceCheckStatus Status, string Message) DownGuard(string node, QuorumDto quorum, bool cephPresent,
        (MaintenanceCheckStatus Status, string Message)? ceph, string? cephError, CephStopReading? stop = null, bool stays = false)
    {
        var held = QuorumStopCheck(node, quorum);
        var checks = new List<(MaintenanceCheckStatus Status, string Message)>
            { stays && held.Status == MaintenanceCheckStatus.Ok ? QuorumCheck(node, quorum, nodeGoesDown: false) : held };
        if (cephPresent)
        {
            checks.Add(ceph ?? (MaintenanceCheckStatus.Blocking,
                string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Check_CephUnreadable, cephError ?? Messages.Maintenance_Ceph_Unreadable)));
            if (stop is not null)
                checks.Add(CephStopCheck(node, stop));
        }

        // Sentences placed end to end, each ending with a full stop (no more "). ; HEALTH_WARN").
        return (checks.Max(c => c.Status), string.Join(" ", checks.Select(c => c.Message.TrimEnd().EndsWith('.') ? c.Message.TrimEnd() : $"{c.Message.TrimEnd()}.")));
    }

    /// <summary>
    ///     "Ceph: safe to stop" ("ok-to-stop"): Ceph refuses the shutdown of the node's OSDs or monitor,
    ///     blocking (the guard waits as for a degraded PG); answer not read (no SSH key, script too old, failed command):
    ///     never a "yes", never a refusal, an information (the previous checks decide alone). The MDS never blocks: without a standby,
    ///     its step says so.
    /// </summary>
    /// <param name="node">Node that is going to stop.</param>
    /// <param name="stop">Ceph's answer for the daemons of this node.</param>
    public static (MaintenanceCheckStatus Status, string Message) CephStopCheck(string node, CephStopReading stop)
    {
        ArgumentNullException.ThrowIfNull(stop);
        CephStopVerdict[] asked = [stop.Osds, stop.Monitors];
        if (asked.Any(v => v.Answer == CephStopAnswer.No))
        {
            // MDS excluded: the sentence is that of the OSDs or the monitor, never "no standby MDS".
            var refusal = CephStopRules.FirstRefusal(stop with { Mds = new CephStopVerdict(CephStopAnswer.Yes, null) });
            return (MaintenanceCheckStatus.Blocking, refusal ?? Messages.Maintenance_Ceph_Unreadable);
        }

        return asked.FirstOrDefault(v => v.Answer == CephStopAnswer.Unknown) is { } unread
            ? (MaintenanceCheckStatus.Info, string.Format(CultureInfo.CurrentCulture, Messages.CephStop_Unknown, unread.Detail ?? "?"))
            : (MaintenanceCheckStatus.Ok, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_CephStop_Ok, node));
    }

    /// <summary>The "MDS failed over to a standby" step is only in the plan if the cluster has an MDS: without CephFS, it would be noise (reading not done: kept).</summary>
    public static bool MdsStepWanted(CephStopReading? stop) => stop is not { ClusterHasMds: false };

    /// <summary>
    ///     MDS to fail over to a standby before the node shuts down: its active MDS, if there is a standby elsewhere. No active MDS:
    ///     nothing to do, stated (MDS list not read: stated too); active without a standby: a warning (CephFS will be paused during
    ///     the shutdown), never a refusal.
    /// </summary>
    /// <param name="node">Node that is going to stop.</param>
    /// <param name="stop">Reading of the node's daemons; null: not read.</param>
    public static (IReadOnlyList<string> Names, bool Warning, string Message) MdsHandOver(string node, CephStopReading? stop) => stop switch
    {
        { ActiveMds.Count: 0, Mds: { Answer: CephStopAnswer.Unknown, Detail: var unread } } =>
            ([], false, string.Format(CultureInfo.CurrentCulture, Messages.CephStop_Unknown, unread ?? "?")),
        null or { ActiveMds.Count: 0 } => ([], false, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Mds_None, node)),
        { MdsStandby: false } => ([], true, string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Mds_NoStandby, node)),
        // Argument of "ceph-mds-fail" built by the script rule only: a malformed name is never sent, it is reported.
        _ => ([.. stop.ActiveMds.Select(NodeSshRules.CephDaemonArgument).OfType<string>()],
            stop.ActiveMds.FirstOrDefault(n => NodeSshRules.CephDaemonArgument(n) is null) is not null,
            stop.ActiveMds.FirstOrDefault(n => NodeSshRules.CephDaemonArgument(n) is null) is { } refused
                ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Mds_NotDone, refused, Messages.Maintenance_Mds_BadName, node)
                : "")
    };

    /// <summary>
    ///     Nodes that cannot receive VMs during an evacuation: those occupied by a maintenance of the application (they are going to
    ///     stop) and those in HA maintenance (HA removes its resources from them). The evacuated node itself is not listed.
    /// </summary>
    /// <param name="source">Evacuated node.</param>
    /// <param name="active">Maintenances in progress on the datacenter: node → job title.</param>
    /// <param name="haMaintenance">Nodes whose local HA agent (LRM) is in maintenance.</param>
    public static IReadOnlyDictionary<string, string> UnavailableTargets(string source, IReadOnlyDictionary<string, string> active,
        IReadOnlyCollection<string> haMaintenance)
        => NodeReceiveRules.Unavailable(source, active, haMaintenance);

    /// <summary>
    ///     Nodes that receive nothing, plus those excluded from the plan by a click in "Where the VMs go": the evacuation plan is
    ///     recomputed on the others, a VM that no longer fits says why ("excluded from the plan"). A reason already known (maintenance) is
    ///     kept; the evacuated node and duplicates are ignored.
    /// </summary>
    /// <param name="unavailable">Nodes that receive nothing, with the reason (<see cref="UnavailableTargets" />).</param>
    /// <param name="excluded">Nodes excluded by the person.</param>
    /// <param name="source">Evacuated node.</param>
    public static IReadOnlyDictionary<string, string> WithExcluded(IReadOnlyDictionary<string, string> unavailable, IEnumerable<string>? excluded,
        string source)
    {
        var merged = new Dictionary<string, string>(unavailable, StringComparer.Ordinal);
        foreach (var node in (excluded ?? []).Where(n => !string.IsNullOrWhiteSpace(n) && n != source))
            merged.TryAdd(node, Messages.Maintenance_Excluded_Reason);
        return merged;
    }

    /// <summary>Active alerts (excluding muted ones), by code: the baseline from before the maintenance.</summary>
    public static IReadOnlySet<string> Baseline(IReadOnlyList<CephCheckDto> checks) => ActiveCodes(checks).ToHashSet(StringComparer.Ordinal);

    /// <summary>What will be done, subtask by subtask, in order (checks first).</summary>
    public static IReadOnlyList<MaintenancePlanStepDto> Plan(string node, MaintenanceOperations operations, MaintenanceFacts facts)
    {
        var plan = new List<MaintenancePlanStepDto>
        {
            // In place ("Update only"): neither migration nor node shutdown, no "room elsewhere" or "VMs that cannot migrate".
            new() { Label = Messages.Maintenance_Op_Checks, Actions = [facts.UpdateInPlace ? Messages.Maintenance_Plan_ChecksInPlace : Messages.Maintenance_Plan_Checks] }
        };
        foreach (var operation in Order.Where(o => operations.HasFlag(o)))
            plan.Add(new MaintenancePlanStepDto { Label = Label(operation), Actions = Actions(node, operation, operations, facts), Operation = operation });
        return plan;
    }

    private const string FlagsCheck = "OSDMAP_FLAGS";

    private static IEnumerable<string> ActiveCodes(IEnumerable<CephCheckDto> checks) => checks.Where(c => !c.Muted).Select(c => c.Code).Distinct(StringComparer.Ordinal);

    private static string PgStates(CephPgSummaryDto pgs) =>
        string.Join(", ", pgs.States.Where(s => !CephPgStates.IsClean(s.State)).Select(s => $"{s.Count} {s.State}"));

    private static IReadOnlyList<string> Actions(string node, MaintenanceOperations operation, MaintenanceOperations operations, MaintenanceFacts facts)
    {
        var actions = new List<string>();
        switch (operation)
        {
            case MaintenanceOperations.Prepare:
                actions.Add(!facts.CephPresent ? Messages.Maintenance_Plan_NooutNoCeph
                    : facts.CephNooutAlready && facts.NooutSetByUnfinishedMaintenance ? F(Messages.Maintenance_Plan_NooutLeftover, node)
                    : facts.CephNooutAlready ? Messages.Maintenance_Plan_NooutAlready : Messages.Maintenance_Plan_NooutSet);
                break;
            case MaintenanceOperations.HaMaintenance:
                actions.Add(facts.HaMaintenanceAlready ? F(Messages.Maintenance_Plan_HaAlready, node)
                    : facts.HaManaged ? F(facts.SshReady ? Messages.Maintenance_Plan_HaEnableSsh : Messages.Maintenance_Plan_HaEnable, node)
                    : F(Messages.Maintenance_HaNone, node));
                if (facts.HaMoved > 0 && !facts.HaMaintenanceAlready)
                    actions.Add(F(Messages.Maintenance_Plan_HaMoves, facts.HaMoved, facts.AskCeiling));
                break;
            case MaintenanceOperations.Evacuate:
                // "Remove the CD then migrate": the step added to the job, stated in the plan.
                if (facts.EjectCd is { Count: > 0 } ejected)
                    actions.Add(F(Messages.Maintenance_Plan_EjectCd, ObjectList.Block(ejected)));
                actions.Add(F(Messages.Maintenance_Plan_Evacuate, facts.Migratable, facts.Parallelism));
                if (facts.Restarted is { Count: > 0 } restarted)
                {
                    // Their number in the first line, the only one shown before "Detail"; their names below it. In front of
                    // the CDs to remove: that line ends with a list of names.
                    var restarts = restarted.Count == 1 ? Messages.Maintenance_Plan_Restarts_One : F(Messages.Maintenance_Plan_Restarts_Many, restarted.Count);
                    actions[0] = facts.EjectCd is { Count: > 0 } ? $"{restarts} {actions[0]}" : $"{actions[0]} {restarts}";
                    actions.Add(F(Messages.Maintenance_Plan_Restarted, ObjectList.Block(restarted)));
                }
                if (facts.ToShutdown > 0)
                    actions.Add(F(Messages.Maintenance_Plan_Shutdown, facts.ToShutdown));
                if (facts.Retried > 0)
                    actions.Add(F(Messages.Maintenance_Plan_Retried, facts.Retried, facts.AskCeiling));
                actions.Add(F(Messages.Maintenance_Plan_EvacuateCheck, node));
                break;
            case MaintenanceOperations.BackupHost:
                actions.Add(facts.HostBackup is { } verdict ? MaintenanceHostBackupRules.Line(verdict) : F(Messages.Maintenance_Plan_HostBackup, node));
                break;
            case MaintenanceOperations.Update:
                actions.Add(facts.UpdateInPlace ? Messages.Maintenance_Plan_UpdateInPlace : Messages.Maintenance_Plan_UpdateEmpty);
                actions.Add(F(Messages.Maintenance_Plan_GuardWatch, node));
                actions.Add(facts.UpdateMode switch
                {
                    MaintenanceUpdateMode.Ssh when facts.Packages is { Count: > 0 } only => F(Messages.Maintenance_Plan_UpdatePackages, ObjectList.Block(only)),
                    MaintenanceUpdateMode.Ssh => Messages.Maintenance_Plan_UpdateSsh,
                    MaintenanceUpdateMode.Semaphore => Messages.Maintenance_Plan_UpdateSemaphore,
                    MaintenanceUpdateMode.Console => Messages.Maintenance_Plan_UpdateConsole,
                    _ => Messages.Maintenance_Plan_UpdateManual
                });
                actions.Add(Messages.Maintenance_Plan_UpdateAfter);
                break;
            case MaintenanceOperations.Reboot:
                RebootActions(actions, node, facts);
                break;
            case MaintenanceOperations.Shutdown:
                actions.Add(F(Messages.Maintenance_Plan_GuardWatch, node));
                actions.Add(F(Messages.Maintenance_Plan_NodeShutdown, node));
                actions.Add(F(Messages.Maintenance_Plan_ShutdownEnd, node));
                break;
            case MaintenanceOperations.Control:
                ControlActions(actions, node, operations, facts);
                break;
            case MaintenanceOperations.HaExit:
                actions.Add(HaExitAsked(operations, facts.HaManaged, facts.HaMaintenanceAlready)
                    ? F(facts.SshReady ? Messages.Maintenance_Plan_HaDisableSsh : Messages.Maintenance_Plan_HaDisable, node)
                    : operations.HasFlag(MaintenanceOperations.HaMaintenance) && facts.HaMaintenanceAlready ? F(Messages.Maintenance_Plan_HaKept, node)
                    : F(Messages.Maintenance_Plan_HaNotIn, node));
                break;
            case MaintenanceOperations.Return:
                var returning = operations.HasFlag(MaintenanceOperations.Evacuate) ? facts.Migratable + facts.PendingReturn : facts.PendingReturn;
                // Node without KVM: the return holds them back (none would start there), the plan says so instead of "Bring back".
                actions.Add(returning == 0 ? F(Messages.Maintenance_Plan_ReturnNone, node)
                    : F(facts.NoKvm ? Messages.Maintenance_Plan_ReturnNoKvm : Messages.Maintenance_Plan_Return, returning, node));
                // Those that this pass will shut down, and those that an interrupted maintenance left off.
                var restart = facts.ToShutdown + facts.ShutDownNoted;
                if (restart > 0)
                    actions.Add(restart == 1 ? Messages.Maintenance_Plan_RestartOne : F(Messages.Maintenance_Plan_Restart, restart));
                break;
        }

        return actions;
    }

    /// <summary>Node restart according to the setting: monitoring, then always, never or if the kernel requires it.</summary>
    private static void RebootActions(List<string> actions, string node, MaintenanceFacts facts)
    {
        if (facts.Reboot != MaintenanceRebootMode.Never)
            actions.Add(F(Messages.Maintenance_Plan_GuardWatch, node));
        actions.Add(facts.Reboot switch
        {
            MaintenanceRebootMode.Always => F(Messages.Maintenance_Plan_RebootAlways, node),
            MaintenanceRebootMode.Never => Messages.Maintenance_Plan_RebootNever,
            _ => facts.RebootRequired || facts.KernelUpdatePending
                ? F(Messages.Maintenance_Plan_RebootLikely, node)
                : F(Messages.Maintenance_Plan_RebootIfRequired, node)
        });
    }

    /// <summary>Final check: node online, Ceph, and noout removed if it was set (or left by an unfinished maintenance).</summary>
    private static void ControlActions(List<string> actions, string node, MaintenanceOperations operations, MaintenanceFacts facts)
    {
        if (operations.HasFlag(MaintenanceOperations.Shutdown))
            actions.Add(F(Messages.Maintenance_Plan_PowerOnWait, node));
        actions.Add(F(Messages.Maintenance_Plan_ControlOnline, node));
        if (facts.CephPresent)
        {
            actions.Add(Messages.Maintenance_Plan_ControlCeph);
            // wilco only lifts the noout it set: by the "Prepare" of this maintenance, or by an unfinished maintenance that covered this node.
            // Said first: the plan shows the first line of a step, the others are folded.
            if (facts.CephNooutAlready && facts.NooutSetByUnfinishedMaintenance)
                actions.Insert(0, F(Messages.Maintenance_Plan_NooutLeftover, node));
            else if (facts.CephNooutAlready)
                actions.Add(Messages.Maintenance_Plan_NooutKept);
            else if (operations.HasFlag(MaintenanceOperations.Prepare))
                actions.Add(Messages.Maintenance_Plan_NooutUnset);
        }
    }
}

/// <summary>RAM of a node for the load computation (bytes).</summary>
public sealed record MaintenanceNodeLoad(string Name, bool Online, long MemUsed, long MemTotal);
