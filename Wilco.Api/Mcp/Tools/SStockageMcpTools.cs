using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Services;
using static Wilco.Api.Mcp.Tools.SensitiveMcpSteps;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive actions: storage": add, modify, remove and purge a storage of the datacenter, and read the shares
///     of an SMB server. Each tool takes over the checks of its API action (<see cref="McpMirrorAttribute" />), then the arming as on
///     screen (storage named in the request) and the same service. Passwords, keyring and encryption key: write-only, never
///     returned or logged; the key that Proxmox generates is never handed to an agent (the tool refuses).
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class SStockageMcpTools(
    InfraMcpGate gate,
    IInventoryService inventory,
    IStorageAddService adds,
    IStorageEditService edits,
    IStoragePurgeService purges,
    ILogger<SStockageMcpTools> logger)
{
    private const string Dc = InfraMcpTools.DatacenterHelp;
    private const string Arming = InfraMcpGestures.Arming;
    private const string Typed = "The exact storage id, typed by the user to confirm (never filled in by you).";
    private const string StorageId = "Storage id, as on the Storage tab of the datacenter.";
    private const string Never = " Never logged, never returned.";

    private static CultureInfo C => CultureInfo.CurrentCulture;

    [McpServerTool(Name = "add_storage", Title = "Add a storage to the cluster", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Add a storage to the whole cluster, checked on each node. Give only the fields of its type. Returns the job (wait_job)." + Arming)]
    [McpMirror(typeof(StorageAddController), nameof(StorageAddController.AddAsync))]
    public Task<string> AddStorageAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("Type.")] [Required] [AllowedValues("nfs", "pbs", "cifs", "dir", "lvmthin", "zfspool", "cephfs", "rbd", "iscsi", "lvm")] string type,
        [Description("New storage id.")] [Required] [MaxLength(64)] string id,
        [Description("Server (NFS, PBS, SMB).")] [MaxLength(255)] string? server = null,
        [Description("Contents (images, rootdir, iso, vztmpl, backup, snippets).")] [MaxLength(10)] string[]? content = null,
        [Description("Nodes allowed; omit for all.")] [MaxLength(64)] string[]? nodes = null,
        [Description("Enabled (default true).")] bool? enabled = null,
        [Description("Backup retention: keep-all, keep-last=3, keep-last=7 or keep-daily=7,keep-weekly=4,keep-monthly=6.")] [MaxLength(200)] string? retention = null,
        [Description("NFS export path.")] [MaxLength(512)] string? export = null,
        [Description("NFS version (auto, 3, 4, 4.1, 4.2).")] [MaxLength(8)] string? nfsVersion = null,
        [Description("PBS datastore.")] [MaxLength(64)] string? datastore = null,
        [Description("PBS or SMB user.")] [MaxLength(128)] string? username = null,
        [Description("PBS or SMB password." + Never)] [MaxLength(512)] string? password = null,
        [Description("PBS certificate fingerprint (see get_storage_pbs_fingerprint).")] [MaxLength(128)] string? fingerprint = null,
        [Description("PBS namespace.")] [MaxLength(128)] string? @namespace = null,
        [Description("PBS port.")] [Range(1, 65535)] int? port = null,
        [Description("SMB share.")] [MaxLength(255)] string? share = null,
        [Description("SMB domain.")] [MaxLength(255)] string? domain = null,
        [Description("Subdirectory (SMB, CephFS).")] [MaxLength(255)] string? subdir = null,
        [Description("Directory path on the nodes.")] [MaxLength(512)] string? path = null,
        [Description("Create the directory on the nodes.")] bool createFolder = false,
        [Description("Directory shared between nodes.")] bool shared = false,
        [Description("LVM volume group.")] [MaxLength(128)] string? volumeGroup = null,
        [Description("LVM thin pool.")] [MaxLength(128)] string? thinPool = null,
        [Description("ZFS or RBD pool.")] [MaxLength(255)] string? pool = null,
        [Description("ZFS thin provisioning.")] bool sparse = false,
        [Description("ZFS block size.")] [MaxLength(16)] string? blockSize = null,
        [Description("CephFS name.")] [MaxLength(128)] string? fsName = null,
        [Description("RBD through the kernel module.")] bool krbd = false,
        [Description("External Ceph monitors.")] [MaxLength(512)] string? monitors = null,
        [Description("External Ceph keyring." + Never)] [MaxLength(4096)] string? keyring = null,
        [Description("iSCSI portal.")] [MaxLength(255)] string? portal = null,
        [Description("iSCSI target.")] [MaxLength(255)] string? target = null,
        [Description("iSCSI: use the LUNs directly (default true).")] bool? useLunsDirectly = null,
        [Description("PBS encryption: None, or Paste with encryptionKey.")] [AllowedValues("None", "Paste")] string? encryption = null,
        [Description("PBS encryption key to paste (JSON)." + Never)] [MaxLength(8192)] string? encryptionKey = null,
        [Description("PBS master public key (PEM), optional.")] [MaxLength(8192)] string? masterPubKey = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(AddStorageAsync), datacenter, ct);
            var request = new StorageAddRequest
            {
                Type = Enum.Parse<StorageAddType>(type, true), Id = id.Trim(), Server = server?.Trim() ?? "", Content = content ?? [], Nodes = nodes ?? [],
                Enabled = enabled ?? true, Retention = Blank(retention) ?? StorageRetention.KeepAll, Export = Blank(export), NfsVersion = Blank(nfsVersion) ?? "auto",
                Datastore = Blank(datastore), Username = Blank(username), Password = password, Fingerprint = Blank(fingerprint), Namespace = Blank(@namespace),
                Port = port, Share = Blank(share), Domain = Blank(domain), Subdir = Blank(subdir), Path = Blank(path), CreateFolder = createFolder, Shared = shared,
                VolumeGroup = Blank(volumeGroup), ThinPool = Blank(thinPool), Pool = Blank(pool), Sparse = sparse, BlockSize = Blank(blockSize), FsName = Blank(fsName),
                Krbd = krbd, Monitors = Blank(monitors), Keyring = keyring, Portal = Blank(portal), Target = Blank(target), UseLunsDirectly = useLunsDirectly ?? true,
                Encryption = encryption is null ? PbsEncryptionMode.None : Enum.Parse<PbsEncryptionMode>(encryption, true), EncryptionKey = encryptionKey,
                MasterPubKey = Blank(masterPubKey)
            };
            return await ArmedAsync(gate, inventory, GetType(), nameof(AddStorageAsync), dc, TokenArmingRules.StorageAdd, request.Id, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SStockage_Storage, request.Id), await adds.AddAsync(dc.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "add_storage_with_key", Title = "Add an encrypted PBS with a generated key", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Always refused through MCP after the checks: the key Proxmox generates is shown once and never goes through an agent. Add it in the " +
                 "app, or use add_storage with encryption Paste and your own key.")]
    [McpMirror(typeof(StorageAddController), nameof(StorageAddController.AddWithKeyAsync))]
    public Task<string> AddStorageWithKeyAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await CheckedAsync(gate, GetType(), nameof(AddStorageWithKeyAsync), datacenter, ct);
            throw await RefusedAsync(gate, GetType(), nameof(AddStorageWithKeyAsync), Messages.Mcp_SStockage_KeyRefused);
        });

    [McpServerTool(Name = "cifs_storage_shares", Title = "List the shares of an SMB server", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("List the shares an SMB server offers to this account, seen from a node of the cluster, to fill add_storage (type cifs). Nothing changes.")]
    [McpMirror(typeof(StorageEditController), nameof(StorageEditController.CifsSharesAsync))]
    public Task<string> CifsStorageSharesAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description("SMB server (name or IPv4).")] [Required] [MaxLength(255)] string server,
        [Description("User.")] [MaxLength(128)] string? username = null,
        [Description("Password." + Never)] [MaxLength(512)] string? password = null,
        [Description("Domain.")] [MaxLength(255)] string? domain = null,
        [Description("Lines at most (default 100).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(CifsStorageSharesAsync), datacenter, ct);
            var shares = await edits.CifsSharesAsync(dc.Id, new CifsSharesRequest { Server = server.Trim(), Username = Blank(username), Password = password, Domain = Blank(domain) }, ct);
            return InfraMcpRules.CifsShares(shares, InfraMcpRules.Limit(limit));
        });

    [McpServerTool(Name = "edit_storage", Title = "Change a storage", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Change a storage like Edit on the Storage tab: contents, nodes, enabled, retention; what is left out is kept. Refused while VM disks " +
                 "depend on what is removed." + Arming)]
    [McpMirror(typeof(StorageEditController), nameof(StorageEditController.EditAsync))]
    public Task<string> EditStorageAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(StorageId)] [Required] [MaxLength(64)] string storage,
        [Description("Full list of contents. Omit to keep them.")] [MaxLength(10)] string[]? content = null,
        [Description("Full list of nodes; empty for all. Omit to keep them.")] [MaxLength(64)] string[]? nodes = null,
        [Description("Enabled. Omit to keep it.")] bool? enabled = null,
        [Description("Backup retention. Omit to keep it.")] [MaxLength(200)] string? retention = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(EditStorageAsync), datacenter, ct);
            var id = storage.Trim();
            var request = InfraMcpRules.StorageEdit(await edits.GetEditAsync(dc.Id, id, ct), content, nodes, enabled, retention);
            return await ArmedAsync(gate, inventory, GetType(), nameof(EditStorageAsync), dc, TokenArmingRules.StorageEdit, id, async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SStockage_Storage, id), await edits.EditAsync(dc.Id, id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "remove_storage", Title = "Remove a storage from Proxmox", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a storage from Proxmox (data stays; see get_storage_removal). Ask the user to type its id as confirmName." + Arming)]
    [McpMirror(typeof(StorageEditController), nameof(StorageEditController.RemoveAsync))]
    public Task<string> RemoveStorageAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(StorageId)] [Required] [MaxLength(64)] string storage,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(RemoveStorageAsync), datacenter, ct);
            var id = storage.Trim();
            if (!InfraMcpRules.ConfirmsObject(confirmName, id))
                throw await RefusedAsync(gate, GetType(), nameof(RemoveStorageAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            return await ArmedAsync(gate, inventory, GetType(), nameof(RemoveStorageAsync), dc, TokenArmingRules.StorageRemove, id, async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SStockage_Storage, id), await edits.RemoveAsync(dc.Id, id, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "purge_storage", Title = "Prune a storage by its rule", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Prune a storage by its rule; confirmName typed by the user. First call: preview and previewId; call again with it once agreed." + Arming)]
    [McpMirror(typeof(StoragePurgeController), nameof(StoragePurgeController.PurgeAsync))]
    public Task<string> PurgeStorageAsync([Description(Dc)] [Required] [MaxLength(64)] string datacenter,
        [Description(StorageId)] [Required] [MaxLength(64)] string storage,
        [Description(Typed)] [Required] [MaxLength(64)] string confirmName,
        [Description("previewId of the preview just shown, once the user agreed.")] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description("Lines at most in the preview (default 100).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var dc = await CheckedAsync(gate, GetType(), nameof(PurgeStorageAsync), datacenter, ct);
            var id = storage.Trim();
            if (!InfraMcpRules.ConfirmsObject(confirmName, id))
                throw await RefusedAsync(gate, GetType(), nameof(PurgeStorageAsync), Messages.Mcp_EcrInfra_NotConfirmed);
            // The preview re-read right now (kept server side with its backups, like the window's one): identical to the one shown, otherwise
            // the new preview; the purge only deletes the backups of this preview.
            var preview = await purges.PreviewAsync(dc.Id, id, ct);
            if (!McpPreviewRules.Check(InfraMcpRules.StoragePurgePreviewId(dc.Id, preview), previewId))
                return InfraMcpRules.StoragePurgeAsk(dc.Id, preview, !string.IsNullOrWhiteSpace(previewId), InfraMcpRules.Limit(limit));
            return await ArmedAsync(gate, inventory, GetType(), nameof(PurgeStorageAsync), dc, TokenArmingRules.StoragePurge, id, async () =>
                InfraMcpRules.EcrJob(F(Messages.Mcp_SStockage_Storage, id),
                    await purges.PurgeAsync(dc.Id, id, new StoragePurgeRequest { Confirm = confirmName.Trim(), PreviewId = preview.PreviewId }, gate.User, ct)), ct);
        });

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string F(string format, params object?[] args) => string.Format(C, format, args);
}
