using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Sensitive: writes of a PBS": server (add, modify, remove, test), power, packages,
///     datastores (garbage collection, verification, prune, groups, backups, namespaces, creation), jobs, remotes and sync between two PBS.
///     Each tool takes over the checks of its PbsController action (<see cref="McpMirrorAttribute" />: roles, function on the server or
///     the datastore, key limit, rate limit, refusals audited), then the arming of the PBS as on screen (test or armed PBS: acts; production:
///     the request link, object named), and calls the same service. Adding or testing a server only writes in wilco (no arming); removing a
///     production one or changing its connection asks a person first.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed partial class SPbsMcpTools(
    InfraMcpGate gate,
    IPbsServerRepository repository,
    IPbsServerService servers,
    IPbsService pbs,
    IPbsHostService host,
    IPbsScope reach,
    ILogger<SPbsMcpTools> logger)
{
    private const string PbsHelp = "PBS server id or name (see list_pbs).";
    private const string StoreHelp = "Datastore name (see get_pbs_overview).";
    private const string NsHelp = "Namespace (empty: root).";
    private const string Arming = InfraMcpGestures.Arming;
    private const string Typed = "typed by the user to confirm (never filled in by you).";
    private const string SecretHelp = "Token secret. Never logged, never returned.";
    private const int Shown = 50;

    private static CultureInfo C => CultureInfo.CurrentCulture;

    [GeneratedRegex("^TechnicalDetails$")]
    private static partial Regex Technical();

    // ------------------------------------------------------------------ serveur

    [McpServerTool(Name = "create_pbs", Title = "Add a PBS server", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Add a Proxmox Backup Server to the app, like Datacenters > PBS > Add: the connection is tested before saving.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.CreateAsync))]
    public Task<string> CreatePbsAsync([Description("Name shown in the app.")] [Required] [MaxLength(64)] string name,
        [Description("API address, e.g. https://pbs1:8007.")] [Required] [MaxLength(255)] string apiUrl,
        [Description("API token id, e.g. wilco@pbs!app.")] [Required] [MaxLength(128)] string apiAccount,
        [Description(SecretHelp)] [Required] [MaxLength(256)] string tokenSecret,
        [Description("Production (armed before any change) or Test.")] [AllowedValues(nameof(DatacenterProtection.Production), nameof(DatacenterProtection.Test))]
        string protection = nameof(DatacenterProtection.Production),
        [Description("Check the TLS certificate.")] bool verifyTls = true,
        [Description("Pinned certificate fingerprint (SHA-256), when not publicly trusted.")] [MaxLength(128)] string? tlsFingerprint = null,
        [Description("Description.")] [MaxLength(500)] string? description = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var created = await RefusedAsAuditedAsync(() => servers.CreateAsync(new DatacenterUpsertRequest
            {
                Name = name.Trim(), ApiUrl = apiUrl.Trim(), TokenId = apiAccount.Trim(), TokenSecret = tokenSecret, Protection = Enum.Parse<DatacenterProtection>(protection),
                VerifyTls = verifyTls, TlsFingerprint = TextRules.NullIfBlank(tlsFingerprint), Description = description?.Trim() ?? ""
            }, gate.User, ct));
            return InfraMcpRules.Done(F(Messages.Mcp_SPbs_Server, created.Name), InfraMcpRules.DatacenterSheet(created));
        });

    [McpServerTool(Name = "update_pbs", Title = "Edit a PBS server", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Edit a PBS server (omitted values are kept; a changed connection is tested first). Out of production, or a new connection of a production one, needs arming." +
                 Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.UpdateAsync))]
    public Task<string> UpdatePbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("New name.")] [MaxLength(64)] string? name = null,
        [Description("New API address.")] [MaxLength(255)] string? apiUrl = null,
        [Description("New API token id.")] [MaxLength(128)] string? apiAccount = null,
        [Description("New token secret; omit to keep the saved one. Never logged, never returned.")] [MaxLength(256)] string? tokenSecret = null,
        [Description("Production or Test.")] [AllowedValues(nameof(DatacenterProtection.Production), nameof(DatacenterProtection.Test))] string? protection = null,
        [Description("Check the TLS certificate.")] bool? verifyTls = null,
        [Description("Pinned certificate fingerprint (SHA-256); empty to remove it.")] [MaxLength(128)] string? tlsFingerprint = null,
        [Description("Description.")] [MaxLength(500)] string? description = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            var current = await RefusedAsAuditedAsync(() => servers.GetAsync(server.Id, gate.User, ct));
            var request = new DatacenterUpsertRequest
            {
                Name = name?.Trim() ?? current.Name, Description = description?.Trim() ?? current.Description, ApiUrl = apiUrl?.Trim() ?? current.ApiUrl,
                TokenId = apiAccount?.Trim() ?? current.TokenId, TokenSecret = TextRules.NullIfBlank(tokenSecret), VerifyTls = verifyTls ?? current.VerifyTls,
                TlsFingerprint = tlsFingerprint is null ? current.TlsFingerprint : TextRules.NullIfBlank(tlsFingerprint),
                Protection = protection is null ? current.Protection : Enum.Parse<DatacenterProtection>(protection), FallbackUrls = current.FallbackUrls,
                TlsCaCertificate = current.TlsCaCertificate
            };
            async Task<string> Save()
            {
                var saved = await servers.UpdateAsync(server.Id, request, gate.User, ct);
                return InfraMcpRules.Done(F(Messages.Mcp_SPbs_Server, saved.Name), InfraMcpRules.DatacenterSheet(saved));
            }

            // A production taken out of production or whose connection changes: a person agrees first; any other change is saved.
            List<McpGesture> gestures = [];
            if (current.Protection == DatacenterProtection.Production && request.Protection != DatacenterProtection.Production)
                gestures.Add(Gesture(server, TokenArmingRules.PbsEdit, server.Name));
            if (InfraMcpRules.ConnectionChange(current, request) is { } change)
                gestures.Add(Gesture(server, TokenArmingRules.PbsConnection, change));
            return await gate.RunArmedAsync(gestures, () => RefusedAsAuditedAsync(Save), ct);
        });

    [McpServerTool(Name = "delete_pbs", Title = "Remove a PBS server", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a PBS server from the app (nothing is deleted on the PBS); refused while a datacenter storage uses it. " +
                 "Ask the user to type the PBS name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.DeleteAsync))]
    public Task<string> DeletePbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("The PBS name, " + Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            Confirm(confirmName, server.Name);
            return await ArmedAsync(server, TokenArmingRules.PbsDelete, server.Name, async () =>
            {
                await servers.DeleteAsync(server.Id, gate.User, ct);
                return F(Messages.Mcp_SPbs_Deleted, server.Name);
            }, ct);
        });

    [McpServerTool(Name = "test_pbs", Title = "Test a PBS connection", Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Test a PBS connection without saving it (version, datastores, certificate). With id and no secret, the saved secret is used.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.TestAsync))]
    public Task<string> TestPbsAsync([Description("API address, e.g. https://pbs1:8007.")] [Required] [MaxLength(255)] string apiUrl,
        [Description("API token id.")] [Required] [MaxLength(128)] string apiAccount,
        [Description("Token secret; omit with id to use the saved one. Never logged, never returned.")] [MaxLength(256)] string? tokenSecret = null,
        [Description("Saved PBS whose secret to reuse (id).")] [MaxLength(64)] string? id = null,
        [Description("Check the TLS certificate.")] bool verifyTls = true,
        [Description("Pinned certificate fingerprint (SHA-256).")] [MaxLength(128)] string? tlsFingerprint = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            await gate.CheckAsync(Mirror(), new McpTarget(""), Tool(), true, ct);
            var result = await RefusedAsAuditedAsync(() => servers.TestConnectionAsync(new ConnectionTestRequest
            {
                DatacenterId = TextRules.NullIfBlank(id),
                Settings = new DatacenterUpsertRequest
                {
                    Name = "test", ApiUrl = apiUrl.Trim(), TokenId = apiAccount.Trim(), TokenSecret = TextRules.NullIfBlank(tokenSecret), VerifyTls = verifyTls,
                    TlsFingerprint = TextRules.NullIfBlank(tlsFingerprint)
                }
            }, gate.User, ct));
            // Technical detail of the failure (raw response) never returned to the agent, like the test of a webhook.
            return InfraMcpRules.Describe(result, Shown, hidden: Technical());
        });

    [McpServerTool(Name = "power_pbs", Title = "Reboot or shut down a PBS", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Reboot or shut down a PBS server (its backups stop meanwhile). Ask the user to type the PBS name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.PowerAsync))]
    public Task<string> PowerPbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Reboot or Shutdown.")] [Required] [AllowedValues(nameof(PbsPowerCommand.Reboot), nameof(PbsPowerCommand.Shutdown))] string command,
        [Description("The PBS name, " + Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            Confirm(confirmName, server.Name);
            var power = Enum.Parse<PbsPowerCommand>(command);
            var (gesture, what) = power == PbsPowerCommand.Reboot
                ? (TokenArmingRules.PbsReboot, Messages.Mcp_SPbs_Reboot)
                : (TokenArmingRules.PbsShutdown, Messages.Mcp_SPbs_Shutdown);
            return await ArmedAsync(server, gesture, server.Name, async () =>
            {
                await host.PowerAsync(server.Id, power, gate.User, ct);
                return InfraMcpRules.Operation(F(what, server.Name), new OperationResult());
            }, ct);
        });

    [McpServerTool(Name = "upgrade_pbs", Title = "Update the packages of a PBS", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Update the packages of a PBS server through the maintenance SSH key: a job, follow it with wait_job." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.UpgradeAsync))]
    public Task<string> UpgradePbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        OnServerAsync(id, null, TokenArmingRules.PbsUpgrade, server => server.Name,
            async server => InfraMcpRules.Job(F(Messages.Mcp_SPbs_Upgrade, server.Name), await host.UpgradeAsync(server.Id, gate.User, ct)), ct);

    // ------------------------------------------------------------------ datastores

    [McpServerTool(Name = "garbage_pbs_collect", Title = "Clean a PBS datastore", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run garbage collection on a PBS datastore now (frees the space of pruned backups). Returns the task UPID (wait_task)." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.GarbageCollectAsync))]
    public Task<string> GarbagePbsCollectAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store, CancellationToken ct = default) =>
        OnServerAsync(id, store, TokenArmingRules.PbsGc, _ => store.Trim(),
            async server => InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Gc, store.Trim()), await pbs.GarbageCollectAsync(server.Id, store.Trim(), gate.User, ct)), ct);

    [McpServerTool(Name = "verify_pbs", Title = "Verify a PBS datastore", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Verify the backups of a PBS datastore now. Returns the task UPID (wait_task)." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.VerifyAsync))]
    public Task<string> VerifyPbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("Skip backups already verified (default true).")] bool ignoreVerified = true, CancellationToken ct = default) =>
        OnServerAsync(id, store, TokenArmingRules.PbsVerify, _ => store.Trim(), async server => InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Verify, store.Trim()),
            await pbs.VerifyAsync(server.Id, store.Trim(), new PbsDatastoreActionRequest { IgnoreVerified = ignoreVerified }, gate.User, ct)), ct);

    [McpServerTool(Name = "prune_pbs", Title = "Prune a PBS datastore", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Run the prune jobs of a PBS datastore now (their retention): old backups are removed. First call: what would go and " +
                 "previewId; call again with it once agreed. Returns the task UPID (wait_task)." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.PruneAsync))]
    public Task<string> PrunePbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("previewId of the preview just shown, once the user agreed.")] [MaxLength(McpPreviewRules.Length)] string? previewId = null,
        [Description("Lines at most in the preview (default 100).")] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, store, ct);
            // Like the purge of a storage, the preview re-read right now; what the person saw is what will be purged.
            var simulation = await pbs.SimulatePruneAsync(server.Id, store.Trim(), gate.User, ct);
            if (!McpPreviewRules.Check(InfraMcpRules.PbsPrunePreviewId(server.Id, store.Trim(), simulation), previewId))
                return InfraMcpRules.PbsPruneAsk(server.Id, store.Trim(), simulation, !string.IsNullOrWhiteSpace(previewId), InfraMcpRules.Limit(limit));
            return await ArmedAsync(server, TokenArmingRules.PbsPrune, store.Trim(),
                async () => InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Prune, store.Trim()), await pbs.PruneAsync(server.Id, store.Trim(), gate.User, ct)), ct);
        });

    [McpServerTool(Name = "run_pbs_groups", Title = "Act on PBS backup groups", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete, verify, prune, protect, unprotect or change the owner of backup groups (vm/100): a job. Delete: a first call says how " +
                 "to write them in the second one, with confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.RunGroupsAsync))]
    public Task<string> RunPbsGroupsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("What to do.")] [Required] [AllowedValues(nameof(PbsGroupAction.Delete), nameof(PbsGroupAction.Verify), nameof(PbsGroupAction.ChangeOwner),
            nameof(PbsGroupAction.Protect), nameof(PbsGroupAction.Unprotect), nameof(PbsGroupAction.Prune))] string action,
        [Description("Groups: type/id, e.g. vm/100. Delete: as the first call wrote them, e.g. vm/100@12@1793700000.")] [Required] [MaxLength(100)] string[] groups,
        [Description(NsHelp)] [MaxLength(128)] string? ns = null,
        [Description("Delete only: the group, or the number of groups, " + Typed)] [MaxLength(64)] string? confirmName = null,
        CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, store, ct);
            var refs = InfraMcpRules.PbsGroups(groups, ns ?? "") ?? throw new McpException(F(Messages.Mcp_SPbs_BadGroup, string.Join(' ', groups)));
            var kind = Enum.Parse<PbsGroupAction>(action);
            // Like a prune: what the person saw is what goes.
            if (kind == PbsGroupAction.Delete && refs.Any(r => r.SeenCount is null))
            {
                var content = await pbs.GetContentAsync(server.Id, store.Trim(), true, ct);
                var held = (await reach.ReachAsync(Capabilities.PbsOperate, ct)).Groups(server.Id, store.Trim(), content.Groups);
                var (ask, missing) = InfraMcpRules.PbsGroupsAsk(refs, held);
                return missing is null ? ask : throw new McpException(F(Messages.Pbs_Delete_NotFound, missing, store.Trim()));
            }

            var what = F(Messages.Mcp_SPbs_Groups, store.Trim(), string.Join(' ', refs.Select(r => $"{r.BackupType}/{r.BackupId}")));
            return await ArmedAsync(server, InfraMcpRules.PbsGroupGesture(kind), $"{store.Trim()} {InfraMcpRules.PbsGroupNames(refs)}", async () =>
                InfraMcpRules.Job(what, await pbs.RunGroupsAsync(server.Id, store.Trim(),
                    new PbsGroupsRequest { Action = kind, Groups = refs, Confirm = TextRules.NullIfBlank(confirmName) }, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "run_pbs_snapshot", Title = "Act on one PBS backup", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete, protect, unprotect or set the note of one backup of a group (see get_pbs_snapshots). Delete: ask the user to type the group " +
                 "(vm/100) as confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.RunSnapshotAsync))]
    public Task<string> RunPbsSnapshotAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("Group: type/id, e.g. vm/100.")] [Required] [MaxLength(100)] string group,
        [Description("Backup time: ISO 8601 date or Unix seconds.")] [Required] [MaxLength(40)] string time,
        [Description("What to do.")] [Required] [AllowedValues(nameof(PbsSnapshotAction.Delete), nameof(PbsSnapshotAction.Protect), nameof(PbsSnapshotAction.Unprotect),
            nameof(PbsSnapshotAction.Notes))] string action,
        [Description(NsHelp)] [MaxLength(128)] string? ns = null,
        [Description("Notes only: the new note.")] [MaxLength(2000)] string? notes = null,
        [Description("Delete only: the group, " + Typed)] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, store, ct);
            var target = InfraMcpRules.PbsGroups([group], ns ?? "") is [var one] ? one : throw new McpException(F(Messages.Mcp_SPbs_BadGroup, group));
            var at = InfraMcpRules.PbsTime(time) ?? throw new McpException(F(Messages.Mcp_SPbs_BadTime, time));
            var kind = Enum.Parse<PbsSnapshotAction>(action);
            var name = $"{target.BackupType}/{target.BackupId}";
            return await ArmedAsync(server, InfraMcpRules.PbsSnapshotGesture(kind), $"{store.Trim()} {name} {at.ToUnixTimeSeconds()}", async () =>
            {
                await pbs.RunSnapshotAsync(server.Id, store.Trim(), new PbsSnapshotRequest
                {
                    Namespace = target.Namespace, BackupType = target.BackupType, BackupId = target.BackupId, Time = at, Action = kind, Notes = notes,
                    Confirm = TextRules.NullIfBlank(confirmName)
                }, gate.User, ct);
                return InfraMcpRules.Done(F(Messages.Mcp_SPbs_Snapshot, $"{name} {at.ToString("u", C)}", store.Trim()));
            }, ct);
        });

    [McpServerTool(Name = "create_pbs_namespace", Title = "Create a PBS namespace", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a namespace in a PBS datastore (Datastores tab)." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.CreateNamespaceAsync))]
    public Task<string> CreatePbsNamespaceAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("Namespace name.")] [Required] [MaxLength(64)] string name,
        [Description("Parent namespace (empty: root).")] [MaxLength(128)] string? parent = null, CancellationToken ct = default) =>
        OnServerAsync(id, store, TokenArmingRules.PbsNamespace, _ => $"{store.Trim()} {InfraMcpRules.PbsNamespacePath(parent, name)}", async server =>
            InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Namespace, InfraMcpRules.PbsNamespacePath(parent, name), store.Trim()),
                await pbs.CreateNamespaceAsync(server.Id, store.Trim(), new PbsNamespaceRequest { Parent = parent?.Trim() ?? "", Name = name.Trim() }, gate.User, ct)), ct);

    [McpServerTool(Name = "create_pbs_datastore", Title = "Create a PBS datastore", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Create a datastore in an existing folder (Directory) or on a free disk that is formatted (Disk: ask the user to type the disk name as " +
                 "confirmName). A job, follow it with wait_job." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.CreateDatastoreAsync))]
    public Task<string> CreatePbsDatastoreAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("New datastore name.")] [Required] [MaxLength(64)] string name,
        [Description("Directory or Disk.")] [Required] [AllowedValues(nameof(PbsDatastoreSource.Directory), nameof(PbsDatastoreSource.Disk))] string source,
        [Description("Directory: the existing folder path.")] [MaxLength(255)] string? path = null,
        [Description("Disk: the free disk name (sdb...; see get_pbs_config).")] [MaxLength(64)] string? disk = null,
        [Description("Disk: ext4 or xfs.")] [AllowedValues("ext4", "xfs")] string filesystem = "ext4",
        [Description("Garbage collection schedule (calendar event); empty: the app's default.")] [MaxLength(64)] string? gcSchedule = null,
        [Description("Comment.")] [MaxLength(255)] string? comment = null,
        [Description("Disk only: the disk name, " + Typed)] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default) =>
        OnServerAsync(id, null, TokenArmingRules.PbsDatastore, _ => name.Trim(), async server =>
            InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Datastore, name.Trim(), server.Name), await pbs.CreateDatastoreAsync(server.Id, new PbsDatastoreRequest
            {
                Name = name.Trim(), Source = Enum.Parse<PbsDatastoreSource>(source), Path = TextRules.NullIfBlank(path), Disk = TextRules.NullIfBlank(disk),
                Filesystem = filesystem, GcSchedule = TextRules.NullIfBlank(gcSchedule), Comment = TextRules.NullIfBlank(comment), Confirm = TextRules.NullIfBlank(confirmName)
            }, gate.User, ct)), ct);

    // ------------------------------------------------------------------ jobs

    [McpServerTool(Name = "save_pbs_job", Title = "Create or edit a PBS job", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Create or edit (existing: true, omitted values kept) a sync, prune or verify job of the PBS (Jobs tab). Sync with removeVanished: " +
                 "ask the user to type the job id as confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.SaveJobAsync))]
    public Task<string> SavePbsJobAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Sync, Prune or Verify.")] [Required] [AllowedValues(nameof(PbsJobKind.Sync), nameof(PbsJobKind.Prune), nameof(PbsJobKind.Verify))] string kind,
        [Description("Job id.")] [Required] [MaxLength(64)] string jobId,
        [Description("Edit the existing job of that id.")] bool existing = false,
        [Description("Datastore.")] [MaxLength(64)] string? store = null,
        [Description(NsHelp)] [MaxLength(128)] string? ns = null,
        [Description("Schedule (calendar event, e.g. daily).")] [MaxLength(64)] string? schedule = null,
        [Description("Comment.")] [MaxLength(255)] string? comment = null,
        [Description("Namespace depth (empty: all).")] [Range(0, 7)] int? maxDepth = null,
        [Description("Sync: remote name.")] [MaxLength(64)] string? remote = null,
        [Description("Sync: remote datastore.")] [MaxLength(64)] string? remoteStore = null,
        [Description("Sync: remote namespace.")] [MaxLength(128)] string? remoteNs = null,
        [Description("Sync: remove what vanished on the remote.")] bool? removeVanished = null,
        [Description("Sync: rate limit in MiB/s.")] [Range(1, 100_000)] int? rateIn = null,
        [Description("Prune: keep last.")] [Range(0, 10_000)] int? keepLast = null,
        [Description("Prune: keep hourly.")] [Range(0, 10_000)] int? keepHourly = null,
        [Description("Prune: keep daily.")] [Range(0, 10_000)] int? keepDaily = null,
        [Description("Prune: keep weekly.")] [Range(0, 10_000)] int? keepWeekly = null,
        [Description("Prune: keep monthly.")] [Range(0, 10_000)] int? keepMonthly = null,
        [Description("Prune: keep yearly.")] [Range(0, 10_000)] int? keepYearly = null,
        [Description("Verify: skip backups already verified.")] bool? ignoreVerified = null,
        [Description("Verify: re-verify after this many days.")] [Range(1, 10_000)] int? outdatedAfter = null,
        [Description("Sync with removeVanished: the job id, " + Typed)] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            var type = Enum.Parse<PbsJobKind>(kind);
            var job = jobId.Trim();
            // Modify: the window opens filled with the saved job; what is not given stays as is.
            var current = existing ? (await pbs.GetConfigAsync(server.Id, ct)).Jobs.FirstOrDefault(j => j.Kind == type && j.Id == job) : null;
            var request = new PbsJobRequest
            {
                Kind = type, Id = job, Existing = existing, Store = store?.Trim() ?? current?.Store ?? "", Ns = ns?.Trim() ?? current?.Ns ?? "",
                Schedule = schedule?.Trim() ?? current?.Schedule ?? "", Comment = comment ?? current?.Comment, MaxDepth = maxDepth ?? current?.MaxDepth,
                Remote = remote?.Trim() ?? current?.Remote, RemoteStore = remoteStore?.Trim() ?? current?.RemoteStore, RemoteNs = remoteNs?.Trim() ?? current?.RemoteNs ?? "",
                RemoveVanished = removeVanished ?? current?.RemoveVanished ?? false, RateIn = rateIn ?? current?.RateIn, KeepLast = keepLast ?? current?.KeepLast,
                KeepHourly = keepHourly ?? current?.KeepHourly, KeepDaily = keepDaily ?? current?.KeepDaily, KeepWeekly = keepWeekly ?? current?.KeepWeekly,
                KeepMonthly = keepMonthly ?? current?.KeepMonthly, KeepYearly = keepYearly ?? current?.KeepYearly,
                IgnoreVerified = ignoreVerified ?? current?.IgnoreVerified ?? false, OutdatedAfter = outdatedAfter ?? current?.OutdatedAfter,
                Confirm = TextRules.NullIfBlank(confirmName)
            };
            return await ArmedAsync(server, TokenArmingRules.PbsJob, $"{kind} {job}", async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Job, job, server.Name), await pbs.SaveJobAsync(server.Id, request, gate.User, ct)), ct);
        });

    [McpServerTool(Name = "delete_pbs_job", Title = "Delete a PBS job", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Delete a sync, prune or verify job of the PBS. Ask the user to type the job id and pass it as confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.DeleteJobAsync))]
    public Task<string> DeletePbsJobAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Sync, Prune or Verify.")] [Required] [AllowedValues(nameof(PbsJobKind.Sync), nameof(PbsJobKind.Prune), nameof(PbsJobKind.Verify))] string kind,
        [Description("Job id.")] [Required] [MaxLength(64)] string jobId,
        [Description("The job id, " + Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            Confirm(confirmName, jobId.Trim());
            return await ArmedAsync(server, TokenArmingRules.PbsJobDelete, $"{kind} {jobId.Trim()}", async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Job, jobId.Trim(), server.Name),
                    await pbs.DeleteJobAsync(server.Id, Enum.Parse<PbsJobKind>(kind), jobId.Trim(), gate.User, ct)), ct);
        });

    [McpServerTool(Name = "run_pbs_job", Title = "Run a PBS job now", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a sync, prune or verify job of the PBS now. Returns the task UPID (wait_task)." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.RunJobAsync))]
    public Task<string> RunPbsJobAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Sync, Prune or Verify.")] [Required] [AllowedValues(nameof(PbsJobKind.Sync), nameof(PbsJobKind.Prune), nameof(PbsJobKind.Verify))] string kind,
        [Description("Job id.")] [Required] [MaxLength(64)] string jobId, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            var type = Enum.Parse<PbsJobKind>(kind);
            return await ArmedAsync(server, InfraMcpRules.PbsJobGesture(type), $"{kind} {jobId.Trim()}", async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Job, jobId.Trim(), server.Name),
                    await pbs.RunJobAsync(server.Id, PbsConfigRules.Type(type), jobId.Trim(), gate.User, ct)), ct);
        });

    [McpServerTool(Name = "preview_pbs_prune_job", Title = "Preview a PBS prune job", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("What a prune job with this retention would remove now (backups, space freed), before saving it with save_pbs_job; nothing is written.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.PreviewPruneJobAsync))]
    public Task<string> PreviewPbsPruneJobAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description(NsHelp)] [MaxLength(128)] string? ns = null,
        [Description("Namespace depth (empty: all).")] [Range(0, 7)] int? maxDepth = null,
        [Description("Keep last.")] [Range(0, 10_000)] int? keepLast = null,
        [Description("Keep hourly.")] [Range(0, 10_000)] int? keepHourly = null,
        [Description("Keep daily.")] [Range(0, 10_000)] int? keepDaily = null,
        [Description("Keep weekly.")] [Range(0, 10_000)] int? keepWeekly = null,
        [Description("Keep monthly.")] [Range(0, 10_000)] int? keepMonthly = null,
        [Description("Keep yearly.")] [Range(0, 10_000)] int? keepYearly = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            // A computation only (nothing is written): without arming, like the window's preview.
            return InfraMcpRules.Describe(await RefusedAsAuditedAsync(() => pbs.PreviewPruneJobAsync(server.Id, new PbsPrunePreviewRequest
            {
                Store = store.Trim(), Ns = ns?.Trim() ?? "", MaxDepth = maxDepth, KeepLast = keepLast, KeepHourly = keepHourly, KeepDaily = keepDaily,
                KeepWeekly = keepWeekly, KeepMonthly = keepMonthly, KeepYearly = keepYearly
            }, gate.User, ct)), Shown);
        });

    // ------------------------------------------------------------------ remotes and sync between two PBS

    [McpServerTool(Name = "add_pbs_remote", Title = "Add a PBS remote", Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description("Add a remote (another PBS to sync from) to the PBS; its certificate fingerprint is read by the app when omitted." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.AddRemoteAsync))]
    public Task<string> AddPbsRemoteAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Remote name.")] [Required] [MaxLength(64)] string name,
        [Description("Remote host name or IP.")] [Required] [MaxLength(255)] string address,
        [Description("Remote account or token id (user@realm!token).")] [Required] [MaxLength(128)] string authId,
        [Description("Password or token secret on the remote. Never logged, never returned.")] [Required] [MaxLength(256)] string password,
        [Description("Port (default 8007).")] [Range(1, 65535)] int? port = null,
        [Description("Certificate fingerprint (SHA-256); omitted: read by the app.")] [MaxLength(128)] string? fingerprint = null,
        [Description("Comment.")] [MaxLength(255)] string? comment = null, CancellationToken ct = default) =>
        OnServerAsync(id, null, TokenArmingRules.PbsRemote, _ => name.Trim(), async server =>
            InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Remote, name.Trim(), server.Name), await pbs.AddRemoteAsync(server.Id, new PbsRemoteRequest
            {
                Name = name.Trim(), Host = address.Trim(), Port = port, AuthId = authId.Trim(), Password = password, Fingerprint = TextRules.NullIfBlank(fingerprint),
                Comment = TextRules.NullIfBlank(comment)
            }, gate.User, ct)), ct);

    [McpServerTool(Name = "delete_pbs_remote", Title = "Remove a PBS remote", Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Remove a remote of the PBS; refused while a sync job uses it. Ask the user to type the remote name and pass it as confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.DeleteRemoteAsync))]
    public Task<string> DeletePbsRemoteAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Remote name.")] [Required] [MaxLength(64)] string name,
        [Description("The remote name, " + Typed)] [Required] [MaxLength(64)] string confirmName, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            Confirm(confirmName, name.Trim());
            return await ArmedAsync(server, TokenArmingRules.PbsRemoteDelete, name.Trim(), async () =>
                InfraMcpRules.Operation(F(Messages.Mcp_SPbs_Remote, name.Trim(), server.Name), await pbs.DeleteRemoteAsync(server.Id, name.Trim(), gate.User, ct)), ct);
        });

    [McpServerTool(Name = "create_pbs_sync_pair", Title = "Sync two PBS servers", Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Sync a datastore To or From another PBS known to the app (account, token, remote and job); both PBS are armed. removeVanished: " +
                 "the job id typed as confirmName." + Arming)]
    [McpMirror(typeof(PbsController), nameof(PbsController.CreateSyncPairAsync))]
    public Task<string> CreatePbsSyncPairAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("The other PBS (id or name).")] [Required] [MaxLength(64)] string other,
        [Description("To: this PBS is the source; From: the other one is.")] [Required] [AllowedValues(nameof(PbsSyncDirection.To), nameof(PbsSyncDirection.From))]
        string direction,
        [Description("Datastore read on the source.")] [Required] [MaxLength(64)] string sourceStore,
        [Description("Datastore written on the target.")] [Required] [MaxLength(64)] string targetStore,
        [Description("Sync job id.")] [Required] [MaxLength(64)] string jobId,
        [Description("Schedule (calendar event, e.g. daily).")] [Required] [MaxLength(64)] string schedule,
        [Description("Namespace read on the source (empty: root).")] [MaxLength(128)] string? sourceNs = null,
        [Description("Namespace written on the target (empty: root).")] [MaxLength(128)] string? targetNs = null,
        [Description("Remove on the target what vanished on the source.")] bool removeVanished = false,
        [Description("With removeVanished: the job id, " + Typed)] [MaxLength(64)] string? confirmName = null, CancellationToken ct = default) =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, null, ct);
            var peer = await FindAsync(other, ct) ?? throw await gate.RefusedAsync(Tool(), StatusCodes.Status404NotFound, F(Messages.Error_Pbs_NotFound, other.Trim()));
            var job = jobId.Trim();
            // Both PBS are written (account and token on the source, remote and job on the target): one request per server, as the screen arms them both.
            return await gate.RunArmedAsync([Gesture(server, TokenArmingRules.PbsSyncPair, job), Gesture(peer, TokenArmingRules.PbsSyncPair, job)], () =>
                RefusedAsAuditedAsync(async () => InfraMcpRules.Operation(F(Messages.Mcp_SPbs_SyncPair, job, server.Name, peer.Name),
                    await pbs.CreateSyncPairAsync(server.Id, new PbsSyncPairRequest
                    {
                        OtherServerId = peer.Id, Direction = Enum.Parse<PbsSyncDirection>(direction), SourceStore = sourceStore.Trim(), SourceNs = sourceNs?.Trim() ?? "",
                        TargetStore = targetStore.Trim(), TargetNs = targetNs?.Trim() ?? "", JobId = job, Schedule = schedule.Trim(), RemoveVanished = removeVanished,
                        Confirm = TextRules.NullIfBlank(confirmName)
                    }, gate.User, ct))), ct);
        });

    // ------------------------------------------------------------------ commun

    /// <summary>Armed action on a server (and a datastore): checks of the mirrored action, server re-read, arming of the named object, service.</summary>
    private Task<string> OnServerAsync(string id, string? store, string gesture, Func<DatacenterRecord, string> name, Func<DatacenterRecord, Task<string>> act,
        CancellationToken ct, [CallerMemberName] string method = "") =>
        McpCalls.RunAsync(logger, async () =>
        {
            var server = await ServerAsync(id, store, ct, method);
            return await ArmedAsync(server, gesture, name(server), () => act(server), ct, method);
        });

    /// <summary>Arming of the PBS for this action (object named in the request), then the action; refusals of the service traced under "MCP outil".</summary>
    private Task<string> ArmedAsync(DatacenterRecord server, string gesture, string name, Func<Task<string>> act, CancellationToken ct,
        [CallerMemberName] string method = "") =>
        gate.RunArmedAsync([Gesture(server, gesture, name)], () => RefusedAsAuditedAsync(act, method), ct);

    private static McpGesture Gesture(DatacenterRecord server, string gesture, string name) =>
        new(server, gesture, null, TokenArmingRules.ObjectName(name), Kind: TokenArmingTarget.Pbs);

    /// <summary>
    ///     PBS server by its identifier or its name, then the checks of the mirrored action on this server (and this datastore); unknown: the
    ///     check refuses (404 traced) or, for an action without a scope, refusal traced here.
    /// </summary>
    private async Task<DatacenterRecord> ServerAsync(string id, string? store, CancellationToken ct, [CallerMemberName] string method = "")
    {
        var tool = McpMirrors.ToolName(GetType(), method);
        var found = await FindAsync(id, ct);
        await gate.CheckAsync(McpMirrors.Of(GetType(), method), new McpTarget(found?.Id ?? id.Trim(), Store: store?.Trim()), tool, true, ct);
        return found ?? throw await gate.RefusedAsync(tool, StatusCodes.Status404NotFound, F(Messages.Error_Pbs_NotFound, id.Trim()));
    }

    private async Task<DatacenterRecord?> FindAsync(string id, CancellationToken ct)
    {
        var wanted = id.Trim();
        return await repository.GetAsync(wanted, ct) is { Kind: EndpointKind.Pbs } byId
            ? byId
            : (await repository.GetAllAsync(ct)).FirstOrDefault(s => s.Kind == EndpointKind.Pbs
                                                                                         && string.Equals(s.Name, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Name retyped by the person: refusal before any call or arming if it is not that of the object.</summary>
    private static void Confirm(string? typed, string name)
    {
        if (!InfraMcpRules.ConfirmsObject(typed, name))
            throw McpCalls.NotConfirmed(Messages.Mcp_EcrInfra_NotConfirmed);
    }

    /// <summary>
    ///     Refusal of the service (right, namespace outside the scope, unknown object): traced under "MCP outil" like the refusals of the check,
    ///     then returned to
    ///     the agent; a locked server is left to the arming (<see cref="InfraMcpGate.RunArmedAsync{T}" /> makes the request for it).
    /// </summary>
    private async Task<T> RefusedAsAuditedAsync<T>(Func<Task<T>> act, [CallerMemberName] string method = "")
    {
        try
        {
            return await act();
        }
        catch (ApiException ex) when (ex.StatusCode is StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound && ex.Code != ApiErrorCodes.DatacenterLocked)
        {
            throw await gate.RefusedAsync(McpMirrors.ToolName(GetType(), method), ex.StatusCode, ex.Message);
        }
    }

    private static string F(string format, params object?[] args) => string.Format(C, format, args);

    private McpMirrorAttribute Mirror([CallerMemberName] string method = "") => McpMirrors.Of(GetType(), method);

    private string Tool([CallerMemberName] string method = "") => McpMirrors.ToolName(GetType(), method);
}
