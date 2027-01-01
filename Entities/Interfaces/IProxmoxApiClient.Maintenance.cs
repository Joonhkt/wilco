using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Node maintenance (wizard) ---

    /// <summary>Per node: evacuated VMs waiting to return, maintenance in progress.</summary>
    Task<ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>> GetMaintenanceStatusAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Preview of a node's maintenance with these operations (nothing is modified).</summary>
    /// <summary>Excerpt from the changelog of a pending package (read-only).</summary>
    Task<ApiResponse<PackageChangelogDto>> GetPackageChangelogAsync(string datacenterId, string node, string package, string? version, CancellationToken ct = default);

    Task<ApiResponse<MaintenancePreviewDto>> PreviewMaintenanceAsync(string datacenterId, string node, MaintenanceRequest request, CancellationToken ct = default);

    /// <summary>"Confirm" a node's maintenance: the checks of "Run", without writing anything or asking for arming.</summary>
    Task<ApiResponse<ClusterSimulationDto>> SimulateMaintenanceAsync(string datacenterId, string node, MaintenanceRequest request, CancellationToken ct = default);

    /// <summary>Starts the maintenance: one job with subtasks; <paramref name="replaces" />: reopened schedule, removed once started.</summary>
    Task<ApiResponse<JobDto>> StartMaintenanceAsync(string datacenterId, string node, MaintenanceRequest request, int? replaces = null,
        CancellationToken ct = default);

    /// <summary>Schedules a node's maintenance (or its evacuation, its return) for later.</summary>
    Task<ApiResponse<ScheduledMaintenanceDto>> ScheduleMaintenanceAsync(string datacenterId, string node, MaintenanceScheduleRequest request,
        CancellationToken ct = default);

    /// <summary>Scheduled maintenances (pending, or refused at the set time) of the visible datacenters.</summary>
    Task<ApiResponse<IReadOnlyList<ScheduledMaintenanceDto>>> GetScheduledMaintenancesAsync(CancellationToken ct = default);

    /// <summary>Cancels a scheduled maintenance.</summary>
    Task<ApiResponse<bool>> CancelScheduledMaintenanceAsync(int id, CancellationToken ct = default);

    /// <summary>Preview of the update of the whole cluster (servers, pending updates, mode, refusals).</summary>
    Task<ApiResponse<ClusterUpdatePreviewDto>> PreviewClusterUpdateAsync(string datacenterId, MaintenanceUpdateMode? mode,
        ClusterMaintenanceAction action = ClusterMaintenanceAction.Update, CancellationToken ct = default);

    /// <summary>Simulation of "The whole cluster": the launch checks, server by server, without writing anything.</summary>
    Task<ApiResponse<ClusterSimulationDto>> SimulateClusterUpdateAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct = default);

    /// <summary>Starts the update of the whole cluster: the maintenance of each server, one after the other.</summary>
    Task<ApiResponse<JobDto>> StartClusterUpdateAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct = default);

    /// <summary>Migration plan of "The whole cluster" recomputed for the given order and choices (nothing is modified).</summary>
    Task<ApiResponse<ClusterPlanDto>> PlanClusterUpdateAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct = default);

    /// <summary>Switches the datacenter's HA shutdown policy to "migrate" (arming required); returns the previous policy.</summary>
    Task<ApiResponse<string>> SetHaMigratePolicyAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>Resumes a maintenance that stopped before the end (same job, same number); arming required.</summary>
    Task<ApiResponse<JobDto>> ResumeMaintenanceAsync(string datacenterId, string jobId, CancellationToken ct = default);

    /// <summary>Return ignored: the VMs evacuated from the node stay where they are ("Bring back" banner of the host page); returns their count.</summary>
    Task<ApiResponse<int>> DismissReturnAsync(string datacenterId, string node, CancellationToken ct = default);

    // --- SSH key for node maintenance (Integrations) ---

    Task<ApiResponse<NodeSshStatusDto>> GetNodeSshAsync(CancellationToken ct = default);
    Task<ApiResponse<NodeSshStatusDto>> CreateNodeSshKeyAsync(CancellationToken ct = default);
    Task<ApiResponse<bool>> DeleteNodeSshKeyAsync(CancellationToken ct = default);
    Task<ApiResponse<bool>> ForgetNodeSshHostAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>The person compared this fingerprint of a node or a PBS: the changes may go through the key.</summary>
    Task<ApiResponse<bool>> ConfirmNodeSshHostAsync(string datacenterId, string node, string fingerprint, CancellationToken ct = default);

    Task<ApiResponse<NodeSshTestDto>> TestNodeSshAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Replaces the maintenance script of a joined node or PBS with the application's one (arming required).</summary>
    Task<ApiResponse<NodeSshTestDto>> UpdateNodeSshScriptAsync(string datacenterId, string node, CancellationToken ct = default);

    // --- Optimizations of nodes and PBS servers (Tools › Optimizations) ---

    /// <summary>Nodes of the datacenter: CPU governor, subscription banner, script version (read with the SSH key on joined nodes).</summary>
    Task<ApiResponse<NodeTuningListDto>> GetNodeTuningAsync(string datacenterId, CancellationToken ct = default);

    /// <summary>PBS server: subscription banner, script version.</summary>
    Task<ApiResponse<NodeTuningListDto>> GetPbsTuningAsync(string serverId, CancellationToken ct = default);

    /// <summary>Sets a node's CPU governor and remembers it for that node (arming required).</summary>
    /// <summary>Sets a node's governor; <paramref name="followDefault" />: the one from the Settings, which the node will follow again.</summary>
    Task<ApiResponse<NodeTuningDto>> SetNodeGovernorAsync(string datacenterId, string node, string governor, bool followDefault = false,
        CancellationToken ct = default);

    /// <summary>Removes the "no subscription" banner from a node (arming required); applied again after each update.</summary>
    Task<ApiResponse<NodeTuningDto>> RemoveNodeNagAsync(string datacenterId, string node, CancellationToken ct = default);

    /// <summary>Removes the "no subscription" banner from a PBS (arming required).</summary>
    Task<ApiResponse<NodeTuningDto>> RemovePbsNagAsync(string serverId, CancellationToken ct = default);

    // --- Job subtasks ---

    /// <summary>Answer to the manual action of a waiting step: "Done" or "Skip".</summary>
    Task<ApiResponse<JobDto>> ResolveJobManualAsync(string jobId, int stepIndex, JobManualResolution resolution, CancellationToken ct = default);

    /// <summary>"Skip" a step that moves a VM or a disk, waiting or running (<see cref="JobStepDto.CanPass" />).</summary>
    Task<ApiResponse<JobDto>> PassJobStepAsync(string jobId, int stepIndex, CancellationToken ct = default);

    /// <summary>Answer to a step's multiple-choice question (<see cref="JobManualActionDto.Choices" />): the identifier of the choice.</summary>
    Task<ApiResponse<JobDto>> ResolveJobChoiceAsync(string jobId, int stepIndex, string choice, CancellationToken ct = default);

    /// <summary>Lets a job suspended by the failure of a blocking subtask continue (admins).</summary>
    Task<ApiResponse<JobDto>> ContinueJobAsync(string jobId, CancellationToken ct = default);

    /// <summary>"Fixed, try again": the failed blocking subtask replays its failed steps; if they succeed, the rest resumes (admins).</summary>
    Task<ApiResponse<JobDto>> RetryJobPhaseAsync(string jobId, CancellationToken ct = default);

    /// <summary>"Retry the task" of a step whose task was lost with its node.</summary>
    Task<ApiResponse<JobDto>> RetryJobStepAsync(string jobId, int stepIndex, CancellationToken ct = default);

    /// <summary>Technical output of a step (log of a node update…).</summary>
    Task<ApiResponse<JobStepOutputDto>> GetJobStepOutputAsync(string jobId, int stepIndex, CancellationToken ct = default);

    /// <summary>Last screenshot of the server's screen taken during a step (waiting for a node to stop or come back).</summary>
    Task<ApiResponse<JobStepScreenDto>> GetJobStepScreenAsync(string jobId, int stepIndex, CancellationToken ct = default);

    /// <summary>wilco log of a job, of one of its subtasks or of one of its steps.</summary>
    Task<ApiResponse<JobJournalDto>> GetJobJournalAsync(string jobId, int? stepIndex = null, int? phaseIndex = null, CancellationToken ct = default);
}
