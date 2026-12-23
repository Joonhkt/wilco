using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Action of the next attempt to shut down a VM that does not stop.</summary>
public enum GuestStopMove
{
    /// <summary>Clean shutdown (ACPI / agent).</summary>
    Clean,

    /// <summary>Forced stop (cutting the power), on the last attempt.</summary>
    Forced,

    /// <summary>All attempts made, the VM is still running: a person stops it.</summary>
    AskPerson
}

/// <summary>
///     Shutdown of a VM in several attempts (three attempts, the third forced, then a person is asked): clean shutdowns, the last one
///     forced, then a person.
/// </summary>
public static class GuestStopRules
{
    /// <summary>Action of attempt <paramref name="attempt" /> (from 1) out of <paramref name="attempts" /> (2 at least).</summary>
    public static GuestStopMove Next(int attempt, int attempts)
    {
        var total = Math.Max(2, attempts);
        if (attempt > total)
            return GuestStopMove.AskPerson;
        return attempt == total ? GuestStopMove.Forced : GuestStopMove.Clean;
    }

    /// <summary>Identifiers of the choices: VM that does not stop, then node that still has a VM powered on.</summary>
    public const string Retry = "retry";

    public const string ForceStop = "force";
    public const string LeaveRunning = "leave";
    public const string SkipNode = "skip-node";
    public const string StopMaintenance = "stop";
    public const string RetryMigration = "retry-migration";

    /// <summary>
    ///     VM still running after the attempts: retry, force stop (only if it has not already been tried), or leave it on: the other VMs of
    ///     the node keep leaving, the node is not touched while it runs.
    /// </summary>
    public static IReadOnlyList<JobManualChoiceDto> StopChoices(bool forcedTried) =>
    [
        new JobManualChoiceDto(Retry, Messages.Maintenance_Stop_Retry, "bi-arrow-clockwise"),
        .. forcedTried ? [] : new[] { new JobManualChoiceDto(ForceStop, Messages.Maintenance_Stop_Force, "bi-power", Danger: true) },
        new JobManualChoiceDto(LeaveRunning, Messages.Maintenance_Stop_Leave, "bi-skip-end-fill")
    ];

    /// <summary>VMs still on on the node, agreeing in number: "a running VM", "2 VMs powered on".</summary>
    public static string BusyVms(int count) =>
        count == 1 ? Messages.Maintenance_NodeBusy_One : string.Format(System.Globalization.CultureInfo.CurrentCulture, Messages.Maintenance_NodeBusy_Many, count);

    /// <summary>
    ///     Node that still has a VM powered on just before its update or reboot: never any action on it. "Migrate the VMs (retry)" first when
    ///     another node can receive them; "move on to the next" only if a node is left after this one (maintenance of a single node, or last
    ///     node: absent).
    /// </summary>
    public static IReadOnlyList<JobManualChoiceDto> BusyNodeChoices(bool hasNextNode, bool canMigrate) =>
    [
        .. canMigrate ? [new JobManualChoiceDto(RetryMigration, Messages.Maintenance_NodeBusy_RetryMigrate, "bi-arrow-repeat")] : Array.Empty<JobManualChoiceDto>(),
        new JobManualChoiceDto(ForceStop, Messages.Maintenance_Stop_Force, "bi-power", Danger: true),
        .. hasNextNode ? [new JobManualChoiceDto(SkipNode, Messages.Maintenance_NodeBusy_Skip, "bi-skip-forward")] : Array.Empty<JobManualChoiceDto>(),
        new JobManualChoiceDto(StopMaintenance, Messages.Maintenance_NodeBusy_Stop, "bi-stop-circle", Danger: true)
    ];

    /// <summary>Sentence of the node left aside: "not updated" only when the maintenance includes an update.</summary>
    public static string SkippedText(string node, bool withUpdate) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, withUpdate ? Messages.Maintenance_NodeBusy_Skipped : Messages.Maintenance_NodeBusy_SkippedNoUpdate, node);
}
