using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Client operations: catalogue operations launched from the page (function required by the operation, on the whole client;
///     confirmation according to its level, arming of the client's datacenter included), destruction of a client's environment, deployment
///     wizard of a new client. Each launch is a Semaphore task launched with the client's environment and kept here with the
///     person who launched it; its launch and its end are recorded (success as failure), even if no one is watching the page.
/// </summary>
public interface IClientOperationsService
{
    /// <summary>Operations tab of the page: allowed operations, launched tasks, destruction.</summary>
    Task<ClientOperationsDto> GetOperationsAsync(string code, EffectiveAccessDto access, CancellationToken ct);

    Task<ClientRunDto> LaunchAsync(string code, int operationId, ClientOperationLaunchRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>A task launched for the client, read again in Semaphore (status, log).</summary>
    Task<ClientRunDetailDto> GetRunAsync(string code, long runId, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>
    ///     Client tasks launched by the person (Tasks › My actions), most recent first: their own actions
    ///     only, as the database keeps them (without reading Semaphore again).
    /// </summary>
    Task<IReadOnlyList<ClientRunDto>> GetMyRunsAsync(AppUser user, CancellationToken ct);

    Task<ClientRunDto> StopRunAsync(string code, long runId, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Destruction of the client's environment (Destroy the environment): code typed again, reason, datacenter armed.</summary>
    Task<ClientRunDto> DestroyAsync(string code, ClientDestroyRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    Task<ClientDeploySetupDto> GetDeploySetupAsync(EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Computed values for a new client and collisions, without creating anything.</summary>
    Task<ClientDeployPlanDto> PlanDeployAsync(ClientDeployRequest request, EffectiveAccessDto access, CancellationToken ct);

    Task<ClientDeployResultDto> DeployAsync(ClientDeployRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Deployment of a client ("Deploy a client" on its datacenter): last attempt, and what is needed to relaunch or abandon it.</summary>
    Task<ClientDeployRecoveryDto> GetDeployRecoveryAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Relaunches a failed deployment: same Semaphore environment, parameters of the previous attempt (editable), new task.</summary>
    Task<ClientDeployResultDto> RetryDeployAsync(string code, ClientDeployRetryRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>
    ///     Abandons a failed deployment: the wizard's Semaphore environment deleted, record and tasks removed, code freed; refused
    ///     (409) if the client's pool exists in Proxmox.
    /// </summary>
    Task<ClientDeployAbandonResultDto> AbandonDeployAsync(string code, ClientDeployAbandonRequest request, AppUser user, EffectiveAccessDto access,
        CancellationToken ct);

    /// <summary>Reads again in Semaphore the launched tasks not yet finished and records the end of those that are (background tracking).</summary>
    Task<int> WatchRunsAsync(CancellationToken ct);
}

internal sealed partial class ClientsService : IClientOperationsService
{
    // =========================================================================================== Fiche

    public async Task<ClientOperationsDto> GetOperationsAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        var dc = await ReadDatacenterAsync(client.DatacenterId, ct);
        var context = Visible(Context(client, dc, access), client, dc);
        var datacenter = dc.Datacenter?.ToRef() ?? new DatacenterRef(client.DatacenterId, client.DatacenterName ?? client.DatacenterId, DatacenterProtection.Production);
        // Partial view ("A VM" scope): operations act on the whole client, nothing is shown.
        if (context.View.Partial)
            return new ClientOperationsDto { Datacenter = datacenter, Message = Messages.ClientOps_Error_Partial };

        var grants = access.Grants;
        var all = await catalog.GetAllAsync(ct);
        var (state, message, project) = await LaunchStateAsync(client, dc.Datacenter, ct);
        var operations = ClientOperationRules.ForFiche(all, capability => ClientRules.CoversClient(grants, capability, client))
            .Select(o => new ClientOperationChoiceDto
            {
                Operation = o,
                Unavailable = message ?? (project is { } p && o.ProjectId != p
                    ? string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_OtherProject, o.ProjectId, p)
                    : null)
            }).ToList();

        await using var db = await contexts.CreateDbContextAsync(ct);
        var shown = (int)settings.GetInteger(ClientsSettings.RunsShown);
        var rows = await db.ClientRuns.AsNoTracking().Where(r => r.ClientCode == client.Code).OrderByDescending(r => r.Id).Take(shown).ToListAsync(ct);
        return new ClientOperationsDto
        {
            Datacenter = datacenter,
            Operations = operations,
            Runs = [.. rows.OrderBy(r => r.EndedAt is null ? 0 : 1).ThenByDescending(r => r.Id).Select(r => r.ToDto(ClientRules.CoversClient(grants, r.Capability, client)))],
            Semaphore = state,
            Message = message,
            CanDestroy = !client.IsDestroyed && IsClientDatacenter(dc.Datacenter) && ClientRules.CoversClient(grants, Capabilities.ClientsDestroy, client),
            DestroyOperation = ClientOperationRules.First(all, ClientOperationCategory.Destroy)
        };
    }

    /// <summary>
    ///     What prevents launching a task for this client (Semaphore not set up or without a project, client destroyed, datacenter that carries no
    ///     clients, Semaphore environment missing from the record), and the client's Semaphore project.
    /// </summary>
    private async Task<(ClientConnectorState State, string? Message, int? Project)> LaunchStateAsync(ClientDto client, DatacenterRecord? datacenter,
        CancellationToken ct)
    {
        if (!await semaphore.IsConfiguredAsync(ct))
            return (ClientConnectorState.NotConfigured, Messages.ClientOps_Error_SemaphoreNotConfigured, null);
        var project = client.SemaphoreProjectId ?? await semaphore.GetDefaultProjectIdAsync(ct);
        var message = client.IsDestroyed ? string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Destroyed, client.Name)
            : !IsClientDatacenter(datacenter) ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotClientDatacenter, datacenter?.Name ?? client.DatacenterId)
            : project is null ? Messages.Clients_Semaphore_NoProject
            : client.SemaphoreEnvironmentId is null ? string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_NoEnvironment, client.Name)
            : null;
        return (ClientConnectorState.Ok, message, project);
    }

    // =========================================================================================== Lancement

    public async Task<ClientRunDto> LaunchAsync(string code, int operationId, ClientOperationLaunchRequest request, AppUser user, EffectiveAccessDto access,
        CancellationToken ct)
    {
        var (client, view) = await VisibleForWriteAsync(code, user, access, Capabilities.ClientsOperate, ct);
        var operation = await catalog.FindAsync(operationId, ct) is { Active: true } found && ClientOperationRules.FicheCategories.Contains(found.Category)
            ? found
            : throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_NotFound, operationId));
        // An operation acts on the whole client: an "A VM" scope is not enough.
        if (view.Partial || !ClientRules.CoversClient(access.Grants, operation.Capability, client))
            throw await DeniedAsync(user, client, operation.Capability, null);
        var datacenter = await RequireClientDatacenterAsync(user, client, null, ct);
        var (environment, project) = await RequireLaunchableAsync(client, datacenter, ct);
        if (operation.ProjectId != project)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_OtherProject, operation.ProjectId, project));
        if (ClientOperationValidator.Values(operation.Parameters, request.Values) is { } invalid)
            throw ApiException.Validation(invalid);
        // Update to a major version older than the installed one ("Change channel" downwards): never.
        if (operation.Category == ClientOperationCategory.Update
            && operation.Parameters.Where(p => AppChannels.IsVersionParameter(p.Name)).Select(p => request.Values.GetValueOrDefault(p.Name))
                .FirstOrDefault(v => AppChannels.IsOlderMajor(client.AppVersion, v)) is { } older)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_OlderMajor, older.Trim(), client.AppVersion));
        await EnsureConfirmedAsync(user, client, datacenter, operation, request.ConfirmCode, AuditActions.ClientRun);
        using var reservation = await ReserveAsync(user, client, datacenter, AuditActions.ClientRun, operation.Label, ct);

        var values = ClientOperationRules.Display(operation.Parameters, request.Values);
        var variables = ClientOperationRules.Variables(operation.Parameters, client.Code, client.Name, request.Values, request.ConfirmCode);
        var task = await StartAsync(user, client, datacenter, AuditActions.ClientRun, operation, environment, variables, values, null, CancellationToken.None);
        var run = await RecordRunAsync(client, datacenter, ClientRunKind.Operation, operation, task, environment, user, values, null, CancellationToken.None);
        await TraceLaunchAsync(user, AuditActions.ClientRun, client, datacenter, operation.TemplateName, task, run,
            RunDetail(nameof(Messages.ClientOps_Audit_Launched), operation.Label, operation.TemplateName, task.Id, values));
        return run.ToDto(canStop: true);
    }

    public async Task<ClientRunDto> DestroyAsync(string code, ClientDestroyRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (client, view) = await VisibleForWriteAsync(code, user, access, Capabilities.ClientsDestroy, ct);
        if (view.Partial || !ClientRules.CoversClient(access.Grants, Capabilities.ClientsDestroy, client))
            throw await DeniedAsync(user, client, Capabilities.ClientsDestroy, null);
        if (client.IsDestroyed)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Destroyed, client.Name));
        var datacenter = await RequireClientDatacenterAsync(user, client, null, ct);
        var operation = ClientOperationRules.First(await catalog.GetAllAsync(ct), ClientOperationCategory.Destroy)
                        ?? throw ApiException.Validation(Messages.ClientOps_Error_NoDestroyOperation);
        if (ClientOperationValidator.Reason(request.Reason) is { } reasonError)
            throw ApiException.Validation(reasonError);
        var (environment, project) = await RequireLaunchableAsync(client, datacenter, ct);
        if (operation.ProjectId != project)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_OtherProject, operation.ProjectId, project));
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            if (await db.ClientRuns.AnyAsync(r => r.ClientCode == client.Code && r.Kind == ClientRunKind.Destroy && r.EndedAt == null, ct))
                throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_DestroyRunning, client.Name));
        }

        // No form: the requested parameters take their default value (a required parameter without a default must be set in the catalogue).
        var defaults = ClientOperationRules.Defaults(operation.Parameters);
        if (ClientOperationValidator.Values(operation.Parameters, defaults) is { } invalid)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_DestroyParameters, invalid));
        // Destruction: retyping the code and arming always, whatever level is set in the catalogue.
        await EnsureConfirmedAsync(user, client, datacenter, operation with { Confirmation = ClientOperationConfirmation.RetypeArmed }, request.ConfirmCode,
            AuditActions.ClientDestroy, request.Reason);
        // Like every action on the client: nothing during an operation in progress (deployment, update, sequence, Proxmox task).
        using var reservation = await ReserveAsync(user, client, datacenter, AuditActions.ClientDestroy, operation.Label, ct);

        var reason = request.Reason!.Trim();
        try
        {
            await EnsureOwnNumbersAsync(client, datacenter, project, environment, ct);
        }
        catch (ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.ClientDestroy, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_OpRefused), operation.Label, refusal.Message)
                         + AuditDetail.Of(nameof(Messages.AuditText_Client_ReasonSuffix), reason)
            });
            throw;
        }

        var values = ClientOperationRules.Display(operation.Parameters, defaults);
        var variables = ClientOperationRules.Variables(operation.Parameters, client.Code, client.Name, defaults, request.ConfirmCode, reason);
        var task = await StartAsync(user, client, datacenter, AuditActions.ClientDestroy, operation, environment, variables, values, reason, CancellationToken.None);
        var run = await RecordRunAsync(client, datacenter, ClientRunKind.Destroy, operation, task, environment, user, values, reason, CancellationToken.None);
        await TraceLaunchAsync(user, AuditActions.ClientDestroy, client, datacenter, operation.TemplateName, task, run,
            RunDetail(nameof(Messages.ClientOps_Audit_Launched), operation.Label, operation.TemplateName, task.Id, values)
            + AuditDetail.Of(nameof(Messages.AuditText_Client_ReasonSuffix), reason));
        return run.ToDto(canStop: true);
    }

    /// <summary>
    ///     The template acts on the VM numbers kept by the environment of the client, chosen at the first deployment. Read again right before: each
    ///     one is free, or a machine of its pool; otherwise 409, and an error when nobody can tell. An environment that is gone is refused by the
    ///     launch itself.
    /// </summary>
    private async Task EnsureOwnNumbersAsync(ClientDto client, DatacenterRecord datacenter, int project, int environment, CancellationToken ct)
    {
        if ((await semaphore.GetEnvironmentsAsync(project, ct)).FirstOrDefault(e => e.Id == environment) is not { } kept)
            return;
        inventory.Invalidate(datacenter.Id);
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        IReadOnlyList<int> taken;
        try
        {
            taken = ClientDeployPlanner.TakenVmIds(kept, client.Pool, guests);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_NumbersUnread, kept.Name));
        }

        if (taken.Count > 0)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_NumbersTaken, kept.Name, client.Pool, ObjectList.Block(taken)));
    }

    /// <summary>Semaphore environment and project of the client, otherwise the reason (400): Semaphore not set up, client destroyed, environment
    /// missing.</summary>
    private async Task<(int Environment, int Project)> RequireLaunchableAsync(ClientDto client, DatacenterRecord datacenter, CancellationToken ct)
    {
        var (state, message, project) = await LaunchStateAsync(client, datacenter, ct);
        if (state == ClientConnectorState.NotConfigured)
            throw ApiException.ConnectorNotConfigured(message!);
        if (client.IsDestroyed)
            throw ApiException.Conflict(message!);
        return message is null && client.SemaphoreEnvironmentId is { } environment && project is { } p
            ? (environment, p)
            : throw ApiException.Validation(message ?? Messages.Clients_Semaphore_NoProject);
    }

    /// <summary>
    ///     Confirmation required by the operation: client code typed again (400 otherwise), client's datacenter armed for the caller (403
    ///     DATACENTER_LOCKED otherwise). Each refusal is recorded in the client's name.
    /// </summary>
    private async Task EnsureConfirmedAsync(AppUser user, ClientDto client, DatacenterRecord datacenter, ClientOperationDto operation, string? confirmCode,
        string action, string? reason = null)
    {
        if (ClientOperationRules.RequiresRetype(operation.Confirmation) && !ConfirmNameRules.Matches(confirmCode, client.Code))
        {
            var refusal = ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Retype, client.Code));
            await audit.LogAsync(user, action, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_OpRefused), operation.Label, refusal.Message)
                         + (reason is null ? null : AuditDetail.Of(nameof(Messages.AuditText_Client_ReasonSuffix), reason.Trim()))
            });
            throw refusal;
        }

        if (ClientOperationRules.RequiresArming(operation.Confirmation) && !arming.IsArmed(user.ArmingId, datacenter))
        {
            var locked = ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name);
            await audit.LogAsync(user, action, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_OpRefused), operation.Label, locked.Message)
                         + (reason is null ? null : AuditDetail.Of(nameof(Messages.AuditText_Client_ReasonSuffix), reason.Trim()))
            });
            throw locked;
        }
    }

    /// <summary>Launches the template with the client's environment; a refusal from Semaphore is recorded in the client's name, then
    /// propagates.</summary>
    // Called with CancellationToken.None, like the tracking write that follows: an abandoned request (closed tab) never leaves a
    // Semaphore task started without a tracking row (neither end audited, nor record destroyed, nor deployment relaunchable).
    // Answer lost: the task may be running, it is given back without its number (see UnknownTask) and the row that tracks it looks for it.
    private async Task<SemaphoreTaskDto> StartAsync(AppUser user, ClientDto client, DatacenterRecord? datacenter, string action, ClientOperationDto operation,
        int environment, string variables, IReadOnlyList<ClientRunValue> values, string? reason, CancellationToken ct)
    {
        try
        {
            // Secret parameters: "secret" field of the task, never in the variables read back in clear.
            var (extra, secrets) = ClientOperationRules.SplitSecrets(operation.Parameters, variables);
            return await StartTaskAsync(operation.ProjectId, operation.TemplateId, environment, extra, secrets, ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, action, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_RunNotLaunched), operation.Label, operation.TemplateName, ex.Message)
                         + (values.Count == 0 ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + ClientOperationRules.DisplayLine(values))
                         + (reason is null ? null : AuditDetail.Of(nameof(Messages.AuditText_Client_ReasonSuffix), reason))
            });
            throw;
        }
    }

    /// <summary>
    ///     Task launched in Semaphore; answer lost: a stand-in with a negative number, the time before the launch and the reason as its message
    ///     (<see cref="ClientRunRow.LaunchUnknown" />).
    /// </summary>
    private async Task<SemaphoreTaskDto> StartTaskAsync(int project, int template, int environment, string? variables, string? secrets, CancellationToken ct)
    {
        var before = time.GetUtcNow();
        try
        {
            return await semaphore.StartTaskAsync(project, template, environment, variables, ct, secrets);
        }
        catch (SemaphoreLaunchUnknownException ex)
        {
            // Distinct number: project and task are unique together among the launched tasks.
            return new SemaphoreTaskDto
            {
                Id = -Random.Shared.Next(1, int.MaxValue), ProjectId = project, TemplateId = template, EnvironmentId = environment,
                Status = SemaphoreTaskStatus.Waiting, Created = before, Message = ex.Message
            };
        }
    }

    /// <summary>Launch recorded in the client's name, its no. kept with the task; without a clear answer from Semaphore, it is not a success.</summary>
    private async Task TraceLaunchAsync(AppUser user, string action, ClientDto client, DatacenterRecord? datacenter, string template, SemaphoreTaskDto task,
        ClientRunRow run, AuditDetail launched) =>
        await RememberNumberAsync(run, await audit.LogAsync(user, action, AuditEntityTypes.Client, client.Code, new AuditContext
        {
            EntityName = client.Name, Datacenter = datacenter, Success = !run.LaunchUnknown,
            Detail = run.LaunchUnknown
                ? AuditDetail.Of(nameof(Messages.AuditText_Client_RunUnknown), run.Label, template, task.Message ?? "")
                  + (run.Values.Count == 0 ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + ClientOperationRules.DisplayLine(run.Values))
                  + (run.Reason is null ? null : AuditDetail.Of(nameof(Messages.AuditText_Client_ReasonSuffix), run.Reason))
                : launched
        }));

    private async Task<ClientRunRow> RecordRunAsync(ClientDto client, DatacenterRecord? datacenter, ClientRunKind kind, ClientOperationDto operation,
        SemaphoreTaskDto task, int? environment, AppUser user, IReadOnlyList<ClientRunValue> values, string? reason, CancellationToken ct)
    {
        var row = new ClientRunRow
        {
            ClientCode = client.Code, ClientName = client.Name, DatacenterId = datacenter?.Id ?? client.DatacenterId, Kind = kind, OperationId = kind == ClientRunKind.Action ? null : operation.Id,
            Label = operation.Label, Category = operation.Category, Capability = operation.Capability,
            ProjectId = operation.ProjectId, TemplateId = operation.TemplateId, TaskId = task.Id, EnvironmentId = environment,
            Status = task.IsFinished ? SemaphoreTaskStatus.Running : task.Status, StartedAt = task.Created ?? time.GetUtcNow(), UserId = user.Id,
            UserEmail = user.Email, Values = values, Reason = reason, Message = task.Id < 0 ? Messages.ClientOps_Run_Unknown : null
        };
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            db.ClientRuns.Add(row);
            await db.SaveChangesAsync(ct);
        }

        await FollowInJobAsync(row, datacenter, user);
        return row;
    }

    /// <summary>
    ///     Task launched: tracked in a one-step job (My tasks, banner, end toast), with the link to its log in
    ///     Semaphore. The row is closed by the background tracking or the page; the step reads it again at the tracking interval. A job that does
    ///     not start
    ///     prevents nothing: the task has started, the page follows it.
    /// </summary>
    private async Task FollowInJobAsync(ClientRunRow run, DatacenterRecord? datacenter, AppUser user)
    {
        try
        {
            var semaphoreSettings = await integrations.GetAsync(IntegrationType.Semaphore, CancellationToken.None);
            var log = semaphoreSettings.IsReady && !run.LaunchUnknown
                ? ClientAccessLinks.SemaphoreTask(ClientAccessLinks.BrowserBase(semaphoreSettings.Url, semaphoreSettings.Options.PublicUrl), run.ProjectId, run.TaskId)
                : null;
            var step = new JobStep(Messages.ClientRunJob_Step, (context, token) => WaitRunAsync(run.Id, log, context, token));
            await jobs.FollowAsync(ToolIds.ClientRun, ClientRunJob.Title(run.Label, run.ClientName),
                datacenter ?? new DatacenterRecord { Id = JobRules.AllDatacentersId, Name = Messages.Jobs_AllDatacenters, ApiUrl = "", TokenId = "", TokenSecret = "" },
                user, step, AppLinks.Client(run.ClientCode, "operations"), OperationCodes.ForClientRun(run.Kind));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Tâche Semaphore {Task} du client {Client} : job de suivi non lancé", run.TaskId, run.ClientCode);
        }
    }

    /// <summary>
    ///     Job step: waits for the task to end, then states its outcome (stopped: warning; error: failure with Semaphore's
    ///     message). Semaphore turned off in the meantime: warning, the task is no longer tracked. No stop by the job: the page's "Stop"
    ///     stops the task itself.
    /// </summary>
    private async Task<string?> WaitRunAsync(long runId, string? log, JobStepContext context, CancellationToken token)
    {
        if (log is not null)
            await context.LinkAsync(new JobLinkDto(Messages.ClientRunJob_Log, log));
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(2, settings.GetInteger(ClientsSettings.RunWatchSeconds))), time, token);
            ClientRunRow? row;
            await using (var db = await contexts.CreateDbContextAsync(token))
                row = await db.ClientRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, token);
            if (row is null)
                throw RunNotFound(runId);
            if (row.EndedAt is not null)
            {
                var (state, message) = ClientRunJob.Outcome(row.Status, row.Message);
                if (state == JobState.Error)
                    throw ApiException.InvalidState(message!);
                if (state == JobState.Warning)
                    context.Warn(message!);
                return null;
            }

            if (!await semaphore.IsConfiguredAsync(token))
            {
                context.Warn(Messages.ClientRunJob_NotFollowed);
                return null;
            }
        }
    }

    /// <summary>No. given by the audit entry of the launch, kept with the task: its end reuses it (one operation, one no.).</summary>
    private async Task RememberNumberAsync(ClientRunRow run, string? number)
    {
        if (string.IsNullOrEmpty(number))
            return;
        run.OperationNumber = number;
        // Written even if the request is abandoned: the Semaphore task has started.
        await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
        await db.ClientRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.OperationNumber, number), CancellationToken.None);
    }

    private static AuditDetail RunDetail(string key, string label, string template, int taskId, IReadOnlyList<ClientRunValue> values) =>
        AuditDetail.Of(key, label, template, taskId) + (values.Count == 0 ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + ClientOperationRules.DisplayLine(values));

    // =========================================================================================== Suivi

    public async Task<IReadOnlyList<ClientRunDto>> GetMyRunsAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.ClientRuns.AsNoTracking().Where(r => r.UserId == user.Id).OrderByDescending(r => r.StartedAt)
            .Take((int)Math.Max(1, settings.GetInteger(ClientsSettings.RunsShown))).ToListAsync(ct);
        return [.. rows.Select(r => r.ToDto())];
    }

    public async Task<ClientRunDetailDto> GetRunAsync(string code, long runId, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        // Seen through VMs only: VMs read first, a client outside the scope answers like a made-up code (not "task not found").
        if (!ClientRules.CoversClient(access.Grants, Capabilities.ClientsView, client))
            await ViewAsync(client, access, ct);
        // The tasks act on the whole client: one must see it in full (or have launched them: deployment of a new client).
        var row = await FindRunAsync(client, runId, ct);
        if (!ClientRules.CoversClient(access.Grants, Capabilities.ClientsView, client))
            throw RunNotFound(runId);

        string? error = null;
        IReadOnlyList<SemaphoreOutputLine> output = [];
        try
        {
            if (row.EndedAt is null)
                row = await ReadAsync(row, ct);
            if (!row.LaunchUnknown)
                output = await semaphore.GetTaskOutputAsync(row.ProjectId, row.TaskId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound && row is { EndedAt: null, LaunchUnknown: false })
        {
            try
            {
                row = await FinishMissingAsync(row, ct);
            }
            catch (ApiException unread)
            {
                logger.LogDebug("Tâche Semaphore {Task} du client {Client} toujours suivie : {Message}", row.TaskId, row.ClientCode, ex.Message);
                error = unread.Message;
            }
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            // Task finished then erased from Semaphore: its final status is enough, without log or error.
            logger.LogDebug("Journal de la tâche Semaphore {Task} du client {Client} effacé : {Message}", row.TaskId, row.ClientCode, ex.Message);
        }
        catch (ApiException ex)
        {
            // Semaphore unreachable for a moment: the page says so and reads again at the next round.
            error = ex.Message;
        }

        return new ClientRunDetailDto { Run = row.ToDto(ClientRules.CoversClient(access.Grants, row.Capability, client)), Output = output, Error = error };
    }

    public async Task<ClientRunDto> StopRunAsync(string code, long runId, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (client, view) = await VisibleForWriteAsync(code, user, access, Capabilities.ClientsOperate, ct);
        var row = await FindRunAsync(client, runId, ct);
        if (view.Partial || !ClientRules.CoversClient(access.Grants, row.Capability, client))
            throw await DeniedAsync(user, client, row.Capability, null);
        var datacenter = row.DatacenterId is null ? null : await datacenters.GetAsync(row.DatacenterId, ct);
        // Destruction or deployment stopped midway: the client is left half done; datacenter armed required, as to launch them.
        if (ClientOperationRules.StopRequiresArming(row.Kind))
        {
            var armed = datacenter ?? await RequireDatacenterAsync(client, ct);
            if (!arming.IsArmed(user.ArmingId, armed))
            {
                var refusal = ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, armed.Name), armed.Name);
                await audit.LogAsync(user, AuditActions.ClientRunStop, AuditEntityTypes.Client, client.Code, new AuditContext
                {
                    EntityName = client.Name, Datacenter = armed, Success = false,
                    Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_StopRefused), row.Label, row.TaskId, refusal.Message)
                });
                throw refusal;
            }
        }

        if (row.EndedAt is not null)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_RunFinished, row.Label));
        // Launched without an answer: nothing to stop as long as its task is not found.
        if (row.LaunchUnknown && (row = await LocateAsync(row, ct)).LaunchUnknown)
            throw ApiException.Conflict(row.Message ?? Messages.ClientOps_Run_Unknown);
        try
        {
            // The real state, not the recorded one: Semaphore also stops a task that is over, whose success would become a stop.
            var task = await semaphore.GetTaskAsync(row.ProjectId, row.TaskId, ct);
            if (task.IsFinished)
            {
                await RefreshAsync(row, task, ct);
                throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_RunFinished, row.Label));
            }

            // A plan that waits is rejected: stopped, it would stay "stopping" for ever.
            if (task.AwaitsConfirmation)
                await semaphore.DecideTaskAsync(row.ProjectId, row.TaskId, confirm: false, ct);
            else
                await semaphore.StopTaskAsync(row.ProjectId, row.TaskId, ct);
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.ClientRunStop, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_StopRefused), row.Label, row.TaskId, ex.Message)
            });
            throw;
        }

        await audit.LogAsync(user, AuditActions.ClientRunStop, AuditEntityTypes.Client, client.Code, new AuditContext
        {
            EntityName = client.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_StopRequested), row.Label, row.TaskId, row.UserEmail)
        });
        try
        {
            row = await RefreshAsync(row, await semaphore.GetTaskAsync(row.ProjectId, row.TaskId, ct), ct);
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Tâche Semaphore {Task} illisible après l'arrêt : {Message}", row.TaskId, ex.Message);
        }

        return row.ToDto(canStop: true);
    }

    public async Task<int> WatchRunsAsync(CancellationToken ct)
    {
        List<ClientRunRow> pending;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            pending = await db.ClientRuns.AsNoTracking().Where(r => r.EndedAt == null).OrderBy(r => r.Id).ToListAsync(ct);
        if (pending.Count == 0 || !await semaphore.IsConfiguredAsync(ct))
            return 0;

        var finished = 0;
        foreach (var row in pending)
        {
            try
            {
                if ((await ReadOrFinishAsync(row, ct)).EndedAt is not null)
                    finished++;
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Tâche Semaphore {Task} du client {Client} illisible pour le moment : {Message}", row.TaskId, row.ClientCode, ex.Message);
            }
        }

        return finished;
    }

    private async Task<ClientRunRow> FindRunAsync(ClientDto client, long runId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ClientRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId && r.ClientCode == client.Code, ct) ?? throw RunNotFound(runId);
    }

    private static ApiException RunNotFound(long runId) =>
        ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_RunNotFound, runId));

    /// <summary>Unfinished task read again in Semaphore; launched without an answer, it is looked for first.</summary>
    private async Task<ClientRunRow> ReadAsync(ClientRunRow row, CancellationToken ct)
    {
        if (row.LaunchUnknown)
            row = await LocateAsync(row, ct);
        return row.LaunchUnknown || row.EndedAt is not null ? row : await RefreshAsync(row, await semaphore.GetTaskAsync(row.ProjectId, row.TaskId, ct), ct);
    }

    /// <summary>Same reading; a task that Semaphore does not know is closed (<see cref="FinishMissingAsync" />).</summary>
    private async Task<ClientRunRow> ReadOrFinishAsync(ClientRunRow row, CancellationToken ct)
    {
        try
        {
            return await ReadAsync(row, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound && !row.LaunchUnknown)
        {
            return await FinishMissingAsync(row, ct);
        }
    }

    /// <summary>
    ///     Task launched without an answer, looked for among those of its template: found, the row takes its number; never seen once it can no longer
    ///     appear, the row is closed as "unknown" and a person decides; otherwise the row is given back unchanged.
    /// </summary>
    private async Task<ClientRunRow> LocateAsync(ClientRunRow row, CancellationToken ct)
    {
        IReadOnlyList<SemaphoreTaskDto> tasks;
        try
        {
            tasks = await semaphore.GetTasksAsync(row.ProjectId, row.TemplateId, SemaphoreLaunchRules.Searched, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            tasks = [];
        }

        var client = await registry.FindAsync(row.ClientCode, ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var known = await db.ClientRuns.Where(r => r.ProjectId == row.ProjectId && r.TaskId > 0).Select(r => r.TaskId).ToListAsync(ct);
        var found = client is null ? null : SemaphoreLaunchRules.Find(tasks, row.TemplateId, row.StartedAt, known.ToHashSet(), t => ClientRules.BelongsTo(t, client));
        if (found is null)
        {
            return SemaphoreLaunchRules.MayAppear(row.StartedAt, time.GetUtcNow())
                ? row
                : await FinishAsync(row, SemaphoreTaskStatus.Unknown, time.GetUtcNow(), Messages.ClientOps_Run_NeverFound, ct);
        }

        int taken;
        try
        {
            taken = await db.ClientRuns.Where(r => r.Id == row.Id && r.TaskId == row.TaskId && r.EndedAt == null)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.TaskId, found.Id).SetProperty(r => r.Message, (string?)null), ct);
        }
        catch (Exception ex) when (UniqueViolation.Is(ex))
        {
            // Taken by another launch in the meantime: looked for again at the next reading.
            return row;
        }

        // The page and the background tracking read together: only one of them records it.
        if (taken == 1)
        {
            await audit.LogAsync(new AppUser(row.UserId, row.UserEmail, [], null, null) { Automated = true }, AuditActions.ClientRun, AuditEntityTypes.Client,
                row.ClientCode, new AuditContext
                {
                    EntityName = row.ClientName, Datacenter = row.DatacenterId is null ? null : await datacenters.GetAsync(row.DatacenterId, CancellationToken.None),
                    OperationNumber = row.OperationNumber, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_RunFound), row.Label, found.Id)
                });
        }

        return await db.ClientRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == row.Id, ct) ?? row;
    }

    /// <summary>
    ///     Carries over the status read in Semaphore. Task finished: the row is closed only once (conditional update), and only whoever
    ///     closes it records the end (in the name of the person who launched it), activates the record of a deployed client or marks as destroyed
    ///     that of a
    ///     destroyed client.
    /// </summary>
    private async Task<ClientRunRow> RefreshAsync(ClientRunRow row, SemaphoreTaskDto task, CancellationToken ct)
    {
        if (!task.IsFinished)
        {
            if (task.Status != row.Status && task.Status != SemaphoreTaskStatus.Unknown)
            {
                await using var db = await contexts.CreateDbContextAsync(ct);
                await db.ClientRuns.Where(r => r.Id == row.Id && r.EndedAt == null).ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, task.Status), ct);
                row.Status = task.Status;
            }

            return row;
        }

        return await FinishAsync(row, task.Status, task.End ?? time.GetUtcNow(), string.IsNullOrWhiteSpace(task.Message) ? null : task.Message, ct);
    }

    /// <summary>
    ///     Task not found in Semaphore (deleted, other server): closed as "unknown", end recorded as failure. A proxy also answers 404 while
    ///     Semaphore restarts, and so does the log of a task that has none yet: the task itself is read again once Semaphore has answered for
    ///     itself; otherwise an error, and the task still counts as running.
    /// </summary>
    private async Task<ClientRunRow> FinishMissingAsync(ClientRunRow row, CancellationToken ct)
    {
        await semaphore.GetProjectsAsync(ct);
        SemaphoreTaskDto task;
        try
        {
            task = await semaphore.GetTaskAsync(row.ProjectId, row.TaskId, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return await FinishAsync(row, SemaphoreTaskStatus.Unknown, time.GetUtcNow(),
                string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_TaskMissing, row.TaskId, ex.Message), ct);
        }

        return await RefreshAsync(row, task, ct);
    }

    private async Task<ClientRunRow> FinishAsync(ClientRunRow row, SemaphoreTaskStatus status, DateTimeOffset end, string? message, CancellationToken ct)
    {
        int closed;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            closed = await db.ClientRuns.Where(r => r.Id == row.Id && r.EndedAt == null).ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, status).SetProperty(r => r.EndedAt, end).SetProperty(r => r.Message, message), ct);
        }

        if (closed == 0)
        {
            // Closed in the meantime by another reading (page and background tracking): it did everything.
            await using var db = await contexts.CreateDbContextAsync(ct);
            return await db.ClientRuns.AsNoTracking().FirstAsync(r => r.Id == row.Id, ct);
        }

        // Row closed: what follows (record activated or destroyed, version, audit) is completed even if the page that was reading the task has left;
        // no one else will redo it. A follow-up that fails reopens the row: the next reading closes it and redoes the follow-up.
        var done = CancellationToken.None;
        try
        {
            await FinishFollowUpAsync(row, status, end, message, done);
        }
        catch (Exception)
        {
            try
            {
                await using var db = await contexts.CreateDbContextAsync(done);
                await db.ClientRuns.Where(r => r.Id == row.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.EndedAt, (DateTimeOffset?)null), done);
                row.EndedAt = null;
            }
            catch (Exception reopen)
            {
                // The original cause remains the one that propagates: a reopening that fails itself is only noted.
                logger.LogError(reopen, "Tâche Semaphore {Task} du client {Client} : ligne non rouverte", row.TaskId, row.ClientCode);
            }

            throw;
        }

        return row;
    }

    /// <summary>Follow-up of the closing of a task: record activated or marked destroyed, installed version, audit of the end, checks read
    /// again.</summary>
    private async Task FinishFollowUpAsync(ClientRunRow row, SemaphoreTaskStatus status, DateTimeOffset end, string? message, CancellationToken done)
    {
        row.Status = status;
        row.EndedAt = end;
        row.Message = message;
        var success = status == SemaphoreTaskStatus.Success;
        var outcome = row.Kind switch
        {
            ClientRunKind.Deploy when success => AuditDetail.Of(await registry.ActivateDeployedAsync(row.ClientCode, row.UserEmail, done) is null
                ? nameof(Messages.ClientOps_Audit_DeployMissing)
                : nameof(Messages.ClientOps_Audit_DeployActivated)),
            ClientRunKind.Deploy => AuditDetail.Of(nameof(Messages.ClientOps_Audit_DeployInactive)),
            ClientRunKind.Destroy when success => AuditDetail.Of(await registry.MarkDestroyedAsync(row.ClientCode, row.UserEmail, done) is null
                ? nameof(Messages.ClientOps_Audit_DestroyMissing)
                : nameof(Messages.ClientOps_Audit_Destroyed)),
            ClientRunKind.Destroy => AuditDetail.Of(nameof(Messages.ClientOps_Audit_DestroyFailed)),
            _ => null
        };

        var datacenter = row.DatacenterId is null ? null : await datacenters.GetAsync(row.DatacenterId, done);
        var launcher = new AppUser(row.UserId, row.UserEmail, [], null, null) { Automated = true };
        // Successful update: the installed version goes into the record and into the client's Semaphore environment.
        if (success && row is { Kind: ClientRunKind.Operation, Category: ClientOperationCategory.Update })
            outcome = await VersionAfterUpdateAsync(row, launcher, done);
        await audit.LogAsync(launcher, AuditActions.ClientRunEnd, AuditEntityTypes.Client, row.ClientCode, new AuditContext
        {
            EntityName = row.ClientName, Datacenter = datacenter, Success = success, Duration = end - row.StartedAt, OperationNumber = row.OperationNumber,
            Detail = AuditDetail.Of(nameof(Messages.ClientOps_Audit_Finished), row.Label, row.ShownTaskId, ConnectorText.TaskStatus(status),
                         JobRules.Elapsed(row.StartedAt, end, end))
                     + (message is null ? null : " : " + message) + (outcome is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + outcome)
        });
        // Restart from a large button finished: the client's checks (probes, VPN) read again at once, the page shows the state afterwards.
        if (row.Kind == ClientRunKind.Action)
            checksStore.Request(row.ClientCode);
        logger.LogInformation("Tâche Semaphore {Task} du client {Client} terminée : {Status}", row.TaskId, row.ClientCode, status);
    }

    /// <summary>Semaphore tasks launched for the client from the application (the person is kept there), most recent first.</summary>
    private async Task<IReadOnlyList<ClientRunRow>> RunsOfAsync(string code, int limit, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ClientRuns.AsNoTracking().Where(r => r.ClientCode == code).OrderByDescending(r => r.StartedAt).Take(Math.Max(1, limit)).ToListAsync(ct);
    }
}
