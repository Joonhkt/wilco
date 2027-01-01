using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Connectors;

/// <summary>
///     Semaphore through its REST API (v2.10 and later), with the API token of the Integrations page (<c>Authorization: Bearer</c>), named
///     HTTP client "semaphore". The token appears neither in messages nor in logs; environment secrets are never
///     read. Writes (environment created, modified or deleted, task started or stopped) are logged here and audited by
///     the calling service.
/// </summary>
internal sealed class SemaphoreClient(IIntegrationStore store, ConnectorHttp http, ILogger<SemaphoreClient> logger) : ISemaphoreClient, IConnectorProbe
{
    private const string Name = "Semaphore";

    public IntegrationType Type => IntegrationType.Semaphore;

    public async Task<bool> IsConfiguredAsync(CancellationToken ct) => (await store.GetAsync(Type, ct)).IsReady;

    public async Task<int?> GetDefaultProjectIdAsync(CancellationToken ct) =>
        await store.GetAsync(Type, ct) is { IsReady: true } settings ? settings.Options.ProjectId : null;

    public async Task<IReadOnlyList<SemaphoreProjectDto>> GetProjectsAsync(CancellationToken ct) => await ProjectsAsync(await SettingsAsync(ct), ct);

    public async Task<IReadOnlyList<SemaphoreTemplateDto>> GetTemplatesAsync(int projectId, CancellationToken ct) =>
        await TemplatesAsync(await SettingsAsync(ct), projectId, ct);

    public async Task<IReadOnlyList<SemaphoreEnvironmentDto>> GetEnvironmentsAsync(int projectId, CancellationToken ct) =>
        await EnvironmentsAsync(await SettingsAsync(ct), projectId, ct);

