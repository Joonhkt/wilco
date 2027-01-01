using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Writes: configuration of a VM": startup, agent, CPU, I/O, network cards, note, tags, pool, protection, template,
///     CD, disks, boot order, cloud-init drive, options of a container. Each tool mirrors an action of GuestsController
///     (<see cref="McpMirrorAttribute" />), its body checks (storage, network, ISO, pool), its arming, and calls the same service.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class EcrVm1McpTools(
    InfraMcpGate gate,
    IGuestOperationsService guests,
    IGuestLockWaiter locks,
    IInfraScope scope,
    IAccessContext access,
    IResourceScope resources,
    ILogger<EcrVm1McpTools> logger) : EcrVmMcpBase(gate, locks, logger)
{
    private const string DiskKey = "Disk key (scsi0, virtio1, ide2, unused0...; see get_guest).";
    private const string NicKey = "Card key: net0, net1... (see get_guest).";

    [McpServerTool(Name = "set_guest_onboot", Title = "Set start at boot", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Start or not a VM or container when its node boots, like the Start at boot switch of the VM sheet." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetOnbootAsync))]
    public Task<string> SetGuestOnbootAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("true: started at node boot.")] bool enabled, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.GuestStartup, AuditActions.SetOnboot,
            (guest, user, token) => guests.SetOnbootAsync(guest.Datacenter.Id, vmId, enabled, user, token), guest => Format(Messages.Mcp_EcrVm_Onboot, guest), ct);

    [McpServerTool(Name = "set_guest_startup", Title = "Set start-up order", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Start-up order, delay after start and shutdown timeout of a VM or container (see get_guest_startup). Each value omitted is " +
                 "cleared; pass the current ones to keep them." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetStartupAsync))]
    public Task<string> SetGuestStartupAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Start-up order (lower first).")] [Range(0, 100_000)] int? order = null,
        [Description("Seconds to wait after the start before the next one.")] [Range(0, StartupRules.MaxDelay)] int? up = null,
        [Description("Shutdown timeout in seconds.")] [Range(0, StartupRules.MaxDelay)] int? down = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.GuestStartup, AuditActions.SetStartup,
            (guest, user, token) => guests.SetStartupAsync(guest.Datacenter.Id, vmId, new GuestStartupRequest { Order = order, Up = up, Down = down }, user, token),
            guest => Format(Messages.Mcp_EcrVm_Startup, guest), ct);

    [McpServerTool(Name = "set_guest_agent", Title = "Set the QEMU agent option", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Enable or disable the QEMU guest agent option of a VM (its other agent settings kept); applied at the next start." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetAgentAsync))]
    public Task<string> SetGuestAgentAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("true: agent enabled.")] bool enabled, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.GuestAgent, AuditActions.SetAgent,
            (guest, user, token) => guests.SetAgentAsync(guest.Datacenter.Id, vmId, enabled, user, token), guest => Format(Messages.Mcp_EcrVm_Agent, guest), ct);

    [McpServerTool(Name = "set_guest_cpu_type", Title = "Change the CPU type", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the CPU type of a VM to one accepted by every node (see get_guest_cpu_type); applied at the next start." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetCpuTypeAsync))]
    public Task<string> SetGuestCpuTypeAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("CPU type, e.g. x86-64-v2-AES or host.")] [Required] [MaxLength(64)] string cpuType, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.CpuType, AuditActions.SetCpuType,
            (guest, user, token) => guests.SetCpuTypeAsync(guest.Datacenter.Id, vmId, cpuType.Trim(), user, token), guest => Format(Messages.Mcp_EcrVm_CpuType, guest), ct);

    [McpServerTool(Name = "set_guest_io_limits", Title = "Cap the I/O of a disk", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Cap the read and write rate (MB/s) and IOPS of one VM disk, live (see get_guest_io_limits). Each value omitted is removed: " +
                 "all omitted lifts the caps." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetIoLimitsAsync))]
    public Task<string> SetGuestIoLimitsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(DiskKey)] [Required] [MaxLength(16)] string disk,
        [Description("Read MB/s.")] [Range(1, long.MaxValue)] long? mbpsRead = null,
        [Description("Write MB/s.")] [Range(1, long.MaxValue)] long? mbpsWrite = null,
        [Description("Read IOPS.")] [Range(1, long.MaxValue)] long? iopsRead = null,
        [Description("Write IOPS.")] [Range(1, long.MaxValue)] long? iopsWrite = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.IoLimits, AuditActions.GuestIoLimit,
            (guest, user, token) => guests.SetIoLimitsAsync(guest.Datacenter.Id, vmId, new GuestIoLimitsRequest
            {
                Disks = [new GuestDiskIoLimit { Disk = disk.Trim(), Limits = new IoLimitsDto { MbpsRead = mbpsRead, MbpsWrite = mbpsWrite, IopsRead = iopsRead, IopsWrite = iopsWrite } }]
            }, user, token), guest => Format(Messages.Mcp_EcrVm_IoLimits, guest), ct);

    [McpServerTool(Name = "set_guest_nic_link", Title = "Connect or disconnect a card", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Connect or disconnect a network card of a VM or container (link_down), the rest of its line kept. Disconnecting cuts " +
                 "its network." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetNicLinkAsync))]
    public Task<string> SetGuestNicLinkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(NicKey)] [Required] [RegularExpression("^net[0-9]{1,2}$")] string nic,
        [Description("true: connected; false: disconnected.")] bool connected, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.NicLink, AuditActions.GuestNicLink,
            (guest, user, token) => guests.SetNicLinkAsync(guest.Datacenter.Id, vmId, nic, connected, user, token), guest => Format(Messages.Mcp_EcrVm_Card, guest, nic), ct);

    [McpServerTool(Name = "revert_guest_pending_config", Title = "Revert a pending change", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Keep the current value of a configuration change still pending (waiting for a restart), like Keep current of the Reboot " +
                 "window. See get_guest for the pending keys." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.RevertPendingConfigAsync))]
    public Task<string> RevertGuestPendingConfigAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Pending configuration key (memory, cores, net0...).")] [Required] [MaxLength(64)] string key, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.PendingRevert, AuditActions.PendingRevert,
            (guest, user, token) => guests.RevertPendingConfigAsync(guest.Datacenter.Id, vmId, key.Trim(), user, token),
            guest => Format(Messages.Mcp_EcrVm_PendingRevert, guest, key.Trim()), ct);

    [McpServerTool(Name = "set_guest_notes", Title = "Write the note of a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Write, change or remove (empty text) the note (Proxmox description) of a VM or container." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetNotesAsync))]
    public Task<string> SetGuestNotesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Note text (Markdown); empty or omitted removes it.")] [MaxLength(Entities.Validation.ProxmoxValidator.MaxGuestNotesLength)] string? notes = null,
        CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Notes, AuditActions.GuestNotes,
            (guest, user, token) => guests.SetNotesAsync(guest.Datacenter.Id, vmId, notes ?? "", user, token), guest => Format(Messages.Mcp_EcrVm_Notes, guest), ct);

    [McpServerTool(Name = "set_guest_tags", Title = "Set the tags of a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Replace the tags of a VM or container (see get_guest_pool_tags_options for the existing ones); an empty list removes them." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetTagsAsync))]
    public Task<string> SetGuestTagsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Tags: lowercase letters, digits and - _ + . ; empty removes all.")] [MaxLength(64)] string[]? tags = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Tags, AuditActions.GuestTags,
            (guest, user, token) => guests.SetTagsAsync(guest.Datacenter.Id, vmId, [.. (tags ?? []).Select(t => t?.Trim() ?? "")], user, token),
            guest => Format(Messages.Mcp_EcrVm_Tags, guest), ct);

    [McpServerTool(Name = "set_guest_pool", Title = "Move a VM to a pool", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Move a VM or container to a Proxmox pool, or out of any pool (empty). The right must cover the pool itself; leaving every " +
                 "pool needs the whole datacenter." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetPoolAsync))]
    public Task<string> SetGuestPoolAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Pool name (see get_guest_pool_tags_options); empty or omitted: out of any pool.")] [MaxLength(64)] string? pool = null,
        CancellationToken ct = default)
    {
        var wanted = (pool ?? "").Trim();
        return OperationAsync(datacenter, vmId, TokenArmingRules.GuestPool, AuditActions.GuestPool,
            (guest, user, token) => guests.SetPoolAsync(guest.Datacenter.Id, vmId, wanted, user, token), guest => Format(Messages.Mcp_EcrVm_Pool, guest), ct,
            before: guest =>
            {
                // Like the action: empty, the VM would leave the scope of a person limited to pools (whole datacenter required); a pool: the
                // right must bear on this pool itself (or the datacenter), never only on the VM.
                var dcId = guest.Datacenter.Id;
                var configure = access.Scope(Capabilities.VmConfig);
                if (!scope.FunctionsOnGuest(dcId, vmId, wanted.Length > 0 ? wanted : null).Contains(Capabilities.VmConfig, StringComparer.Ordinal)
                    || (wanted.Length == 0 ? !configure.CoversDatacenter(dcId) : !configure.CoversPool(dcId, wanted)))
                    throw ApiException.Forbidden(Messages.Error_Pool_Scope);
                return Task.CompletedTask;
            });
    }

    [McpServerTool(Name = "set_guest_protection", Title = "Protect a VM", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set or lift the Proxmox protection of a VM or container (a protected one cannot be deleted nor its disks removed)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetProtectionAsync))]
    public Task<string> SetGuestProtectionAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("true: protected; false: protection lifted.")] bool protect, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Protection, AuditActions.GuestProtection,
            (guest, user, token) => guests.SetProtectionAsync(guest.Datacenter.Id, vmId, protect, user, token), guest => Format(Messages.Mcp_EcrVm_Protection, guest), ct);

    [McpServerTool(Name = "convert_guest_to_template", Title = "Convert a VM to a template", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Convert a stopped VM or container to a template, for cloning. Cannot be undone: ask the user to type the VM name and pass " +
                 "it as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.ConvertToTemplateAsync))]
    public Task<string> ConvertGuestToTemplateAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.Template, AuditActions.TemplateConvert,
            (guest, user, token) => guests.ConvertGuestToTemplateAsync(guest.Datacenter.Id, vmId, confirmName.Trim(), user, token),
            guest => Format(Messages.Mcp_EcrVm_Template, guest), ct, before: guest => Confirm(guest, confirmName));

    [McpServerTool(Name = "set_guest_cdrom", Title = "Insert or eject a CD", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Insert an ISO in a VM (first empty CD drive, else a SCSI drive added live; see get_guest_iso_choices), or eject (iso omitted): " +
                 "every CD, or only one ISO." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetCdromAsync))]
    public Task<string> SetGuestCdromAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("ISO volume to insert (local:iso/debian.iso); omit to eject.")] [MaxLength(256)] string? iso = null,
        [Description("Insert: replace the ISO of the first loaded drive instead of adding one.")] bool replace = false,
        [Description("Insert: boot on this drive at the next start.")] bool boot = false,
        [Description("Eject: only this ISO volume; omit for every CD.")] [MaxLength(256)] string? only = null, CancellationToken ct = default)
    {
        var request = new GuestCdromRequest { Iso = TextRules.NullIfBlank(iso), Replace = replace, Boot = boot, Only = TextRules.NullIfBlank(only) };
        return OperationAsync(datacenter, vmId, TokenArmingRules.Cdrom, AuditActions.Cdrom,
            (guest, user, token) => guests.SetCdromAsync(guest.Datacenter.Id, vmId, request, user, token), guest => Format(Messages.Mcp_EcrVm_Cdrom, guest), ct,
            before: guest => request.Iso is { } volume ? resources.EnsureIsoAsync(Capabilities.VmConfig, guest.Datacenter.Id, volume, ct) : Task.CompletedTask);
    }

    [McpServerTool(Name = "remove_guest_disk", Title = "Delete a disk", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a disk of a VM or container (or an unused volume): its data is destroyed. Ask the user to type the disk key and " +
                 "pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.RemoveDiskAsync))]
    public Task<string> RemoveGuestDiskAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(DiskKey)] [Required] [MaxLength(16)] string disk,
        [Description("The disk key, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(16)] string confirmName,
        CancellationToken ct = default)
    {
        string? volume = null;
        return OperationAsync(datacenter, vmId, TokenArmingRules.RemoveDisk, AuditActions.RemoveDisk,
            (guest, user, token) => guests.RemoveDiskAsync(guest.Datacenter.Id, vmId,
                new RemoveDiskRequest { Disk = disk.Trim(), ConfirmName = confirmName.Trim(), ShownVolume = volume }, user, token),
            guest => Format(Messages.Mcp_EcrVm_RemoveDisk, guest, disk.Trim()), ct, before: async guest => volume = await VolumeAsync(guest, disk, ct),
            refusal: KeyRefusal(disk, confirmName));
    }

    /// <summary>Volume under this key when the tool is called: after a wait (arming, VM busy), another volume there is refused.</summary>
    private async Task<string?> VolumeAsync(GuestContext guest, string disk, CancellationToken ct) =>
        (await guests.GetDetailAsync(guest.Datacenter.Id, guest.Guest.VmId, false, ct)).Disks.FirstOrDefault(d => d.Key == disk.Trim())?.VolumeId;

    [McpServerTool(Name = "update_guest_disk", Title = "Change a disk", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the options of a VM disk: cache, discard, SSD, IO thread, async I/O, backup; the rest of its line kept. Each value " +
                 "omitted keeps the current one, like the window." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.UpdateDiskAsync))]
    public Task<string> UpdateGuestDiskAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(DiskKey)] [Required] [MaxLength(16)] string disk,
        [Description("Cache: none, writethrough, writeback, unsafe, directsync; empty: default.")] [MaxLength(16)] string? cache = null,
        [Description("Async I/O: native, threads, io_uring; empty: default.")] [MaxLength(16)] string? aio = null,
        [Description("Discard (trim).")] bool? discard = null,
        [Description("Present as an SSD.")] bool? ssd = null,
        [Description("IO thread.")] bool? ioThread = null,
        [Description("Included in backups.")] bool? backup = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.EditDisk, AuditActions.EditDisk, async (guest, user, token) =>
            {
                var current = (await guests.GetDetailAsync(guest.Datacenter.Id, vmId, false, token)).Disks.FirstOrDefault(d => d.Key == disk.Trim())
                              ?? throw ApiException.NotFound(string.Format(C, Messages.Error_Disk_NotFound, disk.Trim()));
                return await guests.UpdateDiskAsync(guest.Datacenter.Id, vmId,
                    InfraMcpRules.DiskEdit(DiskEditRules.Current(current), cache, aio, discard, ssd, ioThread, backup), user, token);
            },
            guest => Format(Messages.Mcp_EcrVm_Disk, guest, disk.Trim()), ct);

    [McpServerTool(Name = "detach_guest_disk", Title = "Detach a disk", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Detach a disk from a VM without destroying it: the volume stays as unusedN (attach_guest_disk puts it back)." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.DetachDiskAsync))]
    public Task<string> DetachGuestDiskAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(DiskKey)] [Required] [MaxLength(16)] string disk, CancellationToken ct = default)
    {
        string? volume = null;
        return OperationAsync(datacenter, vmId, TokenArmingRules.DetachDisk, AuditActions.DetachDisk,
            (guest, user, token) => guests.DetachDiskAsync(guest.Datacenter.Id, vmId, new DetachDiskRequest { Disk = disk.Trim(), ShownVolume = volume }, user, token),
            guest => Format(Messages.Mcp_EcrVm_DetachDisk, guest, disk.Trim()), ct, before: async guest => volume = await VolumeAsync(guest, disk, ct));
    }

    [McpServerTool(Name = "attach_guest_disk", Title = "Attach an unused volume", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Attach an unused volume (unusedN) of a VM on a bus and slot, its options kept." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.AttachDiskAsync))]
    public Task<string> AttachGuestDiskAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Unused key: unused0, unused1...")] [Required] [RegularExpression("^unused[0-9]{1,3}$")] string unused,
        [Description("Bus: scsi (default), virtio, sata or ide.")] [AllowedValues("scsi", "virtio", "sata", "ide")] string bus = "scsi",
        [Description("Slot number on the bus; omit for the first free one.")] [MaxLength(4)] string? slot = null, CancellationToken ct = default)
    {
        string? volume = null;
        return OperationAsync(datacenter, vmId, TokenArmingRules.AttachDisk, AuditActions.AttachDisk,
            (guest, user, token) => guests.AttachDiskAsync(guest.Datacenter.Id, vmId,
                new AttachDiskRequest { Unused = unused, Bus = bus, Slot = TextRules.NullIfBlank(slot), ShownVolume = volume }, user, token),
            guest => Format(Messages.Mcp_EcrVm_AttachDisk, guest, unused), ct, before: async guest => volume = await VolumeAsync(guest, unused, ct));
    }

    [McpServerTool(Name = "set_guest_boot_order", Title = "Set the boot order", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Set the boot order of a VM: the disks, drives and cards to boot from, first first; those left out are not booted." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.SetBootOrderAsync))]
    public Task<string> SetGuestBootOrderAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Device keys in boot order, e.g. scsi0, ide2, net0.")] [Required] [MinLength(1)] [MaxLength(32)] string[] order, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.BootOrder, AuditActions.BootOrder,
            (guest, user, token) => guests.SetBootOrderAsync(guest.Datacenter.Id, vmId, new BootOrderRequest { Order = [.. order.Select(o => o?.Trim() ?? "")] }, user, token),
            guest => Format(Messages.Mcp_EcrVm_BootOrder, guest), ct);

    [McpServerTool(Name = "add_guest_cloud_init_drive", Title = "Add a cloud-init drive", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add an empty cloud-init drive to a VM, on a storage of its node." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.AddCloudInitDriveAsync))]
    public Task<string> AddGuestCloudInitDriveAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Storage of the VM's node (see get_guest_disk_storages).")] [Required] [MaxLength(64)] string storage,
        [Description("Bus: ide (default), scsi or sata.")] [AllowedValues("ide", "scsi", "sata")] string? bus = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.CloudInitDrive, AuditActions.AddCloudInitDrive,
            (guest, user, token) => guests.AddCloudInitDriveAsync(guest.Datacenter.Id, vmId, new AddCloudInitDriveRequest { Storage = storage.Trim(), Bus = bus }, user, token),
            guest => Format(Messages.Mcp_EcrVm_CloudInitDrive, guest), ct,
            before: guest => resources.EnsureStorageAsync(Capabilities.VmConfig, guest.Datacenter.Id, storage.Trim(), ct));

    [McpServerTool(Name = "update_guest_network", Title = "Change a network card", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change a network card of a VM or container: network, VLAN, model, MAC, rate, MTU, firewall. Omitted values are kept; 0 " +
                 "removes the VLAN, rate or MTU." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.UpdateNetworkAsync))]
    public Task<string> UpdateGuestNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(NicKey)] [Required] [RegularExpression("^net[0-9]{1,2}$")] string nic,
        [Description("Bridge or VNet (see get_guest_network_choices).")] [MaxLength(64)] string? bridge = null,
        [Description("VLAN tag 1 to 4094; 0 removes it.")] [Range(0, 4094)] int? vlan = null,
        [Description("VM only: virtio, e1000, vmxnet3 or rtl8139.")] [MaxLength(16)] string? model = null,
        [Description("MAC address.")] [MaxLength(17)] string? mac = null,
        [Description("Rate limit in MB/s; 0 removes it.")] [Range(0, 100_000)] int? rateMbps = null,
        [Description("MTU; 0 removes it.")] [Range(0, 65_520)] int? mtu = null,
        [Description("Proxmox firewall on the card.")] bool? firewall = null, CancellationToken ct = default)
    {
        UpdateNetworkRequest? request = null;
        return OperationAsync(datacenter, vmId, TokenArmingRules.EditNetwork, AuditActions.NetworkEdit,
            (guest, user, token) => guests.UpdateNetworkAsync(guest.Datacenter.Id, vmId, nic, request!, user, token), guest => Format(Messages.Mcp_EcrVm_Card, guest, nic), ct,
            before: async guest =>
            {
                // Like the window: the current card first, then what changes; the wanted bridge and VLAN go through the network scope.
                var current = (await guests.GetDetailAsync(guest.Datacenter.Id, vmId, false, ct)).Networks.FirstOrDefault(n => n.Key == nic)
                              ?? throw new McpException(string.Format(C, Messages.Network_NotFound, nic));
                request = InfraMcpRules.NetworkEdit(current, bridge, vlan, model, mac, rateMbps, mtu, firewall);
                await resources.EnsureNetworkAsync(Capabilities.VmConfig, guest.Datacenter.Id, request.Bridge, request.VlanTag, ct);
            });
    }

    [McpServerTool(Name = "remove_guest_network", Title = "Remove a network card", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a network card of a VM or container (and the cloud-init IP of that card): its network is cut. Ask the user to type the " +
                 "card key and pass it as confirmName." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.RemoveNetworkAsync))]
    public Task<string> RemoveGuestNetworkAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(NicKey)] [Required] [RegularExpression("^net[0-9]{1,2}$")] string nic,
        [Description("The card key, typed by the user to confirm (never filled in by you).")] [Required] [MaxLength(16)] string confirmName,
        CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.RemoveNetwork, AuditActions.NetworkRemove,
            (guest, user, token) => guests.RemoveNetworkAsync(guest.Datacenter.Id, vmId, nic, user, token), guest => Format(Messages.Mcp_EcrVm_RemoveNetwork, guest, nic), ct,
            refusal: KeyRefusal(nic, confirmName));

    [McpServerTool(Name = "update_guest_container_options", Title = "Change container options", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Change the options of a container: swap, DNS, search domain, IPv6 of net0, features (nesting, keyctl, fuse, nfs), console. " +
                 "Omitted values are kept." + Arming)]
    [McpMirror(typeof(GuestsController), nameof(GuestsController.UpdateContainerOptionsAsync))]
    public Task<string> UpdateGuestContainerOptionsAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(Vm)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description("Swap in MiB.")] [Range(0, 1_048_576)] int? swapMb = null,
        [Description("DNS servers (1 to 3 IPs); empty: those of the host.")] [MaxLength(128)] string? nameserver = null,
        [Description("Search domain; empty: that of the host.")] [MaxLength(253)] string? searchdomain = null,
        [Description("IPv6 of net0: none, dhcp, auto or static; omit to keep.")] [AllowedValues("none", "dhcp", "auto", "static")] string? ip6Mode = null,
        [Description("Static IPv6 in CIDR (mode static).")] [MaxLength(64)] string? ip6Address = null,
        [Description("IPv6 gateway (mode static).")] [MaxLength(64)] string? ip6Gateway = null,
        [Description("Features to have: nesting, keyctl, fuse, nfs; empty list: none.")] [MaxLength(4)] string[]? features = null,
        [Description("Console: tty, console or shell.")] [AllowedValues("tty", "console", "shell")] string? console = null, CancellationToken ct = default) =>
        OperationAsync(datacenter, vmId, TokenArmingRules.ContainerOptions, AuditActions.ContainerOptions, async (guest, user, token) =>
            {
                var current = (await guests.GetDetailAsync(guest.Datacenter.Id, vmId, false, token)).Container
                              ?? throw ApiException.Validation(Messages.Container_OnlyContainer);
                return await guests.UpdateContainerOptionsAsync(guest.Datacenter.Id, vmId,
                    InfraMcpRules.ContainerOptionsEdit(current, swapMb, nameserver, searchdomain, ip6Mode, ip6Address, ip6Gateway, features, console), user, token);
            },
            guest => Format(Messages.Mcp_EcrVm_ContainerOptions, guest), ct);
}
