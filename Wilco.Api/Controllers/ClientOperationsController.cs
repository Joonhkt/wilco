using Entities.Constants;
using Entities.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Controllers;

/// <summary>
///     Operations of a client from its page: catalogue operations (Semaphore tasks started with the client's environment), live
///     tracking, stop, destruction of its environment. The function required by the operation is checked by the service on the whole client:
///     an out-of-scope client answers 404, a missing function 403 (recorded).
/// </summary>
[ApiController]
[Route("api/clients")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.UseClients)]
[Function(Capabilities.ClientsView)]
public sealed class ClientOperationsController(IClientOperationsService operations, ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    private EffectiveAccessDto Access => access.Required();

    /// <summary>Operations tab: catalogue operations allowed on this client, tasks started from the application, destruction.</summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Operations and tasks (empty for a partial view).</response>
    /// <response code="404">Unknown client, or outside the caller's scope.</response>
    [HttpGet("{code}/operations")]
    [ProducesResponseType(typeof(ApiResponse<ClientOperationsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientOperationsDto>>> GetOperationsAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientOperationsDto>.Ok(await operations.GetOperationsAsync(code, Access, ct)));

    /// <summary>
    ///     Starts a catalogue operation on the client: Semaphore task with the client's environment, the variables <c>client_code</c>,
    ///     <c>client_name</c> and the entered parameters. Confirmation depending on the operation: code typed again, client's datacenter armed.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="operationId">Catalogue operation.</param>
    /// <param name="request">Parameters and code typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task started (to follow through <c>runs/{id}</c>).</response>
    /// <response code="400">Invalid parameter, code not typed again, Semaphore environment missing from the page.</response>
    /// <response code="403">Required function missing on this client, or datacenter locked (DATACENTER_LOCKED).</response>
    /// <response code="404">Unknown client or operation.</response>
    [HttpPost("{code}/operations/{operationId:int}")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.RunClientOperations)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<ClientRunDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientRunDto>>> LaunchAsync(string code, int operationId, [FromBody] ClientOperationLaunchRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClientRunDto>.Ok(await operations.LaunchAsync(code, operationId, request, users.Current, Access, ct)));

    /// <summary>Client tasks started by the person (Tasks › My actions), most recent first.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Their started tasks (empty: none).</response>
    [HttpGet("runs/mine")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ClientRunDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ClientRunDto>>>> GetMyRunsAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ClientRunDto>>.Ok(await operations.GetMyRunsAsync(users.Current, ct)));

    /// <summary>A task started for the client: status read again in Semaphore, log line by line (read again as long as it runs).</summary>
    /// <param name="code">Client code.</param>
    /// <param name="runId">Started task (number in the application).</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Task and log (Semaphore unreachable: <c>Error</c>, tracking resumes on the next round).</response>
    /// <response code="404">Task unknown for this client.</response>
    [HttpGet("{code}/runs/{runId:long}")]
    [ProducesResponseType(typeof(ApiResponse<ClientRunDetailDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientRunDetailDto>>> GetRunAsync(string code, long runId, CancellationToken ct) =>
        Ok(ApiResponse<ClientRunDetailDto>.Ok(await operations.GetRunAsync(code, runId, Access, ct)));

    /// <summary>Requests the stop of a running task (the function that allowed starting it is required; recorded).</summary>
    /// <param name="code">Client code.</param>
    /// <param name="runId">Started task.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Stop requested.</response>
    /// <response code="403">Function missing on this client.</response>
    /// <response code="409">Task already finished.</response>
    [HttpPost("{code}/runs/{runId:long}/stop")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.StopClientRuns)]
    [Function(Capabilities.ClientsOperate)]
    [ProducesResponseType(typeof(ApiResponse<ClientRunDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientRunDto>>> StopRunAsync(string code, long runId, CancellationToken ct) =>
        Ok(ApiResponse<ClientRunDto>.Ok(await operations.StopRunAsync(code, runId, users.Current, Access, ct)));

    /// <summary>
    ///     Destroys the client's environment ("Destruction" operation of the catalogue, Destroy the environment): code typed again, reason, client's
    ///     datacenter armed. On success, the page is marked destroyed and kept for the history.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">Code typed again and reason.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Destruction started.</response>
    /// <response code="400">Code not typed again, missing reason, no destruction operation in the catalogue.</response>
    /// <response code="403">"Destroy a client" missing on this client, or datacenter locked.</response>
    /// <response code="409">Client already destroyed, or destruction already in progress.</response>
    [HttpPost("{code}/destroy")]
    [EnableRateLimiting("strict")]
    [Authorize(Roles = UserRoles.DestroyClients)]
    [Function(Capabilities.ClientsDestroy)]
    [ProducesResponseType(typeof(ApiResponse<ClientRunDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientRunDto>>> DestroyAsync(string code, [FromBody] ClientDestroyRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientRunDto>.Ok(await operations.DestroyAsync(code, request, users.Current, Access, ct)));
}

/// <summary>
///     Deployment wizard of a new client ("Deploy a client" on the targeted client datacenter): rules read in Semaphore,
///     computed values and collisions, then Semaphore environment, inactive page and deployment task; taking over a failed
///     deployment (restart, abandon), checked by the service on the client's datacenter.
/// </summary>
[ApiController]
[Route("api/clients-deploy")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.DeployClients)]
[Function(Capabilities.ClientsDeploy)]
public sealed class ClientsDeployController(IClientOperationsService operations, ICurrentUserAccessor users, IAccessContext access) : ControllerBase
{
    private EffectiveAccessDto Access => access.Required();

    /// <summary>Rules of the ".regles" environment (read-only), catalogue deployment operation, targeted datacenter.</summary>
    /// <response code="200">Setup (what is missing is in <c>Error</c>).</response>
    [HttpGet("setup")]
    [ProducesResponseType(typeof(ApiResponse<ClientDeploySetupDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDeploySetupDto>>> GetSetupAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientDeploySetupDto>.Ok(await operations.GetDeploySetupAsync(Access, ct)));

    /// <summary>Computed values for the new client and collisions (code, pool, VMID, VM name, environment, VLAN), without creating anything.</summary>
    /// <param name="request">Code, company name, parameters.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Values and collisions.</response>
    /// <response code="400">Invalid field, or wizard not ready (rules, operation, datacenter).</response>
    /// <response code="403">"Deploy a client" missing on the targeted datacenter.</response>
    [HttpPost("plan")]
    [ReadOnlyAction]
    [ProducesResponseType(typeof(ApiResponse<ClientDeployPlanDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDeployPlanDto>>> PlanAsync([FromBody] ClientDeployRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDeployPlanDto>.Ok(await operations.PlanDeployAsync(request, Access, ct)));

    /// <summary>
    ///     Deploys the new client: Semaphore environment of the client (computed variables), inactive registry page, deployment
    ///     task; the page becomes active when the task succeeds.
    /// </summary>
    /// <param name="request">Code, company name, parameters, code typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Deployment started.</response>
    /// <response code="400">Invalid field, code not typed again, wizard not ready.</response>
    /// <response code="403">"Deploy a client" missing on the targeted datacenter.</response>
    /// <response code="409">Collision (code, pool, VMID, VM name, environment, VLAN).</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDeployResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDeployResultDto>>> DeployAsync([FromBody] ClientDeployRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDeployResultDto>.Ok(await operations.DeployAsync(request, users.Current, Access, ct)));

    /// <summary>
    ///     Deployment of a client: the last attempt (status, message, person), the parameters to pre-fill to restart it, and what
    ///     prevents restarting or abandoning it (pool already present in Proxmox: "Destroy a client").
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">State of the deployment (failed, running, or nothing to take over).</response>
    /// <response code="403">"Deploy a client" missing on the client's datacenter.</response>
    /// <response code="404">Unknown client.</response>
    [HttpGet("{code}/recovery")]
    [ProducesResponseType(typeof(ApiResponse<ClientDeployRecoveryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDeployRecoveryDto>>> GetRecoveryAsync(string code, CancellationToken ct) =>
        Ok(ApiResponse<ClientDeployRecoveryDto>.Ok(await operations.GetDeployRecoveryAsync(code, users.Current, Access, ct)));

    /// <summary>
    ///     Restarts a failed deployment: the catalogue "Deployment" operation runs again with the Semaphore environment already created (its
    ///     variables read again, not recalculated) and the given parameters; same confirmations as on the first run. The page becomes active
    ///     when the task succeeds.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">Parameters (those of the previous attempt, pre-filled) and code typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Deployment restarted (task to follow).</response>
    /// <response code="400">Invalid parameter, or code not typed again.</response>
    /// <response code="403">"Deploy a client" missing on the client's datacenter, or datacenter locked.</response>
    /// <response code="409">Deployment not failed (running, succeeded), Semaphore environment gone, operation absent.</response>
    [HttpPost("{code}/retry")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDeployResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDeployResultDto>>> RetryAsync(string code, [FromBody] ClientDeployRetryRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientDeployResultDto>.Ok(await operations.RetryDeployAsync(code, request, users.Current, Access, ct)));

    /// <summary>
    ///     Abandons a failed deployment: the Semaphore environment created by the wizard is deleted, the page and its tasks are
    ///     removed (the audit log keeps track of them), the code becomes free for the wizard again.
    /// </summary>
    /// <param name="code">Client code.</param>
    /// <param name="request">Code typed again.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Deployment abandoned.</response>
    /// <response code="400">Code not typed again, or Semaphore refuses the deletion (environment used by a template).</response>
    /// <response code="403">"Deploy a client" missing on the client's datacenter.</response>
    /// <response code="409">Deployment not failed, task running, or client pool present in Proxmox ("Destroy a client").</response>
    [HttpPost("{code}/abandon")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientDeployAbandonResultDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientDeployAbandonResultDto>>> AbandonAsync(string code, [FromBody] ClientDeployAbandonRequest request,
        CancellationToken ct) =>
        Ok(ApiResponse<ClientDeployAbandonResultDto>.Ok(await operations.AbandonDeployAsync(code, request, users.Current, Access, ct)));
}

/// <summary>
///     Catalogue of client operations (infra Admin and Client operator: "Operations catalog" function, on all): operations,
///     Semaphore templates of the client project, proposals, adding, editing. Nothing is written in Semaphore.
/// </summary>
[ApiController]
[Route("api/clients-catalog")]
[EnableRateLimiting("standard")]
[Produces("application/json")]
[Authorize(Roles = UserRoles.ManageClientsCatalog)]
[Function(Capabilities.ClientsCatalog, Check = FunctionCheck.Everything)]
public sealed class ClientsCatalogController(IClientCatalog catalog, ICurrentUserAccessor users) : ControllerBase
{
    /// <summary>All operations, by category and by rank.</summary>
    /// <response code="200">Operations.</response>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ClientOperationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ClientOperationDto>>>> GetAllAsync(CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ClientOperationDto>>.Ok(await catalog.GetAllAsync(ct)));

    /// <summary>Templates of the clients' Semaphore project (survey included), or the state of the connector.</summary>
    /// <response code="200">Templates.</response>
    [HttpGet("templates")]
    [ProducesResponseType(typeof(ApiResponse<ClientCatalogTemplatesDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientCatalogTemplatesDto>>> GetTemplatesAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientCatalogTemplatesDto>.Ok(await catalog.GetTemplatesAsync(ct)));

    /// <summary>One proposed operation per template: category, function, confirmation and parameters inferred from the template.</summary>
    /// <response code="200">Proposals.</response>
    [HttpGet("proposals")]
    [ProducesResponseType(typeof(ApiResponse<ClientCatalogProposalsDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientCatalogProposalsDto>>> GetProposalsAsync(CancellationToken ct) =>
        Ok(ApiResponse<ClientCatalogProposalsDto>.Ok(await catalog.ProposeAsync(ct)));

    /// <summary>Adds an operation (template checked in Semaphore).</summary>
    /// <param name="request">Operation.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Operation added.</response>
    /// <response code="400">Invalid field, or template not found.</response>
    [HttpPost]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientOperationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientOperationDto>>> CreateAsync([FromBody] ClientOperationUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientOperationDto>.Ok(await catalog.CreateAsync(request, users.Current, ct)));

    /// <summary>Adds the selected proposed operations (all validated before the first write).</summary>
    /// <param name="request">Operations.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Operations added.</response>
    /// <response code="400">One invalid operation: nothing is added.</response>
    [HttpPost("import")]
    [EnableRateLimiting("bulk")]
    [ProducesResponseType(typeof(ApiResponse<IReadOnlyList<ClientOperationDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ClientOperationDto>>>> ImportAsync([FromBody] ClientCatalogImportRequest request, CancellationToken ct) =>
        Ok(ApiResponse<IReadOnlyList<ClientOperationDto>>.Ok(await catalog.ImportAsync(request, users.Current, ct)));

    /// <summary>Edits an operation (disabled: it leaves the pages, the tasks already started still cite it).</summary>
    /// <param name="id">Operation number.</param>
    /// <param name="request">Operation.</param>
    /// <param name="ct">Cancellation.</param>
    /// <response code="200">Operation modified.</response>
    /// <response code="400">Invalid field, or template not found.</response>
    /// <response code="404">Unknown operation.</response>
    /// <response code="409">Modified in the meantime (the version read is outdated).</response>
    [HttpPut("{id:int}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ClientOperationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ClientOperationDto>>> UpdateAsync(int id, [FromBody] ClientOperationUpsertRequest request, CancellationToken ct) =>
        Ok(ApiResponse<ClientOperationDto>.Ok(await catalog.UpdateAsync(id, request, users.Current, ct)));
}
