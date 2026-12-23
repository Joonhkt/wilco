using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Client registry: one record per client (code = Proxmox pool = "A client" scope of the permissions), imported from the pools
///     of a client datacenter ("Client datacenters" parameter) and matched to the Semaphore environments, or imported from
///     the Semaphore environments themselves, then completed in the application. An infrastructure datacenter and the Lab pool never get in.
///     Each creation, import, change,
///     deactivation is recorded in the audit (Clients module). No write to Proxmox; in Semaphore, only the client's
///     environment, kept up to date by the application (company name and application version, environment created from the registry), always
///     recorded.
/// </summary>
public interface IClientRegistry
{
    /// <summary>All records (active first, then by company name), with the name of their datacenter.</summary>
    Task<IReadOnlyList<ClientDto>> GetAllAsync(CancellationToken ct);

    /// <summary>A record, or null.</summary>
    Task<ClientDto?> FindAsync(string code, CancellationToken ct);

    /// <summary>Clients offered for an "A client" scope (Permissions page): code, company name, datacenter.</summary>
    Task<IReadOnlyList<ClientChoiceDto>> GetChoicesAsync(CancellationToken ct);

    /// <summary>Client datacenters offered for the import and the records (identity and protection, without "See the infrastructure").</summary>
    Task<IReadOnlyList<DatacenterRef>> GetDatacentersAsync(CancellationToken ct);

    /// <summary>Semaphore environments offered in a record (default project of the Integrations), or the state of the connector.</summary>
    Task<ClientSemaphoreChoicesDto> GetSemaphoreChoicesAsync(CancellationToken ct);

    /// <summary>Preview of the import of a datacenter's pools: new, already known, empty (ignored), Lab (excluded), invalid names.</summary>
    Task<ClientImportPreviewDto> PreviewImportAsync(string datacenterId, CancellationToken ct);

