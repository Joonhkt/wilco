using Entities.Models;

namespace Entities.Interfaces;

/// <summary>What the connectors of the Clients area read (Semaphore, Guacamole, Uptime Kuma), read-only for admins.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<IReadOnlyList<SemaphoreProjectDto>>> GetSemaphoreProjectsAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<SemaphoreTemplateDto>>> GetSemaphoreTemplatesAsync(int projectId, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<SemaphoreEnvironmentDto>>> GetSemaphoreEnvironmentsAsync(int projectId, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<SemaphoreTaskDto>>> GetSemaphoreTasksAsync(int projectId, int? templateId, int limit, CancellationToken ct = default);
    Task<ApiResponse<SemaphoreTaskDto>> GetSemaphoreTaskAsync(int projectId, int taskId, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<SemaphoreOutputLine>>> GetSemaphoreTaskOutputAsync(int projectId, int taskId, CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<GuacamoleConnectionLinkDto>>> GetGuacamoleConnectionsAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<UptimeMonitorDto>>> GetUptimeMonitorsAsync(CancellationToken ct = default);

    /// <summary>Semaphore wizard: what the application expects from the saved connector (default project), as badges.</summary>
    Task<ApiResponse<ConnectorReadinessDto>> GetSemaphoreReadinessAsync(CancellationToken ct = default);

    /// <summary>Client registry wizard: the clients' datacenters and the state of Semaphore.</summary>
    Task<ApiResponse<RegistryReadinessDto>> GetRegistryReadinessAsync(CancellationToken ct = default);
}
