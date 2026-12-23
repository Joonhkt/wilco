using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

/// <summary>Connectors of the Clients space: reads for the Integrations page (Connectors tab).</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<IReadOnlyList<SemaphoreProjectDto>>> GetSemaphoreProjectsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SemaphoreProjectDto>>("/connectors/semaphore/projects", ct);

    public Task<ApiResponse<IReadOnlyList<SemaphoreTemplateDto>>> GetSemaphoreTemplatesAsync(int projectId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SemaphoreTemplateDto>>($"/connectors/semaphore/projects/{ConnectorNumber(projectId)}/templates", ct);

    public Task<ApiResponse<IReadOnlyList<SemaphoreEnvironmentDto>>> GetSemaphoreEnvironmentsAsync(int projectId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SemaphoreEnvironmentDto>>($"/connectors/semaphore/projects/{ConnectorNumber(projectId)}/environments", ct);

    public Task<ApiResponse<IReadOnlyList<SemaphoreTaskDto>>> GetSemaphoreTasksAsync(int projectId, int? templateId, int limit, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SemaphoreTaskDto>>(
            $"/connectors/semaphore/projects/{ConnectorNumber(projectId)}/tasks?limit={ConnectorNumber(limit)}{(templateId is { } template ? $"&templateId={ConnectorNumber(template)}" : "")}",
            ct);

    public Task<ApiResponse<SemaphoreTaskDto>> GetSemaphoreTaskAsync(int projectId, int taskId, CancellationToken ct = default) =>
        GetAsync<SemaphoreTaskDto>($"/connectors/semaphore/projects/{ConnectorNumber(projectId)}/tasks/{ConnectorNumber(taskId)}", ct);

    public Task<ApiResponse<IReadOnlyList<SemaphoreOutputLine>>> GetSemaphoreTaskOutputAsync(int projectId, int taskId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<SemaphoreOutputLine>>($"/connectors/semaphore/projects/{ConnectorNumber(projectId)}/tasks/{ConnectorNumber(taskId)}/output", ct);

    public Task<ApiResponse<IReadOnlyList<GuacamoleConnectionLinkDto>>> GetGuacamoleConnectionsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuacamoleConnectionLinkDto>>("/connectors/guacamole/connections", ct);

    public Task<ApiResponse<IReadOnlyList<UptimeMonitorDto>>> GetUptimeMonitorsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<UptimeMonitorDto>>("/connectors/uptime-kuma/monitors", ct);

    public Task<ApiResponse<ConnectorReadinessDto>> GetSemaphoreReadinessAsync(CancellationToken ct = default) =>
        GetAsync<ConnectorReadinessDto>("/connectors/semaphore/readiness", ct);

    public Task<ApiResponse<RegistryReadinessDto>> GetRegistryReadinessAsync(CancellationToken ct = default) =>
        GetAsync<RegistryReadinessDto>("/connectors/clients-registry/readiness", ct);

    private static string ConnectorNumber(int value) => value.ToString(CultureInfo.InvariantCulture);
}
