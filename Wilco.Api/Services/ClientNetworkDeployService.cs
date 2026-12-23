using System.Globalization;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     "Compose an environment", network part: client no. (the next free one), the VLANs of its zones, pool and Terrakube workspace
///     computed and checked (<see cref="ClientNetworkDeployRules" />), then a job: OpenTofu plan launched by Semaphore (by default) or by
///     Terrakube, reviewed by wilco (any plan that destroys or replaces is refused, the task or job rejected), then the apply of that same
///     plan. OpenTofu writes to Proxmox outside the veto (launcher's access): wilco guards the launch (right "Deploy a
///     client", code typed again, datacenter armed, checked again here) and records every action, refusals included. The registry record
///     (inactive, client no.
///     and workspace) is set at launch, removed if nothing was applied.
/// </summary>
public interface IClientNetworkDeployService
{
    Task<ClientNetworkDeploySetupDto> GetSetupAsync(EffectiveAccessDto access, CancellationToken ct);

    /// <summary>What will be created and the collisions, without writing anything; 400 input, 403 permission missing on the datacenter.</summary>
    Task<ClientNetworkDeployPlanDto> PlanAsync(ClientNetworkDeployRequest request, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Launches the job (plan reviewed, then apply); 400, 403 (permission, datacenter not armed), 409 (collision): recorded.</summary>
    Task<JobDto> DeployAsync(ClientNetworkDeployRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct);
}

internal sealed partial class ClientNetworkDeployService(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IProxmoxClientFactory proxmox,
    IClientRegistry registry,
    IClientEnvironmentService environments,
    ISemaphoreClient semaphore,
    ITerrakubeClient terrakube,
    IAuditService audit,
    IArmingService arming,
    ISettingsService settings,
    IJobRunner jobs,
    IAppPackageService packages,
    ISondesService sondes,
    IClusterConfigService clusterConfig,
    IGuestOperationsService guestOps,
    IInventoryService inventory,
    ITaskTracker tracker,
    Entities.Interfaces.IEncryptionService encryption,
    TimeProvider time,
    ILogger<ClientNetworkDeployService> logger) : IClientNetworkDeployService
{
    private static readonly string[] _TofuApps = ["tofu", "terraform", "opentofu"];

    public async Task<ClientNetworkDeploySetupDto> GetSetupAsync(EffectiveAccessDto access, CancellationToken ct)
    {
        var allowed = await AllowedDatacentersAsync(access, ct);
        if (allowed.Count == 0)
            return new ClientNetworkDeploySetupDto { Error = Messages.ClientNetwork_Error_NoDatacenter };
        var (taken, _) = await TakenCcsAsync(access, ct);
        return new ClientNetworkDeploySetupDto
        {
            Datacenters = [.. allowed.Select(d => d.ToRef())], NextFreeCc = ClientEnvironmentRules.NextFreeCc(taken.Keys),
            Launchers = [await SemaphoreLauncherAsync(ct), await TerrakubeLauncherAsync(ct)], Sizes = Sizes(), Network = settings.ClientNetwork(),
            Defaults = new ClientMonitoringDefaultsDto((int)settings.GetInteger(ClientsSettings.ResourceCpu), (int)settings.GetInteger(ClientsSettings.ResourceRam),
                (int)settings.GetInteger(ClientsSettings.ResourceDisk), settings.GetText(ClientsSettings.BackupStorage).Trim(), BackupTime(),
                (int)settings.GetInteger(ClientsSettings.BackupKeepDays)),
            Packages = [.. (await packages.GetAllAsync(ct)).Where(p => !p.Withdrawn)]
        };
    }

    public async Task<ClientNetworkDeployPlanDto> PlanAsync(ClientNetworkDeployRequest request, EffectiveAccessDto access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = Normalize(request);
        var datacenter = await DatacenterAsync(request, ct);
        if (!Allows(access, datacenter))
            throw ApiException.Forbidden(F(Messages.ClientDeploy_Error_Denied, datacenter.Name));
        return await ComputeAsync(request, datacenter, access, ct);
    }

    public async Task<JobDto> DeployAsync(ClientNetworkDeployRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = Normalize(request);
        var datacenter = await DatacenterAsync(request, ct);
        var cc = request.Cc?.ToString("00", CultureInfo.InvariantCulture) ?? "—";

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.ClientNetworkDeploy, AuditEntityTypes.Client, request.Code.Length == 0 ? $"n° {cc}" : request.Code, new AuditContext
            {
                EntityName = request.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientNetwork_Refused), request.Name, cc, refusal.Message)
            });
            return refusal;
        }

        if (!Allows(access, datacenter))
            throw await RefuseAsync(ApiException.Forbidden(F(Messages.ClientDeploy_Error_Denied, datacenter.Name)));
        if (!arming.IsArmed(user.ArmingId, datacenter))
            throw await RefuseAsync(ApiException.Locked(F(Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name));
        ClientNetworkDeployPlanDto plan;
        try
        {
            plan = await ComputeAsync(request, datacenter, access, ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseAsync(ex);
        }

        cc = plan.Cc.ToString("00", CultureInfo.InvariantCulture);
        if (plan.Collisions.Count > 0)
            throw await RefuseAsync(ApiException.Conflict(F(Messages.ClientNetwork_Error_Collisions, string.Join(" ", plan.Collisions))));
        if (!ConfirmNameRules.Matches(request.ConfirmCode, plan.ConfirmCode))
            throw await RefuseAsync(ApiException.ConfirmationRequired(F(Messages.ClientOps_Error_Retype, plan.ConfirmCode)));
        var launcher = request.Launcher == OpenTofuLauncher.Terrakube ? await TerrakubeLauncherAsync(ct) : await SemaphoreLauncherAsync(ct);
        if (!launcher.Ready)
            throw await RefuseAsync(ApiException.Validation(launcher.Problem ?? "?"));
        if (plan.Applications.Count > 0 && await PackageLauncherProblemAsync(ct) is { } packageProblem)
            throw await RefuseAsync(ApiException.Validation(packageProblem));

        // Inactive record set at launch (code, pool, client no. and workspace taken: a second launch is refused), removed if nothing is applied.
        try
        {
            await registry.CreateDeployingAsync(new ClientUpsertRequest { Code = plan.Code, Name = plan.Name, DatacenterId = datacenter.Id, Pool = plan.Pool, Active = false },
                user, ct);
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.Clients.Where(c => c.Code == plan.Code).ExecuteUpdateAsync(u => u.SetProperty(c => c.Cc, plan.Cc).SetProperty(c => c.Workspace, plan.Workspace), ct);
        }
        catch (ApiException ex)
        {
            throw await RefuseAsync(ex);
        }
        catch (Exception ex) when (ex is DbUpdateException || UniqueViolation.Is(ex))
        {
            // ExecuteUpdate (setting the client no.) raises the uniqueness violation without wrapping it in a DbUpdateException.
            logger.LogInformation(ex, "Réseau du client {Code} : n° du client {Cc} déjà pris au registre", plan.Code, cc);
            await registry.RemoveAbandonedAsync(plan.Code, CancellationToken.None);
            throw await RefuseAsync(ApiException.Conflict(F(Messages.ClientNetwork_Collision_Cc, cc, plan.Code)));
        }

        // The armed datacenter and that of the plan are the same: it is the one the run names to the module ("target" variable).
        if (plan.Datacenter.Id != datacenter.Id)
            throw await RefuseAsync(ApiException.Conflict(F(Messages.ClientNetwork_TargetMismatch, datacenter.Name)));
        var run = new NetworkRun(plan, request.Launcher, datacenter, user, JsonSerializer.Serialize(ClientNetworkDeployRules.Variables(plan, settings.GetText(ClientsSettings.NetworkZone).Trim(),
            settings.ClientNetwork(), datacenter.ApiUrl)))
        {
            Choices = request.Applications, Monitoring = request.Monitoring
        };
        // Each step is a precondition of the next: nothing is installed on a network not applied, no probe after a failed installation.
        List<JobStep> steps =
        [
            new(Messages.ClientNetwork_Step_Plan, (context, token) => PlanStepAsync(run, context, token)) { Guard = true, NoReplay = true },
            new(Messages.ClientNetwork_Step_Apply, (context, token) => ApplyStepAsync(run, context, token)) { Guard = true, NoReplay = true }
        ];
        steps.AddRange(EnvironmentSteps(run));
        try
        {
            return await jobs.StartAsync(ToolIds.ClientNetwork, F(Messages.ClientNetwork_Job_Title, plan.Name, cc), datacenter, user, steps, 1, AppLinks.ClientCompose);
        }
        catch (ApiException ex)
        {
            await registry.RemoveAbandonedAsync(plan.Code, CancellationToken.None);
            throw await RefuseAsync(ex);
        }
    }

    /// <summary>Step 1: plan launched, awaited, reviewed; refused (it destroys, it is unreadable): rejected, recorded, record removed, nothing
    /// applied.</summary>
    private async Task<string?> PlanStepAsync(NetworkRun run, JobStepContext context, CancellationToken ct)
    {
        IReadOnlyList<string> output;
        try
        {
            output = run.Launcher == OpenTofuLauncher.Terrakube ? await TerrakubePlanAsync(run, ct) : await SemaphorePlanAsync(run, ct);
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            if (!run.Applied)
                await registry.RemoveAbandonedAsync(run.Plan.Code, CancellationToken.None);
            await FailedAsync(run, ex.Message);
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Job cancelled during the wait: plan rejected at the launcher, record removed, failure recorded (without the cancellation token).
            await DecideAsync(run, approve: false, CancellationToken.None);
            if (!run.Applied)
                await registry.RemoveAbandonedAsync(run.Plan.Code, CancellationToken.None);
            await FailedAsync(run, Messages.ClientNetwork_Run_Cancelled);
            throw;
        }

        await context.AppendOutputAsync([.. output.SelectMany(o => o.Split('\n')).Where(l => l.Length > 0)]);
        var summary = ClientNetworkDeployRules.ParsePlan(output);
        var refusal = summary is null ? Messages.ClientNetwork_Plan_Unreadable : ClientNetworkDeployRules.Refusal(summary);
        if (refusal is not null)
        {
            await DecideAsync(run, approve: false, CancellationToken.None);
            await registry.RemoveAbandonedAsync(run.Plan.Code, CancellationToken.None);
            await audit.LogAsync(run.User, AuditActions.ClientNetworkPlanRefused, AuditEntityTypes.Client, run.Plan.Code, new AuditContext
            {
                EntityName = run.Plan.Name, Datacenter = run.Datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientNetwork_PlanRefused), run.Plan.Name, Cc(run), refusal)
            });
            throw ApiException.Conflict(refusal);
        }

        run.Summary = summary;
        // The text returned by a step would be read as a Proxmox task to track: the summary goes through the context.
        await context.ReportAsync(F(Messages.ClientNetwork_Plan_Reviewed, ClientNetworkDeployRules.Summary(summary!)));
        return null;
    }

    /// <summary>Step 2: the reviewed plan is confirmed (Semaphore) or approved (Terrakube), then awaited; record kept (inactive) in all cases.</summary>
    private async Task<string?> ApplyStepAsync(NetworkRun run, JobStepContext context, CancellationToken ct)
    {
        var summary = ClientNetworkDeployRules.Summary(run.Summary!);
        try
        {
            if (run.Summary is not { Add: 0, Change: 0, Destroy: 0 } || run.Launcher == OpenTofuLauncher.Semaphore)
            {
                await DecideAsync(run, approve: true, ct);
                run.Approved = true;
                await WaitAppliedAsync(run, ct);
            }
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            await FailedAsync(run, ex.Message);
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Job cancelled: a plan not yet confirmed is rejected; record kept (inactive), failure recorded without the cancellation token.
            if (!run.Approved)
                await DecideAsync(run, approve: false, CancellationToken.None);
            await FailedAsync(run, Messages.ClientNetwork_Run_Cancelled);
            throw;
        }

        await audit.LogAsync(run.User, AuditActions.ClientNetworkDeploy, AuditEntityTypes.Client, run.Plan.Code, new AuditContext
        {
            EntityName = run.Plan.Name, Datacenter = run.Datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientNetwork_Applied), run.Plan.Name, Cc(run), summary, run.Plan.Workspace)
        });
        logger.LogInformation("Réseau du client {Code} (n° {Cc}) appliqué par {Launcher} pour {User}", run.Plan.Code, Cc(run), run.Launcher, run.User.Email);
        await context.ReportAsync(F(Messages.ClientNetwork_Applied, summary, run.Plan.Workspace));
        return null;
    }

    // --------------------------------------------------------------------------------------------- Semaphore

    private async Task<IReadOnlyList<string>> SemaphorePlanAsync(NetworkRun run, CancellationToken ct)
    {
        var (project, template) = await SemaphoreTemplateAsync(settings.GetText(ClientsSettings.NetworkSemaphoreTemplate).Trim(), ct) ?? throw ApiException.Validation((await SemaphoreLauncherAsync(ct)).Problem ?? "?");
        var task = await semaphore.StartPlanTaskAsync(project, template.Id, run.VariablesJson, ct);
        run.SemaphoreProject = project;
        run.SemaphoreTask = task.Id;
        while (!task.AwaitsConfirmation && !Finished(task.Status))
        {
            await PauseAsync(ct);
            task = await semaphore.GetTaskAsync(project, task.Id, ct);
        }

        if (!task.AwaitsConfirmation)
        {
            // Finished without waiting: successful, it may have applied without review (the record stays); otherwise nothing was applied.
            run.Applied = task.Status == SemaphoreTaskStatus.Success;
            throw ApiException.Conflict(task.Status == SemaphoreTaskStatus.Success
                ? F(Messages.ClientNetwork_Plan_NotWaiting, task.Status)
                : F(Messages.ClientNetwork_Run_Failed, $"Semaphore {task.Id}", task.Message ?? task.Status.ToString()));
        }

        return [.. (await semaphore.GetTaskOutputAsync(project, task.Id, ct)).Select(l => l.Output)];
    }

    private async Task<(int Project, SemaphoreTemplateDto Template)?> SemaphoreTemplateAsync(string name, CancellationToken ct)
    {
        if (name.Length == 0)
            return null;
        foreach (var project in await semaphore.GetProjectsAsync(ct))
        {
            if ((await semaphore.GetTemplatesAsync(project.Id, ct)).FirstOrDefault(t => string.Equals(t.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) is { } template)
                return (project.Id, template);
        }

        return null;
    }

    private async Task<OpenTofuLauncherDto> SemaphoreLauncherAsync(CancellationToken ct)
    {
        if (!await semaphore.IsConfiguredAsync(ct))
            return new OpenTofuLauncherDto(OpenTofuLauncher.Semaphore, false, F(Messages.ClientNetwork_Launcher_NotConfigured, "Semaphore"));
        try
        {
            var name = settings.GetText(ClientsSettings.NetworkSemaphoreTemplate).Trim();
            if (name.Length == 0)
                return new OpenTofuLauncherDto(OpenTofuLauncher.Semaphore, false, F(Messages.ClientSettings_NotSet, ClientsSettings.NetworkSemaphoreTemplate.Label));
            return await SemaphoreTemplateAsync(name, ct) switch
            {
                null => new OpenTofuLauncherDto(OpenTofuLauncher.Semaphore, false,
                    F(Messages.ClientNetwork_Launcher_NoTemplate, name, ClientsSettings.NetworkSemaphoreTemplate.Key)),
                { Template.App: var app } when !_TofuApps.Contains(app ?? "", StringComparer.OrdinalIgnoreCase) => new OpenTofuLauncherDto(OpenTofuLauncher.Semaphore,
                    false, F(Messages.ClientNetwork_Launcher_NotTofu, name)),
                _ => new OpenTofuLauncherDto(OpenTofuLauncher.Semaphore, true, null)
            };
        }
        catch (ApiException ex)
        {
            return new OpenTofuLauncherDto(OpenTofuLauncher.Semaphore, false, ex.Message);
        }
    }

    // --------------------------------------------------------------------------------------------- Terrakube

    private async Task<IReadOnlyList<string>> TerrakubePlanAsync(NetworkRun run, CancellationToken ct)
    {
        var variables = System.Text.Json.Nodes.JsonNode.Parse(run.VariablesJson)!.AsObject();
        run.Terrakube = await terrakube.StartPlanAsync(new TerrakubePlanRequest(settings.GetText(ClientsSettings.NetworkTerrakubeOrganization).Trim(),
            settings.GetText(ClientsSettings.NetworkTerrakubeTemplate).Trim(), run.Plan.Workspace,
            new TerrakubeModule(settings.GetText(ClientsSettings.NetworkModuleRepository).Trim(), settings.GetText(ClientsSettings.NetworkModuleBranch).Trim(),
                settings.GetText(ClientsSettings.NetworkModuleFolder).Trim()), variables), ct);
        while (true)
        {
            var job = await terrakube.GetJobAsync(run.Terrakube, ct);
            switch (job.Status?.ToLowerInvariant())
            {
                case "waitingapproval" or "nochanges":
                    return job.Output;
                case "completed":
                    run.Applied = true;
                    throw ApiException.Conflict(F(Messages.ClientNetwork_Plan_NotWaiting, job.Status));
                case "failed" or "rejected" or "cancelled" or "unknown":
                    throw ApiException.Conflict(F(Messages.ClientNetwork_Run_Failed, $"Terrakube {run.Terrakube.JobId}", job.Status));
            }

            await PauseAsync(ct);
        }
    }

    private async Task<OpenTofuLauncherDto> TerrakubeLauncherAsync(CancellationToken ct)
    {
        if (!await terrakube.IsConfiguredAsync(ct))
            return new OpenTofuLauncherDto(OpenTofuLauncher.Terrakube, false, F(Messages.ClientNetwork_Launcher_NotConfigured, "Terrakube"));
        var organization = settings.GetText(ClientsSettings.NetworkTerrakubeOrganization).Trim();
        var jobTemplate = settings.GetText(ClientsSettings.NetworkTerrakubeTemplate).Trim();
        if (organization.Length == 0 || jobTemplate.Length == 0)
            return new OpenTofuLauncherDto(OpenTofuLauncher.Terrakube, false, F(Messages.ClientSettings_NotSet,
                (organization.Length == 0 ? ClientsSettings.NetworkTerrakubeOrganization : ClientsSettings.NetworkTerrakubeTemplate).Label));
        try
        {
            var missing = await terrakube.CheckLaunchAsync(organization, jobTemplate, ct);
            return missing switch
            {
                null => new OpenTofuLauncherDto(OpenTofuLauncher.Terrakube, true, null),
                _ when missing == organization => new OpenTofuLauncherDto(OpenTofuLauncher.Terrakube, false,
                    F(Messages.ClientNetwork_Launcher_NoOrganization, organization, ClientsSettings.NetworkTerrakubeOrganization.Key)),
                _ => new OpenTofuLauncherDto(OpenTofuLauncher.Terrakube, false,
                    F(Messages.ClientNetwork_Launcher_NoJobTemplate, missing, ClientsSettings.NetworkTerrakubeTemplate.Key))
            };
        }
        catch (ApiException ex)
        {
            return new OpenTofuLauncherDto(OpenTofuLauncher.Terrakube, false, ex.Message);
        }
    }

    // --------------------------------------------------------------------------------------------- Commun

    /// <summary>Confirms or refuses the plan at the launcher; a refusal that does not go through is noted (nothing is applied without
    /// confirmation).</summary>
    private async Task DecideAsync(NetworkRun run, bool approve, CancellationToken ct)
    {
        try
        {
            if (run.SemaphoreTask is { } task)
                await semaphore.DecideTaskAsync(run.SemaphoreProject!.Value, task, approve, ct);
            else if (run.Terrakube is { } job)
                await terrakube.DecideAsync(job, approve, ct);
        }
        catch (Exception ex) when (!approve && ex is ApiException or HttpRequestException)
        {
            logger.LogWarning("Refus du plan du client {Code} non transmis au lanceur : {Message}", run.Plan.Code, ex.Message);
        }
    }

    private async Task WaitAppliedAsync(NetworkRun run, CancellationToken ct)
    {
        while (true)
        {
            await PauseAsync(ct);
            if (run.SemaphoreTask is { } id)
            {
                var task = await semaphore.GetTaskAsync(run.SemaphoreProject!.Value, id, ct);
                if (task.Status == SemaphoreTaskStatus.Success)
                    return;
                if (Finished(task.Status))
                    throw ApiException.Conflict(F(Messages.ClientNetwork_Run_Failed, $"Semaphore {id}", task.Message ?? task.Status.ToString()));
            }
            else
            {
                var job = await terrakube.GetJobAsync(run.Terrakube!, ct);
                switch (job.Status?.ToLowerInvariant())
                {
                    case "completed" or "nochanges":
                        return;
                    case "failed" or "rejected" or "cancelled" or "unknown":
                        throw ApiException.Conflict(F(Messages.ClientNetwork_Run_Failed, $"Terrakube {run.Terrakube!.JobId}", job.Status));
                }
            }
        }
    }

    private Task FailedAsync(NetworkRun run, string reason) =>
        audit.LogAsync(run.User, AuditActions.ClientNetworkDeploy, AuditEntityTypes.Client, run.Plan.Code, new AuditContext
        {
            EntityName = run.Plan.Name, Datacenter = run.Datacenter, Success = false,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_ClientNetwork_Failed), run.Plan.Name, Cc(run), reason)
        });

    private Task PauseAsync(CancellationToken ct) => Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(ClientsSettings.RunWatchSeconds))), time, ct);

    private static bool Finished(SemaphoreTaskStatus status) =>
        status is SemaphoreTaskStatus.Success or SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped or SemaphoreTaskStatus.Unknown;

    private static string Cc(NetworkRun run) => run.Plan.Cc.ToString("00", CultureInfo.InvariantCulture);

    private async Task<ClientNetworkDeployPlanDto> ComputeAsync(ClientNetworkDeployRequest request, DatacenterRecord datacenter, EffectiveAccessDto access,
        CancellationToken ct)
    {
        var (ccs, known) = await TakenCcsAsync(access, ct);
        var next = ClientEnvironmentRules.NextFreeCc(ccs.Keys);
        var cc = request.Cc ?? next ?? throw ApiException.Validation(Messages.ClientNetwork_Validation_Cc);
        if (ClientNetworkDeployRules.Validate(request.Code, request.Name, cc) is { } invalid)
            throw ApiException.Validation(invalid);
        var reader = proxmox.CreateReader(datacenter);
        var vnets = SdnParsers.Vnets(await reader.GetAsync<JsonElement>("cluster/sdn/vnets", ct: ct)).Select(v => v.Name).ToList();
        var pools = (await reader.GetAsync<List<PvePoolListItem>>("pools", ct: ct)).Select(p => p.PoolId).ToList();
        return await EnvironmentAsync(ClientNetworkDeployRules.Plan(settings.ClientNetwork(), datacenter.ToRef(), request.Code, request.Name, cc, next, new ClientNetworkTaken(ccs, vnets, pools, known, ClientNetworkDeployRules.HiddenCodes(known, access.Grants))),
            request, ct);
    }

    /// <summary>
    ///     Client no. taken: clients detected in all the client datacenters and registry records that carry one (common addressing plan).
    ///     The client's name is only given to whoever has the right to see it (<see cref="ClientNetworkDeployRules.TakenCcs" />).
    /// </summary>
    private async Task<(IReadOnlyDictionary<int, string> Ccs, IReadOnlyList<ClientDto> Registry)> TakenCcsAsync(EffectiveAccessDto access, CancellationToken ct)
    {
        var detected = await environments.DetectAsync(ct);
        var known = await registry.GetAllAsync(ct);
        var ccs = ClientNetworkDeployRules.TakenCcs(
            detected.Clients.Select(c => (c.Cc, c.Name, c.Datacenter.Id, c.RegistryCode))
                .Concat(known.Where(c => c.Cc is not null).Select(c => (c.Cc!.Value, c.Name, c.DatacenterId, (string?)c.Code))), access.Grants);
        return (ccs, known);
    }

    private async Task<IReadOnlyList<DatacenterRecord>> ClientDatacentersAsync(CancellationToken ct)
    {
        var setting = settings.GetText(ClientsSettings.Datacenters);
        return [.. (await datacenters.GetAllAsync(ct)).Where(d => ClientRules.IsClientDatacenter(setting, d.Name)).OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    private async Task<IReadOnlyList<DatacenterRecord>> AllowedDatacentersAsync(EffectiveAccessDto access, CancellationToken ct) =>
        [.. (await ClientDatacentersAsync(ct)).Where(d => Allows(access, d))];

    private async Task<DatacenterRecord> DatacenterAsync(ClientNetworkDeployRequest request, CancellationToken ct) =>
        (await ClientDatacentersAsync(ct)).FirstOrDefault(d => d.Id == request.DatacenterId) ?? throw ApiException.Validation(Messages.Clients_Validation_Datacenter);

    private static bool Allows(EffectiveAccessDto access, DatacenterRecord datacenter) =>
        AccessRules.Allows(access.Grants, Capabilities.ClientsDeploy, ScopeType.Datacenter, datacenter.Id, datacenter.Id);

    private static ClientNetworkDeployRequest Normalize(ClientNetworkDeployRequest request) => request with
    {
        Code = request.Code.Trim().ToLowerInvariant(), Name = request.Name.Trim(), ConfirmCode = request.ConfirmCode?.Trim()
    };

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>A launch tracked by the job: computed plan, variables, launcher, and what each step learns (task, job, reviewed plan).</summary>
    private sealed class NetworkRun(ClientNetworkDeployPlanDto plan, OpenTofuLauncher launcher, DatacenterRecord datacenter, AppUser user, string variablesJson)
    {
        public ClientNetworkDeployPlanDto Plan { get; } = plan;
        public OpenTofuLauncher Launcher { get; } = launcher;
        public DatacenterRecord Datacenter { get; } = datacenter;
        public AppUser User { get; } = user;
        public string VariablesJson { get; } = variablesJson;
        public int? SemaphoreProject { get; set; }
        public int? SemaphoreTask { get; set; }
        public TerrakubeRun? Terrakube { get; set; }
        public OpenTofuPlanSummary? Summary { get; set; }

        /// <summary>The launcher may have applied without review (finished "succeeded" without waiting): the record stays.</summary>
        public bool Applied { get; set; }

        /// <summary>The reviewed plan has been confirmed (Semaphore) or approved (Terrakube) at the launcher.</summary>
        public bool Approved { get; set; }

        /// <summary>Checked packages with their answers (step 3), in the order of the plan.</summary>
        public IReadOnlyList<ClientAppChoice> Choices { get; init; } = [];

        public ClientMonitoringRequest? Monitoring { get; init; }
    }
}
