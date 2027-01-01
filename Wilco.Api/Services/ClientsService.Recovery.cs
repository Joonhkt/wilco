using System.Collections.Concurrent;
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
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Resume of a failed client deployment ("Deploy a client" on the client's datacenter): relaunch the deployment operation
///     with the Semaphore environment already created (its variables read again, not recomputed) and the parameters of the previous attempt, or
///     abandon (the wizard's Semaphore environment deleted, record and tasks removed, code freed; refused if the client's pool exists
///     in Proxmox: it is then destroyed with "Destroy a client"). Each relaunch and each abandonment is recorded, success as refusal.
/// </summary>
internal sealed partial class ClientsService
{
    /// <summary>Codes whose deployment is being relaunched or abandoned: two people do not resume it at the same time.</summary>
    private readonly ConcurrentDictionary<string, bool> _Recovering = new(StringComparer.Ordinal);

    public async Task<ClientDeployRecoveryDto> GetDeployRecoveryAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (client, datacenter) = await RequireDeployerAsync(code, user, access, ct);
        var rows = await RunRowsAsync(client.Code, ct);
        var deploys = ClientDeployRecovery.Deploys(rows.Select(r => r.ToDto()));
        var state = ClientDeployRecovery.State(client, deploys);
        var dto = new ClientDeployRecoveryDto
        {
            Client = client with { DeployState = state }, Datacenter = datacenter.ToRef(), State = state, LastRun = deploys.Count > 0 ? deploys[0] : null,
            Attempts = deploys.Count
        };
        if (state != ClientDeployState.Failed)
        {
            var notFailed = ClientDeployRecovery.NotFailed(client, state);
            return dto with { RetryUnavailable = notFailed, AbandonUnavailable = notFailed };
        }

        var retry = await RetryReadinessAsync(client, datacenter, state, ct);
        string? abandonBlocker;
        var poolExists = false;
        try
        {
            var (exists, vms) = await PoolStateAsync(client, datacenter, ct);
            poolExists = exists || vms > 0;
            abandonBlocker = ClientDeployRecovery.AbandonBlocker(client, state, exists, vms, datacenter.Name);
        }
        catch (ApiException ex)
        {
            abandonBlocker = string.Format(CultureInfo.CurrentCulture, Messages.ClientRecovery_Error_PoolUnreadable, client.Pool, datacenter.Name, ex.Message);
        }

        return dto with
        {
            Operation = retry.Operation,
            Values = retry.Operation is { } operation ? ClientDeployRecovery.PreviousValues(operation.Parameters, deploys[0].Values) : new Dictionary<string, string?>(),
            RetryUnavailable = retry.Blocker, AbandonUnavailable = abandonBlocker, PoolExists = poolExists
        };
    }

    public async Task<ClientDeployResultDto> RetryDeployAsync(string code, ClientDeployRetryRequest request, AppUser user, EffectiveAccessDto access,
        CancellationToken ct)
    {
        var (client, datacenter) = await RequireDeployerAsync(code, user, access, ct);
        if (!_Recovering.TryAdd(client.Code, true))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientRecovery_Error_Busy, client.Name));
        try
        {
            async Task<ApiException> RefuseAsync(ApiException refusal)
            {
                await audit.LogAsync(user, AuditActions.ClientDeployRetry, AuditEntityTypes.Client, client.Code, new AuditContext
                {
                    EntityName = client.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_DeployRetryRefused), client.Name, refusal.Message)
                });
                return refusal;
            }

            await RequireClientDatacenterAsync(user, client, null, ct);
            // Reserved for the time of the launch, like the operations of the page.
            using var reservation = sequences.TryReserve(client.Code) ?? throw await RefuseAsync(LaunchRefusal(client));
            var rows = await RunRowsAsync(client.Code, ct);
            var deploys = ClientDeployRecovery.Deploys(rows.Select(r => r.ToDto()));
            var state = ClientDeployRecovery.State(client, deploys);
            if (state != ClientDeployState.Failed)
                throw await RefuseAsync(ApiException.Conflict(ClientDeployRecovery.NotFailed(client, state)));

            var retry = await RetryReadinessAsync(client, datacenter, state, ct);
            if (retry.NotConfigured)
                throw await RefuseAsync(ApiException.ConnectorNotConfigured(retry.Blocker!));
            if (retry.Blocker is not null || retry.Operation is not { } operation || client.SemaphoreEnvironmentId is not { } environment)
                throw await RefuseAsync(ApiException.Conflict(retry.Blocker ?? Messages.ClientDeploy_Error_NoOperation));
            if (ClientOperationValidator.Values(operation.Parameters, request.Values) is { } invalid)
                throw ApiException.Validation(invalid);
            await EnsureConfirmedAsync(user, client, datacenter, operation, request.ConfirmCode, AuditActions.ClientDeployRetry);
            // Like every action on the client: nothing during an operation in progress (destruction, Proxmox task).
            await EnsureUnlockedAsync(user, client, datacenter, AuditActions.ClientDeployRetry, operation.Label, ct);
            try
            {
                await EnsureOwnNumbersAsync(client, datacenter, operation.ProjectId, environment, ct);
            }
            catch (ApiException refusal)
            {
                throw await RefuseAsync(refusal);
            }

            // Same variables as at the first launch: the client's environment (read again by Semaphore, never recomputed) and the parameters.
            var values = ClientOperationRules.Display(operation.Parameters, request.Values);
            var variables = ClientOperationRules.Variables(operation.Parameters, client.Code, client.Name, request.Values, request.ConfirmCode);
            var task = await StartAsync(user, client, datacenter, AuditActions.ClientDeployRetry, operation, environment, variables, values, null, CancellationToken.None);
            var run = await RecordRunAsync(client, datacenter, ClientRunKind.Deploy, operation, task, environment, user, values, null, CancellationToken.None);
            await TraceLaunchAsync(user, AuditActions.ClientDeployRetry, client, datacenter, operation.TemplateName, task, run,
                AuditDetail.Of(nameof(Messages.AuditText_Client_DeployRetry), deploys.Count + 1, deploys[0].TaskId, ConnectorText.TaskStatus(deploys[0].Status),
                    operation.Label, operation.TemplateName, client.SemaphoreEnvironmentName ?? client.Code, environment, task.Id)
                + (values.Count == 0 ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + ClientOperationRules.DisplayLine(values)));
            return new ClientDeployResultDto { Client = client with { DeployState = ClientDeployState.Running }, Run = run.ToDto(canStop: true) };
        }
        finally
        {
            _Recovering.TryRemove(client.Code, out _);
        }
    }

    public async Task<ClientDeployAbandonResultDto> AbandonDeployAsync(string code, ClientDeployAbandonRequest request, AppUser user, EffectiveAccessDto access,
        CancellationToken ct)
    {
        var (client, datacenter) = await RequireDeployerAsync(code, user, access, ct);
        if (!_Recovering.TryAdd(client.Code, true))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientRecovery_Error_Busy, client.Name));
        try
        {
            async Task<ApiException> RefuseAsync(ApiException refusal)
            {
                await audit.LogAsync(user, AuditActions.ClientDeployAbandon, AuditEntityTypes.Client, client.Code, new AuditContext
                {
                    EntityName = client.Name, Datacenter = datacenter, Success = false,
                    Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_DeployAbandonRefused), client.Name, refusal.Message)
                });
                return refusal;
            }

            // Nothing removed while a task of the client is being launched.
            using var reservation = sequences.TryReserve(client.Code) ?? throw await RefuseAsync(LaunchRefusal(client));
            var rows = await RunRowsAsync(client.Code, ct);
            var deploys = ClientDeployRecovery.Deploys(rows.Select(r => r.ToDto()));
            var state = ClientDeployRecovery.State(client, deploys);
            if (state != ClientDeployState.Failed)
                throw await RefuseAsync(ApiException.Conflict(ClientDeployRecovery.NotFailed(client, state)));
            // Another task of the client is still running (operation launched on the inactive record): its end must be able to be recorded.
            if (rows.FirstOrDefault(r => r.EndedAt is null) is { } running)
                throw await RefuseAsync(ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientRecovery_Error_RunInProgress, running.Label)));
            if (!ConfirmNameRules.Matches(request.ConfirmCode, client.Code))
                throw await RefuseAsync(ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Retype, client.Code)));

            // The pool exists (the deployment started creating the environment): no abandonment, "Destroy a client".
            int poolVms;
            try
            {
                (var exists, poolVms) = await PoolStateAsync(client, datacenter, ct);
                if (ClientDeployRecovery.AbandonBlocker(client, state, exists, poolVms, datacenter.Name) is { } blocker)
                    throw ApiException.Conflict(blocker);
            }
            catch (ApiException ex)
            {
                throw await RefuseAsync(ex.StatusCode == StatusCodes.Status409Conflict
                    ? ex
                    : new ApiException(ex.Code, string.Format(CultureInfo.CurrentCulture, Messages.ClientRecovery_Error_PoolUnreadable, client.Pool, datacenter.Name,
                        ex.Message), ex.StatusCode, ex.TechnicalDetails));
            }

            // Portal account that can sign in: it would open a record recreated under this code; refused before any deletion.
            await using (var db = await contexts.CreateDbContextAsync(ct))
            {
                if (await db.ClientDirectoryAccounts.AnyAsync(r => r.ClientCode == client.Code && r.AccountId != null, ct))
                    throw await RefuseAsync(ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientRecovery_Error_PortalAccount, client.Code)));
            }

            // Semaphore environment created by the wizard (that of the deployment tasks, named like the code): deleted before the record.
            string? deleted = null;
            var environments = rows.Where(r => r.Kind == ClientRunKind.Deploy).Select(r => r.EnvironmentId).ToList();
            if (environments.Any(e => e is not null))
            {
                try
                {
                    if (!await semaphore.IsConfiguredAsync(ct))
                        throw ApiException.ConnectorNotConfigured(Messages.ClientOps_Error_SemaphoreNotConfigured);
                    var project = client.SemaphoreProjectId ?? deploys[0].ProjectId;
                    if (ClientDeployRecovery.EnvironmentToDelete(client.Code, environments, await semaphore.GetEnvironmentsAsync(project, ct)) is { } environment)
                    {
                        await semaphore.DeleteEnvironmentAsync(project, environment.Id, ct);
                        deleted = string.Create(CultureInfo.InvariantCulture, $"« {environment.Name} » (n° {environment.Id}, projet {project})");
                    }
                }
                catch (ApiException ex)
                {
                    throw await RefuseAsync(ex);
                }
            }

            var removed = await registry.RemoveAbandonedAsync(client.Code, ct);
            if (removed is null)
                throw await RefuseAsync(ApiException.Conflict(ClientDeployRecovery.NotFailed(client, ClientDeployState.None)));
            await audit.LogAsync(user, AuditActions.ClientDeployAbandon, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_DeployAbandoned), deploys.Count, deploys[0].TaskId, ConnectorText.TaskStatus(deploys[0].Status),
                    deleted is null ? AuditDetail.Of(nameof(Messages.AuditText_Client_EnvNone)) : AuditDetail.Of(nameof(Messages.AuditText_Client_EnvDeleted), deleted),
                    client.Pool, datacenter.Name, removed, client.Code)
            });
            logger.LogInformation("Déploiement du client {Client} abandonné par {User}", client.Code, user.Email);
            return new ClientDeployAbandonResultDto { Code = client.Code, Name = client.Name, EnvironmentDeleted = deleted, RunsRemoved = removed.Value };
        }
        finally
        {
            _Recovering.TryRemove(client.Code, out _);
        }
    }

    /// <summary>
    ///     Registry client and its datacenter, with "Deploy a client" on this datacenter (or on everything): otherwise 403, recorded in the
    ///     client's name. An unknown code answers 404.
    /// </summary>
    private async Task<(ClientDto Client, DatacenterRecord Datacenter)> RequireDeployerAsync(string code, AppUser user, EffectiveAccessDto access,
        CancellationToken ct)
    {
        var client = await registry.FindAsync(code, ct) ?? throw NotFound(code);
        // The right before the datacenter: one removed since would otherwise answer differently for a real code than for a made-up one.
        if (AccessRules.Allows(access.Grants, Capabilities.ClientsDeploy, ScopeType.Datacenter, client.DatacenterId, client.DatacenterId))
            return (client, await RequireDatacenterAsync(client, ct));
        var name = (await datacenters.GetAsync(client.DatacenterId, ct))?.Name ?? client.DatacenterName ?? client.DatacenterId;
        var denied = await DeniedAsync(user, client, null, string.Format(CultureInfo.CurrentCulture, Messages.ClientDeploy_Error_Denied, name));
        // Refusal recorded; to whoever does not see the client, the same answer as a made-up code (neither its existence nor its datacenter).
        throw ClientRules.CoversClient(access.Grants, Capabilities.ClientsView, client) ? denied : NotFound(code);
    }

    /// <summary>Tasks launched for this code (all kinds), most recent first.</summary>
    private async Task<IReadOnlyList<ClientRunRow>> RunRowsAsync(string code, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ClientRuns.AsNoTracking().Where(r => r.ClientCode == code).OrderByDescending(r => r.Id).ToListAsync(ct);
    }

    /// <summary>Does the client's pool exist in its datacenter, and how many VMs (templates included) are filed in it? Proxmox unreadable: the
    /// error.</summary>
    private async Task<(bool Exists, int Vms)> PoolStateAsync(ClientDto client, DatacenterRecord datacenter, CancellationToken ct)
    {
        var pools = await proxmox.CreateReader(datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct);
        var guests = await inventory.GetGuestsAsync(datacenter, ct);
        return (pools.Any(p => string.Equals(p.PoolId, client.Pool, StringComparison.OrdinalIgnoreCase)),
            guests.Count(g => string.Equals(g.Pool, client.Pool, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    ///     What is needed to relaunch: Semaphore set up, "Deployment" operation in the catalogue in the client's project, client
    ///     datacenter, client's Semaphore environment still present; otherwise the reason.
    /// </summary>
    private async Task<RetryReadiness> RetryReadinessAsync(ClientDto client, DatacenterRecord datacenter, ClientDeployState state, CancellationToken ct)
    {
        if (!await semaphore.IsConfiguredAsync(ct))
            return new RetryReadiness(null, Messages.ClientOps_Error_SemaphoreNotConfigured, true);
        var operation = ClientOperationRules.First(await catalog.GetAllAsync(ct), ClientOperationCategory.Deploy);
        if (operation is null)
            return new RetryReadiness(null, Messages.ClientDeploy_Error_NoOperation, false);
        if (!IsClientDatacenter(datacenter))
            return new RetryReadiness(operation, string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotClientDatacenter, datacenter.Name), false);
        if ((client.SemaphoreProjectId ?? await semaphore.GetDefaultProjectIdAsync(ct)) is not { } project)
            return new RetryReadiness(operation, Messages.Clients_Semaphore_NoProject, false);
        if (operation.ProjectId != project)
            return new RetryReadiness(operation, string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_OtherProject, operation.ProjectId, project), false);

        bool exists;
        try
        {
            exists = client.SemaphoreEnvironmentId is { } environment && (await semaphore.GetEnvironmentsAsync(project, ct)).Any(e => e.Id == environment);
        }
        catch (ApiException ex)
        {
            return new RetryReadiness(operation, string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_SemaphoreUnreadable, ex.Message), false);
        }

        return new RetryReadiness(operation, ClientDeployRecovery.RetryBlocker(client, state, exists), false);
    }

    /// <summary>Failed deployments of the wizard's datacenter (to resume rather than start over).</summary>
    private async Task<IReadOnlyList<ClientDto>> FailedDeploysAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        [.. (await registry.GetAllAsync(ct)).Where(c => c.DatacenterId == datacenter.Id && c.DeployState == ClientDeployState.Failed)];

    /// <summary>Last deployment attempt of a client whose deployment is running or failed, otherwise null.</summary>
    private async Task<ClientRunDto?> LastDeployAsync(ClientDto client, CancellationToken ct)
    {
        if (client.DeployState == ClientDeployState.None)
            return null;
        await using var db = await contexts.CreateDbContextAsync(ct);
        return (await db.ClientRuns.AsNoTracking().Where(r => r.ClientCode == client.Code && r.Kind == ClientRunKind.Deploy).OrderByDescending(r => r.Id)
            .FirstOrDefaultAsync(ct))?.ToDto();
    }

    /// <summary>
    ///     Successful update: the target version ("Variable of the updates' target version" parameter) goes into the record and into
    ///     the client's Semaphore environment; what is said about it at the end of the task in the audit, or null if there is no version to take.
    /// </summary>
    private async Task<AuditDetail?> VersionAfterUpdateAsync(ClientRunRow row, AppUser launcher, CancellationToken ct)
    {
        try
        {
            var parameters = row.OperationId is { } id ? (await catalog.FindAsync(id, ct))?.Parameters : null;
            if (ClientEnvironmentSync.TargetVersion(row.Values, parameters, settings.GetText(ClientsSettings.UpdateVersionVariable)) is not { } version)
                return null;
            var client = await registry.SetVersionAfterUpdateAsync(row.ClientCode, version, launcher,
                string.Create(CultureInfo.InvariantCulture, $"« {row.Label} » (tâche Semaphore {row.TaskId})"), ct);
            return client is null ? null
                : client.SemaphoreSync is { Success: false } failed ? AuditDetail.Of(nameof(Messages.AuditText_Client_VersionKeptFailed), version, failed.Message)
                : AuditDetail.Of(client.SemaphoreSync is null ? nameof(Messages.AuditText_Client_VersionKept) : nameof(Messages.AuditText_Client_VersionKeptSync), version);
        }
        catch (Exception ex) when (ex is ApiException or DbUpdateException)
        {
            logger.LogWarning(ex, "Version de l'application du client {Client} non reprise après la tâche {Task}", row.ClientCode, row.TaskId);
            return AuditDetail.Of(nameof(Messages.AuditText_Client_VersionNotKept), ex.Message);
        }
    }

    private sealed record RetryReadiness(ClientOperationDto? Operation, string? Blocker, bool NotConfigured);
}
