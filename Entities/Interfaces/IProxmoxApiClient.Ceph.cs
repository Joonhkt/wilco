using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Ceph (Ceph page) ---
    Task<ApiResponse<IReadOnlyList<CephDatacenterDto>>> GetCephDatacentersAsync(CancellationToken ct = default);

    /// <summary>Ceph view: read again at once (<paramref name="refresh" />), otherwise the last background reading.</summary>
    Task<ApiResponse<CephOverviewDto>> GetCephOverviewAsync(string datacenterId, bool refresh, CancellationToken ct = default);

    /// <summary>Ceph and PG report, "Apply": writes the suggested pg_num of a pool.</summary>
    Task<ApiResponse<OperationResult>> ApplyCephPgAsync(string datacenterId, string pool, int pgNum, CancellationToken ct = default);

    /// <summary>"Ceph paused": pause flags set, other flags, Ceph operation in progress.</summary>
    Task<ApiResponse<CephPauseDto>> GetCephPauseAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Pauses Ceph (noout, norebalance; advanced: nobackfill, norecover) or resumes it (arming required).</summary>
    Task<ApiResponse<OperationResult>> SetCephPauseAsync(string datacenterId, CephPauseRequest request, CancellationToken ct = default);

    /// <summary>DR capacity, "Ignore…": the VM becomes a known risk (Health decision).</summary>
    Task<ApiResponse<HealthDecisionDto>> IgnorePraRiskAsync(PraIgnoreRequest request, CancellationToken ct = default);

    // --- Configure Ceph (tool) and actions on an OSD (Ceph page): each one a job ---

    /// <summary>Nodes, Ceph state, roles in place, free disks and choices suggested by default.</summary>
    Task<ApiResponse<CephSetupPlanDto>> GetCephSetupPlanAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Encryption of each OSD: Ceph (dm-crypt) and hardware (SED) of its disk.</summary>
    Task<ApiResponse<CephEncryptionDto>> GetCephEncryptionAsync(string datacenterId, CancellationToken ct = default);

    Task<ApiResponse<JobDto>> StartCephSetupAsync(string datacenterId, CephSetupRequest request, CancellationToken ct = default);

    /// <summary>Window of an action on an OSD: disk, Ceph health, refusals.</summary>
    Task<ApiResponse<CephOsdActionInfoDto>> GetCephOsdActionAsync(string datacenterId, int osdId, CancellationToken ct = default);

    /// <summary>"Restart" an OSD: noout, restart, noout removed.</summary>
    Task<ApiResponse<JobDto>> RestartCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Stop" a running OSD (refused if Ceph says stopping it is not safe).</summary>
    Task<ApiResponse<JobDto>> StopCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Take out" an OSD (out, it keeps running); refused if a pool would drop below its min_size.</summary>
    Task<ApiResponse<JobDto>> OutCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Put back" an OSD that was taken out of the cluster (in).</summary>
    Task<ApiResponse<JobDto>> InCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Make room": diagnosis and suggested actions (read-only).</summary>
    Task<ApiResponse<CephCleanupDto>> GetCephCleanupAsync(string datacenterId, string? node = null, CancellationToken ct = default);

    /// <summary>"Clean up": the ticked actions, one job.</summary>
    Task<ApiResponse<JobDto>> StartCephCleanupAsync(string datacenterId, CephCleanupRequest request, CancellationToken ct = default);

    /// <summary>"Start" a stopped OSD: reset-failed, start, return awaited.</summary>
    Task<ApiResponse<JobDto>> StartCephOsdAsync(string datacenterId, int osdId, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Recreate" an OSD: out, wait for "emptied", stop, deletion, creation, start (name retyped).</summary>
    Task<ApiResponse<JobDto>> RecreateCephOsdAsync(string datacenterId, int osdId, CephOsdRecreateRequest request, CancellationToken ct = default);

    /// <summary>"Remove" an OSD: out, wait for "emptied", stop, deletion, disk wiped (name retyped).</summary>
    Task<ApiResponse<JobDto>> RemoveCephOsdAsync(string datacenterId, int osdId, CephOsdRemoveRequest request, CancellationToken ct = default);

    /// <summary>"Wipe" window of an orphan OSD: LVM group to delete, reasons for a refusal.</summary>
    Task<ApiResponse<CephOrphanInfoDto>> GetCephOrphanAsync(string datacenterId, string node, string disk, CancellationToken ct = default);

    /// <summary>"Ceph sites": site of each node, pool copies spread across sites (one job).</summary>
    Task<ApiResponse<JobDto>> SetCephSitesAsync(string datacenterId, CephSitesRequest request, CancellationToken ct = default);

    /// <summary>"Align" a node whose Ceph is behind: Ceph packages, then monitor, manager and OSDs restarted one by one (one job).</summary>
    Task<ApiResponse<JobDto>> AlignCephAsync(string datacenterId, CephAlignRequest request, CancellationToken ct = default);

    /// <summary>"Restart Ceph on a node": the node's daemons in order, and whether Ceph accepts stopping them now (nothing is modified).</summary>
    Task<ApiResponse<CephRestartPlanDto>> GetCephRestartPlanAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>"Restart Ceph on a node": daemons restarted one by one, each with Ceph's approval, active MDS handed over to a standby first (one job).</summary>
    Task<ApiResponse<JobDto>> RestartCephNodeAsync(string datacenterId, CephRestartRequest request, CancellationToken ct = default);

    /// <summary>"Add disks": one OSD per chosen free disk, created one by one (one job).</summary>
    Task<ApiResponse<JobDto>> AddCephOsdsAsync(string datacenterId, CephOsdBatchRequest request, CancellationToken ct = default);

    /// <summary>"New pool" and "New CephFS": Ceph read again (nodes, pools, storages, rules, MDS, CephFS).</summary>
    Task<ApiResponse<CephCreatePlanDto>> GetCephCreatePlanAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>"New pool" (no. 32·57): one job.</summary>
    Task<ApiResponse<JobDto>> CreateCephPoolAsync(string datacenterId, CephPoolCreateRequest request, CancellationToken ct = default);

    /// <summary>"New CephFS" (no. 32·58, 32·59): one job.</summary>
    Task<ApiResponse<JobDto>> CreateCephFsAsync(string datacenterId, CephFsCreateRequest request, CancellationToken ct = default);

    /// <summary>"Wipe" the disk of an orphan OSD (disk name retyped).</summary>
    Task<ApiResponse<JobDto>> WipeCephOrphanAsync(string datacenterId, string node, string disk, CephOrphanWipeRequest request, CancellationToken ct = default);

    /// <summary>Stopped Ceph services (OSD "down", monitor out of quorum) and their cause, read with the SSH key (read-only).</summary>
    Task<ApiResponse<CephFailuresDto>> GetCephFailuresAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>"Unblock and restart" an OSD, "Restart the monitor": reset-failed, restart, return and rebuild followed (one job).</summary>
    Task<ApiResponse<JobDto>> UnblockCephServiceAsync(string datacenterId, string service, bool ignoreConsistency = false, CancellationToken ct = default);

    /// <summary>"Clean up the alerts" (no. 32·91), read-only: recent daemon crashes not yet archived, and alerts that will remain (never hidden).</summary>
    Task<ApiResponse<CephAlertsDto>> GetCephAlertsAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>"Clean up the alerts" (no. 32·91): archives the recent crashes shown; returns what is archived and the alerts that remain.</summary>
    Task<ApiResponse<CephAlertsCleanDto>> CleanCephAlertsAsync(string datacenterId, CephAlertsCleanRequest request, CancellationToken ct = default);

    /// <summary>Ceph consistency check before an action: discrepancies between the monmap, ceph.conf, the directories and the services, with their repair (read-only).</summary>
    Task<ApiResponse<CephConsistencyDto>> GetCephConsistencyAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Repair a consistency discrepancy (an armed job).</summary>
    Task<ApiResponse<JobDto>> RepairCephConsistencyAsync(string datacenterId, CephRepairRequest request, CancellationToken ct = default);

    /// <summary>Autoscaler of a Ceph pool (on, warn, off): pg_autoscale_mode written, task followed.</summary>
    Task<ApiResponse<OperationResult>> SetCephAutoscaleAsync(string datacenterId, string pool, string mode, CancellationToken ct = default);

    /// <summary>Size quota of a Ceph pool (bytes, 0: removed), with the SSH key.</summary>
    Task<ApiResponse<OperationResult>> SetCephQuotaAsync(string datacenterId, string pool, CephQuotaRequest request, CancellationToken ct = default);

    /// <summary>Deep scrub of a Ceph PG or pool, with the SSH key.</summary>
    Task<ApiResponse<OperationResult>> ScrubCephAsync(string datacenterId, CephScrubRequest request, CancellationToken ct = default);

    /// <summary>Repair of a damaged Ceph PG, with the SSH key.</summary>
    Task<ApiResponse<OperationResult>> RepairCephPgAsync(string datacenterId, CephPgRepairRequest request, CancellationToken ct = default);

    /// <summary>Ceph log, most recent first.</summary>
    Task<ApiResponse<CephLogDto>> GetCephLogAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>"Edit the pool": one job.</summary>
    Task<ApiResponse<JobDto>> EditCephPoolAsync(string datacenterId, string pool, CephPoolEditRequest request, CancellationToken ct = default);

    /// <summary>What destroying a pool or a CephFS would take with it, and what prevents it.</summary>
    Task<ApiResponse<CephDestroyPlanDto>> GetCephDestroyPlanAsync(string datacenterId, string name, bool fileSystem, CancellationToken ct = default);

    /// <summary>"Destroy" a pool or a CephFS, name retyped: one job.</summary>
    Task<ApiResponse<JobDto>> DestroyCephAsync(string datacenterId, string name, bool fileSystem, CephDestroyRequest request, CancellationToken ct = default);

    /// <summary>"New CRUSH rule" (no. 32·76): one job.</summary>
    Task<ApiResponse<JobDto>> CreateCephCrushRuleAsync(string datacenterId, CephCrushRuleRequest request, CancellationToken ct = default);

    /// <summary>"Edit" a CRUSH rule (no. 32·77): one job.</summary>
    Task<ApiResponse<JobDto>> EditCephCrushRuleAsync(string datacenterId, string rule, CephCrushRuleRequest request, CancellationToken ct = default);

    /// <summary>"Delete" a CRUSH rule (no. 32·78): one job.</summary>
    Task<ApiResponse<JobDto>> DeleteCephCrushRuleAsync(string datacenterId, string rule, CancellationToken ct = default);
}
