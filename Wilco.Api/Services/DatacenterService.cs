using Wilco.Connecteur.Proxmox;
using System.Diagnostics;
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
using Wilco.Api.LinkedModules;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Administration of a type of access point (PVE datacenters, PBS servers): CRUD, test, arming.</summary>
public interface IEndpointService
{
    Task<IReadOnlyList<DatacenterDto>> GetAllAsync(AppUser user, CancellationToken ct);
    Task<DatacenterDto> GetAsync(string id, AppUser user, CancellationToken ct);
    Task<DatacenterRecord> GetRecordAsync(string id, CancellationToken ct);
    Task<DatacenterDto> CreateAsync(DatacenterUpsertRequest request, AppUser user, CancellationToken ct);
    Task<DatacenterDto> UpdateAsync(string id, DatacenterUpsertRequest request, AppUser user, CancellationToken ct);
    Task DeleteAsync(string id, AppUser user, CancellationToken ct);
    Task<ConnectionTestResult> TestConnectionAsync(ConnectionTestRequest request, AppUser user, CancellationToken ct);

    /// <summary>4-digit code to copy in order to arm this production access point (no code for a test access point).</summary>
    Task<ArmingChallengeDto> ArmingChallengeAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Arms this access point for the caller, with the copied code (production); a refusal is audited.</summary>
    Task<ArmingStatusDto> ArmAsync(string id, AppUser user, ArmRequest? request, CancellationToken ct);

    Task<ArmingStatusDto> DisarmAsync(string id, AppUser user, CancellationToken ct);

    /// <summary>Color chosen with one click on the indicator (one of the palette), audited like a modification.</summary>
    Task<DatacenterDto> SetColorAsync(string id, string color, AppUser user, CancellationToken ct);

    /// <summary>"Allow the automatic tasks", once for each access point: before it, wilco does nothing there by itself.</summary>
    Task<DatacenterDto> AllowAutomaticTasksAsync(string id, AppUser user, CancellationToken ct);
}

public interface IDatacenterService : IEndpointService
{
    /// <summary>
    ///     A single code to arm this datacenter and another in one action (Move: source and destination); the caller must be able to arm
    ///     both (Arming permission on each, one of their pools or one of their VMs).
    /// </summary>
    Task<ArmingChallengeDto> PairArmingChallengeAsync(string id, IReadOnlyList<string> otherIds, AppUser user, CancellationToken ct);
}

public interface IPbsServerService : IEndpointService;

/// <summary>Proxmox VE datacenters: probes /version then /cluster/status.</summary>
internal sealed class DatacenterService(
    IDatacenterRepository repository,
    IPbsServerRepository pbsServers,
    IProxmoxClientFactory clients,
    IArmingService arming,
    IAuditService audit,
    IHubNotifier notifier,
    IInventoryService inventory,
    IAccessContext access,
    IDbContextFactory<WilcoDbContext> contexts,
    IWebLinksStore links,
    ISettingsService settings,
    TimeProvider time,
    HealthAfterChange health,
    EndpointUrlRules urls,
    IClusterIdentityGuard clusters,
    ProductionPasskeyGuard? passkeyGuard = null,
    OtherWilco? otherWilco = null)
    : EndpointService(repository, clients, arming, audit, notifier, inventory, access, links, time, health, urls, passkeyGuard), IDatacenterService
{
    protected override bool PasskeyRequired(DatacenterRecord record) =>
        record.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    protected override EndpointKind Kind => EndpointKind.Pve;

    protected override Task<DatacenterRecord?> PbsPartnerAsync(string otherId, CancellationToken ct) => pbsServers.GetAsync(otherId, ct);

    /// <summary>RAM thresholds compared with those in use: a critical one below the Settings warning is refused, not raised silently.</summary>
    protected override string? ThresholdsError(HealthThresholdsDto? thresholds) =>
        RamThresholdRules.Validate(thresholds, (int)settings.GetInteger(HealthSettings.NodeRamPercent), (int)settings.GetInteger(HealthSettings.NodeRamCriticalPercent));
    protected override string EntityType => AuditEntityTypes.Datacenter;

    /// <summary>A Proxmox cluster already declared as a datacenter is not declared a second time: one node at a time, arming, maintenance.</summary>
    protected override async Task EnsureClusterNotDeclaredAsync(ProxmoxConnection connection, string? selfId, CancellationToken ct)
    {
        var check = await clusters.CheckAsync(connection, selfId, ct);
        if (check.DeclaredAs is { } declaredAs)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_ClusterTaken, declaredAs));
        if (check.OtherClusterUrl is { } other)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_FallbackOtherCluster, other));
    }

    protected override Task<IReadOnlyList<string>> WarningsOfNewAsync(ProxmoxConnection connection, CancellationToken ct) =>
        otherWilco?.WarningsAsync(connection, ct) ?? base.WarningsOfNewAsync(connection, ct);

    protected override Task EnsureNewConfirmedAsync(ProxmoxConnection connection, string? typed, AppUser user, CancellationToken ct) =>
        otherWilco?.EnsureConfirmedAsync(connection, typed, user, ct) ?? Task.CompletedTask;

    /// <summary>The datacenter stays the one it was: what wilco keeps by VM number (rights, groups, schedules) would otherwise apply to other VMs.</summary>
    protected override async Task EnsureSameClusterAsync(DatacenterRecord existing, ProxmoxConnection connection, CancellationToken ct)
    {
        var refusal = await clusters.CompareAsync(ProxmoxConnection.From(existing), connection, ct) switch
        {
            ClusterMove.OtherCluster => Messages.Error_Datacenter_OtherCluster,
            ClusterMove.SeesNothing => Messages.Error_Datacenter_SeesNothing,
            _ => null
        };
        if (refusal is not null)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, refusal, existing.Name));
    }

    /// <summary>
    ///     The Lab datacenter, or a datacenter that still holds Lab environments, cannot be deleted (409): the Lab would no longer
    ///     know where to create, nor where to shut down and delete their VMs (orphaned in Proxmox).
    /// </summary>
    protected override async Task<string?> DeletionRefusalAsync(DatacenterRecord existing, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await LaboRefusalAsync(db, existing.Id, existing.Name, ct);
    }

    /// <summary>Refusal to remove a datacenter, shared by "Delete" and the "Replace" import; null: it can go.</summary>
    internal static async Task<string?> LaboRefusalAsync(WilcoDbContext db, string id, string name, CancellationToken ct)
    {
        // Job running on it (maintenance, bulk migration…): its next steps would fail, node left in maintenance.
        var running = await db.Jobs.Where(j => j.DatacenterId == id && (j.State == JobState.Pending || j.State == JobState.Running))
            .OrderByDescending(j => j.StartedAt).Select(j => j.Title).FirstOrDefaultAsync(ct);
        if (running is not null)
            return string.Format(CultureInfo.CurrentCulture, Messages.Datacenter_Error_JobRunning, name, running);
        var environments = await db.LaboEnvironments.CountAsync(e => e.DatacenterId == id, ct);
        if (environments > 0)
            return string.Format(CultureInfo.CurrentCulture, Messages.Datacenter_Error_LaboEnvironments, name, environments);
        return await db.LaboSettings.AnyAsync(l => l.DatacenterId == id, ct)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Datacenter_Error_LaboDatacenter, name)
            : null;
    }

    protected override async Task<ConnectionTestResult> ProbeCoreAsync(ProxmoxClient client, CancellationToken ct)
    {
        var version = await client.GetAsync<PveVersion>("version", ct: ct);
        var status = await client.GetAsync<List<PveClusterStatusItem>>("cluster/status", ct: ct);
        var (clusterName, quorate) = InventoryMapper.Cluster(status);
        return new ConnectionTestResult
        {
            Success = true, Version = version.Version, ClusterName = clusterName, Quorate = quorate, NodeCount = status.Count(s => s.Type == "node")
        };
    }

    /// <summary>The default storage must exist in the datacenter configuration, accept backups and not be disabled.</summary>
    protected override async Task ValidateBackupDefaultsAsync(ProxmoxClient client, string datacenterName, BackupDefaultsDto defaults, CancellationToken ct)
    {
        if (defaults.Storage is not { } storage)
            return;

        List<PveStorageConfig> configs;
        try
        {
            configs = await client.GetAsync<List<PveStorageConfig>>("storage", ct: ct);
        }
        catch (ProxmoxApiException ex)
        {
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Pbs_BackupDefault_Unverifiable, storage, ex.Message));
        }

        var config = configs.FirstOrDefault(c => c.Storage == storage)
                     ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Pbs_BackupDefault_UnknownStorage, storage,
                         datacenterName));
        if (!config.Accepts("backup"))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Pbs_BackupDefault_NoBackupContent, storage));
        if (config.Disable == 1)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Pbs_BackupDefault_Disabled, storage));
    }
}

