using Entities.Models;

namespace Entities.Services;

/// <summary>What the step that moves a VM (evacuation, return) does, on the VM read again when it is launched.</summary>
public enum GuestMoveDecision
{
    /// <summary>HA is already moving it (HA maintenance, return to its preferred node) or a migration is running: wait for it to end.</summary>
    Wait,

    /// <summary>Already gone (evacuation) or already back (return): nothing to do.</summary>
    AlreadyDone,

    /// <summary>Migrate it.</summary>
    Move
}

/// <summary>
///     Move of a VM without duplicates (pure core, tested), shared by the maintenance wizard and the Evacuate and Reintegrate tools: a
///     migration that HA is already doing is waited for, a VM already in the right place is not migrated a second time.
/// </summary>
public static class GuestMoveRules
{
    /// <summary>
    ///     Title of a move step: the preview's refusal reason in brackets as long as the migration has not started
    ///     (<paramref name="refusal" />); once started, the title becomes <paramref name="label" /> again (the reason is erased).
    /// </summary>
    public static string Labeled(string label, string? refusal) => string.IsNullOrWhiteSpace(refusal) ? label : $"{label} ({refusal})";

    /// <summary>
    ///     The VM answers after its migration: Proxmox sees it running and, for a VM, its QEMU process too (neither paused, nor in disk error,
    ///     nor in post-migration). Read only of status/current.
    /// </summary>
    public static bool Responds(string? status, string? qmpStatus) =>
        string.Equals(status, "running", StringComparison.Ordinal) && (string.IsNullOrEmpty(qmpStatus) || string.Equals(qmpStatus, "running", StringComparison.Ordinal));

    /// <summary>Migration running: driven by HA (migrate or relocate state) or "migrate" lock on the VM.</summary>
    public static bool Moving(GuestSummary guest) => guest.HaState is "migrate" or "relocate" || guest.Lock == "migrate";

    /// <summary>
    ///     Migration really running: "migrate" lock on the VM, or a running Proxmox migration task for it. Otherwise, a VM in HA state
    ///     "migrate" or "relocate" is only in the HA queue (at most max_workers migrations at a time).
    /// </summary>
    /// <param name="guest">VM read again.</param>
    /// <param name="migrationTask">A migration task (qmigrate, vzmigrate) of this VM is running.</param>
    public static bool Migrating(GuestSummary guest, bool migrationTask) => guest.Lock == "migrate" || migrationTask;

    /// <summary>Running Proxmox migration task for VM <paramref name="vmId" /> (qmigrate for a VM, vzmigrate for a CT).</summary>
    /// <param name="type">Task type (cluster/tasks).</param>
    /// <param name="id">Task identifier (VM number).</param>
    /// <param name="vmId">Expected VM.</param>
    /// <param name="running">Task with neither status nor end.</param>
    public static bool MigrationTask(string? type, string? id, int vmId, bool running) =>
        running && type is "qmigrate" or "vzmigrate" && id == vmId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The VM has arrived: gone from the drained node (evacuation), or back on the reintegrated node (return).</summary>
    /// <param name="where">Node where the VM sits.</param>
    /// <param name="node">Drained node (evacuation) or reintegrated one (return).</param>
    /// <param name="evacuate">Evacuation (otherwise return).</param>
    public static bool Arrived(string where, string node, bool evacuate) => evacuate ? where != node : where == node;

    /// <summary>
    ///     Move retried outside a job ("Migrate the VMs (retry)"): the VM has left only if the returned task did not fail. On the last failed
    ///     attempt, the step returns the task without throwing (the job usually follows it): without this reading, the VM would be noted as
    ///     evacuated.
    /// </summary>
    /// <param name="state">Final state of the task returned by the step (<c>null</c>: no task, nothing failed).</param>
    public static bool RetryMoved(TaskState? state) => state is not TaskState.Error;

    /// <summary>Decision for the VM read again: wait, nothing to do, or migrate it.</summary>
    /// <param name="guest">VM read again (cache invalidated).</param>
    /// <param name="node">Drained node (evacuation) or reintegrated one (return).</param>
    /// <param name="evacuate">Evacuation (otherwise return).</param>
    public static GuestMoveDecision Decide(GuestSummary guest, string node, bool evacuate) =>
        Moving(guest) ? GuestMoveDecision.Wait
        : evacuate ? guest.Node != node ? GuestMoveDecision.AlreadyDone : GuestMoveDecision.Move
        : guest.Node == node ? GuestMoveDecision.AlreadyDone : GuestMoveDecision.Move;
}
