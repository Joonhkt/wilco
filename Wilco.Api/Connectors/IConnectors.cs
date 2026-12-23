using System.Text.Json.Nodes;
using Entities.Models;

namespace Wilco.Api.Connectors;

// Contracts of the connectors of the Clients space (Guacamole also serves RDP in the lab browser). Settings (URL, service account, encrypted secret): Integrations page.
// Errors: ApiException.ConnectorNotConfigured (integration not set up or disabled) and ApiException.ConnectorUnavailable
// (service unreachable, timeout, authentication refused, unreadable response); never a secret in a message or in a log.

/// <summary>
///     Semaphore (Ansible): reading of projects, templates, environments and tasks; starting tasks and keeping one
///     environment per client up to date. Every write is audited by the calling service.
/// </summary>
public interface ISemaphoreClient
{
    /// <summary>True if the integration is set up and enabled (no network call).</summary>
    Task<bool> IsConfiguredAsync(CancellationToken ct);

    /// <summary>
    ///     Default project set on the Integrations page (null: none, or integration not set up), without a network call. Compatible addition:
    ///     a test double that does not override it answers null.
    /// </summary>
    Task<int?> GetDefaultProjectIdAsync(CancellationToken ct) => Task.FromResult<int?>(null);

    Task<IReadOnlyList<SemaphoreProjectDto>> GetProjectsAsync(CancellationToken ct);
    Task<IReadOnlyList<SemaphoreTemplateDto>> GetTemplatesAsync(int projectId, CancellationToken ct);
    Task<IReadOnlyList<SemaphoreEnvironmentDto>> GetEnvironmentsAsync(int projectId, CancellationToken ct);
    Task<SemaphoreEnvironmentDto> CreateEnvironmentAsync(int projectId, string name, string extraVarsJson, CancellationToken ct);
    Task<SemaphoreEnvironmentDto> UpdateEnvironmentAsync(int projectId, int environmentId, string name, string extraVarsJson, CancellationToken ct);

    /// <summary>
    ///     Deletes an environment (the one created by the wizard for an abandoned deployment). Semaphore refuses (400) an environment
    ///     that a template uses. Compatible addition: a test double that does not override it fails.
    /// </summary>
    Task DeleteEnvironmentAsync(int projectId, int environmentId, CancellationToken ct) =>
        Task.FromException(new NotSupportedException("Suppression d'un environnement Semaphore non prise en charge par ce client."));

    /// <summary>Latest tasks of the project (most recent first), possibly of a single template.</summary>
    Task<IReadOnlyList<SemaphoreTaskDto>> GetTasksAsync(int projectId, int? templateId, int limit, CancellationToken ct);

    Task<SemaphoreTaskDto> GetTaskAsync(int projectId, int taskId, CancellationToken ct);
    Task<IReadOnlyList<SemaphoreOutputLine>> GetTaskOutputAsync(int projectId, int taskId, CancellationToken ct);

    /// <summary>Starts a template, with an optional environment and extra variables (JSON).</summary>
    /// <remarks>
    ///     Semaphore always runs a template with its own environment (<c>environment_id</c> of the template): the given environment
    ///     (that of a client) is applied by adding its variables (<c>json</c> field) to the extra variables of the task
    ///     (<c>environment</c> field), those passed here taking precedence. Its secrets are never read: those of the template's environment apply.
    ///     The secret parameters of an operation (<paramref name="secretVarsJson" />) go in the task's <c>secret</c> field, never returned.
    /// </remarks>
    Task<SemaphoreTaskDto> StartTaskAsync(int projectId, int templateId, int? environmentId, string? extraVarsJson, CancellationToken ct,
        string? secretVarsJson = null);

    Task StopTaskAsync(int projectId, int taskId, CancellationToken ct);

    /// <summary>
    ///     Starts an OpenTofu template that stops after the plan (a client's network): the task waits for its confirmation
    ///     (<see cref="SemaphoreTaskDto.AwaitsConfirmation" />). Compatible addition: a test double that does not override it fails.
    /// </summary>
    Task<SemaphoreTaskDto> StartPlanTaskAsync(int projectId, int templateId, string extraVarsJson, CancellationToken ct) =>
        Task.FromException<SemaphoreTaskDto>(new NotSupportedException("Plan OpenTofu non pris en charge par ce client."));

    /// <summary>Confirms (applies the reviewed plan) or refuses a task waiting for its confirmation. Compatible addition, as above.</summary>
    Task DecideTaskAsync(int projectId, int taskId, bool confirm, CancellationToken ct) =>
        Task.FromException(new NotSupportedException("Confirmation d'une tâche non prise en charge par ce client."));
}

/// <summary>
///     Guacamole: connections visible to the service account, and link that opens a connection in the browser. Writes, for the
///     lab only (RDP in the browser): one RDP connection per VM in the lab group, and read permission on this connection given to the
///     owner alone. The calling service only writes the connections it created (identifier kept, name checked) and audits everything.
/// </summary>
/// <remarks>
///     The write members are compatible additions: a test double that does not override them reads empty lists and refuses
///     to write (<see cref="NotSupportedException" />).
/// </remarks>
public interface IGuacamoleClient
{
    Task<bool> IsConfiguredAsync(CancellationToken ct);

    Task<IReadOnlyList<GuacamoleConnectionDto>> GetConnectionsAsync(CancellationToken ct);

    /// <summary>
    ///     Address that opens the connection in Guacamole ("{base}/#/client/{encoded id}"): the person authenticates there with their own
    ///     Guacamole account; the service account token is never sent to the browser. Null if the integration is not set up.
    /// </summary>
    Task<string?> ClientUrlAsync(string connectionIdentifier, CancellationToken ct);

