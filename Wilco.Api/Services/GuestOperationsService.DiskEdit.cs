using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Disks of a VM, page › Resources: settings of a disk (no. 93), detaching that keeps the volume (no. 94),
///     attaching an unused volume (no. 95), boot order (no. 96), cloud-init drive (no. 98). Everything goes through <c>PUT …/config</c>.
/// </summary>
internal sealed partial class GuestOperationsService
{
    private async Task<(GuestContext Context, IReadOnlyDictionary<string, string> Raw, GuestConfig Config)> ReadQemuConfigAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (context.Guest.Type != GuestType.Qemu)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Error_Guest_QemuOnly, context.DisplayName));
        var raw = await clients.RawConfigAsync(context, ct);
        return (context, raw, GuestConfigParser.Parse(context.Guest.Type, raw));
    }

    /// <summary>The configuration is still the one the window showed; otherwise a refusal, audited, before any write.</summary>
    private async Task EnsureShownConfigAsync(GuestContext context, IReadOnlyDictionary<string, string> raw, string? shown, AppUser user, string auditAction)
    {
        if (!string.IsNullOrEmpty(shown) && !string.Equals(shown, GuestLockRules.ConfigVersion(raw), StringComparison.Ordinal))
            throw await RefusedAsync(context, user, auditAction, ApiException.Conflict(Messages.Error_Config_Changed));
    }

    /// <summary>
    ///     Lines built from the configuration just read (<paramref name="raw" />), written with its digest: Proxmox refuses them if the
    ///     configuration changed in between, said clearly.
    /// </summary>
    private async Task<OperationResult> WriteFromReadingAsync(GuestContext context, AppUser user, string auditAction, string description, string details,
        IReadOnlyDictionary<string, string> raw, Dictionary<string, string?> form, CancellationToken ct)
    {
        if (raw.GetValueOrDefault("digest") is { Length: > 0 } digest)
            form["digest"] = digest;
        try
        {
            return await ExecuteAsync(context, user, auditAction, description, details, client => client.PutAsync($"{context.Path}/config", form, ct), ct: ct);
        }
        catch (ApiException ex) when (ex.Message.Contains("detected modified configuration", StringComparison.OrdinalIgnoreCase))
        {
            throw ApiException.Conflict(Messages.Error_Config_Changed);
        }
    }

    public async Task<OperationResult> UpdateDiskAsync(string datacenterId, int vmId, UpdateDiskRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.DiskKey(request.Disk) is { } keyError)
            throw ApiException.Validation(keyError);
        var (context, raw, config) = await ReadQemuConfigAsync(datacenterId, vmId, ct);
        var disk = config.Disks.FirstOrDefault(d => d.Key == request.Disk)
                   ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotFound, request.Disk));
        if (!DiskEditRules.IsShown(disk, request.ShownVolume))
            throw await RefusedAsync(context, user, AuditActions.EditDisk, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Disk_ShownChanged, disk.Key)));
        await EnsureShownConfigAsync(context, raw, request.ShownConfig, user, AuditActions.EditDisk);
        if (!DiskEditRules.IsEditable(disk) || context.Guest.IsTemplate)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Disk_NotEditable, disk.Key));
        if (DiskEditRules.Refusal(request, raw.GetValueOrDefault("scsihw")) is { } refusal)
            throw ApiException.Validation(refusal);
        if (DiskEditRules.Unchanged(disk, request))
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        var value = DiskEditRules.Value(raw[disk.Key], request);
        return await WriteFromReadingAsync(context, user, AuditActions.EditDisk,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_EditDisk, context.Guest.Name, disk.Key), $"{disk.Key} = {value}",
            raw, new Dictionary<string, string?> { [disk.Key] = value }, ct);
    }

    /// <summary>
    ///     "Detach" (no. 94): the volume stays on its storage, the key becomes unusedN (<c>delete=</c> without destruction). The disk leaves
    ///     the boot order in the same write: refused (protected VM), nothing has changed. Destruction is a separate action ("Delete the disk").
    /// </summary>
    public async Task<OperationResult> DetachDiskAsync(string datacenterId, int vmId, DetachDiskRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.DiskKey(request.Disk) is { } keyError)
            throw ApiException.Validation(keyError);
        var (context, raw, config) = await ReadQemuConfigAsync(datacenterId, vmId, ct);
        var disk = config.Disks.FirstOrDefault(d => d.Key == request.Disk)
                   ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotFound, request.Disk));
        if (!DiskEditRules.IsShown(disk, request.ShownVolume))
            throw await RefusedAsync(context, user, AuditActions.DetachDisk, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Disk_ShownChanged, disk.Key)));
        await EnsureShownConfigAsync(context, raw, request.ShownConfig, user, AuditActions.DetachDisk);
        if (!DiskEditRules.IsDetachable(disk) || context.Guest.IsTemplate)
            throw await RefusedAsync(context, user, AuditActions.DetachDisk, ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Disk_NotRemovable, disk.Key)));
        var boot = raw.GetValueOrDefault("boot");
        var newBoot = BootOrderRules.WithoutDevice(boot, disk.Key);
        var form = new Dictionary<string, string?> { ["delete"] = disk.Key };
        if (!string.Equals(newBoot, boot ?? "", StringComparison.Ordinal))
            form["boot"] = newBoot;
        return await WriteFromReadingAsync(context, user, AuditActions.DetachDisk,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_DetachDisk, context.Guest.Name, disk.Key, disk.Storage), $"{disk.Key} = {disk.VolumeId}", raw, form, ct);
    }

    /// <summary>"Attach" (no. 95): an unused volume (unusedN) taken back on a free bus and slot, its options kept.</summary>
    public async Task<OperationResult> AttachDiskAsync(string datacenterId, int vmId, AttachDiskRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.DiskKey(request.Unused) is { } keyError)
            throw ApiException.Validation(keyError);
        if (!DiskEditRules.Buses.Contains(request.Bus ?? "", StringComparer.Ordinal))
            throw ApiException.Validation(Messages.Validation_DiskBus);
        var (context, raw, config) = await ReadQemuConfigAsync(datacenterId, vmId, ct);
        var unused = config.Disks.FirstOrDefault(d => d.IsUnused && d.Key == request.Unused)
                     ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_NotFound, request.Unused));
        if (!DiskEditRules.IsShown(unused, request.ShownVolume))
            throw await RefusedAsync(context, user, AuditActions.AttachDisk, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Disk_ShownChanged, unused.Key)));
        await EnsureShownConfigAsync(context, raw, request.ShownConfig, user, AuditActions.AttachDisk);
        if (context.Guest.IsTemplate)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Disk_TemplateNotRemovable, unused.Key));
        var slot = string.IsNullOrEmpty(request.Slot) ? DiskEditRules.FirstFreeSlot(request.Bus!, raw.Keys) : request.Slot;
        if (slot is null)
            throw ApiException.Conflict(Messages.Disk_NoFreeSlot);
        if (!DiskEditRules.IsSlot(slot) || DiskEditRules.Bus(slot) != request.Bus)
            throw ApiException.Validation(Messages.Validation_DiskKey);
        if (raw.ContainsKey(slot))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Disk_SlotTaken, slot));
        // A volume already carried by an active disk is not attached a second time (two disks on the same volume corrupt the data).
        if (config.Disks.Any(d => !d.IsUnused && string.Equals(d.VolumeId, unused.VolumeId, StringComparison.Ordinal)))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Disk_AlreadyAttached, unused.VolumeId));
        var value = raw[unused.Key];
        return await WriteFromReadingAsync(context, user, AuditActions.AttachDisk,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_AttachDisk, context.Guest.Name, unused.VolumeId, slot), $"{slot} = {value}",
            raw, new Dictionary<string, string?> { [slot] = value }, ct);
    }

    /// <summary>"Boot order" (no. 96): <c>boot: order=…</c> with the ticked devices, in the dragged order; the other options of the key stay.</summary>
    public async Task<OperationResult> SetBootOrderAsync(string datacenterId, int vmId, BootOrderRequest request, AppUser user, CancellationToken ct)
    {
        var (context, raw, config) = await ReadQemuConfigAsync(datacenterId, vmId, ct);
        await EnsureShownConfigAsync(context, raw, request.ShownConfig, user, AuditActions.BootOrder);
        if (BootOrderRules.Refusal(request.Order, BootOrderRules.Items(raw.GetValueOrDefault("boot"), config.Disks, config.Networks)) is { } refusal)
            throw ApiException.Validation(refusal);
        var boot = raw.GetValueOrDefault("boot");
        var value = BootOrderRules.WithOrder(boot, request.Order);
        if (string.Equals(value, boot, StringComparison.Ordinal) || BootOrderRules.Order(boot).SequenceEqual(request.Order, StringComparer.Ordinal))
            throw ApiException.Validation(Messages.Validation_NothingToChange);
        return await WriteFromReadingAsync(context, user, AuditActions.BootOrder,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_BootOrder, context.Guest.Name), $"boot = {value}",
            raw, new Dictionary<string, string?> { ["boot"] = value }, ct);
    }

    /// <summary>"Add a cloud-init drive" (no. 98): <c>ide0: &lt;storage&gt;:cloudinit</c> (4 MiB, created empty), on the first free ide; its
    /// fields are set in "Cloud-init".</summary>
    public async Task<OperationResult> AddCloudInitDriveAsync(string datacenterId, int vmId, AddCloudInitDriveRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.StorageId(request.Storage) is { } error)
            throw ApiException.Validation(error);
        if (request.Bus is not (null or "" or "ide" or "sata"))
            throw ApiException.Validation(Messages.Validation_DiskBus);
        var (context, raw, config) = await ReadQemuConfigAsync(datacenterId, vmId, ct);
        if (context.Guest.IsTemplate)
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Disk_TemplateNotRemovable, "cloud-init"));
        if (config.Disks.Any(d => d.IsCloudInit))
            throw ApiException.Conflict(Messages.CloudInit_DriveExists);
        var storage = (await ReadDiskStoragesAsync(context, ct)).FirstOrDefault(s => s.Storage == request.Storage)
                      ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Error_Disk_StorageUnavailable, request.Storage, context.Guest.Node));
        var key = DiskEditRules.CloudInitKey(raw.Keys, request.Bus) ?? throw ApiException.Conflict(Messages.Disk_NoFreeSlot);
        var value = $"{storage.Storage}:cloudinit";
        return await WriteFromReadingAsync(context, user, AuditActions.AddCloudInitDrive,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_AddCloudInitDrive, context.Guest.Name, key, storage.Storage), $"{key} = {value}",
            raw, new Dictionary<string, string?> { [key] = value }, ct);
    }
}
