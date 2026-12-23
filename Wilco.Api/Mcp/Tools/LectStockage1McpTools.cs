using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Entities.Constants;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Server;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Mcp.Tools;

/// <summary>
///     MCP tools "Reads: PBS and storage addition": PBS servers, their content, their tasks and their settings, restore
///     of a PBS backup, NFS shares and fingerprints offered when adding a storage. Reads only: each tool takes over the checks
///     of an API action (<see cref="McpMirrorAttribute" />) and calls the same service. Preview, content and snapshots reduced to the
///     person's PBS scope (namespaces of their datacenters), as in the API.
/// </summary>
[McpServerToolType]
[Authorize(Roles = UserRoles.ReadInventory)]
internal sealed class LectStockage1McpTools(
    InfraMcpGate gate,
    IPbsServerService servers,
    IPbsService pbs,
    IPbsMuteService mute,
    IPbsRestoreService restore,
    IPbsRestoreTestService restoreTests,
    IStorageAddService storageAdd,
    IJobRunner jobs,
    IPbsScope reach,
    IAccessContext access,
    ILogger<LectStockage1McpTools> logger) : LectInfraMcpBase(gate, logger)
{
    private const string DatacenterHelp = InfraMcpTools.DatacenterHelp;
    private const string LimitHelp = "Max lines (default 100, at most 500).";
    private const string PbsHelp = "PBS server id, from list_pbs.";
    private const string StoreHelp = "Datastore name.";
    private const string NamespaceHelp = "Namespace. Omit for the root.";

    /// <summary>Namespace outside the person's PBS scope: unknown to them, as in the API (same message as a missing datastore).</summary>
    private async Task NamespaceAsync(string id, string store, string? ns, CancellationToken ct)
    {
        if (!(await reach.ReachAsync(Capabilities.Pbs, ct)).CoversNamespace(id, store, ns))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Pbs_DatastoreNotFound,
                string.IsNullOrEmpty(ns) ? store : $"{store}/{ns}", (await servers.GetAsync(id, Gate.User, ct)).Name));
    }

    [McpServerTool(Name = "list_pbs", Title = "List the PBS servers", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Proxmox Backup Server servers configured in the app: name, id, number and protection. Never the token.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetAllAsync))]
    public Task<string> ListPbsAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Lines(await servers.GetAllAsync(Gate.User, ct), InfraMcpRules.Datacenter, InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs", Title = "Get a PBS server", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Sheet of one PBS server: id, number, protection, armed or not, address in use. The token is never shown.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetAsync))]
    public Task<string> GetPbsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.DatacenterSheet(await servers.GetAsync(serverId, Gate.User, ct)), ct);

    [McpServerTool(Name = "get_pbs_overviews", Title = "Get the overview of every PBS", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Overview of each PBS server I can see: state, version, datastores with usage and trend, tasks and failures. 'refresh' reads them again without waiting.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetOverviewsAsync))]
    public Task<string> GetPbsOverviewsAsync([Description("Read again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await pbs.GetOverviewsAsync(Gate.User, refresh, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_overview", Title = "Get the overview of a PBS", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Overview of one PBS server: state, version, datastores with usage and trend, tasks and failures. 'refresh' reads it again without waiting.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetOverviewAsync))]
    public Task<string> GetPbsOverviewAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Read again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(PbsService.Within(await reach.ReachAsync(Capabilities.Pbs, ct),
            await pbs.GetOverviewAsync(serverId, Gate.User, refresh, ct)), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_updates", Title = "Get the PBS updates", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Packages waiting for an update on a PBS server, and whether it must restart.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetUpdatesAsync))]
    public Task<string> GetPbsUpdatesAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await pbs.GetUpdatesAsync(serverId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_history", Title = "Get the PBS history", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("History of one PBS server: usage of its datastores over time and the outcome of its recent jobs.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetHistoryAsync))]
    public Task<string> GetPbsHistoryAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await pbs.GetHistoryAsync(serverId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_access", Title = "Get the PBS access", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Users, API tokens and permissions of a PBS server, as read from it. Secrets are never shown. 'refresh' reads them again.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetAccessAsync))]
    public Task<string> GetPbsAccessAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Read again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await pbs.GetAccessAsync(serverId, refresh, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_content", Title = "Get the content of a PBS datastore", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Content of one PBS datastore: usage, backup groups with their last backup, size and owner. 'refresh' reads it again without waiting.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetContentAsync))]
    public Task<string> GetPbsContentAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("Read again without waiting (default false).")] bool refresh = false,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(PbsService.Linkable(AccessScope.Of(access.Current?.Grants ?? [], Capabilities.Infrastructure),
            PbsService.Within(await reach.ReachAsync(Capabilities.Pbs, ct), serverId, store.Trim(), await pbs.GetContentAsync(serverId, store.Trim(), refresh, ct))),
            InfraMcpRules.Limit(limit)), ct, store);

    [McpServerTool(Name = "get_pbs_snapshots", Title = "Get the snapshots of a PBS backup group", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Snapshots of one backup group of a PBS datastore (type vm or ct and machine number): time, size, verification, protected, comment.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetSnapshotsAsync))]
    public Task<string> GetPbsSnapshotsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("Group type.")] [Required] [AllowedValues("vm", "ct", "host")] string type,
        [Description("Group id, e.g. the VM number 101.")] [Required] [MaxLength(64)] string backupId,
        [Description(NamespaceHelp)] [MaxLength(256)] string? ns = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId =>
        {
            var (datastore, space) = (store.Trim(), string.IsNullOrWhiteSpace(ns) ? null : ns.Trim());
            await NamespaceAsync(serverId, datastore, space, ct);
            return InfraMcpRules.PbsSnapshots(await pbs.GetSnapshotsAsync(serverId, datastore, space, type, backupId.Trim(), ct), type, backupId.Trim(), InfraMcpRules.Limit(limit));
        }, ct, store);

    [McpServerTool(Name = "get_pbs_guest_backups", Title = "Get the PBS backups of a VM", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("PBS backups of one VM or CT of a datacenter, from every PBS datastore its storages write to: time, size, verification, protected.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetGuestBackupsAsync))]
    public Task<string> GetPbsGuestBackupsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(InfraMcpTools.VmIdHelp)] [Range(NewVmRules.MinVmId, NewVmRules.MaxVmId)] int vmId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadGuestAsync(datacenter, vmId, async dc => InfraMcpRules.Describe(await pbs.GetGuestBackupsAsync(dc, vmId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_tasks", Title = "Get the PBS tasks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Recent tasks of a PBS server, linked to the app job that started them when there is one: type, state, start, end, user.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetTasksAsync))]
    public Task<string> GetPbsTasksAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await jobs.LinkTasksAsync(await pbs.GetTasksAsync(serverId, ct), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_simulate_prune", Title = "Simulate a PBS prune", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("What the prune of one PBS datastore would remove, from its retention settings: snapshots to keep and to remove. Read only: nothing is removed.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.SimulatePruneAsync))]
    public Task<string> GetPbsSimulatePruneAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await pbs.SimulatePruneAsync(serverId, store.Trim(), Gate.User, ct), InfraMcpRules.Limit(limit)), ct, store);

    [McpServerTool(Name = "get_pbs_search", Title = "Search across the PBS servers", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Everything the global search can find on the PBS servers I can see: servers, datastores, backup groups, one line each.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.SearchAsync))]
    public Task<string> GetPbsSearchAsync([Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadAsync(async () => InfraMcpRules.Describe(await pbs.SearchAsync(Gate.User, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_config", Title = "Get the PBS configuration", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Configuration of a PBS server: datastores, jobs (prune, garbage collection, verify, sync), remotes, namespaces. Passwords are never shown.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetConfigAsync))]
    public Task<string> GetPbsConfigAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await pbs.GetConfigAsync(serverId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_remote_fingerprint", Title = "Read the fingerprint of a PBS remote", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Certificate fingerprint of a remote server, read through a PBS server (host and optional port), to check before adding it as a sync remote. Nothing is saved.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetRemoteFingerprintAsync))]
    public Task<string> GetPbsRemoteFingerprintAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Host name or IPv4 of the remote.")] [Required] [MaxLength(253)] string host,
        [Description("Port. Omit for 8007.")] [Range(1, 65535)] int? port = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await pbs.ReadRemoteFingerprintAsync(serverId, host.Trim(), port, ct), InfraMcpRules.MaxLimit), ct);

    [McpServerTool(Name = "get_pbs_sync_runs", Title = "Get the runs of a PBS sync job", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Past runs of one PBS sync job (job id from get_pbs_config): start, end, state, duration.")]
    [McpMirror(typeof(PbsController), nameof(PbsController.GetSyncRunsAsync))]
    public Task<string> GetPbsSyncRunsAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description("Sync job id.")] [Required] [MaxLength(128)] string jobId,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await pbs.GetSyncRunsAsync(serverId, jobId.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_mute", Title = "Get why a PBS is silent", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Why a PBS server does not answer, its management card as declared (never the password) and the power state read from the card.")]
    [McpMirror(typeof(PbsMuteController), nameof(PbsMuteController.ReadAsync))]
    public Task<string> GetPbsMuteAsync([Description(PbsHelp)] [Required] [MaxLength(64)] string id,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadPbsAsync(id, async serverId => InfraMcpRules.Describe(await mute.ReadAsync(serverId, ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_restore_options", Title = "Get the choices to restore a PBS backup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Choices to restore one PBS backup as a new machine: free number, nodes and their load, storages, machine that still holds the number. Time is the backup time in Unix seconds.")]
    [McpMirror(typeof(PbsRestoreController), nameof(PbsRestoreController.OptionsAsync))]
    public Task<string> GetPbsRestoreOptionsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(PbsHelp)] [Required] [MaxLength(64)] string serverId,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("Backup type.")] [Required] [AllowedValues("vm", "ct")] string type,
        [Description("Machine number of the backup.")] [Required] [MaxLength(64)] string backupId,
        [Description("Backup time, Unix seconds (from get_pbs_snapshots).")] [Range(0, 253_402_300_799)] long time,
        [Description(NamespaceHelp)] [MaxLength(256)] string? ns = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await restore.GetOptionsAsync(dc, serverId.Trim(), store.Trim(),
            string.IsNullOrWhiteSpace(ns) ? null : ns.Trim(), type, backupId.Trim(), DateTimeOffset.FromUnixTimeSeconds(time), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_pbs_restore_tests", Title = "Get the restore tests of a PBS backup", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Restore tests already made for the backups of one machine of a PBS datastore: date, outcome, where it was restored.")]
    [McpMirror(typeof(PbsRestoreController), nameof(PbsRestoreController.TestsAsync))]
    public Task<string> GetPbsRestoreTestsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description(PbsHelp)] [Required] [MaxLength(64)] string serverId,
        [Description(StoreHelp)] [Required] [MaxLength(64)] string store,
        [Description("Backup type.")] [Required] [AllowedValues("vm", "ct")] string type,
        [Description("Machine number of the backup.")] [Required] [MaxLength(64)] string backupId,
        [Description(NamespaceHelp)] [MaxLength(256)] string? ns = null,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await restoreTests.ListAsync(dc, serverId.Trim(), store.Trim(),
            string.IsNullOrWhiteSpace(ns) ? null : ns.Trim(), type, backupId.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_storage_nfs_exports", Title = "List the shares of an NFS server", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Shares offered by an NFS server (name or IPv4), as seen from a node of the cluster, before adding it as a storage. Nothing is changed.")]
    [McpMirror(typeof(StorageAddController), nameof(StorageAddController.GetNfsExportsAsync))]
    public Task<string> GetStorageNfsExportsAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("NFS server, name or IPv4.")] [Required] [MaxLength(253)] string server,
        [Description(LimitHelp)] [Range(1, InfraMcpRules.MaxLimit)] int? limit = null, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await storageAdd.NfsExportsAsync(dc, server.Trim(), ct), InfraMcpRules.Limit(limit)), ct);

    [McpServerTool(Name = "get_storage_pbs_fingerprint", Title = "Get the fingerprint of a PBS for a storage", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Certificate fingerprint of a PBS server (name or IPv4): the one pinned in the app, else read from the server, to add a PBS storage. Nothing is changed.")]
    [McpMirror(typeof(StorageAddController), nameof(StorageAddController.GetPbsFingerprintAsync))]
    public Task<string> GetStoragePbsFingerprintAsync([Description(DatacenterHelp)] [Required] [MaxLength(64)] string datacenter,
        [Description("PBS server, name or IPv4.")] [Required] [MaxLength(253)] string server, CancellationToken ct = default) =>
        ReadDatacenterAsync(datacenter, async dc => InfraMcpRules.Describe(await storageAdd.PbsFingerprintAsync(dc, server.Trim(), ct), InfraMcpRules.MaxLimit), ct);
}