/// <summary>Proxmox Backup Server servers: probes /version then /status/datastore-usage.</summary>
internal sealed class PbsServerService(
    IPbsServerRepository repository,
    IProxmoxClientFactory clients,
    IArmingService arming,
    IAuditService audit,
    IHubNotifier notifier,
    IInventoryService inventory,
    ISettingsService settings,
    IAccessContext access,
    IWebLinksStore links,
    TimeProvider time,
    HealthAfterChange health,
    EndpointUrlRules urls,
    IPbsScope reach,
    ProductionPasskeyGuard? passkeyGuard = null,
    ModuleServers? modules = null)
    : EndpointService(repository, clients, arming, audit, notifier, inventory, access, links, time, health, urls, passkeyGuard, modules), IPbsServerService
{
    /// <summary>A PBS server where the caller reaches something: the server itself, a member datastore, or a datastore of their datacenters.</summary>
    protected override async Task<Func<string, bool>> VisibleAsync(CancellationToken ct)
    {
        var mine = await reach.ReachAsync(Capabilities.Pbs, ct);
        return mine.TouchesServer;
    }

    protected override bool PasskeyRequired(DatacenterRecord record) =>
        record.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    protected override EndpointKind Kind => EndpointKind.Pbs;
    protected override string EntityType => AuditEntityTypes.PbsServer;

    /// <summary>
    ///     Version, datastores visible to the token, then its effective rights: a connection that succeeds with a token without rights
    ///     (no visible datastore, state refused) is reported with the commands that fix it, for this token and its user.
    /// </summary>
    protected override async Task<ConnectionTestResult> ProbeCoreAsync(ProxmoxClient client, CancellationToken ct)
    {
        var version = await client.GetAsync<PveVersion>("version", ct: ct);
        var datastores = await client.GetAsync<List<PbsDatastoreUsage>>("status/datastore-usage", ct: ct);
        var tokenId = client.Connection.TokenId;
        var access = await PbsAccessReader.ReadAsync(client, tokenId, datastores.Select(d => d.Store), (int)settings.GetInteger(PbsSettings.AccessMaxStores),
            ct);

        var warnings = new List<string>();
        if (datastores.Count == 0)
            warnings.Add(string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Test_NoDatastore, tokenId));
        if (PbsPrivileges.Summary(tokenId, access.Checks) is { } summary)
            warnings.Add(summary);
        if (access.PermissionsError is { } error)
            warnings.Add(error);
        return new ConnectionTestResult
        {
            Success = true, Version = version.Version, DatastoreCount = datastores.Count, Warnings = warnings, PbsAccess = access
        };
    }

    protected override string SuccessSummary(ConnectionTestResult result) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Pbs_Test_Summary, result.Version, result.DatastoreCount ?? 0)
        + (result.Warnings.Count > 0 ? Words.Semicolon + string.Join(Words.Semicolon, result.Warnings) : "");
}

