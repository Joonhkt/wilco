using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>Converts a stopped VM into a template (POST …/template, "Prepare a template…"); audited, task tracked.</summary>
    Task<OperationResult> ConvertToTemplateAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     "Convert to template" of the VM page: VM (not a container), really stopped, not already a template, name
    ///     (or number) retyped because there is no way back; then the same conversion, audited, task tracked, under arming veto.
    /// </summary>
    Task<OperationResult> ConvertGuestToTemplateAsync(string datacenterId, int vmId, string confirmName, AppUser user, CancellationToken ct);
}

internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> ConvertToTemplateAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type != GuestType.Qemu)
            throw await RefusedAsync(context, user, AuditActions.TemplateConvert,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_QemuOnly, context.DisplayName)));
        // Proxmox refuses (synchronous 500 "unable to create template, because VM contains snapshots"): clear message before the call.
        if ((await ReadSnapshotsAsync(context, ct)).Count > 0)
            throw await RefusedAsync(context, user, AuditActions.TemplateConvert,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_TemplateHasSnapshots, context.DisplayName)));
        var result = await ExecuteAsync(context, user, AuditActions.TemplateConvert,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_TemplateConvert, context.Guest.Name), context.DisplayName,
            client => client.PostAsync($"{context.Path}/template", ct: ct), ct: ct);
        if (result.Upid is { } upid)
            _ = NoteTemplatedWhenDoneAsync(context.Datacenter.Id, context.Guest.VmId, upid);
        return result;
    }

    /// <summary>
    ///     Conversion finished successfully: the page shows a template right away. The Proxmox cluster list keeps the VM "stopped"
    ///     for up to a minute; without this the page kept Start, Shut down and Restart.
    /// </summary>
    private async Task NoteTemplatedWhenDoneAsync(string datacenterId, int vmId, string upid)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            if ((await tracker.WaitAsync(upid, limit.Token)).State is not (TaskState.Ok or TaskState.Warning))
                return;
            inventory.NoteTemplated(datacenterId, vmId);
            await notifier.InventoryChangedAsync(datacenterId);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ApiException or InvalidOperationException)
        {
            logger.LogDebug("Conversion en modèle de {VmId} : fin non suivie ({Message})", vmId, ex.Message);
        }
    }

    public async Task<OperationResult> ConvertGuestToTemplateAsync(string datacenterId, int vmId, string confirmName, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
        EnsureConfirmed(context, confirmName);
        if (context.Guest.IsTemplate)
            throw await RefusedAsync(context, user, AuditActions.TemplateConvert,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_AlreadyTemplate, context.DisplayName)));
        if (!context.Guest.IsStopped)
            throw await RefusedAsync(context, user, AuditActions.TemplateConvert,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_TemplateNeedsStop, context.DisplayName)));
        return await ConvertToTemplateAsync(datacenterId, vmId, user, ct);
    }
}
