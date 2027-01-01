using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>An operation that can be run again as is: the same power action on the same VM of the same datacenter.</summary>
/// <param name="DatacenterId">Datacenter of the VM.</param>
/// <param name="VmId">VM number.</param>
/// <param name="Action">Action run again, without options (never "Shut down", whose timeout and forced power-off are not kept).</param>
/// <param name="Name">VM name read from the audit (or its number).</param>
/// <param name="Number">Short number of the failed operation ("26A-42"), recorded in the audit of the retry.</param>
public sealed record OperationRetry(string DatacenterId, int VmId, PowerAction Action, string Name, string Number);

/// <summary>
///     "Retry" a failed operation from its page. Pure core: which operation can be run again (a power action without options, on a VM
///     or a container, failed, outside a batch), why the button is greyed out, and the audit note "run again from operation N".
///     A batch (job) cannot be run again from here: its request is not kept (node maintenance has "Resume", which redoes its checks).
/// </summary>
public static class OperationRetryRules
{
    /// <summary>Length beyond which a received operation number is not even read.</summary>
    private const int MaxNumberLength = 32;

    /// <summary>
    ///     Entry that carries the operation: the first that is neither an arming nor a note about the identity used (datacenter token, missing Proxmox
    ///     identity, key mandate), written before the action under the same number; without one, that note, then the arming; null without an entry.
    /// </summary>
    public static AuditEntryDto? MainOf(OperationDto? operation) =>
        operation?.Entries.MinBy(e => e.Action switch
        {
            AuditActions.Arm or AuditActions.TokenArmingGrant => 2,
            AuditActions.ProxmoxIdentityShared or AuditActions.ProxmoxIdentityRefuse or AuditActions.ApiTokenMandateUse => 1,
            _ => 0
        });

    /// <summary>
    ///     Duration of the operation, in ms: that of its main entry; if it is zero (a tool whose first entry is "Tool started"), the
    ///     duration of the finished job, otherwise the longest of its entries; 0 if unknown.
    /// </summary>
    public static long DurationMsOf(OperationDto? operation)
    {
        if (MainOf(operation) is { DurationMs: > 0 } main)
            return main.DurationMs;
        var job = operation?.Job is { EndedAt: { } ended } finished ? (long)(ended - finished.StartedAt).TotalMilliseconds : 0;
        return Math.Max(job, operation?.Entries.Select(e => e.DurationMs).DefaultIfEmpty(0).Max() ?? 0);
    }

    /// <summary>
    ///     Power action that can be run again according to the audit action: Start, Stop, Reboot, Reset, Suspend, Resume;
    ///     null for the rest ("Shut down" included: its timeout and forced power-off are not read back from the audit).
    /// </summary>
    public static PowerAction? PowerOf(string? auditAction) => auditAction switch
    {
        AuditActions.Start => PowerAction.Start,
        AuditActions.Stop => PowerAction.Stop,
        AuditActions.Reboot => PowerAction.Reboot,
        AuditActions.Reset => PowerAction.Reset,
        AuditActions.Suspend => PowerAction.Suspend,
        AuditActions.Resume => PowerAction.Resume,
        _ => null
    };

    /// <summary>
    ///     What can be run again from the operation, null if nothing: operation without a batch, failed, of a retryable action on an
    ///     identified VM or container (datacenter and number).
    /// </summary>
    public static OperationRetry? Of(OperationDto? operation)
    {
        if (operation is null || operation.Job is not null || MainOf(operation) is not { } main || AuditDisplay.Status(main) != AuditEntryStatus.Error)
            return null;
        if (main.EntityType is not (AuditEntityTypes.VirtualMachine or AuditEntityTypes.Container) || string.IsNullOrEmpty(main.DatacenterId)
            || !int.TryParse(main.EntityId, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) || vmId <= 0)
            return null;
        if (PowerOf(main.Action) is not { } action)
            return null;
        var number = OperationNumber.ShortOf(operation.Number) ?? operation.Number;
        return new OperationRetry(main.DatacenterId, vmId, action, string.IsNullOrWhiteSpace(main.EntityName) ? main.EntityId : main.EntityName, number);
    }