/// <summary>
///     Common base: CRUD with prior connection test, secret kept if empty, audited arming. <paramref name="modules" />: for the PBS only, which a module may
///     keep; it then tries the connection and has the secret, the record here has none.
/// </summary>
internal abstract class EndpointService(
    IEndpointRepository repository,
    IProxmoxClientFactory clients,
    IArmingService arming,
    IAuditService audit,
    IHubNotifier notifier,
    IInventoryService inventory,
    IAccessContext access,
    IWebLinksStore links,
    TimeProvider time,
    HealthAfterChange health,
    EndpointUrlRules urls,
    ProductionPasskeyGuard? passkeyGuard,
    ModuleServers? modules = null) : IEndpointService
{
    protected abstract EndpointKind Kind { get; }
    protected abstract string EntityType { get; }

    /// <summary>Error in the entered RAM thresholds (PVE datacenter), or null.</summary>
    protected virtual string? ThresholdsError(HealthThresholdsDto? thresholds) => RamThresholdRules.Validate(thresholds);
    protected abstract Task<ConnectionTestResult> ProbeCoreAsync(ProxmoxClient client, CancellationToken ct);

    /// <summary>Check of the default backup on the access point (PVE datacenter only).</summary>
    protected virtual Task ValidateBackupDefaultsAsync(ProxmoxClient client, string datacenterName, BackupDefaultsDto defaults, CancellationToken ct) =>
        Task.CompletedTask;

    /// <summary>What the person reads before adding what they have just tested (PVE datacenter only: another {app} there).</summary>
    protected virtual Task<IReadOnlyList<string>> WarningsOfNewAsync(ProxmoxConnection connection, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>What the person confirms to add this access point (PVE datacenter only: another {app} is active there), or a refusal.</summary>
    protected virtual Task EnsureNewConfirmedAsync(ProxmoxConnection connection, string? typed, AppUser user, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Reason to refuse the deletion of this access point (409, traced), or null if it can be deleted.</summary>
    protected virtual Task<string?> DeletionRefusalAsync(DatacenterRecord existing, CancellationToken ct) => Task.FromResult<string?>(null);

    /// <summary>Summary of a successful test, for the audit.</summary>
    protected virtual string SuccessSummary(ConnectionTestResult result) =>
        string.Format(CultureInfo.CurrentCulture, Messages.Datacenter_Test_Summary, result.Version, result.NodeCount);

    /// <summary>Access points the caller sees (datacenters in their scope; PBS servers with their read permission, on all).</summary>
    public async Task<IReadOnlyList<DatacenterDto>> GetAllAsync(AppUser user, CancellationToken ct)
    {
        var visible = await VisibleAsync(ct);
        var all = await repository.GetAllAsync(ct);
        var waits = await repository.GetAutomaticWaitsAsync(ct);
        return all.Where(dc => visible(dc.Id))
            .Select(dc => ForCaller(ToDto(dc, arming.Status(user.ArmingId, dc), clients.EntryPoints(dc)), access) with { AutomaticWaiting = waits.ContainsKey(dc.Id) })
            .ToList();
    }

    public async Task<DatacenterDto> GetAsync(string id, AppUser user, CancellationToken ct)
    {
        var record = (await VisibleAsync(ct))(id)
            ? await GetRecordAsync(id, ct)
            : throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, id));
        return ForCaller(ToDto(record, arming.Status(user.ArmingId, record), clients.EntryPoints(record)), access) with
        {
            AutomaticWaiting = (await repository.GetAutomaticWaitsAsync(ct)).ContainsKey(id)
        };
    }

    /// <summary>
    ///     A datacenter as soon as the caller sees something in it (the datacenter itself, a pool, a VM); a PBS server according to their PBS scope
    ///     (<see cref="PbsServerService" />).
    /// </summary>
    protected virtual Task<Func<string, bool>> VisibleAsync(CancellationToken ct)
    {
        var scope = access.Scope(Capabilities.Infrastructure);
        return Task.FromResult<Func<string, bool>>(scope.TouchesDatacenter);
    }

    public async Task<DatacenterRecord> GetRecordAsync(string id, CancellationToken ct) =>
        await repository.GetAsync(id, ct)
        ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, Shortened(id)));

    public async Task<DatacenterDto> CreateAsync(DatacenterUpsertRequest request, AppUser user, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        if ((ProxmoxValidator.Datacenter(request, isCreate: true, urls.AllowsPlainHttp) ?? PbsValidator.BackupDefaults(request.BackupDefaults)
             ?? ThresholdsError(request.HealthThresholds)) is { } error)
            throw ApiException.Validation(error);

        var name = request.Name.Trim();
        var connection = ProxmoxConnection.From(request, request.TokenSecret!.Trim(), null, Kind);
        var keeper = modules is null ? null : await modules.KeeperAsync(ModuleServers.Pbs, request.Module, ct);
        try
        {
            if (await repository.NameExistsAsync(name, null, ct))
                throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NameTaken, name));
            if (keeper is null)
            {
                await EnsureReachableAsync(connection, ct);
                await EnsureClusterNotDeclaredAsync(connection, null, ct);
            }
            else
                await urls.EnsureUrlsAllowedAsync([connection.ApiUrl], ct);
        }
        catch (ApiException ex)
        {
            // Refusal (name taken, connection impossible, cluster already declared) audited as a failure, like a deletion refusal.
            await LogRefusalAsync(user, AuditActions.Create, name, name, null, ex);
            throw;
        }

        var now = time.GetUtcNow();
        var record = Normalize(request, Guid.NewGuid().ToString("N"), request.TokenSecret!.Trim(), null, null) with
        {
            CreatedAt = now, UpdatedAt = now, CreatedBy = user.Email
        };
        if (record.BackupDefaults.Storage is not null)
            await ValidateBackupDefaultsAsync(clients.CreateForTest(connection, new CertificateCapture(), urls.ConnectGuard), record.Name, record.BackupDefaults, ct);
        // Last: a signature or a code serves once.
        await EnsureNewConfirmedAsync(connection, request.ConfirmName, user, ct);
        // Number given on add (never reused): it is part of the number of this operation and the following ones.
        record = keeper is null ? record with { Number = await repository.InsertAsync(record, ct) } : await AddByModuleAsync(keeper, record, user);

        await audit.LogAsync(user, AuditActions.Create, EntityType, record.Id,
            new AuditContext { EntityName = record.Name, Datacenter = record, Duration = stopwatch.Elapsed, Details = Describe(record) });
        // Web links (nodes and their IP, datastores): generated now, once and for all; if it no longer answers, the catch-up takes care of it.
        await links.TryGenerateAsync(record, ct);
        await notifier.DatacentersChangedAsync();
        // Health of this block alone, in the background: a first datacenter does not wait for the scheduled run showing "Not checked yet".
        health.AfterAdd(record.Id);
        return ToDto(record, arming.Status(user.ArmingId, record)) with { AutomaticWaiting = true };
    }

    public async Task<DatacenterDto> UpdateAsync(string id, DatacenterUpsertRequest request, AppUser user, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var existing = await GetRecordAsync(id, ct);
        if ((ProxmoxValidator.Datacenter(request, isCreate: false, urls.AllowsPlainHttp) ?? PbsValidator.BackupDefaults(request.BackupDefaults)
             ?? ThresholdsError(request.HealthThresholds) ?? ProxmoxValidator.StoredSecretDestination(ToDto(existing, new ArmingStatusDto()), request)) is { } error)
            throw ApiException.Validation(error);

        // Taking a prod out of production arms it automatically: only someone who has already armed it can do it (otherwise the veto is bypassed).
        if (existing.Protection == DatacenterProtection.Production && request.Protection != DatacenterProtection.Production
            && await LeaveProductionRefusalAsync(existing, request.Signature, user, ct) is { } locked)
        {
            await LogRefusalAsync(user, AuditActions.Update, id, existing.Name, existing, locked);
            throw locked;
        }

        var name = request.Name.Trim();
        if (await repository.NameExistsAsync(name, id, ct))
        {
            var taken = ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NameTaken, name));
            await LogRefusalAsync(user, AuditActions.Update, id, existing.Name, existing, taken);
            throw taken;
        }

        // Empty secret = keep the saved one (it is never returned to the front end), to the same destination only (checked above).
        var secret = string.IsNullOrWhiteSpace(request.TokenSecret) ? existing.TokenSecret : request.TokenSecret.Trim();
        var updated = Normalize(request, id, secret, existing.BackupDefaults, existing.HealthThresholds) with
        {
            CreatedAt = existing.CreatedAt, CreatedBy = existing.CreatedBy, UpdatedAt = time.GetUtcNow(), Number = existing.Number, Color = existing.Color
        };

        var byModule = false;
        var connectionChanged = updated.ApiUrl != existing.ApiUrl || updated.TokenId != existing.TokenId || secret != existing.TokenSecret
                                || updated.VerifyTls != existing.VerifyTls || updated.TlsFingerprint != existing.TlsFingerprint
                                || !updated.FallbackUrls.SequenceEqual(existing.FallbackUrls, StringComparer.Ordinal)
                                || updated.TlsCaCertificate != existing.TlsCaCertificate;
        if (connectionChanged)
        {
            try
            {
                arming.RequireForKey(user, existing);
                byModule = await ChangeByModuleAsync(updated, request.TokenSecret, user, ct);
                if (!byModule)
                    await EnsureReachableAsync(ProxmoxConnection.From(request, secret, id, Kind), ct);
                if (updated.ApiUrl != existing.ApiUrl || !updated.FallbackUrls.SequenceEqual(existing.FallbackUrls, StringComparer.Ordinal))
                    await EnsureClusterNotDeclaredAsync(ProxmoxConnection.From(request, secret, id, Kind), id, ct);
                if (updated.ApiUrl != existing.ApiUrl || updated.TokenId != existing.TokenId || secret != existing.TokenSecret)
                    await EnsureSameClusterAsync(existing, ProxmoxConnection.From(request, secret, id, Kind), ct);
            }
            catch (ApiException ex) when (!ModuleOrders.IsToSign(ex))
            {
                await LogRefusalAsync(user, AuditActions.Update, id, existing.Name, existing, ex);
                throw;
            }
        }

        // Its module has just taken what was typed: the record follows, whoever left. The secret that wilco had stays as it was, for the same destination only.
        if (byModule)
        {
            var isKept = ProxmoxValidator.KeepsDestination(ToDto(existing, new ArmingStatusDto()), request);
            (updated, ct) = (updated with { TokenSecret = isKept ? existing.TokenSecret : "" }, CancellationToken.None);
            // Before the new address can be read.
            if (!isKept)
                await repository.ForgetSecretAsync(id, ct);
        }

        // Default storage changed: checked on the datacenter (existing, active, "backup" content), through the saved connection (fallback
        // URLs included) if it does not change.
        if (updated.BackupDefaults.Storage is not null && updated.BackupDefaults.Storage != existing.BackupDefaults.Storage)
        {
            var client = connectionChanged
                ? clients.CreateForTest(ProxmoxConnection.From(request, secret, id, Kind), new CertificateCapture(), urls.ConnectGuard)
                : clients.CreateReader(existing);
            await ValidateBackupDefaultsAsync(client, updated.Name, updated.BackupDefaults, ct);
        }

        await repository.UpdateAsync(updated, ct);
        clients.Evict(id);
        inventory.Invalidate(id);
        if (updated.Protection == DatacenterProtection.Production && existing.Protection != DatacenterProtection.Production)
            arming.Forget(id);

        await audit.LogAsync(user, AuditActions.Update, EntityType, id,
            new AuditContext
            {
                EntityName = updated.Name, Datacenter = updated, Duration = stopwatch.Elapsed, Details = Changes(existing, updated),
                Detail = ProtectionChange(existing, updated)
            });
        await notifier.DatacentersChangedAsync();
        return ToDto(updated, arming.Status(user.ArmingId, updated));
    }

    /// <summary>Armed by passkey: this change has its own signature, the arming left by another signed gesture is not enough; otherwise, armed.</summary>
    private async Task<ApiException?> LeaveProductionRefusalAsync(DatacenterRecord existing, PasskeyResponseRequest? signature, AppUser user, CancellationToken ct)
    {
        if (!PasskeyRequired(existing))
            return arming.IsArmed(user.ArmingId, existing)
                ? null
                : ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_LeaveProductionUnarmed, existing.Name), existing.Name);
        var refusal = passkeyGuard is null
            ? string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_LeaveProductionUnsigned, existing.Name)
            : await passkeyGuard.LeaveProductionRefusalAsync(existing, signature, user, ct);
        return refusal is null ? null : ApiException.Forbidden(refusal);
    }

    public async Task DeleteAsync(string id, AppUser user, CancellationToken ct)
    {
        var existing = await GetRecordAsync(id, ct);
        arming.RequireForKey(user, existing);
        if (await DeletionRefusalAsync(existing, ct) is { } refusal)
        {
            await audit.LogAsync(user, AuditActions.Delete, EntityType, id,
                new AuditContext { EntityName = existing.Name, Datacenter = existing, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Datacenter_DeleteRefused), refusal) });
            throw ApiException.Conflict(refusal);
        }

        // Refused by its module: nothing is deleted.
        var removal = modules is null ? null : await modules.RemoveAsync(user, ModuleServers.Pbs, id, ct);
        if (removal is { IsDone: true })
            ct = CancellationToken.None;
        await repository.DeleteAsync(id, ct);
        if (modules is not null)
            await modules.ForgetAsync(ModuleServers.Pbs, id);
        clients.Evict(id);
        inventory.Invalidate(id);
        arming.Forget(id);

        await audit.LogAsync(user, AuditActions.Delete, EntityType, id,
            new AuditContext { EntityName = existing.Name, Datacenter = existing, Details = Describe(existing), Detail = removal?.Told(Describe(existing)) });
        await notifier.DatacentersChangedAsync();
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(ConnectionTestRequest request, AppUser user, CancellationToken ct)
    {
        var settings = request.Settings;
        var error = ProxmoxValidator.ApiUrl(settings.ApiUrl, urls.AllowsPlainHttp)
                    ?? ProxmoxValidator.FallbackUrls(settings.ApiUrl, settings.FallbackUrls, urls.AllowsPlainHttp)
                    ?? ProxmoxValidator.TokenId(settings.TokenId)
                    ?? ProxmoxValidator.TlsFingerprint(settings.TlsFingerprint)
                    ?? ProxmoxValidator.TlsCaCertificate(settings.TlsCaCertificate);
        if (error is not null)
            throw ApiException.Validation(error);
        if (await TestByModuleAsync(request, user, ct) is { } shown)
            return shown;

        var secret = settings.TokenSecret?.Trim();
        DatacenterRecord? existing = null;
        if (string.IsNullOrEmpty(secret) && !string.IsNullOrEmpty(request.DatacenterId))
        {
            existing = await GetRecordAsync(request.DatacenterId, ct);
            // The saved secret is not sent to a URL or a TLS policy the person has just entered.
            if (ProxmoxValidator.StoredSecretDestination(ToDto(existing, new ArmingStatusDto()), settings) is { } destination)
                throw ApiException.Validation(destination);
            secret = existing.TokenSecret;
        }

        if (string.IsNullOrEmpty(secret))
            throw ApiException.Validation(Messages.Validation_TokenSecretRequired);

        var result = await ProbeAsync(ProxmoxConnection.From(settings, secret, request.DatacenterId, Kind), ct);
        await LogTestAsync(request, existing, result, result.Success ? SuccessSummary(result) : result.ErrorMessage, user);
        return result.Success && string.IsNullOrEmpty(request.DatacenterId)
            ? result with { Warnings = [.. result.Warnings, .. await WarningsOfNewAsync(ProxmoxConnection.From(settings, secret, null, Kind), ct)] }
            : result;
    }

    private Task LogTestAsync(ConnectionTestRequest request, DatacenterRecord? existing, ConnectionTestResult result, string? summary, AppUser user) =>
        audit.LogAsync(user, AuditActions.TestConnection, EntityType, request.DatacenterId ?? request.Settings.ApiUrl,
            new AuditContext
            {
                EntityName = string.IsNullOrWhiteSpace(request.Settings.Name) ? request.Settings.ApiUrl : request.Settings.Name,
                Datacenter = existing,
                Success = result.Success,
                Details = summary + EntryPointsSummary(result)
            });

    // --- A PBS that a module keeps ---

    /// <summary>The module tries the connection and keeps the secret, which leaves the record.</summary>
    private async Task<DatacenterRecord> AddByModuleAsync(string keeper, DatacenterRecord record, AppUser user)
    {
        var bare = record with { TokenSecret = "" };
        try
        {
            return await modules!.AddAsync(user, ModuleServers.Pbs, keeper, PlaceSettings(record, record.TokenSecret),
                async () => (bare.Id, bare with { Number = await repository.InsertAsync(bare, CancellationToken.None) }),
                id => repository.DeleteAsync(id, CancellationToken.None));
        }
        catch (ApiException ex) when (!ModuleOrders.IsToSign(ex))
        {
            await LogRefusalAsync(user, AuditActions.Create, record.Name, record.Name, null, ex);
            throw;
        }
    }

    /// <summary>False: wilco reaches it itself.</summary>
    private async Task<bool> ChangeByModuleAsync(DatacenterRecord updated, string? typed, AppUser user, CancellationToken ct)
    {
        switch (modules is null ? null : await modules.ServedAsync(user, ModuleServers.Pbs, updated.Id, ct))
        {
            case Served.There there:
                throw there.Why;
            case Served.Added added:
                await urls.EnsureUrlsAllowedAsync([updated.ApiUrl], ct);
                await modules!.ChangeAsync(user, added, PlaceSettings(updated, typed));
                return true;
            default:
                return false;
        }
    }

    /// <summary>A PBS as its module takes it, which must recognise the certificate like that of any site when there is no fingerprint.</summary>
    /// <param name="record">The PBS.</param>
    /// <param name="secret">Of its token; empty: the module keeps the one that it has.</param>
    private static Dictionary<string, object?> PlaceSettings(DatacenterRecord record, string? secret) => new(StringComparer.Ordinal)
    {
        ["label"] = record.Name, ["address"] = record.ApiUrl, ["certificate"] = record.TlsFingerprint ?? "", ["token-id"] = record.TokenId,
        ["token"] = TextRules.NullIfBlank(secret)
    };

    /// <summary>
    ///     For a PBS that a module keeps, or would keep: it shows the certificate, and the token is tried at the save. For one that it does not change from here:
    ///     its own state, and nothing typed is tried. Null: wilco tests itself.
    /// </summary>
    private async Task<ConnectionTestResult?> TestByModuleAsync(ConnectionTestRequest request, AppUser user, CancellationToken ct)
    {
        if (modules is null)
            return null;
        var settings = request.Settings;
        var existing = string.IsNullOrEmpty(request.DatacenterId) ? null : await GetRecordAsync(request.DatacenterId, ct);
        var served = existing is null ? null : await modules.ServedAsync(user, ModuleServers.Pbs, existing.Id, ct);
        if (existing is null ? await modules.KeeperAsync(ModuleServers.Pbs, settings.Module, ct) is null : served is Served.Here)
            return null;

        ConnectionTestResult result;
        if (served is Served.There there)
        {
            if (!string.IsNullOrWhiteSpace(settings.TokenSecret) || ProxmoxValidator.StoredSecretDestination(ToDto(existing!, new ArmingStatusDto()), settings) is not null)
                throw there.Why;
            var trouble = await modules.TroubleAsync(there, ct);
            result = new ConnectionTestResult { Success = trouble is null, ErrorMessage = trouble };
        }
        else
        {
            var shown = await modules.ProbeAsync(user, ModuleServers.Pbs,
                new PlaceProbeRequest { Address = settings.ApiUrl, Record = existing?.Id, Module = settings.Module }, ct);
            var success = ProxmoxValidator.NormalizeFingerprint(settings.TlsFingerprint) is { } typed ? typed == shown.Certificate : shown.Trusted;
            result = new ConnectionTestResult
            {
                Success = success, ErrorMessage = success ? null : string.Format(CultureInfo.CurrentCulture, Messages.Error_Proxmox_Tls, settings.ApiUrl),
                Warnings = success ? [Messages.Module_Place_Tested] : [], ObservedFingerprint = shown.Certificate, PubliclyTrusted = shown.Trusted
            };
        }

        await LogTestAsync(request, existing, result, result.ErrorMessage ?? string.Join(Words.Semicolon, result.Warnings), user);
        return result;
    }

    public async Task<ArmingChallengeDto> ArmingChallengeAsync(string id, AppUser user, CancellationToken ct)
    {
        var record = await GetRecordAsync(id, ct);
        return PasskeyRequired(record) ? new ArmingChallengeDto { Passkey = true } : arming.Challenge(user.Id, record);
    }

    /// <summary>True if this datacenter is armed by passkey (production, "Production arming by passkey"): the code no longer arms there.</summary>
    protected virtual bool PasskeyRequired(DatacenterRecord record) => false;

    /// <summary>Identifier coming from a request, bounded before being repeated in an error message (never returned in full).</summary>
    internal static string Shortened(string value) => value.Length <= 40 ? value : value[..40];

    /// <summary>
    ///     A single code for this datacenter and others (Move: source and destination; Logs: the read-only datacenters) or a
    ///     PBS server (scheduler); the caller must be able to arm each one, otherwise refusal. The code is kept for each one and is used up
    ///     for each at its arming (checked and audited one by one).
    /// </summary>
    public async Task<ArmingChallengeDto> PairArmingChallengeAsync(string id, IReadOnlyList<string> otherIds, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(otherIds);
        var records = new List<DatacenterRecord> { await GetRecordAsync(id, ct) };
        foreach (var otherId in otherIds.Distinct(StringComparer.Ordinal).Where(o => !string.Equals(o, id, StringComparison.Ordinal)))
        {
            // Scheduler (PO): the other one can be a PBS server, armed with the datacenter by a single code (PBS permission on all).
            if (await PbsPartnerAsync(otherId, ct) is { } server)
            {
                // Without the PBS view on all: not found like an unknown identifier (neither name nor existence); seen without the right: refused, named.
                if (!access.Scope(Capabilities.PbsOperate).IsEverything && !access.Scope(Capabilities.Pbs).IsEverything)
                    throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, Shortened(otherId)));
                if (!access.Scope(Capabilities.PbsOperate).IsEverything)
                    throw ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.Error_Arming_PairForbidden, server.Name));
                records.Add(server);
                continue;
            }

            // Out of their view: not found, like an unknown identifier (neither its name nor its existence leak); seen without the right: refused, named.
            if (!access.Scope(Capabilities.Arming).TouchesDatacenter(otherId) && !(await VisibleAsync(ct))(otherId))
                throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, Shortened(otherId)));
            var other = await GetRecordAsync(otherId, ct);
            if (!access.Scope(Capabilities.Arming).TouchesDatacenter(other.Id))
                throw ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.Error_Arming_PairForbidden, other.Name));
            records.Add(other);
        }

        return arming.Challenge(user.Id, records);
    }

    /// <summary>PBS server armed with this datacenter by a single code (scheduler), otherwise null; only a Proxmox datacenter has one.</summary>
    protected virtual Task<DatacenterRecord?> PbsPartnerAsync(string otherId, CancellationToken ct) => Task.FromResult<DatacenterRecord?>(null);

    public async Task<ArmingStatusDto> ArmAsync(string id, AppUser user, ArmRequest? request, CancellationToken ct)
    {
        var record = await GetRecordAsync(id, ct);
        if (PasskeyRequired(record))
            throw ApiException.Forbidden(Messages.Error_Passkey_Required);
        await arming.VerifyCodeAuditedAsync(audit, user, record, request, AuditEntityTypes.Security);
        var status = arming.Arm(user.ArmingId, record);
        await audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, id,
            new AuditContext
            {
                EntityName = record.Name,
                Datacenter = record,
                Detail = status.ArmedUntil is { } until ? AuditDetail.Of(nameof(Messages.AuditText_Arm_Until), until.ToString("O", CultureInfo.InvariantCulture))
                    : AuditDetail.Of(nameof(Messages.AuditText_Arm_TestDatacenter))
            });
        await notifier.ArmingChangedAsync(user.Id, id);
        return status;
    }

    public async Task<DatacenterDto> SetColorAsync(string id, string color, AppUser user, CancellationToken ct)
    {
        var existing = await GetRecordAsync(id, ct);
        if (!DatacenterColors.IsValid(color))
            throw ApiException.Validation(Messages.Error_Datacenter_Color);
        var chosen = DatacenterColors.Normalize(color);
        await repository.SetColorAsync(id, chosen, ct);
        inventory.Invalidate(id);
        var updated = existing with { Color = chosen };
        await audit.LogAsync(user, AuditActions.Update, EntityType, id,
            new AuditContext { EntityName = existing.Name, Datacenter = updated, Detail = AuditDetail.Of(nameof(Messages.AuditText_Datacenter_Color), DatacenterColors.Of(existing.Number, existing.Color), chosen) });
        await notifier.DatacentersChangedAsync();
        return ToDto(updated, arming.Status(user.ArmingId, updated));
    }

    public async Task<DatacenterDto> AllowAutomaticTasksAsync(string id, AppUser user, CancellationToken ct)
    {
        var record = await GetRecordAsync(id, ct);
        if ((await repository.GetAutomaticWaitsAsync(ct)).ContainsKey(id))
        {
            await audit.LogAsync(user, AuditActions.Update, EntityType, id,
                new AuditContext { EntityName = record.Name, Datacenter = record, Detail = AuditDetail.Of(nameof(Messages.AuditText_Datacenter_AutomaticAllowed)) });
            await repository.AllowAutomaticTasksAsync(id, ct);
            await notifier.DatacentersChangedAsync();
            // Its warning in Health goes away.
            health.AfterAdd(id);
        }

        return ToDto(record, arming.Status(user.ArmingId, record));
    }

    public async Task<ArmingStatusDto> DisarmAsync(string id, AppUser user, CancellationToken ct)
    {
        var record = await GetRecordAsync(id, ct);
        var status = arming.Disarm(user.ArmingId, record);
        await audit.LogAsync(user, AuditActions.Disarm, AuditEntityTypes.Security, id, new AuditContext { EntityName = record.Name, Datacenter = record });
        await notifier.ArmingChangedAsync(user.Id, id);
        return status;
    }

    /// <summary>
    ///     What the caller sees of a datacenter (<see cref="ForReader" />): everything with the "Datacenters and PBS" permission; the URL and the
    ///     entry nodes if they read the whole datacenter. A PBS server stays whole: it is read with the PBS permission on all, and its
    ///     page shows the token to diagnose its rights.
    /// </summary>
    internal static DatacenterDto ForCaller(DatacenterDto dto, IAccessContext access) =>
        dto.Kind == EndpointKind.Pbs
            ? dto
            : ForReader(dto, access.Scope(Capabilities.Datacenters).IsEverything, access.Scope(Capabilities.Infrastructure).CoversDatacenter(dto.Id));

    /// <summary>
    ///     Configuration reserved to whoever administers the datacenters (<paramref name="manages" />): token identifier, pinned CA and
    ///     fingerprint, fallback URLs. The URL and the state of the entry nodes (active URL, links to the Proxmox interface) also go to whoever
    ///     reads the whole datacenter (<paramref name="readsWhole" />); a person who only sees a pool or VMs of it only receives the name, the
    ///     description, the protection and its arming (pure core).
    /// </summary>
    internal static DatacenterDto ForReader(DatacenterDto dto, bool manages, bool readsWhole) =>
        manages
            ? dto
            : dto with
            {
                TokenId = "",
                TlsFingerprint = null,
                TlsCaCertificate = null,
                FallbackUrls = [],
                ApiUrl = readsWhole ? dto.ApiUrl : "",
                EntryPoints = readsWhole ? dto.EntryPoints : []
            };

    /// <param name="record">Saved access point.</param>
    /// <param name="arming">Arming state for the caller.</param>
    /// <param name="entryPoints">State of the entry nodes (<see cref="IProxmoxClientFactory.EntryPoints" />), if known.</param>
    internal static DatacenterDto ToDto(DatacenterRecord record, ArmingStatusDto arming, IReadOnlyList<EntryPointStatusDto>? entryPoints = null) => new()
    {
        Id = record.Id,
        Name = record.Name,
        Description = record.Description,
        Kind = record.Kind,
        ApiUrl = record.ApiUrl,
        TokenId = record.TokenId,
        HasTokenSecret = !string.IsNullOrEmpty(record.TokenSecret),
        Number = record.Number,
        VerifyTls = record.VerifyTls,
        TlsFingerprint = record.TlsFingerprint,
        Protection = record.Protection,
        Color = DatacenterColors.Of(record.Number, record.Color),
        CreatedAt = record.CreatedAt,
        UpdatedAt = record.UpdatedAt,
        CreatedBy = record.CreatedBy,
        Arming = arming,
        FallbackUrls = record.FallbackUrls,
        TlsCaCertificate = record.TlsCaCertificate,
        EntryPoints = entryPoints ?? [],
        BackupDefaults = record.BackupDefaults,
        HealthThresholds = record.HealthThresholds
    };

    /// <summary>
    ///     Normalized record: URL without trailing "/", CA re-encoded; the pinned CA replaces the fingerprint. Default backup:
    ///     that of the request, otherwise <paramref name="currentBackupDefaults" /> (null in the request = unchanged); never for a PBS. RAM
    ///     thresholds: likewise with <paramref name="currentThresholds" />.
    /// </summary>
    private DatacenterRecord Normalize(DatacenterUpsertRequest request, string id, string secret, BackupDefaultsDto? currentBackupDefaults,
        HealthThresholdsDto? currentThresholds)
    {
        var ca = CaCertificatePem.Normalize(request.TlsCaCertificate);
        return new DatacenterRecord
        {
            Id = id,
            Kind = Kind,
            Name = request.Name.Trim(),
            Description = request.Description.Trim(),
            ApiUrl = ProxmoxValidator.NormalizeUrl(request.ApiUrl),
            FallbackUrls = ProxmoxValidator.NormalizeFallbackUrls(request.FallbackUrls),
            TokenId = request.TokenId.Trim(),
            TokenSecret = secret,
            VerifyTls = ca is not null || request.VerifyTls,
            TlsFingerprint = ca is null ? ProxmoxValidator.NormalizeFingerprint(request.TlsFingerprint) : null,
            TlsCaCertificate = ca,
            Protection = request.Protection,
            BackupDefaults = Kind == EndpointKind.Pbs
                ? new BackupDefaultsDto()
                : request.BackupDefaults is { } defaults
                    ? defaults with { Storage = TextRules.NullIfBlank(defaults.Storage) }
                    : currentBackupDefaults ?? new BackupDefaultsDto(),
            HealthThresholds = Kind == EndpointKind.Pbs ? new HealthThresholdsDto() : request.HealthThresholds ?? currentThresholds ?? new HealthThresholdsDto()
        };
    }

    /// <summary>Addition or modification refused (name taken, connection impossible): traced as a failure with its reason.</summary>
    private Task LogRefusalAsync(AppUser user, string action, string entityId, string entityName, DatacenterRecord? datacenter, ApiException refusal) =>
        audit.LogAsync(user, action, EntityType, entityId,
            new AuditContext { EntityName = entityName, Datacenter = datacenter, Success = false, Detail = AuditDetail.Verbatim(refusal.Message) });

    /// <summary>Refusal of an access point already declared under another name (409), on add or when its URL changes; none by default.</summary>
    protected virtual Task EnsureClusterNotDeclaredAsync(ProxmoxConnection connection, string? selfId, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Refusal of a new address or token that no longer reads the same cluster, or no longer sees any VM (409); none by default.</summary>
    protected virtual Task EnsureSameClusterAsync(DatacenterRecord existing, ProxmoxConnection connection, CancellationToken ct) => Task.CompletedTask;

    private async Task EnsureReachableAsync(ProxmoxConnection connection, CancellationToken ct)
    {
        var result = await ProbeAsync(connection, ct);
        if (!result.Success)
        {
            var details = result.ObservedFingerprint is { } fp
                ? $"{result.TechnicalDetails}\nEmpreinte du certificat présenté : {fp}"
                : result.TechnicalDetails;
            throw ApiException.BadRequest(
                string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_ConnectionFailed, result.ErrorMessage), details);
        }
    }

    /// <summary>
    ///     Connection test: each entry URL is probed on its own (in parallel), with the probe specific to the product and the reading of the
    ///     certificate presented. The result is that of the first URL that answers (the main one if it answers); the fingerprint
    ///     offered for pinning stays that of the main one; each URL gives its result.
    /// </summary>
    private async Task<ConnectionTestResult> ProbeAsync(ProxmoxConnection connection, CancellationToken ct)
    {
        var entries = connection.EntryUrls;
        // Entered addresses: never the loopback, a link-local address or metadata, before any connection (test, add, modify).
        await urls.EnsureUrlsAllowedAsync(entries, ct);
        var results = await Task.WhenAll(entries.Select(url => ProbeEntryAsync(connection with { ApiUrl = url, FallbackUrls = [] }, ct)));
        var best = results.FirstOrDefault(r => r.Success) ?? results[0];
        return best with
        {
            ObservedFingerprint = results[0].ObservedFingerprint,
            PubliclyTrusted = results[0].PubliclyTrusted,
            EntryPoints = results.Select((r, i) => new EntryPointTestDto
            {
                Url = entries[i], Success = r.Success, ErrorMessage = r.ErrorMessage, ObservedFingerprint = r.ObservedFingerprint,
                PubliclyTrusted = r.PubliclyTrusted
            }).ToList()
        };
    }

    /// <summary>Probe of a single URL, and the fingerprint of the certificate presented.</summary>
    private async Task<ConnectionTestResult> ProbeEntryAsync(ProxmoxConnection connection, CancellationToken ct)
    {
        var capture = new CertificateCapture();
        var client = clients.CreateForTest(connection, capture, urls.ConnectGuard);
        try
        {
            return await ProbeCoreAsync(client, ct) with { ObservedFingerprint = capture.Fingerprint, PubliclyTrusted = capture.PubliclyTrusted };
        }
        catch (ProxmoxApiException ex)
        {
            return new ConnectionTestResult
            {
                Success = false, ErrorMessage = ex.Message, TechnicalDetails = ex.TechnicalDetails, ObservedFingerprint = capture.Fingerprint,
                PubliclyTrusted = capture.PubliclyTrusted
            };
        }
    }

    /// <summary>"; nœuds d'entrée joignables : 2/3" when there are fallback URLs (audit of the test).</summary>
    private static string EntryPointsSummary(ConnectionTestResult result) =>
        result.EntryPoints.Count > 1 ? $" ; nœuds d'entrée joignables : {result.EntryPoints.Count(e => e.Success)}/{result.EntryPoints.Count}" : "";

    private static string Describe(DatacenterRecord record) =>
        $"URL={record.ApiUrl}; " + (record.FallbackUrls.Count > 0 ? $"Secours={string.Join(", ", record.FallbackUrls)}; " : "") +
        $"Jeton={record.TokenId}; TLS={TlsMode(record)}; Protection={record.Protection}";

    private static string TlsMode(DatacenterRecord record) =>
        record.TlsCaCertificate is not null ? "CA épinglée" : record.TlsFingerprint is not null ? "empreinte" : record.VerifyTls ? "vérifié" : "non vérifié";

    /// <summary>
    ///     Protection changed: the detail starts with "Protection abaissée" (leaving production) or "relevée" (entering), followed by the
    ///     changes; otherwise null (the text of <see cref="Changes" /> is enough).
    /// </summary>
    private static AuditDetail? ProtectionChange(DatacenterRecord before, DatacenterRecord after)
    {
        if (before.Protection == after.Protection)
            return null;
        var key = after.Protection == DatacenterProtection.Production
            ? nameof(Messages.AuditText_Datacenter_ProtectionRaised)
            : nameof(Messages.AuditText_Datacenter_ProtectionLowered);
        return AuditDetail.Of(key, before.Protection.ToString(), after.Protection.ToString())
               + AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Verbatim(Changes(before, after));
    }

    private static string Changes(DatacenterRecord before, DatacenterRecord after)
    {
        var changes = new List<string>();
        if (before.Name != after.Name) changes.Add($"Nom : {before.Name} → {after.Name}");
        if (before.ApiUrl != after.ApiUrl) changes.Add($"URL : {before.ApiUrl} → {after.ApiUrl}");
        if (!before.FallbackUrls.SequenceEqual(after.FallbackUrls, StringComparer.Ordinal))
            changes.Add($"URL de secours : {Urls(before.FallbackUrls)} → {Urls(after.FallbackUrls)}");
        if (before.TokenId != after.TokenId) changes.Add($"Jeton : {before.TokenId} → {after.TokenId}");
        if (before.TokenSecret != after.TokenSecret) changes.Add(after.TokenSecret.Length > 0 ? "Secret du jeton remplacé" : "Ancien secret du jeton effacé");
        if (before.VerifyTls != after.VerifyTls || before.TlsFingerprint != after.TlsFingerprint || before.TlsCaCertificate != after.TlsCaCertificate)
            changes.Add($"Politique TLS : {TlsMode(before)} → {TlsMode(after)}");
        if (before.Protection != after.Protection) changes.Add($"Protection : {before.Protection} → {after.Protection}");
        if (before.BackupDefaults != after.BackupDefaults)
            changes.Add($"Sauvegarde par défaut : {BackupDefaultsText(before.BackupDefaults)} → {BackupDefaultsText(after.BackupDefaults)}");
        if (before.HealthThresholds != after.HealthThresholds)
            changes.Add($"Seuils de RAM : {ThresholdsText(before.HealthThresholds)} → {ThresholdsText(after.HealthThresholds)}");
        if (before.Description != after.Description) changes.Add("Description modifiée");
        return changes.Count == 0 ? "Aucun changement" : string.Join("; ", changes);
    }

    private static string ThresholdsText(HealthThresholdsDto thresholds) =>
        thresholds.IsEmpty ? "ceux des Paramètres" : $"avertir {thresholds.RamWarningPercent?.ToString(CultureInfo.InvariantCulture) ?? "—"} %, critique {thresholds.RamCriticalPercent?.ToString(CultureInfo.InvariantCulture) ?? "—"} %";

    private static string Urls(IReadOnlyList<string> urls) => urls.Count == 0 ? "aucune" : string.Join(", ", urls);

    private static string BackupDefaultsText(BackupDefaultsDto defaults) =>
        defaults.IsEmpty
            ? "aucune"
            : $"{defaults.Storage ?? "stockage non imposé"}, mode {defaults.Mode?.ToString() ?? "—"}, compression {defaults.Compression?.ToString() ?? "—"}";
}
