using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Node maintenance (wizard) ---

    public Task<ApiResponse<IReadOnlyList<NodeMaintenanceStatusDto>>> GetMaintenanceStatusAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<NodeMaintenanceStatusDto>>($"/datacenters/{E(datacenterId)}/maintenance", ct);

    public Task<ApiResponse<PackageChangelogDto>> GetPackageChangelogAsync(string datacenterId, string node, string package, string? version,
        CancellationToken ct = default) =>
        GetAsync<PackageChangelogDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/changelog?package={E(package)}"
                                      + (version is null ? "" : $"&version={E(version)}"), ct);

    public Task<ApiResponse<MaintenancePreviewDto>> PreviewMaintenanceAsync(string datacenterId, string node, MaintenanceRequest request,
        CancellationToken ct = default) =>
        PostAsync<MaintenancePreviewDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/preview", request, ct);

    public Task<ApiResponse<ClusterSimulationDto>> SimulateMaintenanceAsync(string datacenterId, string node, MaintenanceRequest request,
        CancellationToken ct = default) =>
        PostAsync<ClusterSimulationDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/simulate", request, ct);

    public Task<ApiResponse<JobDto>> StartMaintenanceAsync(string datacenterId, string node, MaintenanceRequest request, int? replaces = null,
        CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}"
                          + (replaces is { } id ? $"?replaces={id.ToString(CultureInfo.InvariantCulture)}" : ""), request, ct);

    public Task<ApiResponse<ScheduledMaintenanceDto>> ScheduleMaintenanceAsync(string datacenterId, string node, MaintenanceScheduleRequest request,
        CancellationToken ct = default) =>
        PostAsync<ScheduledMaintenanceDto>($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/schedule", request, ct);

    public Task<ApiResponse<IReadOnlyList<ScheduledMaintenanceDto>>> GetScheduledMaintenancesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ScheduledMaintenanceDto>>("/maintenance/scheduled", ct);

    public Task<ApiResponse<bool>> CancelScheduledMaintenanceAsync(int id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/maintenance/scheduled/{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}"), ct), ct);

    public Task<ApiResponse<ClusterUpdatePreviewDto>> PreviewClusterUpdateAsync(string datacenterId, MaintenanceUpdateMode? mode,
        ClusterMaintenanceAction action = ClusterMaintenanceAction.Update, CancellationToken ct = default) =>
        GetAsync<ClusterUpdatePreviewDto>($"/datacenters/{E(datacenterId)}/maintenance/cluster/preview?action={action}"
                                          + (mode is { } m ? $"&mode={m}" : ""), ct);

    public Task<ApiResponse<ClusterSimulationDto>> SimulateClusterUpdateAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterSimulationDto>($"/datacenters/{E(datacenterId)}/maintenance/cluster/simulate", request, ct);

    public Task<ApiResponse<JobDto>> StartClusterUpdateAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/maintenance/cluster", request, ct);

    public Task<ApiResponse<ClusterPlanDto>> PlanClusterUpdateAsync(string datacenterId, ClusterUpdateRequest request, CancellationToken ct = default) =>
        PostAsync<ClusterPlanDto>($"/datacenters/{E(datacenterId)}/maintenance/cluster/plan", request, ct);

    public Task<ApiResponse<JobDto>> ResumeMaintenanceAsync(string datacenterId, string jobId, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/maintenance/resume/{E(jobId)}"), null, ct), ct);

    public Task<ApiResponse<int>> DismissReturnAsync(string datacenterId, string node, CancellationToken ct = default) =>
        SendApiAsync<int>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/maintenance/{E(node)}/dismiss-return"), null, ct), ct);

    public Task<ApiResponse<string>> SetHaMigratePolicyAsync(string datacenterId, CancellationToken ct = default) =>
        SendApiAsync<string>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/maintenance/ha-policy"), null, ct), ct);

    // --- SSH key for node maintenance (Integrations) ---

    public Task<ApiResponse<NodeSshStatusDto>> GetNodeSshAsync(CancellationToken ct = default) => GetAsync<NodeSshStatusDto>("/node-ssh", ct);

    public Task<ApiResponse<NodeSshStatusDto>> CreateNodeSshKeyAsync(CancellationToken ct = default) =>
        SendApiAsync<NodeSshStatusDto>(() => http.PostAsync(Url("/node-ssh/key"), null, ct), ct);

    public Task<ApiResponse<bool>> DeleteNodeSshKeyAsync(CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url("/node-ssh/key"), ct), ct);

    public Task<ApiResponse<bool>> ForgetNodeSshHostAsync(string datacenterId, string node, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/node-ssh/hosts/{E(datacenterId)}/{E(node)}"), ct), ct);

    public Task<ApiResponse<bool>> ConfirmNodeSshHostAsync(string datacenterId, string node, string fingerprint, CancellationToken ct = default) =>
        PostAsync<bool>($"/node-ssh/hosts/{E(datacenterId)}/{E(node)}/confirm", new HostKeyConfirmRequest { Fingerprint = fingerprint }, ct);

    public Task<ApiResponse<NodeSshTestDto>> TestNodeSshAsync(string datacenterId, string node, CancellationToken ct = default) =>
        SendApiAsync<NodeSshTestDto>(() => http.PostAsync(Url($"/node-ssh/test/{E(datacenterId)}/{E(node)}"), null, ct), ct);

    public Task<ApiResponse<NodeSshTestDto>> UpdateNodeSshScriptAsync(string datacenterId, string node, CancellationToken ct = default) =>
        SendApiAsync<NodeSshTestDto>(() => http.PostAsync(Url($"/node-ssh/script/{E(datacenterId)}/{E(node)}"), null, ct), ct);

    // --- Optimizations of nodes and PBS servers (Tools › Optimizations) ---

    public Task<ApiResponse<NodeTuningListDto>> GetNodeTuningAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<NodeTuningListDto>($"/datacenters/{E(datacenterId)}/node-tuning", ct);

    public Task<ApiResponse<NodeTuningListDto>> GetPbsTuningAsync(string serverId, CancellationToken ct = default) =>
        GetAsync<NodeTuningListDto>($"/pbs/{E(serverId)}/node-tuning", ct);

    public Task<ApiResponse<NodeTuningDto>> SetNodeGovernorAsync(string datacenterId, string node, string governor, bool followDefault = false,
        CancellationToken ct = default) =>
        PostAsync<NodeTuningDto>($"/datacenters/{E(datacenterId)}/node-tuning/{E(node)}/governor",
            new NodeGovernorRequest { Governor = governor, FollowDefault = followDefault }, ct);

    public Task<ApiResponse<NodeTuningDto>> RemoveNodeNagAsync(string datacenterId, string node, CancellationToken ct = default) =>
        SendApiAsync<NodeTuningDto>(() => http.PostAsync(Url($"/datacenters/{E(datacenterId)}/node-tuning/{E(node)}/subscription-nag"), null, ct), ct);

    public Task<ApiResponse<NodeTuningDto>> RemovePbsNagAsync(string serverId, CancellationToken ct = default) =>
        SendApiAsync<NodeTuningDto>(() => http.PostAsync(Url($"/pbs/{E(serverId)}/node-tuning/subscription-nag"), null, ct), ct);

    // --- Job subtasks ---

    public Task<ApiResponse<JobDto>> ResolveJobManualAsync(string jobId, int stepIndex, JobManualResolution resolution, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/jobs/{E(jobId)}/steps/{stepIndex.ToString(CultureInfo.InvariantCulture)}/manual", new JobManualRequest { Resolution = resolution }, ct);

    public Task<ApiResponse<JobDto>> PassJobStepAsync(string jobId, int stepIndex, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/jobs/{E(jobId)}/steps/{stepIndex.ToString(CultureInfo.InvariantCulture)}/pass", new { }, ct);

    public Task<ApiResponse<JobDto>> ResolveJobChoiceAsync(string jobId, int stepIndex, string choice, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/jobs/{E(jobId)}/steps/{stepIndex.ToString(CultureInfo.InvariantCulture)}/manual",
            new JobManualRequest { Resolution = JobManualResolution.Done, Choice = choice }, ct);

    public Task<ApiResponse<JobDto>> ContinueJobAsync(string jobId, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsync(Url($"/jobs/{E(jobId)}/continue"), null, ct), ct);

    public Task<ApiResponse<JobDto>> RetryJobPhaseAsync(string jobId, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsync(Url($"/jobs/{E(jobId)}/retry-phase"), null, ct), ct);

    public Task<ApiResponse<JobDto>> RetryJobStepAsync(string jobId, int stepIndex, CancellationToken ct = default) =>
        SendApiAsync<JobDto>(() => http.PostAsync(Url($"/jobs/{E(jobId)}/steps/{stepIndex.ToString(CultureInfo.InvariantCulture)}/retry"), null, ct), ct);

    public Task<ApiResponse<JobStepOutputDto>> GetJobStepOutputAsync(string jobId, int stepIndex, CancellationToken ct = default) =>
        GetAsync<JobStepOutputDto>($"/jobs/{E(jobId)}/steps/{stepIndex.ToString(CultureInfo.InvariantCulture)}/output", ct);

    public async Task<ApiResponse<JobStepScreenDto>> GetJobStepScreenAsync(string jobId, int stepIndex, CancellationToken ct = default)
    {
        // "View as": the image follows the same rule as the output (the job must be visible).
        FlowViewAs();
        try
        {
            using var response = await http.GetAsync(Url($"/jobs/{E(jobId)}/steps/{stepIndex.ToString(CultureInfo.InvariantCulture)}/screen"), ct);
            if (response.IsSuccessStatusCode)
            {
                return ApiResponse<JobStepScreenDto>.Ok(new JobStepScreenDto
                {
                    Image = await response.Content.ReadAsByteArrayAsync(ct), ContentType = response.Content.Headers.ContentType?.MediaType ?? "image/png"
                });
            }

            return TransportError<JobStepScreenDto>(
                string.Format(CultureInfo.CurrentCulture, Messages.Error_Network_HttpStatus, (int)response.StatusCode, response.StatusCode),
                Truncate(await response.Content.ReadAsStringAsync(ct)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return TransportError<JobStepScreenDto>(Messages.Error_Network_Connection, ex.ToString());
        }
    }

    public Task<ApiResponse<JobJournalDto>> GetJobJournalAsync(string jobId, int? stepIndex = null, int? phaseIndex = null, CancellationToken ct = default)
    {
        var query = stepIndex is { } step ? $"?step={step.ToString(CultureInfo.InvariantCulture)}"
            : phaseIndex is { } phase ? $"?phase={phase.ToString(CultureInfo.InvariantCulture)}" : "";
        return GetAsync<JobJournalDto>($"/jobs/{E(jobId)}/journal{query}", ct);
    }
}
