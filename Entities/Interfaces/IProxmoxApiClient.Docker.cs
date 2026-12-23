using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Docker: hosts connected over SSH, stacks and containers ---

    /// <summary>wilco's Docker public key, connected hosts and VMs where Docker was seen.</summary>
    Task<ApiResponse<DockerOverviewDto>> GetDockerAsync(CancellationToken ct = default);

    Task<ApiResponse<DockerHostDto>> GetDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>wilco's Docker key, created at the first connection (right to connect).</summary>
    Task<ApiResponse<DockerOverviewDto>> EnsureDockerKeyAsync(CancellationToken ct = default);

    /// <summary>"Try" a connection before saving it: version, stacks, fingerprint.</summary>
    Task<ApiResponse<DockerTryDto>> TryDockerHostAsync(string datacenterId, int vmId, DockerHostRequest request, CancellationToken ct = default);

    /// <summary>Can the key be installed through the guest agent (and is the address an IP of the VM)? Otherwise the reason (default path).</summary>
    Task<ApiResponse<DockerAgentProbeDto>> ProbeDockerAgentAsync(string datacenterId, int vmId, string? address, CancellationToken ct = default);

    /// <summary>Installs wilco's key through the guest agent (account created if missing, docker group); arming, audit.</summary>
    Task<ApiResponse<DockerTryDto>> InstallDockerKeyByAgentAsync(string datacenterId, int vmId, DockerAgentKeyRequest request, CancellationToken ct = default);

    /// <summary>Containers of the connected hosts (last reading): global search.</summary>
    Task<ApiResponse<IReadOnlyList<DockerSearchItemDto>>> GetDockerContainersAsync(CancellationToken ct = default);

    /// <summary>Looks for updates of the host's images (read-only).</summary>
    Task<ApiResponse<DockerHostReadDto>> CheckDockerUpdatesAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Containers and stacks of the host, read at once.</summary>
    /// <summary>Last background reading (<paramref name="refresh" /> false), or read again at once over SSH.</summary>
    Task<ApiResponse<DockerHostReadDto>> ReadDockerHostAsync(string datacenterId, int vmId, bool refresh = true, CancellationToken ct = default);

    /// <summary>Connects the VM (or edits its connection) then tries it.</summary>
    Task<ApiResponse<DockerHostDto>> SaveDockerHostAsync(string datacenterId, int vmId, DockerHostRequest request, CancellationToken ct = default);

    Task<ApiResponse<DockerHostDto>> TestDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default);

    Task<ApiResponse<DockerHostDto>> ForgetDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Action on a stack or a container (job).</summary>
    Task<ApiResponse<JobDto>> RunDockerActionAsync(string datacenterId, int vmId, DockerActionRequest request, CancellationToken ct = default);

    Task<ApiResponse<DockerStackFilesDto>> GetDockerFilesAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default);

    /// <summary>New stack (job: files validated, "up -d").</summary>
    Task<ApiResponse<JobDto>> CreateDockerStackAsync(string datacenterId, int vmId, NewStackRequest request, CancellationToken ct = default);

    /// <summary>compose.yaml read from an address (git repository, "raw" link).</summary>
    Task<ApiResponse<ComposeUrlDto>> FetchComposeAsync(string datacenterId, int vmId, string url, CancellationToken ct = default);

    Task<ApiResponse<DockerStackFilesDto>> SaveDockerFilesAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request,
        CancellationToken ct = default);

    /// <summary>"Save and apply": checked, saved, then one job (images pulled, services restarted).</summary>
    Task<ApiResponse<JobDto>> ApplyDockerFilesAsync(string datacenterId, int vmId, string stack, DockerStackFilesRequest request, CancellationToken ct = default);

    /// <summary>Applied compose.yaml of a stack, kept by the API.</summary>
    Task<ApiResponse<DockerAppliedDto>> GetDockerAppliedAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default);

    /// <summary>"Copy to another host": the stack recreated on the destination host (job).</summary>
    Task<ApiResponse<DockerDiskDto>> GetDockerDiskAsync(string datacenterId, int vmId, CancellationToken ct = default);

    Task<ApiResponse<JobDto>> CleanDockerHostAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Images of a stack before its last update.</summary>
    Task<ApiResponse<DockerPreviousDto>> GetDockerPreviousAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default);

    /// <summary>"Roll back to the previous version" of a stack (job).</summary>
    Task<ApiResponse<JobDto>> RevertDockerStackAsync(string datacenterId, int vmId, string stack, CancellationToken ct = default);

    Task<ApiResponse<JobDto>> CopyDockerStackAsync(string datacenterId, int vmId, DockerStackCopyRequest request, CancellationToken ct = default);

    /// <summary>Session for live logs (stack or container) or for the terminal (container).</summary>
    /// <summary>Session opened but never attached (window closed while opening): removed by the API.</summary>
    Task<ApiResponse<bool>> AbandonDockerSessionAsync(string datacenterId, int vmId, string sessionId, CancellationToken ct = default);

    Task<ApiResponse<DockerSessionDto>> OpenDockerSessionAsync(string datacenterId, int vmId, DockerSessionRequest request, bool terminal,
        CancellationToken ct = default);
}