    /// <summary>Creates the clients of the pools chosen among the new ones of the preview (all if the list is empty).</summary>
    Task<ClientImportResultDto> ImportAsync(ClientImportRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Preview of the import from Semaphore: one line per environment of the default project (code, company name, pool, datacenter and
    ///     version read from its variables), with its fate stated plainly (<see cref="ClientImportRules.SemaphorePreview" />).
    /// </summary>
    Task<ClientImportPreviewDto> PreviewSemaphoreImportAsync(CancellationToken ct);

    /// <summary>
    ///     Creates a record, attached to its environment, for each environment chosen among the importable lines of the preview (all if
    ///     the list is empty); a pool absent from the datacenter does not prevent the record (to be completed). Nothing is written to Semaphore or
    ///     Proxmox.
    /// </summary>
    Task<ClientImportResultDto> ImportSemaphoreAsync(ClientSemaphoreImportRequest request, AppUser user, CancellationToken ct);

    Task<ClientDto> CreateAsync(ClientUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Edits a record (the code never changes). If the request carries the version read, a record changed in the meantime is refused (409)
    ///     instead of being overwritten.
    /// </summary>
    Task<ClientDto> UpdateAsync(string code, ClientUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>Disables or re-enables a client, without touching the rest of its record. A destroyed client is not re-enabled (409).</summary>
    Task<ClientDto> SetActiveAsync(string code, bool active, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Record of a client being deployed (wizard): inactive until the deployment succeeds, without checking the pool on Proxmox
    ///     (the deployment creates it). Otherwise same checks as creation (free code, client datacenter, not the Lab pool). The caller
    ///     records the deployment.
    /// </summary>
    Task<ClientDto> CreateDeployingAsync(ClientUpsertRequest request, AppUser user, CancellationToken ct);

    /// <summary>Successful deployment: the record becomes active (null if it no longer exists).</summary>
    Task<ClientDto?> ActivateDeployedAsync(string code, string by, CancellationToken ct);

    /// <summary>Successful destruction: the record is marked destroyed and disabled (kept for history; null if it no longer exists).</summary>
    Task<ClientDto?> MarkDestroyedAsync(string code, string by, CancellationToken ct);

    /// <summary>
    ///     Abandoned deployment: the record (still inactive, never destroyed) and the tasks launched for this code are removed together, the
    ///     code becomes free again for the wizard; the audit log keeps the trace. Null if the record changed in the meantime (activated,
    ///     destroyed) or no longer exists; otherwise the number of tasks removed.
    /// </summary>
    Task<int?> RemoveAbandonedAsync(string code, CancellationToken ct);

    /// <summary>
    ///     Deletes the record of a never deployed client: refused (409) with a reason if the client is destroyed, has a machine in its pool,
    ///     a deployment, a running task or probes; name typed again (400) and datacenter armed (423) otherwise. Recorded, refusal included.
    /// </summary>
    Task DeleteSheetAsync(string code, string? confirmName, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Successful application update: the record takes the installed version (recorded in the name of the person who launched it) and its
    ///     Semaphore environment the <c>app_version</c> variable. Null if the record no longer exists.
    /// </summary>
    Task<ClientDto?> SetVersionAfterUpdateAsync(string code, string version, AppUser user, string reason, CancellationToken ct);

    /// <summary>
    ///     Semaphore environment of a record that has none (import not matched): attaches the one already named after its code or pool,
    ///     otherwise creates it (code, company name, pool, version, VMs of the pool, VLAN read on their first card). Recorded, success and failure.
    /// </summary>
    Task<ClientDto> CreateSemaphoreEnvironmentAsync(string code, AppUser user, CancellationToken ct);
}

internal sealed class ClientRegistryService(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory proxmox,
    ISemaphoreClient semaphore,
    IAuditService audit,
    IArmingService arming,
    ISettingsService settings,
    TimeProvider time,
    ClientChecksStore checksStore,
    IAccessResolver access,
    ILogger<ClientRegistryService> logger) : IClientRegistry
{
    public async Task<IReadOnlyList<ClientDto>> GetAllAsync(CancellationToken ct)
    {
        var names = await DatacenterNamesAsync(ct);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Clients.AsNoTracking().ToListAsync(ct);
        var clients = await WithDeployStateAsync(db, [.. rows.Select(r => r.ToDto(names.GetValueOrDefault(r.DatacenterId)))], ct);
        return clients
            .OrderByDescending(c => c.Active)
            .ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<ClientDto?> FindAsync(string code, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.Code == code, ct);
        return row is null ? null : (await WithDeployStateAsync(db, [row.ToDto((await datacenters.GetAsync(row.DatacenterId, ct))?.Name)], ct))[0];
    }

    /// <summary>
    ///     Deployment state of the inactive and not destroyed records (the others have nothing to resume), from the deployment tasks
    ///     launched by the wizard: running, failed.
    /// </summary>
    private static async Task<IReadOnlyList<ClientDto>> WithDeployStateAsync(WilcoDbContext db, IReadOnlyList<ClientDto> clients, CancellationToken ct)
    {
        var pending = clients.Where(c => c is { Active: false, IsDestroyed: false }).Select(c => c.Code).ToList();
        if (pending.Count == 0)
            return clients;
        var runs = await db.ClientRuns.AsNoTracking().Where(r => r.Kind == ClientRunKind.Deploy && pending.Contains(r.ClientCode)).ToListAsync(ct);
        var byCode = runs.GroupBy(r => r.ClientCode, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(r => r.ToDto()).ToList(), StringComparer.Ordinal);
        return [.. clients.Select(c => byCode.TryGetValue(c.Code, out var list) ? c with { DeployState = ClientDeployRecovery.State(c, list) } : c)];
    }

    public async Task<IReadOnlyList<ClientChoiceDto>> GetChoicesAsync(CancellationToken ct) =>
        [.. (await GetAllAsync(ct)).Select(c => new ClientChoiceDto(c.Code, c.Name, c.DatacenterName, c.Active))];

    public async Task<IReadOnlyList<DatacenterRef>> GetDatacentersAsync(CancellationToken ct)
    {
        var setting = settings.GetText(ClientsSettings.Datacenters);
        return
        [
            .. (await datacenters.GetAllAsync(ct)).Where(d => ClientRules.IsClientDatacenter(setting, d.Name)).Select(d => d.ToRef())
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    public async Task<ClientSemaphoreChoicesDto> GetSemaphoreChoicesAsync(CancellationToken ct)
    {
        var read = await ReadEnvironmentsAsync(ct);
        return new ClientSemaphoreChoicesDto
        {
            Configured = read.Configured, ProjectId = read.Project, Error = read.Error,
            Environments = [.. read.Environments.Select(e => new ClientSemaphoreEnvironmentDto(e.Id, e.Name))]
        };
    }

    // =========================================================================================== Import

    public async Task<ClientImportPreviewDto> PreviewImportAsync(string datacenterId, CancellationToken ct) =>
        await PreviewPoolsAsync(await ClientDatacenterAsync(datacenterId, ct), ct);

    private async Task<ClientImportPreviewDto> PreviewPoolsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        // Proxmox unreadable: the error propagates as is (nothing to offer without the pools).
        var (pools, guests) = await PoolsAndGuestsAsync(datacenter, ct);
        var known = await GetAllAsync(ct);
        var (configured, project, environments, error) = await ReadEnvironmentsAsync(ct);
        var items = ClientRules.ImportPreview(datacenter.Id, pools.Select(p => (p.PoolId, p.Comment)), guests, known, environments,
            LaboPools(await LaboAsync(ct), datacenter.Id), settings.GetText(ClientChecksSettings.VersionVariable));
        return new ClientImportPreviewDto
        {
            Datacenter = datacenter.ToRef(), Items = items, Hint = ClientImportRules.PoolsHint(items),
            SemaphoreConfigured = configured, SemaphoreProjectId = project, SemaphoreError = error
        };
    }

    public async Task<ClientImportResultDto> ImportAsync(ClientImportRequest request, AppUser user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.DatacenterId))
            throw ApiException.Validation(Messages.Clients_Validation_Datacenter);
        var datacenter = await ClientDatacenterAsync(request.DatacenterId, ct);
        var preview = await PreviewPoolsAsync(datacenter, ct);
        var wanted = request.Pools.Count == 0
            ? preview.Items.Where(i => i.Importable).Select(i => i.Pool).ToHashSet(StringComparer.Ordinal)
            : request.Pools.ToHashSet(StringComparer.Ordinal);
        var chosen = preview.Items.Where(i => i.Importable && wanted.Contains(i.Pool)).ToList();
        var skipped = wanted.Where(p => chosen.All(i => i.Pool != p)).Order(StringComparer.Ordinal)
            .Select(p => new ClientImportSkippedDto(p, preview.Items.FirstOrDefault(i => i.Pool == p)?.Reason ?? Messages.ClientImport_Reason_Gone))
            .ToList();

        var now = time.GetUtcNow();
        var imported = chosen.Select(i => (Row: new ClientRow
        {
            Code = i.Code, Name = i.Name, DatacenterId = datacenter.Id, Pool = i.Pool,
            SemaphoreProjectId = i.SemaphoreEnvironmentId is null ? null : preview.SemaphoreProjectId,
            SemaphoreEnvironmentId = i.SemaphoreEnvironmentId, SemaphoreEnvironmentName = i.SemaphoreEnvironmentName, AppVersion = i.AppVersion,
            Active = true, CreatedAt = now, CreatedBy = user.Email
        }, Datacenter: datacenter, Details: string.Create(CultureInfo.InvariantCulture,
            $"Import du pool {i.Pool} ({i.VmCount} VM){(i.SemaphoreEnvironmentId is { } env ? $" ; environnement Semaphore {i.SemaphoreEnvironmentName} ({env})" : "")}{(i.AppVersion is { } v ? $" ; version {v}" : "")}"))).ToList();
        await SaveImportedAsync(imported, user, ct);
        return new ClientImportResultDto { Created = [.. imported.Select(i => i.Row.ToDto(datacenter.Name))], Skipped = skipped, SemaphoreError = preview.SemaphoreError };
    }

    public async Task<ClientImportPreviewDto> PreviewSemaphoreImportAsync(CancellationToken ct) => (await ReadSemaphoreImportAsync(ct)).Preview;

    public async Task<ClientImportResultDto> ImportSemaphoreAsync(ClientSemaphoreImportRequest request, AppUser user, CancellationToken ct)
    {
        var (preview, records) = await ReadSemaphoreImportAsync(ct);
        if (!preview.SemaphoreConfigured)
            throw ApiException.ConnectorNotConfigured(string.Format(CultureInfo.CurrentCulture, Messages.Error_Connector_NotConfigured, "Semaphore"));
        if (preview.SemaphoreError is { } error)
            throw ApiException.ConnectorUnavailable(error);
        var project = preview.SemaphoreProjectId!.Value;
        var wanted = request.EnvironmentIds.Count == 0
            ? preview.Items.Where(i => i.Importable).Select(i => i.SemaphoreEnvironmentId!.Value).ToHashSet()
            : request.EnvironmentIds.ToHashSet();
        var chosen = preview.Items.Where(i => i.Importable && wanted.Contains(i.SemaphoreEnvironmentId!.Value)).ToList();
        var skipped = wanted.Where(id => chosen.All(i => i.SemaphoreEnvironmentId != id)).Order()
            .Select(id => preview.Items.FirstOrDefault(i => i.SemaphoreEnvironmentId == id) is { } item
                ? new ClientImportSkippedDto(item.SemaphoreEnvironmentName ?? item.Code, item.Reason)
                : new ClientImportSkippedDto(id.ToString(CultureInfo.InvariantCulture), Messages.ClientImport_Reason_Gone))
            .ToList();

        var now = time.GetUtcNow();
        var byId = records.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var imported = chosen.Select(i =>
        {
            var row = new ClientRow
            {
                Code = i.Code, Name = i.Name, DatacenterId = i.DatacenterId, Pool = i.Pool, AppVersion = i.AppVersion, Active = true, CreatedAt = now,
                CreatedBy = user.Email
            };
            Attach(row, project, i.SemaphoreEnvironmentId!.Value, i.SemaphoreEnvironmentName!);
            var pool = i.Status == ClientImportStatus.PoolMissing ? $"pool {i.Pool} absent du datacenter (fiche à compléter)" : $"pool {i.Pool} ({i.VmCount} VM)";
            return (Row: row, Datacenter: byId[i.DatacenterId], Details: string.Create(CultureInfo.InvariantCulture,
                $"Import de l'environnement Semaphore {i.SemaphoreEnvironmentName} ({i.SemaphoreEnvironmentId}, projet {project}) ; {pool}{(i.AppVersion is { } v ? $" ; version {v}" : "")}"));
        }).ToList();
        await SaveImportedAsync(imported, user, ct);
        return new ClientImportResultDto { Created = [.. imported.Select(i => i.Row.ToDto(i.Datacenter.Name))], Skipped = skipped };
    }

    /// <summary>
    ///     Preview of the import from Semaphore, and the client datacenters (by name): environments of the default project, then pools and VMs
    ///     of each client datacenter (read only if there are environments to match).
    /// </summary>
    private async Task<(ClientImportPreviewDto Preview, IReadOnlyList<DatacenterRecord> Datacenters)> ReadSemaphoreImportAsync(CancellationToken ct)
    {
        var setting = settings.GetText(ClientsSettings.Datacenters);
        var records = (await datacenters.GetAllAsync(ct)).Where(d => ClientRules.IsClientDatacenter(setting, d.Name))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var (configured, project, environments, error) = await ReadEnvironmentsAsync(ct);
        var sites = new List<ClientImportDatacenter>();
        if (environments.Count > 0)
        {
            var labo = await LaboAsync(ct);
            foreach (var datacenter in records)
            {
                var (pools, guests) = await PoolsAndGuestsAsync(datacenter, ct);
                sites.Add(new ClientImportDatacenter(datacenter.ToRef(), ClientImportRules.PoolCounts(pools.Select(p => p.PoolId), guests),
                    LaboPools(labo, datacenter.Id)));
            }
        }

        var items = ClientImportRules.SemaphorePreview(environments, sites, await GetAllAsync(ct), settings.GetText(ClientChecksSettings.VersionVariable));
        return (new ClientImportPreviewDto
        {
            Items = items, Hint = ClientImportRules.SemaphoreHint(records.Count, configured && error is null, sites.Any(s => s.Pools.Count > 0), items),
            SemaphoreConfigured = configured, SemaphoreProjectId = project, SemaphoreError = error
        }, records);
    }

    /// <summary>Pools (Proxmox list) and VMs of a datacenter; Proxmox unreadable: the error propagates.</summary>
    private async Task<(List<PvePoolListItem> Pools, IReadOnlyList<GuestSummary> Guests)> PoolsAndGuestsAsync(DatacenterRecord datacenter, CancellationToken ct) =>
        (await proxmox.CreateReader(datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct), await inventory.GetGuestsAsync(datacenter, ct));

    /// <summary>
    ///     Saves the records of an import together (two simultaneous imports: the second creates nothing, 409, the preview read again will show
    ///     it), then
    ///     records each one (ClientImport).
    /// </summary>
    private async Task SaveImportedAsync(IReadOnlyList<(ClientRow Row, DatacenterRecord Datacenter, string Details)> imported, AppUser user, CancellationToken ct)
    {
        if (imported.Count == 0)
            return;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            db.Clients.AddRange(imported.Select(i => i.Row));
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex)
            {
                logger.LogInformation(ex, "Import de {Count} client(s) en conflit", imported.Count);
                throw ApiException.Conflict(Messages.Clients_Error_ImportConflict);
            }
        }

        foreach (var (row, datacenter, details) in imported)
        {
            await audit.LogAsync(user, AuditActions.ClientImport, AuditEntityTypes.Client, row.Code, new AuditContext
            {
                EntityName = row.Name, Datacenter = datacenter, Details = details
            });
        }
    }

    /// <summary>Lab settings (its datacenter and pool), or null.</summary>
    private async Task<LaboSettingsRow?> LaboAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.LaboSettings.AsNoTracking().FirstOrDefaultAsync(ct);
    }

    /// <summary>Pools excluded in addition to "labo": the configured Lab pool, if it is on this datacenter.</summary>
    private static IReadOnlyList<string> LaboPools(LaboSettingsRow? labo, string datacenterId) =>
        labo is { DatacenterId: { } dc } && dc == datacenterId ? [labo.Pool] : [];

    /// <summary>
    ///     Environments of the default Semaphore project, with their variables (read here to match the import, never sent back
    ///     to the browser); Semaphore not set up: nothing; unreadable: nothing, with the message. Environments starting with "." are discarded.
    /// </summary>
    private async Task<(bool Configured, int? Project, IReadOnlyList<SemaphoreEnvironmentDto> Environments, string? Error)> ReadEnvironmentsAsync(
        CancellationToken ct)
    {
        if (!await semaphore.IsConfiguredAsync(ct))
            return (false, null, [], null);
        var project = await semaphore.GetDefaultProjectIdAsync(ct);
        if (project is null)
            return (true, null, [], Messages.Clients_Semaphore_NoProject);
        try
        {
            var environments = await semaphore.GetEnvironmentsAsync(project.Value, ct);
            return (true, project, [.. environments.Where(e => !e.Name.StartsWith('.')).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)], null);
        }
        catch (ApiException ex)
        {
            return (true, project, [], ex.Message);
        }
    }

    // =========================================================================================== Fiches

    public async Task<ClientDto> CreateAsync(ClientUpsertRequest request, AppUser user, CancellationToken ct)
    {
        request = Normalize(request);
        if (ClientValidator.Upsert(request, isCreate: true) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await ClientDatacenterAsync(request.DatacenterId, ct);
        await EnsureNotLaboPoolAsync(datacenter, request.Pool, ct);
        await EnsurePoolExistsAsync(datacenter, request.Pool, ct);
        var environmentName = await EnvironmentNameAsync(request, null, ct);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await NewRowAsync(db, request, datacenter, user, ct);
        Apply(row, request, environmentName);
        db.Clients.Add(row);
        await SaveAsync(db, row, request, ct);
        await audit.LogAsync(user, AuditActions.ClientCreate, AuditEntityTypes.Client, row.Code, new AuditContext
        {
            EntityName = row.Name, Datacenter = datacenter, Detail = AuditDetail.Verbatim(string.Join("; ", Describe(row).Select(f => $"{f.Label} : {f.Value}")) + "; ")
                         + AuditDetail.Of(nameof(Messages.AuditText_Reg_Active), AuditDetail.Of(row.Active ? nameof(Messages.AuditText_Yes) : nameof(Messages.AuditText_No)))
        });
        return row.ToDto(datacenter.Name);
    }

    public async Task<ClientDto> UpdateAsync(string code, ClientUpsertRequest request, AppUser user, CancellationToken ct)
    {
        request = Normalize(request) with { Code = code };
        if (ClientValidator.Upsert(request, isCreate: false) is { } error)
            throw ApiException.Validation(error);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindRowAsync(db, code, ct);
        if (request.Version is { } version && version != row.Version)
            throw Modified(row);
        if (row.DestroyedAt is not null && request.Active)
            throw Destroyed(row);
        // Datacenter and pool checked only if they change: completing a record does not depend on the availability of the datacenter.
        // Re-pointing a record to a datacenter that carries no clients, or to the Lab pool, is refused as at creation.
        DatacenterRecord datacenter;
        if (row.DatacenterId != request.DatacenterId || row.Pool != request.Pool)
        {
            datacenter = await ClientDatacenterAsync(request.DatacenterId, ct);
            await EnsureNotLaboPoolAsync(datacenter, request.Pool, ct);
            await EnsurePoolExistsAsync(datacenter, request.Pool, ct);
            await EnsurePoolFreeAsync(db, datacenter, request.Pool, code, ct);
        }
        else
        {
            datacenter = await inventory.GetDatacenterAsync(request.DatacenterId, ct);
        }

        var environmentName = await EnvironmentNameAsync(request, row, ct);
        var before = Describe(row);
        var wasActive = row.Active;
        var (nameBefore, versionBefore) = (row.Name, row.AppVersion);
        var placeBefore = (row.DatacenterId, row.Pool, row.SemaphoreEnvironmentId);
        row.Name = request.Name;
        row.DatacenterId = datacenter.Id;
        row.Pool = request.Pool;
        Apply(row, request, environmentName);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await SaveAsync(db, row, request, ct);
        // Record re-pointed (datacenter, pool, environment): read again right away, without keeping disks, certificate and VPN of the old pool.
        if (placeBefore != (row.DatacenterId, row.Pool, row.SemaphoreEnvironmentId))
            checksStore.Request(code);

        var after = Describe(row);
        var changes = before.Zip(after).Where(p => p.First != p.Second).Select(p => $"{p.First.Label} : {p.First.Value} → {p.Second.Value}").ToList();
        // A save without changes is recorded too (a save was requested); a plain (de)activation has its own line.
        if (changes.Count > 0 || wasActive == row.Active)
        {
            await audit.LogAsync(user, AuditActions.ClientUpdate, AuditEntityTypes.Client, row.Code, new AuditContext
            {
                EntityName = row.Name, Datacenter = datacenter, Detail = changes.Count == 0 ? AuditDetail.Of(nameof(Messages.AuditText_Net_NoChange)) : string.Join("; ", changes)
            });
        }

        if (wasActive != row.Active)
            await LogActiveAsync(user, row, datacenter);

        // The client's Semaphore environment follows the company name and version (the record stays saved if Semaphore fails). Without
        // a change to either, it is only checked: a discrepancy left by a previous failure is caught up, without saying
        // anything if Semaphore does not answer (nothing was requested).
        var saved = row.ToDto(datacenter.Name);
        if (row.SemaphoreEnvironmentId is null)
            return saved;
        var requested = ClientEnvironmentSync.Concerns(nameBefore, versionBefore, row.Name, row.AppVersion);
        return saved with { SemaphoreSync = await SyncEnvironmentAsync(saved, datacenter, user, "modification de la fiche", requested, ct) };
    }

    public async Task<ClientDto> SetActiveAsync(string code, bool active, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindRowAsync(db, code, ct);
        var datacenter = await datacenters.GetAsync(row.DatacenterId, ct);
        if (row.Active == active)
            return row.ToDto(datacenter?.Name);
        if (row.DestroyedAt is not null && active)
            throw Destroyed(row);
        // Only "active" changes: a record completed in the meantime by someone else is not overwritten.
        row.Active = active;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw Modified(row);
        }

        await LogActiveAsync(user, row, datacenter);
        return row.ToDto(datacenter?.Name);
    }

    public async Task<ClientDto> CreateDeployingAsync(ClientUpsertRequest request, AppUser user, CancellationToken ct)
    {
        request = Normalize(request) with { Active = false };
        if (ClientValidator.Upsert(request, isCreate: true) is { } error)
            throw ApiException.Validation(error);
        var datacenter = await ClientDatacenterAsync(request.DatacenterId, ct);
        await EnsureNotLaboPoolAsync(datacenter, request.Pool, ct);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await NewRowAsync(db, request, datacenter, user, ct);
        // Semaphore environment created by the wizard just before: its name is the one given, without reading again.
        Apply(row, request, request.Code);
        db.Clients.Add(row);
        await SaveAsync(db, row, request, ct);
        return row.ToDto(datacenter.Name);
    }

    /// <summary>New record (manual creation or by the wizard): code still free (neither client nor partner) and pool not already that of another
    /// client, otherwise 409.</summary>
    private async Task<ClientRow> NewRowAsync(WilcoDbContext db, ClientUpsertRequest request, DatacenterRecord datacenter, AppUser user, CancellationToken ct)
    {
        if (await db.Clients.AnyAsync(c => c.Code == request.Code, ct))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_CodeExists, request.Code));
        if (await db.Partners.AnyAsync(p => p.Code == request.Code, ct))
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Partners_Error_Exists, request.Code));
        await EnsurePoolFreeAsync(db, datacenter, request.Pool, null, ct);
        return new ClientRow
        {
            Code = request.Code, Name = request.Name, DatacenterId = datacenter.Id, Pool = request.Pool, CreatedAt = time.GetUtcNow(), CreatedBy = user.Email
        };
    }

    public async Task<ClientDto?> ActivateDeployedAsync(string code, string by, CancellationToken ct) =>
        await ChangeAsync(code, row =>
        {
            row.Active = row.DestroyedAt is null;
            row.UpdatedAt = time.GetUtcNow();
            row.UpdatedBy = by;
        }, ct);

    public async Task<ClientDto?> MarkDestroyedAsync(string code, string by, CancellationToken ct) =>
        await ChangeAsync(code, row =>
        {
            row.Active = false;
            row.DestroyedAt = time.GetUtcNow();
            row.DestroyedBy = by;
            row.UpdatedAt = row.DestroyedAt;
            row.UpdatedBy = by;
        }, ct);

    public async Task DeleteSheetAsync(string code, string? confirmName, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindRowAsync(db, code, ct);
        var datacenter = await datacenters.GetAsync(row.DatacenterId, ct);

        async Task<ApiException> RefuseAsync(ApiException refusal)
        {
            await audit.LogAsync(user, AuditActions.ClientDelete, AuditEntityTypes.Client, row.Code, new AuditContext
            {
                EntityName = row.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_SheetDeleteRefused), row.Name, refusal.Message)
            });
            return refusal;
        }

        if (!ClientSheetDeleteRules.Confirmed(row.Name, confirmName))
            throw await RefuseAsync(ApiException.ConfirmationRequired(string.Format(CultureInfo.CurrentCulture, Messages.ClientDelete_Error_Retype, row.Name)));
        if (datacenter is not null && !arming.IsArmed(user.ArmingId, datacenter))
            throw await RefuseAsync(ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name));

        // Machines of the pool read from the inventory: unreadable = refusal (the exception propagates), never "empty" by default.
        var poolVms = datacenter is null
            ? 0
            : (await inventory.GetGuestsAsync(datacenter, ct)).Count(g => string.Equals(g.Pool, row.Pool, StringComparison.OrdinalIgnoreCase));
        var runs = await db.ClientRuns.AsNoTracking().Where(r => r.ClientCode == code).Select(r => new { r.Kind, r.EndedAt }).ToListAsync(ct);
        var hasProbes = await db.Probes.AnyAsync(p => p.ClientCode == code, ct);
        // Portal account that can sign in: it would open a record recreated under this code (removed first, its group follows to the directory).
        var hasPortalAccount = await db.ClientDirectoryAccounts.AnyAsync(r => r.ClientCode == code && r.AccountId != null, ct);
        if (ClientSheetDeleteRules.Blocker(row.Name, row.DestroyedAt is not null, poolVms, runs.Any(r => r.Kind == ClientRunKind.Deploy),
                runs.Any(r => r.EndedAt is null), hasProbes, hasPortalAccount) is { } blocker)
            throw await RefuseAsync(ApiException.Conflict(blocker));

        int rights;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.ClientRuns.Where(r => r.ClientCode == code).ExecuteDeleteAsync(ct);
            await db.ClientPartners.Where(l => l.ClientCode == code).ExecuteDeleteAsync(ct);
            await db.ClientServiceDays.Where(d => d.ClientCode == code).ExecuteDeleteAsync(ct);
            await db.ClientServiceMonths.Where(m => m.ClientCode == code).ExecuteDeleteAsync(ct);
            await db.ProbeClientAlerts.Where(a => a.ClientCode == code).ExecuteDeleteAsync(ct);
            rights = await RemoveRightsAsync(db, code, ct);
            if (await db.Clients.Where(c => c.Code == code).ExecuteDeleteAsync(ct) == 0)
                throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotFound, code));
            await transaction.CommitAsync(ct);
        }

        checksStore.Forget(code);
        if (rights > 0)
            access.Invalidate();

        await audit.LogAsync(user, AuditActions.ClientDelete, AuditEntityTypes.Client, row.Code, new AuditContext
        {
            EntityName = row.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_SheetDeleted), row.Pool, datacenter?.Name ?? row.DatacenterId)
        });
        logger.LogInformation("Fiche du client {Client} supprimée par {User}", row.Code, user.Email);
    }

    public async Task<int?> RemoveAbandonedAsync(string code, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Condition read again in the query: a record activated or destroyed in the meantime is not removed.
        var removed = await db.Clients.Where(c => c.Code == code && !c.Active && c.DestroyedAt == null).ExecuteDeleteAsync(ct);
        if (removed == 0)
            return null;
        var runs = await db.ClientRuns.Where(r => r.ClientCode == code).ExecuteDeleteAsync(ct);
        await db.ClientPartners.Where(l => l.ClientCode == code).ExecuteDeleteAsync(ct);
        await db.ClientServiceDays.Where(d => d.ClientCode == code).ExecuteDeleteAsync(ct);
        await db.ClientServiceMonths.Where(m => m.ClientCode == code).ExecuteDeleteAsync(ct);
        await db.ProbeClientAlerts.Where(a => a.ClientCode == code).ExecuteDeleteAsync(ct);
        var rights = await RemoveRightsAsync(db, code, ct);
        await transaction.CommitAsync(ct);
        checksStore.Forget(code);
        if (rights > 0)
            access.Invalidate();
        return runs;
    }

    /// <summary>
    ///     Permissions that target the client ("A client" assignment, member of an object group, group of the portal directory): removed with
    ///     the record, otherwise a record recreated under the same code would be seen at once by these people. Number of rows removed.
    /// </summary>
    private static async Task<int> RemoveRightsAsync(WilcoDbContext db, string code, CancellationToken ct) =>
        await db.RoleAssignments.Where(a => a.ScopeType == ScopeType.Client && a.ScopeId == code).ExecuteDeleteAsync(ct)
        + await db.ObjectGroupMembers.Where(m => m.Type == ObjectMemberType.Client && m.MemberId == code).ExecuteDeleteAsync(ct)
        + await db.ClientDirectoryGroups.Where(g => g.ScopeType == (int)PortalScopeType.Client && g.ScopeCode == code).ExecuteDeleteAsync(ct);

    public async Task<ClientDto?> SetVersionAfterUpdateAsync(string code, string version, AppUser user, string reason, CancellationToken ct)
    {
        string? before = null;
        var changed = false;
        var client = await ChangeAsync(code, row =>
        {
            before = row.AppVersion;
            changed = !string.Equals(before, version, StringComparison.Ordinal);
            if (!changed)
                return;
            row.AppVersion = version;
            row.UpdatedAt = time.GetUtcNow();
            row.UpdatedBy = user.Email;
        }, ct);
        if (client is null)
            return null;

        var datacenter = await datacenters.GetAsync(client.DatacenterId, ct);
        if (changed)
        {
            await audit.LogAsync(user, AuditActions.ClientUpdate, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Detail = before is null
                    ? AuditDetail.Of(nameof(Messages.AuditText_Reg_VersionFirst), version, reason)
                    : AuditDetail.Of(nameof(Messages.AuditText_Reg_Version), before, version, reason)
            });
        }

        // Record already at the right version: the environment is checked anyway (a merge without change writes nothing).
        return client.SemaphoreEnvironmentId is null ? client : client with { SemaphoreSync = await SyncEnvironmentAsync(client, datacenter, user, reason, true, ct) };
    }

    public async Task<ClientDto> CreateSemaphoreEnvironmentAsync(string code, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindRowAsync(db, code, ct);
        if (row.DestroyedAt is not null)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientSync_Destroyed, row.Name));
        if (row.SemaphoreEnvironmentId is not null)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientSync_AlreadyAttached, row.Name, row.SemaphoreEnvironmentName));
        if (!await semaphore.IsConfiguredAsync(ct))
            throw ApiException.ConnectorNotConfigured(string.Format(CultureInfo.CurrentCulture, Messages.Error_Connector_NotConfigured, "Semaphore"));
        var project = await semaphore.GetDefaultProjectIdAsync(ct) ?? throw ApiException.Validation(Messages.Clients_Semaphore_NoProject);
        var datacenter = await datacenters.GetAsync(row.DatacenterId, ct);

        async Task<ApiException> FailedAsync(ApiException error, string what)
        {
            await audit.LogAsync(user, AuditActions.ClientSemaphoreSync, AuditEntityTypes.Client, row.Code, new AuditContext
            {
                EntityName = row.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Colon), what, error.Message)
            });
            return error;
        }

        IReadOnlyList<SemaphoreEnvironmentDto> environments;
        try
        {
            environments = await semaphore.GetEnvironmentsAsync(project, ct);
        }
        catch (ApiException ex)
        {
            throw await FailedAsync(ex, $"Environnement Semaphore de la fiche non créé (projet {project})");
        }

        // An environment with the same name (or whose client_code carries the code) already exists, created by hand in Semaphore: attached, nothing is
        // written to it.
        string message, details;
        if ((ClientRules.MatchEnvironment(environments, row.Code) ?? ClientRules.MatchEnvironment(environments, row.Pool)) is { } existing)
        {
            Attach(row, project, existing.Id, existing.Name);
            row.AppVersion ??= ClientRules.VersionOf(existing.ExtraVarsJson, settings.GetText(ClientChecksSettings.VersionVariable));
            message = string.Format(CultureInfo.CurrentCulture, Messages.ClientSync_Matched, existing.Name, existing.Id, row.Name);
            details = string.Create(CultureInfo.InvariantCulture,
                $"Environnement Semaphore « {existing.Name} » (n° {existing.Id}, projet {project}) déjà présent : rattaché à la fiche, rien n'y est écrit");
        }
        else
        {
            var record = datacenter ?? await inventory.GetDatacenterAsync(row.DatacenterId, ct);
            var vms = await PoolVmsAsync(record, row.ToDto(record.Name), ct);
            var variables = ClientEnvironmentSync.NewEnvironmentVariables(row.ToDto(record.Name), vms, record.Name, settings.GetText(ClientChecksSettings.VersionVariable),
                settings.GetText(ClientsSettings.ApplicationTag));
            SemaphoreEnvironmentDto created;
            try
            {
                created = await semaphore.CreateEnvironmentAsync(project, row.Code, variables, ct);
            }
            catch (ApiException ex)
            {
                throw await FailedAsync(ex, $"Environnement Semaphore « {row.Code} » non créé (projet {project})");
            }

            Attach(row, project, created.Id, created.Name);
            message = string.Format(CultureInfo.CurrentCulture, Messages.ClientSync_Created, created.Name, created.Id, row.Name);
            var vlan = ClientEnvironmentSync.Vlan(vms.Select(v => v.Vlan));
            details = string.Create(CultureInfo.InvariantCulture,
                $"Environnement Semaphore « {created.Name} » (n° {created.Id}, projet {project}) créé : pool {row.Pool}, {vms.Count} VM ({string.Join(", ", vms.Select(v => $"{v.Name} ({v.VmId})"))}), VLAN {vlan?.ToString(CultureInfo.InvariantCulture) ?? "-"}, version {row.AppVersion ?? "-"}");
        }

        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        await SaveAsync(db, row, new ClientUpsertRequest { Code = row.Code }, ct);
        await audit.LogAsync(user, AuditActions.ClientSemaphoreSync, AuditEntityTypes.Client, row.Code, new AuditContext
        {
            EntityName = row.Name, Datacenter = datacenter, Details = details
        });
        return row.ToDto(datacenter?.Name) with { SemaphoreSync = new ClientSemaphoreSyncDto { Success = true, Message = message } };
    }

    private static void Attach(ClientRow row, int project, int environment, string name)
    {
        row.SemaphoreProjectId = project;
        row.SemaphoreEnvironmentId = environment;
        row.SemaphoreEnvironmentName = name.Length <= 100 ? name : name[..100];
    }

    /// <summary>VMs of the client's pool (templates excluded) and the VLAN of their first network card (read from their configuration; unreadable:
    /// unknown).</summary>
    private async Task<IReadOnlyList<ClientEnvironmentVm>> PoolVmsAsync(DatacenterRecord datacenter, ClientDto client, CancellationToken ct)
    {
        var reader = proxmox.CreateReader(datacenter);
        var pool = ClientRules.PoolGuests(await inventory.GetGuestsAsync(datacenter, ct), client);
        return await Task.WhenAll(pool.Select(async guest =>
        {
            int? vlan = null;
            try
            {
                var config = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{new GuestContext(datacenter, guest).Path}/config", ct: ct));
                vlan = GuestConfigParser.Parse(guest.Type, config).Networks.FirstOrDefault(n => n.Key == "net0")?.VlanTag;
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Configuration de la VM {VmId} illisible pour l'environnement Semaphore de {Client} : {Message}", guest.VmId, client.Code,
                    ex.Message);
            }

            return new ClientEnvironmentVm(guest.VmId, guest.Name, guest.Tags, vlan);
        }));
    }

    /// <summary>
    ///     Writes the company name and version of the record into the extra variables of the client's Semaphore environment (the other
    ///     variables, environment variables and secrets stay as they are). A failure does not propagate: it is returned and recorded.
    ///     <paramref name="requested" /> false (neither the company name nor the version changed): an environment already up to date or a Semaphore
    ///     that does not answer give nothing (null), only a discrepancy is caught up.
    /// </summary>
    private async Task<ClientSemaphoreSyncDto?> SyncEnvironmentAsync(ClientDto client, DatacenterRecord? datacenter, AppUser user, string reason,
        bool requested, CancellationToken ct)
    {
        var environmentId = client.SemaphoreEnvironmentId!.Value;
        var label = client.SemaphoreEnvironmentName ?? environmentId.ToString(CultureInfo.InvariantCulture);
        try
        {
            if (!await semaphore.IsConfiguredAsync(ct))
                throw ApiException.ConnectorNotConfigured(string.Format(CultureInfo.CurrentCulture, Messages.Error_Connector_NotConfigured, "Semaphore"));
            var project = client.SemaphoreProjectId ?? await semaphore.GetDefaultProjectIdAsync(ct)
                ?? throw ApiException.Validation(Messages.Clients_Semaphore_NoProject);
            var environment = (await semaphore.GetEnvironmentsAsync(project, ct)).FirstOrDefault(e => e.Id == environmentId)
                              ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_EnvironmentNotFound, environmentId,
                                  project));
            label = environment.Name;
            var merge = ClientEnvironmentSync.Merge(environment.ExtraVarsJson, client.Name, client.AppVersion, settings.GetText(ClientChecksSettings.VersionVariable));
            if (!merge.HasChanges)
                return requested ? new ClientSemaphoreSyncDto { Success = true, Message = string.Format(CultureInfo.CurrentCulture, Messages.ClientSync_UpToDate, label) } : null;
            await semaphore.UpdateEnvironmentAsync(project, environmentId, environment.Name, merge.Json, ct);
            var changes = string.Join(", ", merge.Changes);
            await audit.LogAsync(user, AuditActions.ClientSemaphoreSync, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Reg_SemaphoreUpdated), label, environmentId, reason, changes)
            });
            return new ClientSemaphoreSyncDto { Success = true, Message = string.Format(CultureInfo.CurrentCulture, Messages.ClientSync_Updated, label, changes) };
        }
        catch (Exception ex) when (ex is ApiException or JsonException or InvalidOperationException)
        {
            logger.LogWarning("Environnement Semaphore {Environment} du client {Client} non mis à jour : {Message}", environmentId, client.Code, ex.Message);
            if (!requested)
                return null;
            await audit.LogAsync(user, AuditActions.ClientSemaphoreSync, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Reg_SemaphoreFailed), label, environmentId, reason, ex.Message)
            });
            return new ClientSemaphoreSyncDto { Success = false, Message = string.Format(CultureInfo.CurrentCulture, Messages.ClientSync_Failed, label, ex.Message) };
        }
    }

    /// <summary>Changes a record read again just before (a change made in the meantime is read again and redone, never overwritten).</summary>
    private async Task<ClientDto?> ChangeAsync(string code, Action<ClientRow> change, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            if (await db.Clients.FirstOrDefaultAsync(c => c.Code == code, ct) is not { } row)
                return null;
            change(row);
            try
            {
                await db.SaveChangesAsync(ct);
                return row.ToDto((await datacenters.GetAsync(row.DatacenterId, ct))?.Name);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 3)
            {
                logger.LogDebug("Fiche {Code} modifiée pendant la fin d'une tâche : relue", code);
            }
        }
    }

    private static ApiException Destroyed(ClientRow row) =>
        ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Destroyed, row.Name));

    private async Task LogActiveAsync(AppUser user, ClientRow row, DatacenterRecord? datacenter) =>
        await audit.LogAsync(user, row.Active ? AuditActions.ClientActivate : AuditActions.ClientDeactivate, AuditEntityTypes.Client, row.Code,
            new AuditContext
            {
                EntityName = row.Name, Datacenter = datacenter,
                Detail = AuditDetail.Of(row.Active ? nameof(Messages.AuditText_Reg_Reactivated) : nameof(Messages.AuditText_Reg_Deactivated))
            });

    private static async Task<ClientRow> FindRowAsync(WilcoDbContext db, string code, CancellationToken ct) =>
        await db.Clients.FirstOrDefaultAsync(c => c.Code == code, ct)
        ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotFound, code));

    private static ApiException Modified(ClientRow row) =>
        ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_Modified, row.Name));

    private static ClientUpsertRequest Normalize(ClientUpsertRequest request) => request with
    {
        Code = request.Code.Trim(),
        Name = request.Name.Trim(),
        DatacenterId = request.DatacenterId.Trim(),
        Pool = request.Pool.Trim(),
        GuacamoleGroup = TextRules.NullIfBlank(request.GuacamoleGroup),
        UptimeFilter = TextRules.NullIfBlank(request.UptimeFilter),
        AppVersion = TextRules.NullIfBlank(request.AppVersion),
        Contact = TextRules.NullIfBlank(request.Contact),
        MaintenanceWindow = TextRules.NullIfBlank(request.MaintenanceWindow),
        Notes = TextRules.NullIfBlank(request.Notes)
    };

    private static void Apply(ClientRow row, ClientUpsertRequest request, string? environmentName)
    {
        row.SemaphoreProjectId = request.SemaphoreProjectId;
        row.SemaphoreEnvironmentId = request.SemaphoreEnvironmentId;
        row.SemaphoreEnvironmentName = request.SemaphoreEnvironmentId is null ? null : environmentName;
        row.GuacamoleGroup = request.GuacamoleGroup;
        row.UptimeFilter = request.UptimeFilter;
        row.AppVersion = request.AppVersion;
        row.Contact = request.Contact;
        row.MaintenanceWindow = request.MaintenanceWindow;
        row.Notes = request.Notes;
        row.Active = request.Active;
    }

    /// <summary>Record fields, for the audit ("Label: value", in a fixed order: a change reads before → after).</summary>
    private static List<(string Label, string Value)> Describe(ClientRow row) =>
    [
        ("Raison sociale", row.Name), ("Datacenter", row.DatacenterId), ("Pool", row.Pool),
        ("Semaphore", row.SemaphoreEnvironmentId is { } env ? $"{row.SemaphoreEnvironmentName ?? "?"} ({row.SemaphoreProjectId}/{env})" : "vide"),
        ("Guacamole", row.GuacamoleGroup ?? "vide"), ("Uptime Kuma", row.UptimeFilter ?? "vide"), ("Version", row.AppVersion ?? "vide"),
        ("Contact", row.Contact is null ? "vide" : "renseigné"), ("Maintenance", row.MaintenanceWindow ?? "vide"),
        ("Notes", row.Notes is null ? "vide" : $"{row.Notes.Length} caractères")
    ];

    /// <summary>
    ///     Name of the chosen Semaphore environment, checked in Semaphore if it changes (Semaphore must then be set up and readable); unchanged:
    ///     the name already known.
    /// </summary>
    private async Task<string?> EnvironmentNameAsync(ClientUpsertRequest request, ClientRow? current, CancellationToken ct)
    {
        if (request.SemaphoreEnvironmentId is not { } environment)
            return null;
        if (current is not null && current.SemaphoreEnvironmentId == environment && current.SemaphoreProjectId == request.SemaphoreProjectId)
            return current.SemaphoreEnvironmentName;
        var project = request.SemaphoreProjectId ?? throw ApiException.Validation(Messages.Clients_Validation_SemaphoreProject);
        var found = (await semaphore.GetEnvironmentsAsync(project, ct)).FirstOrDefault(e => e.Id == environment)
                    ?? throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_EnvironmentNotFound, environment,
                        project));
        return found.Name;
    }

    /// <summary>
    ///     Datacenter of an import or a record: it must carry clients ("Client datacenters" parameter). An infrastructure
    ///     or Lab datacenter is refused: its VMs would become controllable from a client's page.
    /// </summary>
    private async Task<DatacenterRecord> ClientDatacenterAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        return ClientRules.IsClientDatacenter(settings.GetText(ClientsSettings.Datacenters), datacenter.Name)
            ? datacenter
            : throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotClientDatacenter, datacenter.Name));
    }

    /// <summary>The Lab pool ("labo", or the one configured on this datacenter) is never a client: its VMs are other people's.</summary>
    private async Task EnsureNotLaboPoolAsync(DatacenterRecord datacenter, string pool, CancellationToken ct)
    {
        if (ClientRules.IsExcludedPool(pool, LaboPools(await LaboAsync(ct), datacenter.Id)))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_LaboPool, pool));
    }

    private async Task EnsurePoolExistsAsync(DatacenterRecord datacenter, string pool, CancellationToken ct)
    {
        var pools = await proxmox.CreateReader(datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct);
        if (pools.All(p => !string.Equals(p.PoolId, pool, StringComparison.Ordinal)))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_PoolNotFound, pool, datacenter.Name));
    }

    private static async Task EnsurePoolFreeAsync(WilcoDbContext db, DatacenterRecord datacenter, string pool, string? except, CancellationToken ct)
    {
        if (await db.Clients.AsNoTracking().FirstOrDefaultAsync(c => c.DatacenterId == datacenter.Id && c.Pool == pool && c.Code != except, ct) is { } other)
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_PoolTaken, pool, datacenter.Name, other.Name));
    }

    private static async Task SaveAsync(WilcoDbContext db, ClientRow row, ClientUpsertRequest request, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Record saved by someone else between the reading and the writing.
            throw Modified(row);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Simultaneous creation or attachment (any other database error propagates as is): same code, or same pool of the same datacenter.
            throw ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_CodeExists, request.Code));
        }
    }

    private async Task<Dictionary<string, string>> DatacenterNamesAsync(CancellationToken ct) =>
        (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
}