    public async Task<SemaphoreEnvironmentDto> CreateEnvironmentAsync(int projectId, string name, string extraVarsJson, CancellationToken ct)
    {
        CheckEnvironment(name, extraVarsJson);
        var settings = await SettingsAsync(ct);
        var reply = await CallAsync(settings, HttpMethod.Post, $"/project/{Id(projectId)}/environment",
            SemaphoreJson.NewEnvironmentBody(projectId, name.Trim(), extraVarsJson), Resource(Messages.Connector_Resource_Project, projectId), ct);

        // Semaphore returns the created environment; a version that would return nothing (204): read again by its name (the most recent).
        var created = string.IsNullOrWhiteSpace(reply.Body)
            ? (await EnvironmentsAsync(settings, projectId, ct)).Where(e => e.Name == name.Trim()).MaxBy(e => e.Id)
            : ConnectorHttp.Parse(Name, reply, SemaphoreJson.ReadEnvironment);
        if (created is null)
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connector_InvalidResponse, Name), "Environnement créé introuvable");
        logger.LogInformation("Environnement Semaphore {Id} « {Name} » créé dans le projet {Project}", created.Id, created.Name, projectId);
        return created;
    }

    public async Task<SemaphoreEnvironmentDto> UpdateEnvironmentAsync(int projectId, int environmentId, string name, string extraVarsJson,
        CancellationToken ct)
    {
        CheckEnvironment(name, extraVarsJson);
        var settings = await SettingsAsync(ct);
        var path = $"/project/{Id(projectId)}/environment/{Id(environmentId)}";
        var resource = Resource(Messages.Connector_Resource_Environment, environmentId);
        // The environment variables ("env" field) are carried over as is: the body of an update replaces everything.
        var current = await CallAsync(settings, HttpMethod.Get, path, null, resource, ct);
        var variables = ConnectorHttp.Parse(Name, current, SemaphoreJson.ReadEnvironmentVariables);
        await CallAsync(settings, HttpMethod.Put, path, SemaphoreJson.UpdateEnvironmentBody(projectId, environmentId, name.Trim(), extraVarsJson, variables),
            resource, ct);
        logger.LogInformation("Environnement Semaphore {Id} « {Name} » mis à jour (projet {Project})", environmentId, name.Trim(), projectId);
        return new SemaphoreEnvironmentDto { Id = environmentId, ProjectId = projectId, Name = name.Trim(), ExtraVarsJson = SemaphoreJson.NormalizeVars(extraVarsJson) };
    }

    public async Task DeleteEnvironmentAsync(int projectId, int environmentId, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        await CallAsync(settings, HttpMethod.Delete, $"/project/{Id(projectId)}/environment/{Id(environmentId)}", null,
            Resource(Messages.Connector_Resource_Environment, environmentId), ct);
        logger.LogInformation("Environnement Semaphore {Id} supprimé (projet {Project})", environmentId, projectId);
    }

    public async Task<IReadOnlyList<SemaphoreTaskDto>> GetTasksAsync(int projectId, int? templateId, int limit, CancellationToken ct)
    {
        if (IntegrationValidator.SemaphoreTaskLimit(limit) is { } error)
            throw ApiException.Validation(error);
        var settings = await SettingsAsync(ct);
        // "/tasks/last": the last 200, like Semaphore's list ("/tasks" would return the whole history).
        var path = templateId is { } template
            ? $"/project/{Id(projectId)}/templates/{Id(template)}/tasks/last"
            : $"/project/{Id(projectId)}/tasks/last";
        var resource = templateId is { } id ? Resource(Messages.Connector_Resource_Template, id) : Resource(Messages.Connector_Resource_Project, projectId);
        var reply = await CallAsync(settings, HttpMethod.Get, path, null, resource, ct);
        return ConnectorHttp.Parse(Name, reply, SemaphoreJson.ReadTasks).Take(limit).ToList();
    }

    public async Task<SemaphoreTaskDto> GetTaskAsync(int projectId, int taskId, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var reply = await CallAsync(settings, HttpMethod.Get, $"/project/{Id(projectId)}/tasks/{Id(taskId)}", null,
            Resource(Messages.Connector_Resource_Task, taskId), ct);
        return await WithTemplateNameAsync(settings, ConnectorHttp.Parse(Name, reply, SemaphoreJson.ReadTask), ct);
    }

    public async Task<IReadOnlyList<SemaphoreOutputLine>> GetTaskOutputAsync(int projectId, int taskId, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        var reply = await CallAsync(settings, HttpMethod.Get, $"/project/{Id(projectId)}/tasks/{Id(taskId)}/output", null,
            Resource(Messages.Connector_Resource_Task, taskId), ct);
        return ConnectorHttp.Parse(Name, reply, SemaphoreJson.ReadOutput);
    }

    public async Task<SemaphoreTaskDto> StartTaskAsync(int projectId, int templateId, int? environmentId, string? extraVarsJson, CancellationToken ct,
        string? secretVarsJson = null)
    {
        if (IntegrationValidator.SemaphoreVars(extraVarsJson) is { } error)
            throw ApiException.Validation(error);
        if (IntegrationValidator.SemaphoreVars(secretVarsJson) is { } secretError)
            throw ApiException.Validation(secretError);
        var settings = await SettingsAsync(ct);

        // Semaphore runs the template with its own environment: the requested one (a client) goes through the task's extra variables.
        var variables = extraVarsJson;
        if (environmentId is { } environment)
        {
            var reply = await CallAsync(settings, HttpMethod.Get, $"/project/{Id(projectId)}/environment/{Id(environment)}", null,
                Resource(Messages.Connector_Resource_Environment, environment), ct);
            variables = SemaphoreJson.MergeVars(ConnectorHttp.Parse(Name, reply, SemaphoreJson.ReadEnvironment).ExtraVarsJson, extraVarsJson);
        }

        var task = await LaunchAsync(settings, projectId, SemaphoreJson.TaskBody(templateId, variables, secretVarsJson), ct);
        // The task is already started in Semaphore: the caller's cancellation must not make them lose it over a mere re-read of a name.
        task = await WithTemplateNameAsync(settings, task with { EnvironmentId = task.EnvironmentId ?? environmentId }, CancellationToken.None);
        logger.LogInformation("Tâche Semaphore {Task} lancée : projet {Project}, template {Template} « {TemplateName} », environnement {Environment}",
            task.Id, projectId, templateId, task.TemplateName, environmentId);
        return task;
    }

    public async Task<SemaphoreTaskDto> StartPlanTaskAsync(int projectId, int templateId, string extraVarsJson, CancellationToken ct)
    {
        if (IntegrationValidator.SemaphoreVars(extraVarsJson) is { } error)
            throw ApiException.Validation(error);
        var settings = await SettingsAsync(ct);
        var task = await LaunchAsync(settings, projectId, SemaphoreJson.PlanTaskBody(templateId, extraVarsJson), ct);
        logger.LogInformation("Plan OpenTofu lancé dans Semaphore : tâche {Task}, projet {Project}, template {Template}", task.Id, projectId, templateId);
        return task;
    }

    public async Task DecideTaskAsync(int projectId, int taskId, bool confirm, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        await CallAsync(settings, HttpMethod.Post, $"/project/{Id(projectId)}/tasks/{Id(taskId)}/{(confirm ? "confirm" : "reject")}", "{}",
            Resource(Messages.Connector_Resource_Task, taskId), ct);
        logger.LogInformation("Tâche Semaphore {Task} (projet {Project}) : plan {Decision}", taskId, projectId, confirm ? "confirmé" : "refusé");
    }

    public async Task StopTaskAsync(int projectId, int taskId, CancellationToken ct)
    {
        var settings = await SettingsAsync(ct);
        await CallAsync(settings, HttpMethod.Post, $"/project/{Id(projectId)}/tasks/{Id(taskId)}/stop", SemaphoreJson.StopBody(),
            Resource(Messages.Connector_Resource_Task, taskId), ct);
        logger.LogInformation("Arrêt de la tâche Semaphore {Task} demandé (projet {Project})", taskId, projectId);
    }

    public async Task<(IntegrationTestResult Result, ConnectorSnapshot? Read)> ProbeAsync(IntegrationSettings settings, CancellationToken ct)
    {
        var projects = await ProjectsAsync(settings, ct);
        var read = new ConnectorSnapshot { Projects = projects };
        if (projects.Count == 0)
            return (new IntegrationTestResult { Success = false, Message = Messages.Connector_Test_SemaphoreNoProject }, read);

        string? version = null;
        try
        {
            version = ConnectorHttp.Parse(Name, await CallAsync(settings, HttpMethod.Get, "/info", null, null, ct), SemaphoreJson.ReadVersion);
        }
        catch (ApiException ex)
        {
            // The version is only information: a server that does not give it remains usable.
            logger.LogDebug("Version de Semaphore illisible : {Message}", ex.Message);
        }

        var list = string.Join(", ", projects.Select(p => $"{p.Name} (n° {Id(p.Id)})"));
        var message = F(Messages.Connector_Test_Semaphore, version is null ? Name : $"{Name} {version}", projects.Count, list);
        if (settings.Options.ProjectId is not { } projectId)
            return (new IntegrationTestResult { Success = true, Message = message }, read);

        if (projects.FirstOrDefault(p => p.Id == projectId) is not { } project)
            return (new IntegrationTestResult
            {
                Success = false, Message = F(Messages.Error_Connector_SemaphoreProjectMissing, projectId), TechnicalDetails = message
            }, read);
        var templates = await TemplatesAsync(settings, projectId, ct);
        var environments = await EnvironmentsAsync(settings, projectId, ct);
        return (new IntegrationTestResult
        {
            Success = true,
            Message = message + " " + F(Messages.Connector_Test_SemaphoreProject, project.Name, templates.Count, environments.Count)
        }, read with { ProjectId = projectId, Templates = templates, Environments = environments });
    }

    // GET /api/ping: "pong", without a token.
    public Task<IntegrationTestResult> ReachAsync(IntegrationSettings settings, CancellationToken ct) =>
        http.ReachAsync(ConnectorHttp.SemaphoreClient, Name, settings, "/api/ping", ConnectorHttp.IsPong, ct);

    private async Task<IntegrationSettings> SettingsAsync(CancellationToken ct) => ConnectorHttp.Ready(await store.GetAsync(Type, ct), Name);

    private async Task<IReadOnlyList<SemaphoreProjectDto>> ProjectsAsync(IntegrationSettings settings, CancellationToken ct) =>
        ConnectorHttp.Parse(Name, await CallAsync(settings, HttpMethod.Get, "/projects", null, null, ct), SemaphoreJson.ReadProjects);

    private async Task<IReadOnlyList<SemaphoreTemplateDto>> TemplatesAsync(IntegrationSettings settings, int projectId, CancellationToken ct) =>
        ConnectorHttp.Parse(Name, await CallAsync(settings, HttpMethod.Get, $"/project/{Id(projectId)}/templates", null,
            Resource(Messages.Connector_Resource_Project, projectId), ct), SemaphoreJson.ReadTemplates);

    private async Task<IReadOnlyList<SemaphoreEnvironmentDto>> EnvironmentsAsync(IntegrationSettings settings, int projectId, CancellationToken ct) =>
        ConnectorHttp.Parse(Name, await CallAsync(settings, HttpMethod.Get, $"/project/{Id(projectId)}/environment", null,
            Resource(Messages.Connector_Resource_Project, projectId), ct), SemaphoreJson.ReadEnvironments);

    // The detail of a task does not carry the name of its template (only the lists give it): read again, without failing the read.
    private async Task<SemaphoreTaskDto> WithTemplateNameAsync(IntegrationSettings settings, SemaphoreTaskDto task, CancellationToken ct)
    {
        if (task.TemplateName is not null || task.TemplateId <= 0)
            return task;
        try
        {
            var reply = await CallAsync(settings, HttpMethod.Get, $"/project/{Id(task.ProjectId)}/templates/{Id(task.TemplateId)}", null,
                Resource(Messages.Connector_Resource_Template, task.TemplateId), ct);
            return task with { TemplateName = ConnectorHttp.Parse(Name, reply, SemaphoreJson.ReadTemplate).Name };
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Nom du template {Template} de la tâche Semaphore {Task} illisible : {Message}", task.TemplateId, task.Id, ex.Message);
            return task;
        }
    }

    /// <summary>
    ///     Task sent to Semaphore. Answer lost, cut by a proxy or unreadable: the task may be running, never taken as a refusal
    ///     (<see cref="SemaphoreLaunchUnknownException" />). Once sent, the caller's cancellation no longer cuts the wait for the answer.
    /// </summary>
    private async Task<SemaphoreTaskDto> LaunchAsync(IntegrationSettings settings, int projectId, string json, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ConnectorReply reply;
        try
        {
            reply = await ReplyAsync(settings, HttpMethod.Post, $"/project/{Id(projectId)}/tasks", json, CancellationToken.None);
        }
        catch (ApiException ex) when (ex.AnswerLost)
        {
            throw new SemaphoreLaunchUnknownException(ex.Message, ex.TechnicalDetails);
        }

        if (!reply.IsSuccess)
        {
            var failure = ConnectorHttp.Failure(Name, reply, Resource(Messages.Connector_Resource_Project, projectId), SemaphoreJson.ReadError(reply.Body));
            throw (int)reply.Status is 408 or >= 500 ? new SemaphoreLaunchUnknownException(failure.Message, failure.TechnicalDetails) : failure;
        }

        try
        {
            return ConnectorHttp.Parse(Name, reply, SemaphoreJson.ReadTask);
        }
        catch (ApiException ex)
        {
            throw new SemaphoreLaunchUnknownException(ex.Message, ex.TechnicalDetails);
        }
    }

    private async Task<ConnectorReply> CallAsync(IntegrationSettings settings, HttpMethod method, string path, string? json, string? resource,
        CancellationToken ct)
    {
        var reply = await ReplyAsync(settings, method, path, json, ct);
        return reply.IsSuccess ? reply : throw ConnectorHttp.Failure(Name, reply, resource, SemaphoreJson.ReadError(reply.Body));
    }

    private async Task<ConnectorReply> ReplyAsync(IntegrationSettings settings, HttpMethod method, string path, string? json, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, ConnectorHttp.Endpoint(settings, "/api" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.Secret);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (json is not null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await http.SendAsync(ConnectorHttp.SemaphoreClient, Name, settings, request, ct);
    }

    private static void CheckEnvironment(string name, string extraVarsJson)
    {
        if ((IntegrationValidator.SemaphoreEnvironmentName(name) ?? IntegrationValidator.SemaphoreVars(extraVarsJson)) is { } error)
            throw ApiException.Validation(error);
    }

    private static string Resource(string format, int id) => F(format, Id(id));

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);
}
