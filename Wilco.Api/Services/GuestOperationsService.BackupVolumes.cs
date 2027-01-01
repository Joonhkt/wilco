using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     A backup of the VM seen up close: its content before restoring (read), its note and its protection, its deletion
///     (no. 16, backups outside PBS: PUT and DELETE /nodes/{n}/storage/{s}/content/{volid}, through the armed client, audited on success and failure).
/// </summary>
internal sealed partial class GuestOperationsService
{
    public async Task<BackupContentDto> GetBackupContentAsync(string datacenterId, int vmId, string volId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        await EnsureBackupShownAsync(datacenterId, vmId, volId, ct);
        // Only a backup of this VM, as the tab lists it: no reading another VM through its volume.
        var backup = (await GetBackupsAsync(datacenterId, vmId, ct)).Backups.FirstOrDefault(b => b.VolId == volId)
                     ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Restore_BackupNotFound, volId, context.Guest.Name));
        await EnsureBackupOwnedAsync(datacenterId, vmId, backup.Storage, volId, AuditActions.AccessDenied, ct);
        try
        {
            var text = await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"nodes/{Uri.EscapeDataString(context.Guest.Node)}/vzdump/extractconfig",
                new Dictionary<string, string?> { ["volume"] = volId }, ct);
            return BackupContentRules.Parse(text.ValueKind == JsonValueKind.String ? text.GetString() : null);
        }
        catch (ApiException ex)
        {
            return new BackupContentDto { Error = ex.Message };
        }
    }

    public async Task<OperationResult> UpdateBackupVolumeAsync(string datacenterId, int vmId, BackupVolumeRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var backup = await FileBackupAsync(context, request.VolId, ct);
        if (BackupVolumeRules.EditRefusal(backup, request) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.BackupVolumeEdit, ApiException.Validation(refusal));
        var storage = backup!.Storage;
        await EnsureBackupOwnedAsync(context, storage, request.VolId, AuditActions.BackupVolumeEdit, user, ct);
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Task_BackupVolumeEdit, DisplayFormatText(backup.Created), context.Guest.Name);
        var result = await ExecuteAsync(context, user, AuditActions.BackupVolumeEdit, title, BackupVolumeRules.Detail(request),
            client => client.PutAsync($"nodes/{Uri.EscapeDataString(context.Guest.Node)}/storage/{Uri.EscapeDataString(storage)}/content/{Uri.EscapeDataString(request.VolId)}",
                BackupVolumeRules.Form(request), ct), changesInventory: false, checkLock: false, ct: ct);
        backupLists.Invalidate(context.Datacenter.Id);
        return result;
    }

    public async Task<OperationResult> DeleteBackupVolumeAsync(string datacenterId, int vmId, string volId, string? confirmName, AppUser user, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var backup = await FileBackupAsync(context, volId, ct);
        if (BackupVolumeRules.DeleteRefusal(backup, confirmName, context.Guest.Name, vmId) is { } refusal)
            throw await RefusedAsync(context, user, AuditActions.BackupDelete, ApiException.Validation(refusal));
        var storage = backup!.Storage;
        await EnsureBackupOwnedAsync(context, storage, volId, AuditActions.BackupDelete, user, ct);
        var title = string.Format(CultureInfo.CurrentCulture, Messages.Task_BackupVolumeDelete, DisplayFormatText(backup.Created), context.Guest.Name);
        var result = await ExecuteAsync(context, user, AuditActions.BackupDelete, title, $"volume={volId}; stockage={storage}; taille={backup.Size}",
            client => client.DeleteAsync($"nodes/{Uri.EscapeDataString(context.Guest.Node)}/storage/{Uri.EscapeDataString(storage)}/content/{Uri.EscapeDataString(volId)}",
                ct: ct), changesInventory: false, checkLock: false, ct: ct);
        backupLists.Invalidate(context.Datacenter.Id);
        return result;
    }

    public async Task EnsureBackupOwnedAsync(string datacenterId, int vmId, string storage, string volId, string action, CancellationToken ct) =>
        await EnsureBackupOwnedAsync(await inventory.FindGuestAsync(datacenterId, vmId, ct), storage, volId, action,
            services.GetRequiredService<ICurrentUserAccessor>().Current, ct);

    private async Task EnsureBackupOwnedAsync(GuestContext context, string storage, string volId, string action, AppUser user, CancellationToken ct)
    {
        var sharing = await services.GetRequiredService<IPbsWriterService>().BackupStorageSharingAsync(context.Datacenter, storage, ct);
        if (sharing.Alone || await IsBackupProvenAsync(context, volId, ct))
            return;
        logger.LogWarning("Sauvegarde {Volume} non prouvée pour {Vm} ({Datacenter}) : stockage partagé {Shared}, datacenters illisibles {Unread}", volId,
            context.DisplayName, context.Datacenter.Name, sharing.Shared, string.Join(", ", sharing.Unread));
        throw await RefusedAsync(context, user, action,
            ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Backup_NotProvenOwn, storage, context.Guest.Name) + Unread(sharing)));
    }

    public async Task<bool> IsBackupProvenAsync(string datacenterId, int vmId, string volId, CancellationToken ct) =>
        await IsBackupProvenAsync(await inventory.FindGuestAsync(datacenterId, vmId, ct), volId, ct);

    private async Task<bool> IsBackupProvenAsync(GuestContext context, string volId, CancellationToken ct) =>
        BackupOriginRules.ProvenOwn(await BackupConfigTextAsync(context.Datacenter, context.Guest.Node, volId, ct), await clients.RawConfigAsync(context, ct));

    /// <summary>The backup re-read (fresh list) among those of the VM; null if it is no longer there.</summary>
    private async Task<BackupDto?> FileBackupAsync(GuestContext context, string volId, CancellationToken ct)
    {
        backupLists.Invalidate(context.Datacenter.Id);
        await EnsureBackupShownAsync(context.Datacenter.Id, context.Guest.VmId, volId, ct);
        return (await GetBackupsAsync(context.Datacenter.Id, context.Guest.VmId, ct)).Backups.FirstOrDefault(b => b.VolId == volId);
    }

    private string DisplayFormatText(DateTimeOffset at) =>
        TimeZoneInfo.ConvertTime(at, time.LocalTimeZone).ToString("dd/MM HH:mm", CultureInfo.CurrentCulture);
}
