using Entities.Constants;
using Entities.Models;
using Entities.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     What the connectors of the Clients space read, read-only for admins (Integrations page, Connectors tab):
///     Semaphore projects, templates, environments and tasks, Guacamole connections, Uptime Kuma monitors. Integration not configured:
///     409 CONNECTOR_NOT_CONFIGURED; service unreachable, authentication refused or timeout: 502 CONNECTOR_UNAVAILABLE.
/// </summary>
[ApiController]
[Route("api/connectors")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageIntegrations)]
[Function(Capabilities.IntegrationsManage)]
public sealed class ConnectorsController(
    ISemaphoreClient semaphore,
    IClientCatalog catalog,
    IGuacamoleClient guacamole,
    IUptimeKumaClient uptimeKuma,
    IConnectorReadiness readiness) : ControllerBase
{
    /// <summary>Semaphore projects visible with the configured API token.</summary>
    /// <response code="200">Projects, by name.</response>
    /// <response code="409">Semaphore is not configured.</response>
    /// <response code="502">Semaphore unreachable or token refused.</response>
    [HttpGet("semaphore/projects")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SemaphoreProjectDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SemaphoreProjectDto>>>> GetProjectsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<SemaphoreProjectDto>>.Ok(await semaphore.GetProjectsAsync(ct)));

    /// <summary>
    ///     What the application expects from Semaphore (wizard): visible projects, and for the default project its templates and
    ///     environments counted, with an indicator per expected name (templates of the checks and of the operator view, start of the name of
    ///     updates, model environments and those of the deployment rules, variables of these rules). Nothing is run or changed.
    /// </summary>
    /// <response code="200">Figures and indicators.</response>
    /// <response code="409">Semaphore is not configured.</response>
    /// <response code="502">Semaphore unreachable or token refused.</response>
    [HttpGet("semaphore/readiness")]
    [ProducesResponseType(typeof(ApiResponse<ConnectorReadinessDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnectorReadinessDto>>> GetSemaphoreReadinessAsync(CancellationToken ct) =>
        Ok(ApiResponse<ConnectorReadinessDto>.Ok(await readiness.GetSemaphoreAsync(ct)));

    /// <summary>
    ///     Client registry wizard: names from the "Client datacenters" setting, declared datacenters that bear them, unknown
    ///     names, and Semaphore configured with a project. Nothing is read from Proxmox.
    /// </summary>
    /// <response code="200">Registry state.</response>
    [HttpGet("clients-registry/readiness")]
    [ProducesResponseType(typeof(ApiResponse<RegistryReadinessDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<RegistryReadinessDto>>> GetRegistryReadinessAsync(CancellationToken ct) =>
        Ok(ApiResponse<RegistryReadinessDto>.Ok(await readiness.GetRegistryAsync(ct)));

    /// <summary>Templates of a Semaphore project, with their survey (variables entered at launch).</summary>
    /// <param name="projectId">Project number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Templates, by name.</response>
    /// <response code="404">Project unknown to Semaphore.</response>
    [HttpGet("semaphore/projects/{projectId:int}/templates")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SemaphoreTemplateDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SemaphoreTemplateDto>>>> GetTemplatesAsync(int projectId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<SemaphoreTemplateDto>>.Ok(await semaphore.GetTemplatesAsync(projectId, ct)));

    /// <summary>Environments of a Semaphore project and their extra variables (JSON); their secrets are never read.</summary>
    /// <param name="projectId">Project number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Environments, by name.</response>
    /// <response code="404">Project unknown to Semaphore.</response>
    [HttpGet("semaphore/projects/{projectId:int}/environments")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SemaphoreEnvironmentDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SemaphoreEnvironmentDto>>>> GetEnvironmentsAsync(int projectId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<SemaphoreEnvironmentDto>>.Ok(await semaphore.GetEnvironmentsAsync(projectId, ct)));

    /// <summary>Latest tasks of a Semaphore project (most recent first), optionally of a single template.</summary>
    /// <param name="projectId">Project number.</param>
    /// <param name="templateId">Template (optional).</param>
    /// <param name="limit">Number of tasks, from 1 to 200 (empty: 200, everything Semaphore returns).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Tasks.</response>
    /// <response code="400">Number of tasks out of bounds.</response>
    [HttpGet("semaphore/projects/{projectId:int}/tasks")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SemaphoreTaskDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SemaphoreTaskDto>>>> GetTasksAsync(int projectId, [FromQuery] int? templateId,
        [FromQuery] int? limit, CancellationToken ct)
    {
        var count = limit ?? IntegrationValidator.MaxSemaphoreTasks;
        if (IntegrationValidator.SemaphoreTaskLimit(count) is { } error)
            throw ApiException.Validation(error);
        var tasks = await semaphore.GetTasksAsync(projectId, templateId, count, ct);
        var secrets = await SecretNamesAsync(ct);
        return Ok(ApiResponse<IReadOnlyList<SemaphoreTaskDto>>.Ok([.. tasks.Select(t => Masked(t, secrets))]));
    }

    /// <summary>A Semaphore task: status, dates, variables passed at launch, account that launched it.</summary>
    /// <param name="projectId">Project number.</param>
    /// <param name="taskId">Task number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task.</response>
    /// <response code="404">Task unknown to Semaphore.</response>
    [HttpGet("semaphore/projects/{projectId:int}/tasks/{taskId:int}")]
    [ProducesResponseType(typeof(ApiResponse<SemaphoreTaskDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<SemaphoreTaskDto>>> GetTaskAsync(int projectId, int taskId, CancellationToken ct) =>
        Ok(ApiResponse<SemaphoreTaskDto>.Ok(Masked(await semaphore.GetTaskAsync(projectId, taskId, ct), await SecretNamesAsync(ct))));

    /// <summary>Secret parameters of the client catalog: masked in the variables of a task launched by an older version.</summary>
    private async Task<IReadOnlySet<string>> SecretNamesAsync(CancellationToken ct) =>
        Entities.Services.ClientOperationRules.SecretNames((await catalog.GetAllAsync(ct)).SelectMany(o => o.Parameters));

    private static SemaphoreTaskDto Masked(SemaphoreTaskDto task, IReadOnlySet<string> secrets) =>
        task with { ExtraVarsJson = Entities.Services.ClientOperationRules.MaskSecrets(task.ExtraVarsJson, secrets) };

    /// <summary>Log of a Semaphore task, line by line (read again while the task is running).</summary>
    /// <param name="projectId">Project number.</param>
    /// <param name="taskId">Task number.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Log lines, in order.</response>
    /// <response code="404">Task unknown to Semaphore.</response>
    [HttpGet("semaphore/projects/{projectId:int}/tasks/{taskId:int}/output")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<SemaphoreOutputLine>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<SemaphoreOutputLine>>>> GetTaskOutputAsync(int projectId, int taskId, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<SemaphoreOutputLine>>.Ok(await semaphore.GetTaskOutputAsync(projectId, taskId, ct)));

    /// <summary>
    ///     Guacamole connections visible to the service account, with the link that opens them in the browser (without token: the person
    ///     signs in there with their own Guacamole account).
    /// </summary>
    /// <response code="200">Connections, by group then by name.</response>
    /// <response code="409">Guacamole is not configured.</response>
    /// <response code="502">Guacamole unreachable or service account refused.</response>
    [HttpGet("guacamole/connections")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<GuacamoleConnectionLinkDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<GuacamoleConnectionLinkDto>>>> GetConnectionsAsync(CancellationToken ct)
    {
        var links = new List<GuacamoleConnectionLinkDto>();
        foreach (var connection in await guacamole.GetConnectionsAsync(ct))
            links.Add(new GuacamoleConnectionLinkDto { Connection = connection, Url = await guacamole.ClientUrlAsync(connection.Identifier, ct) });
        return Ok(ApiResponse<IReadOnlyList<GuacamoleConnectionLinkDto>>.Ok(links));
    }

    /// <summary>Uptime Kuma monitors of the configured status pages, with their last state.</summary>
    /// <response code="200">Monitors, in page order.</response>
    /// <response code="409">Uptime Kuma is not configured.</response>
    /// <response code="502">Uptime Kuma unreachable or status page not found.</response>
    [HttpGet("uptime-kuma/monitors")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<UptimeMonitorDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<UptimeMonitorDto>>>> GetMonitorsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<UptimeMonitorDto>>.Ok(await uptimeKuma.GetMonitorsAsync(ct)));
}