    /// <summary>Connection groups visible to the service account, sorted by path (the root is not one of them).</summary>
    Task<IReadOnlyList<GuacamoleGroupDto>> GetConnectionGroupsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<GuacamoleGroupDto>>([]);

    /// <summary>A connection (without its parameters), null if it does not exist or is not visible to the service account (404).</summary>
    Task<GuacamoleConnectionDto?> GetConnectionAsync(string identifier, CancellationToken ct) => Task.FromResult<GuacamoleConnectionDto?>(null);

    /// <summary>
    ///     Creates the RDP connection (<c>POST …/connections</c>, without identifier) or replaces it (<c>PUT …/connections/{id}</c>); returns its
    ///     identifier. The password goes in the request body, never in a message or a log.
    /// </summary>
    Task<string> SaveRdpConnectionAsync(GuacamoleRdpConnection connection, CancellationToken ct) =>
        throw new NotSupportedException("Écriture de connexion Guacamole non prise en charge par ce client.");

    /// <summary>Deletes a connection (<c>DELETE …/connections/{id}</c>); false if it no longer existed (404).</summary>
    Task<bool> DeleteConnectionAsync(string identifier, CancellationToken ct) =>
        throw new NotSupportedException("Suppression de connexion Guacamole non prise en charge par ce client.");

    /// <summary>
    ///     Gives (<paramref name="read" /> true) or removes the read permission on a connection for a Guacamole account (<c>PATCH
    ///     …/users/{compte}/permissions</c>, JSON Patch on <c>/connectionPermissions/{id}</c>). Unknown account: translated 404.
    /// </summary>
    Task SetConnectionReadAsync(string username, string connectionIdentifier, bool read, CancellationToken ct) =>
        throw new NotSupportedException("Permissions Guacamole non prises en charge par ce client.");
}

/// <summary>Uptime Kuma: monitors and latest heartbeats, read from the configured status page or pages.</summary>
public interface IUptimeKumaClient
{
    Task<bool> IsConfiguredAsync(CancellationToken ct);

    Task<IReadOnlyList<UptimeMonitorDto>> GetMonitorsAsync(CancellationToken ct);

    /// <summary>
    ///     Availability over 30 days (0..1) of each requested monitor, read from its public badge; a monitor whose badge is unreadable is
    ///     absent from the result. Compatible addition: a test double that does not override it returns nothing.
    /// </summary>
    Task<IReadOnlyDictionary<int, double>> GetUptime30dAsync(IReadOnlyCollection<int> monitorIds, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<int, double>>(new Dictionary<int, double>());
}

/// <summary>Gatus: states of the probes and availability over 30 days, read from its REST API (short cache, setting "clients.gatus.cache").</summary>
public interface IGatusClient
{
    Task<bool> IsConfiguredAsync(CancellationToken ct);

    /// <summary>States of all the probes (30-day availability included when Gatus gives it).</summary>
    Task<IReadOnlyList<GatusEndpointDto>> GetEndpointsAsync(CancellationToken ct);

    /// <summary>Health item "Gatus unreachable" (Warning), null if Gatus is not set up or answers. Never blocks wilco.</summary>
    Task<HealthFindingDto?> CheckHealthAsync(CancellationToken ct);
}

/// <summary>OpenTofu states read from Terrakube (useful resources only), and the workspaces whose state could not be read.</summary>
public sealed record TerrakubeRead(IReadOnlyList<OpenTofuState> States, IReadOnlyList<string> Errors);

/// <summary>OpenTofu module given to a workspace created by wilco: git repository, branch (pinned), folder.</summary>
public sealed record TerrakubeModule(string Source, string Branch, string Folder);

/// <summary>Plan to start: organization and job template (by name), workspace (created if missing), OpenTofu variables (values).</summary>
public sealed record TerrakubePlanRequest(string Organization, string Template, string Workspace, TerrakubeModule Module, JsonObject Variables);

/// <summary>Job started in Terrakube: organization, workspace and job (identifiers).</summary>
public sealed record TerrakubeRun(string OrganizationId, string WorkspaceId, string JobId);

/// <summary>Job read again: Terrakube status ("waitingApproval", "completed"…) and output of its steps already done.</summary>
public sealed record TerrakubeJobRead(string? Status, IReadOnlyList<string> Output);

/// <summary>
///     Terrakube: workspaces and last OpenTofu state of each (cache, setting "clients.terrakube.cache"); for writes, only
///     the network of a client composed in wilco: its workspace created if missing, its variables, a plan job, then
///     its approval or refusal.
/// </summary>
public interface ITerrakubeClient
{
    Task<bool> IsConfiguredAsync(CancellationToken ct);

    /// <summary>Last state of each workspace; Terrakube unreachable: ApiException.</summary>
    Task<TerrakubeRead> GetStatesAsync(CancellationToken ct);

    /// <summary>Organization and job template found: null; otherwise what is missing (text); Terrakube unreachable: ApiException.</summary>
    Task<string?> CheckLaunchAsync(string organization, string template, CancellationToken ct);

    /// <summary>Workspace created if missing (given module), variables set, job of the template started; returns the job to follow.</summary>
    Task<TerrakubeRun> StartPlanAsync(TerrakubePlanRequest request, CancellationToken ct);

    Task<TerrakubeJobRead> GetJobAsync(TerrakubeRun run, CancellationToken ct);

    /// <summary>Approves (applies the reviewed plan) or refuses a job waiting for its approval.</summary>
    Task DecideAsync(TerrakubeRun run, bool approve, CancellationToken ct);
}
