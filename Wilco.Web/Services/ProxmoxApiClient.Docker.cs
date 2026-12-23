using Entities.Models;
using Entities.Services;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Docker ---

    private static string Docker(string datacenterId, int vmId) => $"{Guest(datacenterId, vmId)}/docker";

    public Task<ApiResponse<DockerOverviewDto>> GetDockerAsync(CancellationToken ct = default) => GetAsync<DockerOverviewDto>("/docker", ct);

    public Task<ApiResponse<DockerHostDto>> GetDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<DockerHostDto>(Docker(datacenterId, vmId), ct);

    public Task<ApiResponse<DockerOverviewDto>> EnsureDockerKeyAsync(CancellationToken ct = default) => PostAsync<DockerOverviewDto>("/docker/key", new { }, ct);

    public Task<ApiResponse<DockerTryDto>> TryDockerHostAsync(string datacenterId, int vmId, DockerHostRequest request, CancellationToken ct = default) =>
        PostAsync<DockerTryDto>($"{Docker(datacenterId, vmId)}/try", request, ct);

    public Task<ApiResponse<DockerAgentProbeDto>> ProbeDockerAgentAsync(string datacenterId, int vmId, string? address, CancellationToken ct = default) =>
        GetAsync<DockerAgentProbeDto>($"{Docker(datacenterId, vmId)}/agent{(string.IsNullOrWhiteSpace(address) ? "" : "?address=" + Uri.EscapeDataString(address.Trim()))}", ct);

    public Task<ApiResponse<DockerTryDto>> InstallDockerKeyByAgentAsync(string datacenterId, int vmId, DockerAgentKeyRequest request, CancellationToken ct = default) =>
        PostAsync<DockerTryDto>($"{Docker(datacenterId, vmId)}/agent-key", request, ct);

    public Task<ApiResponse<IReadOnlyList<DockerSearchItemDto>>> GetDockerContainersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DockerSearchItemDto>>("/docker/containers", ct);

    public Task<ApiResponse<DockerHostReadDto>> CheckDockerUpdatesAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<DockerHostReadDto>($"{Docker(datacenterId, vmId)}/updates", ct);

    public Task<ApiResponse<DockerHostReadDto>> ReadDockerHostAsync(string datacenterId, int vmId, bool refresh = true, CancellationToken ct = default) =>
        GetAsync<DockerHostReadDto>($"{Docker(datacenterId, vmId)}/read{(refresh ? "" : "?refresh=false")}", ct);

    public Task<ApiResponse<DockerHostDto>> SaveDockerHostAsync(string datacenterId, int vmId, DockerHostRequest request, CancellationToken ct = default) =>
        SendApiAsync<DockerHostDto>(() => http.PutAsJsonAsync(Url(Docker(datacenterId, vmId)), request, _PostOptions, ct), ct);

    public Task<ApiResponse<DockerHostDto>> TestDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        PostAsync<DockerHostDto>($"{Docker(datacenterId, vmId)}/test", new { }, ct);

    public Task<ApiResponse<DockerHostDto>> ForgetDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        SendApiAsync<DockerHostDto>(() => http.DeleteAsync(Url(Docker(datacenterId, vmId)), ct), ct);

    public Task<ApiResponse<JobDto>> RunDockerActionAsync(string datacenterId, int vmId, DockerActionRequest request, CancellationToken ct = default) =>
        // Several containers: bulk actions route ("bulk" limit).
        PostAsync<JobDto>($"{Docker(datacenterId, vmId)}/{(request.Names is { Count: > 1 } ? "bulk-" : "")}{(DockerRules.IsPower(request.Action) ? "power" : "change")}",
            request, ct);

    public Task<ApiResponse<DockerStackFilesDto>> GetDockerFilesAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default) =>
        GetAsync<DockerStackFilesDto>($"{Docker(datacenterId, vmId)}/stacks/{E(stack)}/files", ct);

    public Task<ApiResponse<JobDto>> CreateDockerStackAsync(string datacenterId, int vmId, NewStackRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{Docker(datacenterId, vmId)}/stacks", request, ct);

    public Task<ApiResponse<ComposeUrlDto>> FetchComposeAsync(string datacenterId, int vmId, string url, CancellationToken ct = default) =>
        PostAsync<ComposeUrlDto>($"{Docker(datacenterId, vmId)}/compose-url", new ComposeUrlRequest { Url = url }, ct);

    public Task<ApiResponse<DockerStackFilesDto>> SaveDockerFilesAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request,
        CancellationToken ct = default) =>
        SendApiAsync<DockerStackFilesDto>(() => http.PutAsJsonAsync(Url($"{Docker(datacenterId, vmId)}/stacks/{E(stack)}/files"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<JobDto>> ApplyDockerFilesAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{Docker(datacenterId, vmId)}/stacks/{E(stack)}/apply", request, ct);

    public Task<ApiResponse<DockerAppliedDto>> GetDockerAppliedAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default) =>
        GetAsync<DockerAppliedDto>($"{Docker(datacenterId, vmId)}/stacks/{E(stack)}/applied", ct);

    public Task<ApiResponse<DockerDiskDto>> GetDockerDiskAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<DockerDiskDto>($"{Docker(datacenterId, vmId)}/disk", ct);

    public Task<ApiResponse<DockerPreviousDto>> GetDockerPreviousAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default) =>
        GetAsync<DockerPreviousDto>($"{Docker(datacenterId, vmId)}/stacks/{E(stack)}/previous", ct);

    public Task<ApiResponse<JobDto>> RevertDockerStackAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{Docker(datacenterId, vmId)}/stacks/{E(stack)}/revert", new { }, ct);

    public Task<ApiResponse<JobDto>> CleanDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{Docker(datacenterId, vmId)}/clean", new { }, ct);

    public Task<ApiResponse<JobDto>> CopyDockerStackAsync(string datacenterId, int vmId, DockerStackCopyRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"{Docker(datacenterId, vmId)}/stacks/copy", request, ct);

    public Task<ApiResponse<bool>> AbandonDockerSessionAsync(string datacenterId, int vmId, string sessionId, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"{Docker(datacenterId, vmId)}/sessions/{E(sessionId)}"), ct), ct);

    public Task<ApiResponse<DockerSessionDto>> OpenDockerSessionAsync(string datacenterId, int vmId, DockerSessionRequest request, bool terminal,
        CancellationToken ct = default) =>
        PostAsync<DockerSessionDto>($"{Docker(datacenterId, vmId)}/{(terminal ? "terminal" : "logs")}", request, ct);
}