    /// <summary>
    ///     Reason why "Retry" is greyed out, null if it can be run: VM gone, "Power" function missing on it, then the same reasons as the
    ///     buttons of its page (lock, read only in "view as", action impossible in its current state).
    /// </summary>
    public static string? Refusal(OperationRetry retry, GuestDetailDto? guest, bool viewingAs)
    {
        ArgumentNullException.ThrowIfNull(retry);
        if (guest is null)
            return string.Format(CultureInfo.CurrentCulture, Messages.Operation_Retry_Gone, retry.Name);
        if (!guest.Allows(Capabilities.VmPower))
            return string.Format(CultureInfo.CurrentCulture, Messages.Operation_Retry_NoRight, guest.Summary.Name);
        return VmDetailLabelRules.PowerTitle(retry.Action, GuestLockRules.IsBusyLock(guest.Summary.Lock), null, viewingAs, guest);
    }

    /// <summary>
    ///     Why there is no "Retry" on a failed operation; null if it can be run again (or has not failed). A scheduled one is run again
    ///     with the Scheduler's "Run now"; another batch from its page; an action with options is redone from its page.
    /// </summary>
    public static string? MissingReason(OperationDto? operation)
    {
        if (operation is null || Of(operation) is not null || MainOf(operation) is not { } main
            || (operation.Job is null && AuditDisplay.Status(main) != AuditEntryStatus.Error))
            return null;
        if (operation.Job is { } job)
            return job.Tool == ToolIds.ActionPlanner
                ? Entities.Localization.Text.T("Pas de « Réessayer » ici : relancez cette programmation par « Exécuter maintenant », dans Outils › Actions programmées.")
                // A step can only be run again if its task was lost with its node (CanRetry): the text does not promise a button that does not exist.
                : job.Steps.Any(s => s.CanRetry)
                    ? Entities.Localization.Text.T("Pas de « Réessayer » ici : un lot se relance étape par étape, depuis sa page.")
                    : Entities.Localization.Text.T("Pas de « Réessayer » ici : un lot ne se relance pas en entier, et aucune de ses étapes n'est à relancer ; refaites le geste sur les VM en échec.");
        return Entities.Localization.Text.T("Pas de « Réessayer » : ce geste a des options qu'on ne rejoue pas seul, refaites-le depuis la fiche.");
    }

    /// <summary>Button tooltip: the reason it is greyed out, otherwise "Run X on Y again", with "arming requested" when the datacenter is not armed.</summary>
    public static string Title(OperationRetry retry, string? refusal, bool armingNeeded)
    {
        ArgumentNullException.ThrowIfNull(retry);
        if (refusal is not null)
            return refusal;
        var action = ActionWords.Of(retry.Action);
        return armingNeeded
            ? Entities.Localization.Text.T("Relancer {0} sur {1} : une nouvelle opération, armement demandé", action, retry.Name)
            : Entities.Localization.Text.T("Relancer {0} sur {1} : une nouvelle opération", action, retry.Name);
    }

    /// <summary>The datacenter will ask for arming: neither armed, nor armed by default (test).</summary>
    public static bool NeedsArming(ArmingStatusDto? arming) => arming is { IsArmed: false, ArmedByDefault: false };

    /// <summary>
    ///     The original operation announced by a retry is indeed a failed operation of the same action on the same VM of the same
    ///     datacenter: otherwise no reference is recorded in the audit. The caller already acts on this VM: the number reveals nothing
    ///     more.
    /// </summary>
    public static bool Matches(OperationDto? origin, string datacenterId, int vmId, PowerAction action) =>
        Of(origin) is { } retry && retry.DatacenterId == datacenterId && retry.VmId == vmId && retry.Action == action;

    /// <summary>Short number of the retried operation ("26A-42") read from a request; null if absent or unreadable.</summary>
    public static string? Note(string? retryOf) =>
        string.IsNullOrWhiteSpace(retryOf) || retryOf.Length > MaxNumberLength || OperationNumber.SearchKey(retryOf) is not { } key ? null : OperationNumber.ShortOf(key);

    /// <summary>Audit detail of the retry: that of the action, followed by "run again from operation 26A-42" when there is one.</summary>
    public static string? Detail(string? detail, string? note)
    {
        if (note is null)
            return detail;
        var retried = string.Format(CultureInfo.CurrentCulture, Messages.Operation_Retry_From, note);
        return string.IsNullOrEmpty(detail) ? retried : $"{detail}, {retried}";
    }
}
