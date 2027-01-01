using System.Globalization;
using System.Text.Json.Nodes;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Deployment wizard of a new client ("Deploy a client" on the targeted client datacenter): rules read from
///     the Semaphore environment ".regles" (never modified), computed values, collisions, then the client's Semaphore environment,
///     inactive registry record and deployment task; the record becomes active when the task succeeds.
/// </summary>
internal sealed partial class ClientsService
{
    /// <summary>Numbers (VLAN, VMID) computed then taken by one deployment at a time.</summary>
    private static readonly SemaphoreSlim _Deploying = new(1, 1);

    public async Task<ClientDeploySetupDto> GetDeploySetupAsync(EffectiveAccessDto access, CancellationToken ct) =>
        (await ReadDeploySetupAsync(access, ct)).Dto;

    public async Task<ClientDeployPlanDto> PlanDeployAsync(ClientDeployRequest request, EffectiveAccessDto access, CancellationToken ct)
    {
        var setup = RequireReady(await ReadDeploySetupAsync(access, ct));
        request = Normalize(request);
        if (ClientOperationValidator.Deploy(request, ClientOperationRules.Asked(setup.Operation.Parameters)) is { } error)
            throw ApiException.Validation(error);
        return await PlanAsync(setup, request, ct);
    }

    public async Task<ClientDeployResultDto> DeployAsync(ClientDeployRequest request, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var setup = RequireReady(await ReadDeploySetupAsync(access, ct));
        request = Normalize(request);
        if (ClientOperationValidator.Deploy(request, ClientOperationRules.Asked(setup.Operation.Parameters)) is { } error)
            throw ApiException.Validation(error);
        var operation = setup.Operation;
        var datacenter = setup.Datacenter;

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.ClientDeploy, AuditEntityTypes.Client, request.Code, new AuditContext
            {
                EntityName = request.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_DeployRefused), request.Name, refusal.Message)
            });
            return refusal;
        }

        arming.RequireForKey(user, datacenter);
        // Code reserved until the task is recorded: neither another deployment nor an action of its new record in between.
        using var reservation = sequences.TryReserve(request.Code)
                                ?? throw await RefuseAsync(ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientLock_Error_Busy, request.Name,
                                    Messages.ClientLock_Launching)));
        var (plan, environment, client) = await PrepareDeployAsync(setup, request, user, RefuseAsync, ct);

        // 3. Deployment task, with the client's environment and the parameters entered.
        var values = ClientOperationRules.Display(operation.Parameters, request.Values);
        var variables = ClientOperationRules.Variables(operation.Parameters, request.Code, request.Name, request.Values, request.ConfirmCode);
        SemaphoreTaskDto task;
        try
        {
            task = await StartAsync(user, client, datacenter, AuditActions.ClientDeploy, operation, environment.Id, variables, values, null, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            // Task refused by Semaphore: without a deployment task, the inactive record could be neither relaunched nor abandoned (code
            // blocked). Record removed and environment deleted: the wizard can start over; an environment left behind is reported.
            throw await UndoDeployAsync(client, setup.Project, environment, ex);
        }

        var run = await RecordRunAsync(client, datacenter, ClientRunKind.Deploy, operation, task, environment.Id, user, values, null, CancellationToken.None);
        await TraceLaunchAsync(user, AuditActions.ClientDeploy, client, datacenter, operation.TemplateName, task, run,
            AuditDetail.Of(nameof(Messages.ClientDeploy_Audit_Launched), environment.Name, environment.Id, plan.Pool,
                ObjectList.Block(plan.Vms.Select(v => $"{v.Name} ({v.VmId})")), plan.Vlan?.ToString(CultureInfo.InvariantCulture) ?? "-", task.Id)
            + (values.Count == 0 ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + ClientOperationRules.DisplayLine(values)));
        return new ClientDeployResultDto { Client = client, Run = run.ToDto(canStop: true) };
    }

    /// <summary>
    ///     Plan computed again and confirmed, then the two things that take its numbers: the client's Semaphore environment and its inactive record.
    ///     One deployment at a time: two launches of the same second would otherwise compute the same VLAN and VMIDs.
    /// </summary>
    private async Task<(ClientDeployPlanDto Plan, SemaphoreEnvironmentDto Environment, ClientDto Client)> PrepareDeployAsync(DeploySetup setup,
        ClientDeployRequest request, AppUser user, Func<ApiException, Task<ApiException>> refuseAsync, CancellationToken ct)
    {
        var operation = setup.Operation;
        var datacenter = setup.Datacenter;
        await _Deploying.WaitAsync(ct);
        try
        {
            var plan = await PlanAsync(setup, request, ct);
            if (plan.Collisions.Count > 0)
            {
                throw await refuseAsync(ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_Collisions,
                    string.Join(" ", plan.Collisions.Select(c => c.Message)))));
            }

            // Numbers taken in the meantime by another deployment: the person confirms what is going to be created, not what was shown.
            if (request.ShownPlan is { } shown && shown != plan.VariablesJson)
            {
                throw await refuseAsync(ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_PlanChanged, plan.Pool,
                    plan.Vlan?.ToString(CultureInfo.InvariantCulture) ?? "—", ObjectList.Block(plan.Vms.Select(v => $"{v.Name} ({v.VmId})")))));
            }

            if (ClientOperationRules.RequiresRetype(operation.Confirmation) && !ConfirmNameRules.Matches(request.ConfirmCode, request.Code))
                throw await refuseAsync(ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Retype, request.Code)));

            // 1. Client's Semaphore environment (its variables: code, pool, VLAN, VM…), without secrets.
            SemaphoreEnvironmentDto environment;
            try
            {
                environment = await semaphore.CreateEnvironmentAsync(setup.Project, request.Code, JsonNode.Parse(plan.VariablesJson)!.ToJsonString(), ct);
            }
            catch (ApiException ex)
            {
                throw await refuseAsync(ex);
            }

            // 2. Registry record, inactive until the deployment has succeeded.
            ClientDto client;
            try
            {
                var version = ClientOperationRules.Value(request.Values, settings.GetText(ClientChecksSettings.VersionVariable));
                client = await registry.CreateDeployingAsync(new ClientUpsertRequest
                {
                    Code = request.Code, Name = request.Name, DatacenterId = datacenter.Id, Pool = plan.Pool, SemaphoreProjectId = setup.Project,
                    SemaphoreEnvironmentId = environment.Id, AppVersion = version.Length > 0 && ClientValidator.Version(version) is null ? version : null,
                    Active = false
                }, user, ct);
            }
            catch (ApiException ex)
            {
                throw await refuseAsync(new ApiException(ex.Code, string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_EnvironmentLeft, ex.Message,
                    environment.Name, environment.Id), ex.StatusCode));
            }

            return (plan, environment, client);
        }
        finally
        {
            _Deploying.Release();
        }
    }

    /// <summary>Undoes a deployment whose task could not be launched: record removed, Semaphore environment deleted (otherwise reported).</summary>
    private async Task<ApiException> UndoDeployAsync(ClientDto client, int project, SemaphoreEnvironmentDto environment, ApiException refusal)
    {
        await registry.RemoveAbandonedAsync(client.Code, CancellationToken.None);
        try
        {
            await semaphore.DeleteEnvironmentAsync(project, environment.Id, CancellationToken.None);
            return refusal;
        }
        catch (ApiException ex)
        {
            logger.LogWarning("Environnement Semaphore {Environment} du déploiement de {Client} non supprimé : {Message}", environment.Id, client.Code, ex.Message);
            return new ApiException(refusal.Code, string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_EnvironmentLeft, refusal.Message,
                environment.Name, environment.Id), refusal.StatusCode, refusal.TechnicalDetails);
        }
    }

    private static ClientDeployRequest Normalize(ClientDeployRequest request) => request with
    {
        Code = request.Code.Trim(), Name = request.Name.Trim(), ConfirmCode = request.ConfirmCode?.Trim()
    };

    /// <summary>Computed values and collisions: VMs and pools of the datacenter, registry, Semaphore environments read again each time.</summary>
    private async Task<ClientDeployPlanDto> PlanAsync(DeploySetup setup, ClientDeployRequest request, CancellationToken ct)
    {
        var guests = await inventory.GetGuestsAsync(setup.Datacenter, ct);
        var pools = await proxmox.CreateReader(setup.Datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct);
        var inventoryState = new ClientDeployInventory([.. guests.Select(g => (g.VmId, g.Name))], [.. pools.Select(p => p.PoolId)], await registry.GetAllAsync(ct),
            await semaphore.GetEnvironmentsAsync(setup.Project, ct));
        return ClientDeployPlanner.Plan(setup.Rules, request.Code, request.Name, setup.Datacenter.ToRef(), inventoryState,
            setup.Operation.Parameters, request.Values, setup.Dto.RulesValidated);
    }

    /// <summary>Wizard ready, otherwise the reason: 403 without "Deploy a client" on the targeted datacenter (recorded by the API), 400
    /// otherwise.</summary>
    private static DeploySetup RequireReady((ClientDeploySetupDto Dto, DeploySetup? Setup) read) =>
        read.Setup
        ?? throw (read.Dto.Denied
            ? ApiException.Forbidden(read.Dto.Error!)
            : ApiException.Validation(read.Dto.Error ?? string.Join(" ", read.Dto.RuleProblems)));

    /// <summary>
    ///     Rules, deployment operation and targeted datacenter; what is missing is stated in <see cref="ClientDeploySetupDto.Error" /> (Semaphore,
    ///     rules environment, catalogue operation, client datacenter, "Deploy a client" function on this datacenter).
    /// </summary>
    private async Task<(ClientDeploySetupDto Dto, DeploySetup? Setup)> ReadDeploySetupAsync(EffectiveAccessDto access, CancellationToken ct)
    {
        var name = settings.GetText(ClientsSettings.DeployEnvironment).Trim();
        var dto = new ClientDeploySetupDto { EnvironmentName = name, RulesValidated = settings.GetBoolean(ClientsSettings.DeployRulesValidated) };
        if (!await semaphore.IsConfiguredAsync(ct))
            return (dto with { Error = Messages.ClientOps_Error_SemaphoreNotConfigured }, null);
        dto = dto with { SemaphoreConfigured = true };
        if (name.Length == 0)
            return (dto with { Error = string.Format(CultureInfo.CurrentCulture, Messages.ClientSettings_NotSet, ClientsSettings.DeployEnvironment.Label) }, null);
        if (await semaphore.GetDefaultProjectIdAsync(ct) is not { } project)
            return (dto with { Error = Messages.Clients_Semaphore_NoProject }, null);

        // Nothing of the rules for whoever deploys nowhere: not even read.
        var setting = settings.GetText(ClientsSettings.Datacenters);
        var candidates = (await datacenters.GetAllAsync(ct)).Where(d => ClientRules.IsClientDatacenter(setting, d.Name)).ToList();
        var everywhere = AccessRules.Allows(access.Grants, Capabilities.ClientsDeploy, ScopeType.All, null);
        if (!everywhere && !candidates.Any(d => MayDeploy(access, d)))
            return (dto with { Error = Messages.ClientDeploy_Error_DeniedThere, Denied = true }, null);

        IReadOnlyList<SemaphoreEnvironmentDto> environments;
        try
        {
            environments = await semaphore.GetEnvironmentsAsync(project, ct);
        }
        catch (ApiException ex)
        {
            return (dto with { Error = ex.Message }, null);
        }

        var rulesEnvironment = environments.FirstOrDefault(e => string.Equals(e.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
        var (rules, problems) = rulesEnvironment is null ? (null, []) : ClientDeployPlanner.Parse(rulesEnvironment.ExtraVarsJson);
        // Datacenter: that of the rules, if it carries clients; without rules, the only client datacenter. The rules (names, numbers, networks) are
        // only given to whoever deploys there.
        var datacenter = rules?.Datacenter is { } wanted
            ? candidates.FirstOrDefault(d => string.Equals(d.Name, wanted, StringComparison.OrdinalIgnoreCase))
            : candidates.Count == 1 ? candidates[0] : null;
        if (!everywhere && rulesEnvironment is not null && (datacenter is null || !MayDeploy(access, datacenter)))
            return (dto with { Error = Messages.ClientDeploy_Error_DeniedThere, Denied = true }, null);

        string? pretty = null;
        try
        {
            pretty = rulesEnvironment is null ? null : ClientDeployPlanner.Pretty(rulesEnvironment.ExtraVarsJson);
        }
        catch (System.Text.Json.JsonException)
        {
            pretty = rulesEnvironment?.ExtraVarsJson;
        }

        var operation = ClientOperationRules.First(await catalog.GetAllAsync(ct), ClientOperationCategory.Deploy);
        dto = dto with { EnvironmentId = rulesEnvironment?.Id, RulesJson = pretty, Rules = rules, RuleProblems = problems, Operation = operation };
        if (rulesEnvironment is null)
            return (dto with { Error = string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_NoRulesEnvironment, name, project) }, null);
        if (operation is null)
            return (dto with { Error = Messages.ClientDeploy_Error_NoOperation }, null);
        if (operation.ProjectId != project)
            return (dto with { Error = string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_OtherProject, operation.ProjectId, project) }, null);

        if (datacenter is null)
        {
            return (dto with
            {
                Error = string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_Datacenter, rules?.Datacenter ?? "—", setting)
            }, null);
        }

        dto = dto with { Datacenter = datacenter.ToRef() };
        // Failed deployments of this datacenter: the wizard offers to resume them (their code is not free).
        dto = dto with { FailedDeploys = await FailedDeploysAsync(datacenter, ct) };
        return rules is null ? (dto, null) : (dto, new DeploySetup(dto, rules, operation, datacenter, project));
    }

    private static bool MayDeploy(EffectiveAccessDto access, DatacenterRecord datacenter) =>
        AccessRules.Allows(access.Grants, Capabilities.ClientsDeploy, ScopeType.Datacenter, datacenter.Id, datacenter.Id);

    private sealed record DeploySetup(ClientDeploySetupDto Dto, ClientDeployRules Rules, ClientOperationDto Operation, DatacenterRecord Datacenter, int Project);
}
