using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Clients space: home and page of the clients visible to the caller ("See the clients" on the client, its datacenter, everything, or
///     one of its VMs), Guacamole connections ("Guacamole"), Uptime Kuma probes, history, and operations on the VMs of a client's pool
///     ("Operate the clients"): a support person of one client never touches another client's VM, even knowing its VMID. Each
///     operation goes through <see cref="IGuestOperationsService" /> (arming veto, VM audit, task tracking) and also leaves
///     a line in the client's name (success as failure). A connector not set up or unreachable is reported, never a page error.
/// </summary>
public interface IClientsService
{
    Task<AccueilClientsDto> GetAccueilAsync(EffectiveAccessDto access, CancellationToken ct);

    /// <summary>
    ///     Alerts page: the alerts of the home, one line each, oldest first; <paramref name="withStops" />: who
    ///     stopped each VM and since when (VM tasks), otherwise the count alone is enough (menu pill).
    /// </summary>
    Task<ClientAlertsDto> GetAlertsAsync(EffectiveAccessDto access, bool withStops, CancellationToken ct);

    /// <summary>Active clients the caller can see (Ctrl+K palette), without reading Proxmox or the connectors.</summary>
    Task<IReadOnlyList<ClientChoiceDto>> GetVisibleAsync(EffectiveAccessDto access, CancellationToken ct);

    Task<ClientDetailDto> GetDetailAsync(string code, EffectiveAccessDto access, CancellationToken ct);
    Task<ClientGuacamoleDto> GetGuacamoleAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct);
    Task<ClientMonitorsDto> GetMonitorsAsync(string code, EffectiveAccessDto access, CancellationToken ct);
    Task<ClientHistoryDto> GetHistoryAsync(string code, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>
    ///     Client seen by the caller, VMs read like the page: outside the scope (VM of another pool of the datacenter), same 404 as a made-up code.
    ///     For the readings that do not go through this service (environment, MCP tools).
    /// </summary>
    Task<ClientDto> FindSeenAsync(string code, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>
    ///     Like <see cref="FindSeenAsync" />, for a reading that covers the whole client (network environment): partial view (only a few
    ///     VMs) refused (403).
    /// </summary>
    Task<ClientDto> FindSeenWholeAsync(string code, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Starts, reboots or cleanly shuts down a VM of the client's pool.</summary>
    Task<OperationResult> PowerAsync(string code, int vmId, PowerAction action, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>
    ///     Console of a running VM of the client's pool (Support, "VM access" on the client or on the VM): without arming, recorded with the
    ///     client (name and code in the detail of the console entry), session checked again on the client as long as it lasts.
    /// </summary>
    Task<ConsoleTicketDto> OpenConsoleAsync(string code, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>VM whose console this person may open now from the page of the client: same checks as <see cref="OpenConsoleAsync" />, nothing opened.</summary>
    Task<GuestContext> ConsoleGuestAsync(string code, int vmId, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Arming of the client's datacenter for the caller (client profiles do not have the general arming).</summary>
    Task<ArmingStatusDto> GetArmingAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    Task<ArmingChallengeDto> ArmingChallengeAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Arms the client's datacenter for the caller, with the typed code ("Operate the clients" required); a refusal is audited.</summary>
    Task<ArmingStatusDto> ArmAsync(string code, ArmRequest? request, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    Task<ArmingStatusDto> DisarmAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct);
}

internal sealed partial class ClientsService(
    IClientRegistry registry,
    IClientCatalog catalog,
    IDbContextFactory<WilcoDbContext> contexts,
    IProxmoxClientFactory proxmox,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IGuestOperationsService guests,
    IClientState state,
    ISemaphoreClient semaphore,
    IGuacamoleClient guacamole,
    IProbeSourceService probeSource,
    IClientChecksService checks,
    IArmingService arming,
    IAuditService audit,
    IAuditRepository auditLog,
    ISettingsService settings,
    IClientLocks locks,
    ClientSequenceStore sequences,
    ClientCheckTasks checkTasks,
    ClientChecksStore checksStore,
    ITaskTracker tracker,
    IIntegrationStore integrations,
    IHostApplicationLifetime lifetime,
    IHubNotifier notifier,
    IJobRunner jobs,
    IVulnerabilityService vulnerabilities,
    TimeProvider time,
    ILogger<ClientsService> logger,
    IPartnersService? partners = null) : IClientsService
{
    /// <summary>Readings of a page run at the same time, each one its own calls to Proxmox: never one per VM at once.</summary>
    private int ParallelReads => (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism));

    // =========================================================================================== Overview of the application

    public async Task<AccueilClientsDto> GetAccueilAsync(EffectiveAccessDto access, CancellationToken ct)
    {
        var all = await registry.GetAllAsync(ct);
        var candidates = all.Where(c => c.Active && ClientRules.MaySee(access.Grants, c)).ToList();
        var notes = new List<string>();

        var monitorsTask = ReadMonitorsAsync(ct);
        var tasksTask = ReadSemaphoreTasksAsync(candidates, ct);
        var states = (await BoundedParallel.MapAsync(candidates.Select(c => c.DatacenterId).Distinct(StringComparer.Ordinal), ParallelReads, id => ReadDatacenterAsync(id, ct), ct))
            .ToDictionary(s => s.DatacenterId, StringComparer.Ordinal);
        var monitors = await monitorsTask;
        var tasks = await tasksTask;
        notes.AddRange(states.Values.SelectMany(s => s.Notes));
        if (monitors.Error is not null)
            notes.Add(monitors.Error);
        if (tasks.Error is not null)
            notes.Add(tasks.Error);

        var contexts = candidates.Select(c => (Client: c, State: states[c.DatacenterId], Context: Context(c, states[c.DatacenterId], access))).ToList();
        // Clients seen through VMs of an unreachable datacenter: neither shown (nothing says they are in the scope), nor "request access".
        notes.AddRange(contexts.Where(x => x.Context.View.IsUnconfirmed).Select(x => x.State.Datacenter?.Name ?? x.Client.DatacenterName ?? x.Client.DatacenterId)
            .Distinct(StringComparer.Ordinal).Select(name => string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_UnconfirmedNote, name)));
        var checkSummaries = checks.Summaries();
        var certificateWarningDays = (int)settings.GetInteger(ClientChecksSettings.CertificateWarningDays);
        var summaries = contexts.Where(x => x.Context.View.Visible).Select(x => Summarize(x.Client, x.State, x.Context, monitors, tasks) with
            {
                // Checks (beta): on the whole client only, never in partial view.
                Checks = x.Context.View.Partial ? null : checkSummaries.GetValueOrDefault(x.Client.Code),
                // Same version as the Checks tab: that of the registry, otherwise the one read on the environment.
                AppVersion = x.Context.View.Partial ? null : x.Client.AppVersion ?? checkSummaries.GetValueOrDefault(x.Client.Code)?.InstalledVersion
            })
            // Volume almost full: one more alert, counted everywhere like the others (pill, Alerts page, ring).
            .Select(s => s with { Alerts = [.. s.Alerts, .. s.Checks?.FullDisks ?? []] })
            .OrderByDescending(s => ClientBoard.HasAlert(s, certificateWarningDays))
            .ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return new AccueilClientsDto
        {
            Clients = summaries,
            VmRunning = summaries.Sum(s => s.VmRunning),
            VmTotal = summaries.Sum(s => s.VmTotal),
            // Same count as the Alerts page and the menu (VPN down and certificate included).
            Alerts = ClientAlertsBoard.Build(summaries, certificateWarningDays, (int)settings.GetInteger(HealthSettings.BackupMaxAgeDays), time.GetUtcNow()).Count,
            RegistryEmpty = all.Count == 0,
            SemaphoreConfigured = tasks.Configured,
            UptimeConfigured = monitors.Configured, ProbeSourceUsed = monitors.Read?.Source ?? ProbeSource.None,
            VpnDown = summaries.Count(s => ClientCheckRules.VpnDown(s.Checks)),
            CertificatesExpiring = summaries.Count(s => ClientCheckRules.CertificateExpiring(s.Checks, certificateWarningDays)),
            CertificateWarningDays = certificateWarningDays,
            Notes = [.. notes.Distinct(StringComparer.Ordinal)]
        };
    }

    public async Task<ClientAlertsDto> GetAlertsAsync(EffectiveAccessDto access, bool withStops, CancellationToken ct)
    {
        var accueil = await GetAccueilAsync(access, ct);
        IReadOnlyList<ClientSummaryDto> clients = accueil.Clients;
        if (withStops)
        {
            clients = await BoundedParallel.MapAsync(accueil.Clients, ParallelReads, async c => c.Alerts.Any(a => a.Kind == ClientAlertKind.VmStopped)
                ? c with { Alerts = await WithStopsAsync(c.Alerts, await datacenters.GetAsync(c.DatacenterId, ct), ct) }
                : c, ct);
        }

        return new ClientAlertsDto
        {
            Items = ClientAlertsBoard.Build(clients, accueil.CertificateWarningDays, (int)settings.GetInteger(HealthSettings.BackupMaxAgeDays), time.GetUtcNow()),
            Notes = accueil.Notes
        };
    }

    public async Task<IReadOnlyList<ClientChoiceDto>> GetVisibleAsync(EffectiveAccessDto access, CancellationToken ct)
    {
        var candidates = (await registry.GetAllAsync(ct)).Where(c => c.Active && ClientRules.MaySee(access.Grants, c)).ToList();
        // Seen through VMs only: confirmed on the inventory (a VM of the pool), otherwise all clients of their datacenter would appear.
        var partial = candidates.Where(c => !ClientRules.CoversClient(access.Grants, Capabilities.ClientsView, c)).ToList();
        var guests = new Dictionary<string, IReadOnlyList<GuestSummary>>(StringComparer.Ordinal);
        foreach (var id in partial.Select(c => c.DatacenterId).Distinct(StringComparer.Ordinal))
        {
            try
            {
                if (await datacenters.GetAsync(id, ct) is { } datacenter)
                    guests[id] = await inventory.GetGuestsAsync(datacenter, ct);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Clients de {Datacenter} non confirmés pour la palette : {Message}", id, ex.Message);
            }
        }

        return
        [
            .. candidates.Where(c => ClientRules.CoversClient(access.Grants, Capabilities.ClientsView, c)
                                     || (guests.TryGetValue(c.DatacenterId, out var list)
                                         && ClientRules.View(access.Grants, c, ClientRules.PoolGuests(list, c).Select(g => g.VmId)).Visible))
                // Contact of the record, and that of its Semaphore environment (Ctrl+K "Céline" finds their client even without a contact entered).
                // Never through a few of its VMs: these say who and what the whole client is.
                .Select(c => partial.Contains(c)
                    ? new ClientChoiceDto(c.Code, c.Name, c.DatacenterName, c.Active, null, c.DatacenterId, c.Pool)
                    : new ClientChoiceDto(c.Code, c.Name, c.DatacenterName, c.Active, ClientRules.Contacts(c.Contact, checksStore.Environment(c.Code).Contact),
                        c.DatacenterId, c.Pool, ClientRules.SearchKeywords(checksStore.Get(c.Code))))
        ];
    }

    private ClientSummaryDto Summarize(ClientDto client, DatacenterState dc, ClientContext context, MonitorRead monitors, SemaphoreTasks tasks)
    {
        var clientMonitors = monitors.Monitors is null ? [] : MonitorsOf(monitors, client, context);
        var update = LastUpdate(client, tasks);
        return new ClientSummaryDto
        {
            Code = client.Code, Name = client.Name, DatacenterId = client.DatacenterId, DatacenterName = dc.Datacenter?.Name ?? client.DatacenterName,
            Pool = client.Pool, AppVersion = context.View.Partial ? null : client.AppVersion, VmRunning = context.Vms.Count(v => v.IsRunning), VmTotal = context.Vms.Count,
            Alerts = Alerts(context, clientMonitors), LastUpdate = update is null ? null : ClientRules.At(update), LastUpdateTemplate = update?.TemplateName,
            Uptime = monitors.Monitors is null ? null : ClientRules.Uptime(clientMonitors), Error = dc.Error, Partial = context.View.Partial
        };
    }

    // =========================================================================================== Fiche

    public async Task<ClientDetailDto> GetDetailAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        var monitorsTask = ReadMonitorsAsync(ct);
        var tasksTask = ReadSemaphoreTasksAsync([client], ct);
        var dc = await ReadDatacenterAsync(client.DatacenterId, ct);
        var context = Visible(Context(client, dc, access), client, dc);

        // Per VM, in parallel: configuration (allocated disks), addresses read by the agent and maximum of the last 24 hours (running VMs);
        // a VM that does not answer keeps what the inventory says about it.
        var grants = access.Grants;
        var canAccess = Allows(grants, Capabilities.ClientsAccess, client, context.View);
        var guacamoleBase = settings.GetText(ClientsOperatorSettings.GuacamoleUrl);
        var guacamoleLink = settings.GetText(ClientsOperatorSettings.GuacamoleLink);
        var withFacts = await BoundedParallel.MapAsync(context.Vms, ParallelReads, vm => VmFactsAsync(vm, dc.Datacenter, client, canAccess, guacamoleBase, guacamoleLink, access, ct), ct);
        // Environment and role stored in wilco; role not saved: that of the tags.
        var classes = partners is null ? null : await partners.GetClassesAsync(client.DatacenterId, ct);
        withFacts = [.. withFacts.Select(v => classes?.GetValueOrDefault(v.VmId) is var c
            ? v with { Environment = c?.Environment, StoredRole = c?.Role, ServerRole = ClientPartnerRules.Role(c?.Role, v.Role) }
            : v)];
        var monitors = await monitorsTask;
        var update = LastUpdate(client, await tasksTask);
        var clientMonitors = monitors.Monitors is null ? [] : MonitorsOf(monitors, client, context);
        var wholeClient = !client.IsDestroyed && IsClientDatacenter(dc.Datacenter) && !context.View.Partial;
        var canLevel2 = wholeClient && ClientRules.CoversClient(grants, Capabilities.ClientsUpdate, client);
        var canOperateWhole = wholeClient && ClientRules.CoversClient(grants, Capabilities.ClientsOperate, client);
        return new ClientDetailDto
        {
            Client = ClientRules.Shown(client, context.View.Partial),
            Datacenter = dc.Datacenter?.ToRef() ?? new DatacenterRef(client.DatacenterId, client.DatacenterName ?? client.DatacenterId, DatacenterProtection.Production),
            Vms = withFacts,
            Partner = partners is null || context.View.Partial ? null : await partners.PartnerOfAsync(client.Code, ct),
            Alerts = await WithStopsAsync(Alerts(context, clientMonitors), dc.Datacenter, ct),
            LastUpdate = update is null ? null : ClientRules.At(update),
            LastUpdateTemplate = update?.TemplateName,
            Error = string.Join(" ", dc.Notes) is { Length: > 0 } error ? error : null,
            BackupsKnown = context.BackupsKnown,
            BackupMaxAgeDays = (int)settings.GetInteger(HealthSettings.BackupMaxAgeDays),
            Partial = context.View.Partial,
            CanAccess = canAccess,
            // Datacenter removed from the "Client datacenters": the page stays readable, its actions do not.
            CanOperate = Allows(grants, Capabilities.ClientsOperate, client, context.View) && IsClientDatacenter(dc.Datacenter),
            CanEdit = AccessRules.Allows(grants, Capabilities.ClientsRegistry, ScopeType.All, null),
            // Catalogue operations and destruction: on the whole client only (never in partial view), as long as it is not destroyed.
            CanRunOperations = !client.IsDestroyed && IsClientDatacenter(dc.Datacenter)
                               && (ClientRules.CoversClient(grants, Capabilities.ClientsOperate, client) || ClientRules.CoversClient(grants, Capabilities.ClientsUpdate, client)),
            CanDestroy = !client.IsDestroyed && IsClientDatacenter(dc.Datacenter) && ClientRules.CoversClient(grants, Capabilities.ClientsDestroy, client),
            DeployRun = context.View.Partial ? null : await LastDeployAsync(client, ct),
            CanRecoverDeploy = client.DeployState != ClientDeployState.None
                               && AccessRules.Allows(grants, Capabilities.ClientsDeploy, ScopeType.Datacenter, client.DatacenterId, client.DatacenterId),
            CanLevel2 = canLevel2,
            Lock = ClientLockRules.Shown(await locks.FindAsync(client, dc.Datacenter, ct), context.View.Partial),
            Unfollowed = context.View.Partial ? [] : await locks.UnfollowedAsync(client, ct),
            Failles = ClientFaillesRules.Build(withFacts, await vulnerabilities.GetGuestRisksAsync(client.DatacenterId, [.. withFacts.Select(v => v.VmId)], ct),
                AccessRules.Allows(grants, Capabilities.Infrastructure, ScopeType.Datacenter, client.DatacenterId, client.DatacenterId)),
            Totals = ClientOperatorRules.Totals(withFacts),
            Links = await LinksAsync(client, guacamoleBase, ct),
            // Without a Semaphore environment, the update is refused at launch: no large button.
            UpdateOperation = canLevel2 && client.SemaphoreEnvironmentId is not null
                ? ClientOperationRules.First(await catalog.GetAllAsync(ct), ClientOperationCategory.Update)
                : null,
            CanRelaunchApp = canOperateWhole && await TemplateFoundAsync(client, ClientsOperatorSettings.RelaunchTemplate, ct),
            CanRelaunchVpn = canOperateWhole && await TemplateFoundAsync(client, ClientsOperatorSettings.VpnRelaunchTemplate, ct),
            CanRdp = canAccess
        };
    }

    /// <summary>Configuration, addresses, 24-hour maximum and Guacamole link of a VM of the page; a failed reading erases nothing.</summary>
    private async Task<ClientVmDto> VmFactsAsync(ClientVmDto vm, DatacenterRecord? datacenter, ClientDto client, bool canAccess, string guacamoleBase,
        string guacamoleLink, EffectiveAccessDto access, CancellationToken ct)
    {
        if (datacenter is null)
            return vm;
        var result = vm;
        try
        {
            var detail = await guests.GetDetailAsync(datacenter.Id, vm.VmId, true, ct);
            result = result with { IpAddresses = detail.IpAddresses, StorageBytes = GuestFacts.DataDisks(detail.Disks).TotalBytes };
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Configuration de la VM {VmId} illisible : {Message}", vm.VmId, ex.Message);
        }

        if (vm.IsRunning)
        {
            try
            {
                var (cpuPeak, memPeak) = UsagePeak.OfGuest(await guests.GetRrdAsync(datacenter.Id, vm.VmId, "day", ct), vm.MemTotal,
                    UsagePeak.Since(time.GetUtcNow(), (int)settings.GetInteger(InterfaceSettings.PeakHours)));
                result = result with { CpuPeak24h = cpuPeak, MemPeak24h = memPeak };
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Historique de la VM {VmId} illisible : {Message}", vm.VmId, ex.Message);
            }
        }

        var guacamoleAllowed = canAccess && ClientRules.AllowsVm(access.Grants, Capabilities.ClientsAccess, client, vm.VmId);
        return result with
        {
            CanConsole = guacamoleAllowed,
            GuacamoleUrl = guacamoleAllowed
                ? ClientAccessLinks.Guacamole(guacamoleBase, guacamoleLink, vm.Name, result.IpAddresses.Count > 0 ? result.IpAddresses[0] : null, client.Code)
                : null
        };
    }

    /// <summary>Header links (Semaphore, Uptime Kuma) and of the client in the portal; a connector not set up has no link.</summary>
    private async Task<ClientLinksDto> LinksAsync(ClientDto client, string guacamoleBase, CancellationToken ct)
    {
        var connectors = await integrations.GetManyAsync([IntegrationType.Semaphore, IntegrationType.UptimeKuma], ct);
        var semaphoreSettings = connectors.GetValueOrDefault(IntegrationType.Semaphore);
        var kuma = connectors.GetValueOrDefault(IntegrationType.UptimeKuma);
        var project = semaphoreSettings is { IsReady: true } ? client.SemaphoreProjectId ?? await semaphore.GetDefaultProjectIdAsync(ct) : null;
        return new ClientLinksDto
        {
            SemaphoreReady = semaphoreSettings is { IsReady: true },
            Semaphore = semaphoreSettings is { IsReady: true } ? ClientAccessLinks.Semaphore(ClientAccessLinks.BrowserBase(semaphoreSettings.Url, semaphoreSettings.Options.PublicUrl), project) : null,
            UptimeKuma = kuma is { IsReady: true } ? ClientAccessLinks.UptimeKuma(ClientAccessLinks.BrowserBase(kuma.Url, kuma.Options.PublicUrl), kuma.Options.StatusPages) : null,
            Portal = ClientAccessLinks.Portal(settings.GetText(ClientsOperatorSettings.PortalLink), client.Code),
            Guacamole = !string.IsNullOrWhiteSpace(guacamoleBase)
        };
    }

    /// <summary>
    ///     Does the parameter's template exist in the client's Semaphore project, and does the record have its environment (without it, the restart
    ///     is refused: button hidden rather than a click that fails)?
    /// </summary>
    private async Task<bool> TemplateFoundAsync(ClientDto client, SettingDefinition setting, CancellationToken ct)
    {
        if (client.SemaphoreEnvironmentId is null)
            return false;
        try
        {
            return await semaphore.IsConfiguredAsync(ct) && await checkTasks.ProjectAsync(client, ct) is { } project
                                                         && await checkTasks.TemplateAsync(project, setting, ct) is not null;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    public async Task<ClientGuacamoleDto> GetGuacamoleAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        var context = await ViewAsync(client, access, ct);
        if (!Allows(access.Grants, Capabilities.ClientsAccess, client, context.View))
            throw await DeniedAsync(user, client, Capabilities.ClientsAccess, null);
        if (!await guacamole.IsConfiguredAsync(ct))
            return new ClientGuacamoleDto { State = ClientConnectorState.NotConfigured };
        try
        {
            var codes = (await registry.GetAllAsync(ct)).Select(c => c.Code).ToList();
            var connections = ClientRules.GuacamoleConnections(await guacamole.GetConnectionsAsync(ct), client, codes);
            // "Guacamole" granted on VMs of the client only: the connections of those VMs, not those of the others.
            if (!ClientRules.CoversClient(access.Grants, Capabilities.ClientsAccess, client))
            {
                connections = ClientRules.ConnectionsOfVms(connections,
                    context.Vms.Where(v => ClientRules.AllowsVm(access.Grants, Capabilities.ClientsAccess, client, v.VmId)).Select(v => v.Name), context.PoolVmNames);
            }

            var links = new List<GuacamoleConnectionLinkDto>();
            foreach (var connection in connections)
                links.Add(new GuacamoleConnectionLinkDto { Connection = connection, Url = await guacamole.ClientUrlAsync(connection.Identifier, ct) });
            return new ClientGuacamoleDto { State = ClientConnectorState.Ok, Connections = links };
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.ConnectorNotConfigured)
        {
            return new ClientGuacamoleDto { State = ClientConnectorState.NotConfigured };
        }
        catch (ApiException ex)
        {
            return new ClientGuacamoleDto { State = ClientConnectorState.Unavailable, Message = ex.Message };
        }
    }

    public async Task<ClientMonitorsDto> GetMonitorsAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        var context = await ViewAsync(client, access, ct);
        var monitors = await ReadMonitorsAsync(ct);
        return !monitors.Configured ? new ClientMonitorsDto { State = ClientConnectorState.NotConfigured }
            : monitors.Monitors is null ? new ClientMonitorsDto { State = ClientConnectorState.Unavailable, Message = monitors.Error }
            : new ClientMonitorsDto { State = ClientConnectorState.Ok, Monitors = MonitorsOf(monitors, client, context) };
    }

    public async Task<ClientHistoryDto> GetHistoryAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        var dc = await ReadDatacenterAsync(client.DatacenterId, ct);
        var context = Visible(Context(client, dc, access), client, dc);
        var limit = (int)settings.GetInteger(ClientsSettings.HistoryLines);
        var vmIds = context.Vms.Select(v => v.VmId).ToList();
        var names = context.Vms.ToDictionary(v => v.VmId, v => v.Name);

        var automatic = settings.GetText(ClientsSettings.AutomaticAccounts);
        var now = time.GetUtcNow();

        // Partial view: nothing about the client's other VMs (neither their operations from the page, nor the refusals that target them). A task
        // launched from the application has only one line, its own (no "Operation started" nor "End of an operation" in addition).
        // Reused VMID: for a VM, only the audit after its creation in Proxmox (never that of an old VM with the same no.).
        var audited = await auditLog.GetClientHistoryAsync(client.Code, client.DatacenterId, vmIds, limit, ct);
        var created = dc.Datacenter is not null && dc.Error is null ? await CreatedAtAsync(dc.Datacenter.Id, vmIds, ct) : new Dictionary<int, DateTimeOffset>();
        var entries = ClientRules.HistoryAudit(ClientRules.SinceCreation(audited, created), client, context.View)
            .Where(e => !ClientRules.DuplicatesRun(e)).ToList();
        var ownLines = entries.Where(e => e.EntityType != AuditEntityTypes.VirtualMachine && e.EntityType != AuditEntityTypes.Container)
            .Select(e => AuditEntry(e, automatic));
        var vmLines = entries.Where(e => e.EntityType is AuditEntityTypes.VirtualMachine or AuditEntityTypes.Container).Select(e => AuditEntry(e, automatic));

        string? proxmoxError = dc.Error;
        var proxmoxLines = new List<ClientHistoryEntryDto>();
        if (dc.Datacenter is not null && dc.Error is null)
        {
            try
            {
                foreach (var tasks in await BoundedParallel.MapAsync(vmIds, ParallelReads, id => guests.GetGuestTasksAsync(dc.Datacenter.Id, id, ct), ct))
                    proxmoxLines.AddRange(tasks.Select(t => ProxmoxEntry(t, names, automatic)));
            }
            catch (ApiException ex)
            {
                proxmoxError = ex.Message;
            }
        }

        var semaphoreTasks = await ReadSemaphoreTasksAsync([client], ct);
        var project = client.SemaphoreProjectId ?? semaphoreTasks.DefaultProject;
        // Tasks launched from the application: Semaphore only knows the service account, the person is kept here. They act
        // on the whole client, like the other Semaphore tasks: not in partial view ("A VM" scope).
        var runs = context.View.Partial ? [] : await RunsOfAsync(client.Code, limit, ct);
        var launched = runs.Select(r => (r.ProjectId, r.TaskId)).ToHashSet();
        // Last VPN check: its actual result ("VPN down") rather than "Succeeded" (the task itself succeeded).
        var vpnChecks = checks.Summaries().GetValueOrDefault(client.Code);
        var runLines = ClientHistoryLines.WithVpnResult(runs.Select(r => RunEntry(r, now)), vpnChecks);
        var semaphoreLines = !context.View.Partial && project is { } p && semaphoreTasks.ByProject.TryGetValue(p, out var list)
            ? ClientHistoryLines.WithVpnResult(list.Where(t => ClientRules.BelongsTo(t, client) && !launched.Contains((t.ProjectId, t.Id)))
                .Select(t => SemaphoreEntry(t, automatic, now)), vpnChecks)
            : [];
        // Raw Proxmox statuses and audit details without any node, address or VM outside their scope (the client's VMs remain).
        var mask = await HistoryMaskAsync(dc.Datacenter, access, vmIds, ct);
        IEnumerable<ClientHistoryEntryDto> Shown(IEnumerable<ClientHistoryEntryDto> lines) => mask is { IsEmpty: true } ? lines
            : mask is null ? lines.Select(l => l with { Hint = null, Status = null })
            : lines.Select(l => l with { Detail = mask.TextOrNull(l.Detail), Hint = mask.TextOrNull(l.Hint), Status = mask.TextOrNull(l.Status) });
        return new ClientHistoryDto
        {
            Entries = ClientHistoryLines.Collapse(ClientRules.Merge(limit, Shown(ownLines), Shown(vmLines), Shown(proxmoxLines), runLines, semaphoreLines)),
            Semaphore = !semaphoreTasks.Configured ? ClientConnectorState.NotConfigured
                : semaphoreTasks.Error is not null ? ClientConnectorState.Unavailable
                : ClientConnectorState.Ok,
            SemaphoreMessage = semaphoreTasks.Error,
            ProxmoxError = mask is null ? proxmoxError : mask.TextOrNull(proxmoxError)
        };
    }

    /// <summary>
    ///     Mask of a client's history: nothing for the whole datacenter or without a datacenter; its VMs are always seen. Inventory
    ///     unreadable: null (raw statuses and hover texts removed).
    /// </summary>
    private async Task<GuestMask?> HistoryMaskAsync(DatacenterRecord? datacenter, EffectiveAccessDto access, IReadOnlyList<int> vmIds, CancellationToken ct)
    {
        var read = AccessScope.Of(access.Grants, Capabilities.Infrastructure);
        if (datacenter is null || read.CoversDatacenter(datacenter.Id))
            return GuestMask.None;
        try
        {
            return GuestMask.For(read, datacenter.Id, await inventory.GetNodesAsync(datacenter, ct), await inventory.GetGuestsAsync(datacenter, ct), vmIds.ToHashSet());
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Historique d'un client : inventaire illisible, textes bruts retirés ({Message})", ex.Message);
            return null;
        }
    }

    // =========================================================================================== Operations

    public async Task<OperationResult> PowerAsync(string code, int vmId, PowerAction action, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        if (!ClientRules.Actions.Contains(action))
            throw ApiException.Validation(Messages.Clients_Error_ActionNotOffered);
        var (client, _) = await VisibleForWriteAsync(code, user, access, Capabilities.ClientsOperate, ct);
        var datacenter = await RequireClientDatacenterAsync(user, client, vmId, ct);
        // VM read again when acting (the node and pool may have changed): it must be in the client's pool.
        var guest = await GuestInPoolAsync(user, client, datacenter, Capabilities.ClientsOperate, vmId, ct);
        if (!ClientRules.AllowsVm(access.Grants, Capabilities.ClientsOperate, client, vmId))
            throw await DeniedAsync(user, client, Capabilities.ClientsOperate, vmId, guestName: guest.DisplayName);

        var label = ActionLabel(action);
        // Operation in progress on the client: refused (409); a datacenter not armed is refused first, by the write veto (403).
        if (arming.IsArmed(user.ArmingId, datacenter))
            await EnsureUnlockedAsync(user, client, datacenter, AuditActions.ClientOperation, string.Format(CultureInfo.CurrentCulture, "{0} {1}", label, guest.Guest.Name), ct);
        try
        {
            var result = await guests.PowerAsync(datacenter.Id, vmId, action, user, ct);
            await audit.LogAsync(user, AuditActions.ClientOperation, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Upid = result.Upid,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_VmAction), label, guest.Guest.Name, vmId)
            });
            return result;
        }
        catch (ApiException ex)
        {
            await audit.LogAsync(user, AuditActions.ClientOperation, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Datacenter = datacenter, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_VmActionFailed), label, guest.Guest.Name, vmId, ex.Message)
            });
            throw;
        }
    }

    public async Task<ArmingStatusDto> GetArmingAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        // Like the page: 404 if the caller sees no VM of the client (an "A VM" scope does not enumerate the other clients).
        var client = await FindVisibleAsync(code, access, ct);
        await ViewAsync(client, access, ct);
        return arming.Status(user.ArmingId, await RequireDatacenterAsync(client, ct));
    }

    public async Task<ArmingChallengeDto> ArmingChallengeAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (_, datacenter) = await RequireOperatorAsync(code, user, access, ct);
        // Under "Production arming by passkey", the challenge says so: a code challenge would lead to the refusal of ArmAsync.
        return PasskeyRequired(datacenter) ? new ArmingChallengeDto { Passkey = true } : arming.Challenge(user.Id, datacenter);
    }

    public async Task<ArmingStatusDto> ArmAsync(string code, ArmRequest? request, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        var (client, datacenter) = await RequireOperatorAsync(code, user, access, ct);
        // As for a datacenter: under "Production arming by passkey", the code no longer arms a production.
        if (PasskeyRequired(datacenter))
            throw ApiException.Forbidden(Messages.Error_Passkey_Required);
        // As for a datacenter and for the Lab: code verified, refusal audited, "Security" entry in both cases.
        var prefix = string.Format(CultureInfo.InvariantCulture, "Armement pour le client {0} : ", client.Name);
        await arming.VerifyCodeAuditedAsync(audit, user, datacenter, request, AuditEntityTypes.Security, prefix);
        var status = arming.Arm(user.ArmingId, datacenter);
        await audit.LogAsync(user, AuditActions.Arm, AuditEntityTypes.Security, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name, Datacenter = datacenter,
            Detail = status.ArmedUntil is { } until
                ? AuditDetail.Of(nameof(Messages.AuditText_Client_ArmUntil), client.Name, until.ToString("O", CultureInfo.InvariantCulture))
                : AuditDetail.Of(nameof(Messages.AuditText_Client_ArmTest), client.Name)
        });
        // Windows open elsewhere (another tab) follow, as for a datacenter.
        await notifier.ArmingChangedAsync(user.Id, datacenter.Id);
        return status;
    }

    private bool PasskeyRequired(DatacenterRecord datacenter) =>
        datacenter.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    public async Task<ArmingStatusDto> DisarmAsync(string code, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        // Same conditions as arming through this route: "Operate the clients" on this client (or one of its seen VMs), refusal recorded.
        var (client, datacenter) = await RequireOperatorAsync(code, user, access, ct, toArm: false);
        var status = arming.Disarm(user.ArmingId, datacenter);
        await audit.LogAsync(user, AuditActions.Disarm, AuditEntityTypes.Security, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_Disarm), client.Name) });
        await notifier.ArmingChangedAsync(user.Id, datacenter.Id);
        return status;
    }

    // =========================================================================================== Lectures

    /// <summary>Registry client the caller can see (before reading its VMs); otherwise unknown to them (404, like a code that does not exist).</summary>
    private async Task<ClientDto> FindVisibleAsync(string code, EffectiveAccessDto access, CancellationToken ct) =>
        await registry.FindAsync(code, ct) is { } client && ClientRules.MaySee(access.Grants, client) ? client : throw NotFound(code);

    public async Task<ClientDto> FindSeenAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        return ClientRules.Shown(client, (await ViewAsync(client, access, ct)).View.Partial);
    }

    public async Task<ClientDto> FindSeenWholeAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindVisibleAsync(code, access, ct);
        return (await ViewAsync(client, access, ct)).View.Partial ? throw ApiException.Forbidden(Messages.Clients_Error_PartialView) : client;
    }

    /// <summary>What the caller sees of the client, VMs read (404 if they see none: "A VM" scope on a VM of another pool).</summary>
    private async Task<ClientContext> ViewAsync(ClientDto client, EffectiveAccessDto access, CancellationToken ct)
    {
        var dc = await ReadDatacenterAsync(client.DatacenterId, ct);
        return Visible(Context(client, dc, access), client, dc);
    }

    /// <summary>
    ///     The client seen by the caller; otherwise unknown to them (404). Datacenter unreachable and client seen through VMs only: 503 that says so
    ///     (impossible to check that their VMs are in the pool), rather than a misleading "Client not found".
    /// </summary>
    private static ClientContext Visible(ClientContext context, ClientDto client, DatacenterState dc) =>
        context.View.Visible ? context
        : context.View.IsUnconfirmed
            ? throw new ApiException(ApiErrorCodes.ProxmoxUnreachable,
                string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_DatacenterUnconfirmed, dc.Datacenter?.Name ?? client.DatacenterName ?? client.DatacenterId),
                StatusCodes.Status503ServiceUnavailable, dc.Error)
            : throw NotFound(client.Code);

    /// <summary>
    ///     Client visible before a write, VMs read (a person who only sees VMs of it does not target another client of their datacenter);
    ///     otherwise unknown to them (404), and the attempt is recorded as a denied access, as the function filter does.
    /// </summary>
    private async Task<(ClientDto Client, ClientView View)> VisibleForWriteAsync(string code, AppUser user, EffectiveAccessDto access, string function,
        CancellationToken ct)
    {
        try
        {
            var client = await FindVisibleAsync(code, access, ct);
            return (client, (await ViewAsync(client, access, ct)).View);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            var label = FunctionCatalog.Find(function)?.Label ?? function;
            await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, "client:" + code, new AuditContext
            {
                Success = false, Detail = "HTTP 404 — " + AuditDetail.Of(nameof(Messages.AuditText_Client_Http404Scope), label, ex.Message)
            });
            throw;
        }
    }

    /// <summary>
    ///     Arming and disarming of the client's datacenter: "Operate the clients" on the client or on one of its VMs, or a function that
    ///     requires arming for an operation on the whole client ("Update the clients", "Destroy a client"); to arm, the
    ///     datacenter must carry clients. Refusal audited.
    /// </summary>
    private async Task<(ClientDto Client, DatacenterRecord Datacenter)> RequireOperatorAsync(string code, AppUser user, EffectiveAccessDto access,
        CancellationToken ct, bool toArm = true)
    {
        var (client, view) = await VisibleForWriteAsync(code, user, access, Capabilities.ClientsOperate, ct);
        if (!Allows(access.Grants, Capabilities.ClientsOperate, client, view)
            && !ClientRules.CoversClient(access.Grants, Capabilities.ClientsUpdate, client)
            && !ClientRules.CoversClient(access.Grants, Capabilities.ClientsDestroy, client))
            throw await DeniedAsync(user, client, Capabilities.ClientsOperate, null);
        return (client, toArm ? await RequireClientDatacenterAsync(user, client, null, ct) : await RequireDatacenterAsync(client, ct));
    }

    private async Task<DatacenterRecord> RequireDatacenterAsync(ClientDto client, CancellationToken ct) =>
        await datacenters.GetAsync(client.DatacenterId, ct)
        ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, client.DatacenterId));

    /// <summary>
    ///     Client's datacenter before an action: it must carry clients ("Client datacenters" parameter); otherwise refusal recorded (403).
    ///     Checked again here even if the registry checked it: the parameter may have changed since the record was created.
    /// </summary>
    private async Task<DatacenterRecord> RequireClientDatacenterAsync(AppUser user, ClientDto client, int? vmId, CancellationToken ct)
    {
        var datacenter = await RequireDatacenterAsync(client, ct);
        return IsClientDatacenter(datacenter)
            ? datacenter
            : throw await DeniedAsync(user, client, vmId, string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotClientDatacenter, datacenter.Name));
    }

    private bool IsClientDatacenter(DatacenterRecord? datacenter) =>
        ClientRules.IsClientDatacenter(settings.GetText(ClientsSettings.Datacenters), datacenter?.Name);

    /// <summary>Probes of the client; in partial view, only those of the VMs seen.</summary>
    private IReadOnlyList<UptimeMonitorDto> MonitorsOf(MonitorRead monitors, ClientDto client, ClientContext context)
    {
        var mine = probeSource.OfClient(monitors.Read!, client, monitors.Codes);
        return context.View.Partial ? ClientRules.MonitorsOfVms(mine, context.Vms.Select(v => v.Name), context.PoolVmNames) : mine;
    }

    /// <summary>Does the function apply to the whole client, or to at least one of the VMs the caller sees?</summary>
    private static bool Allows(IReadOnlyList<AccessGrant> grants, string function, ClientDto client, ClientView view) =>
        ClientRules.CoversClient(grants, function, client) || view.VmIds.Any(id => ClientRules.AllowsVm(grants, function, client, id));

    /// <summary>VMs of the pool, reduced to what the caller sees, with their backup and what they can do with them.</summary>
    private ClientContext Context(ClientDto client, DatacenterState dc, EffectiveAccessDto access)
    {
        var pool = ClientRules.PoolGuests(dc.Guests, client);
        var view = dc.Error is not null
            ? ClientRules.ViewWhenUnreadable(access.Grants, client)
            : ClientRules.View(access.Grants, client, pool.Select(g => g.VmId));
        var visible = pool.Where(g => view.VmIds.Contains(g.VmId)).ToList();
        var vms = visible.Select(g => ClientRules.Vm(g, dc.Backups?.GetValueOrDefault(g.VmId),
            ClientRules.AllowsVm(access.Grants, Capabilities.ClientsOperate, client, g.VmId), applicationTag: settings.GetText(ClientsSettings.ApplicationTag))).ToList();
        return new ClientContext(view, vms, visible.ToDictionary(g => g.VmId, g => g.HaState), dc.Backups is not null)
        {
            PoolVmNames = [.. pool.Select(g => g.Name)],
            PoolMissing = view.Partial ? null : ClientRules.PoolMissing(client, dc.Pools, dc.Datacenter?.Name ?? client.DatacenterName ?? client.DatacenterId)
        };
    }

    /// <summary>
    ///     Page: each stopped VM gets the end of its last stop and its author, read from its Proxmox tasks; a failed
    ///     reading leaves the alert as is.
    /// </summary>
    private async Task<IReadOnlyList<ClientAlertDto>> WithStopsAsync(IReadOnlyList<ClientAlertDto> alerts, DatacenterRecord? datacenter, CancellationToken ct)
    {
        if (datacenter is null || !alerts.Any(a => a is { Kind: ClientAlertKind.VmStopped, VmId: not null }))
            return alerts;
        return await BoundedParallel.MapAsync(alerts, ParallelReads, async alert =>
        {
            if (alert is not { Kind: ClientAlertKind.VmStopped, VmId: { } vmId })
                return alert;
            try
            {
                return ClientSayRules.LastStop(await state.GetGuestTasksAsync(datacenter.Id, vmId, token => guests.GetGuestTasksAsync(datacenter.Id, vmId, token), ct)) is { } stop
                    ? alert with { StoppedAt = stop.At, StoppedBy = stop.By }
                    : alert;
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Tâches de la VM {VmId} illisibles : {Message}", vmId, ex.Message);
                return alert;
            }
        }, ct);
    }

    private IReadOnlyList<ClientAlertDto> Alerts(ClientContext context, IReadOnlyList<UptimeMonitorDto> monitors) =>
        [.. context.PoolMissing is { } missing ? [missing] : Array.Empty<ClientAlertDto>(), .. VmAlerts(context, monitors)];

    private IReadOnlyList<ClientAlertDto> VmAlerts(ClientContext context, IReadOnlyList<UptimeMonitorDto> monitors) =>
        ClientRules.Alerts(context.BackupsKnown ? context.Vms : context.Vms.Select(v => v with { BackupExpected = false }), monitors, time.GetUtcNow(),
            (int)settings.GetInteger(HealthSettings.BackupMaxAgeDays), context.HaStates, settings.GetText(ClientChecksSettings.ServiceFamilies));

    private SemaphoreTaskDto? LastUpdate(ClientDto client, SemaphoreTasks tasks) =>
        (client.SemaphoreProjectId ?? tasks.DefaultProject) is { } project && tasks.ByProject.TryGetValue(project, out var list)
            ? ClientRules.LastUpdate(list, client, settings.GetText(ClientsSettings.UpdateTemplatePrefix))
            : null;

    /// <summary>VMs and backups of a datacenter; unreadable: the message, without blocking the other datacenters.</summary>
    private async Task<DatacenterState> ReadDatacenterAsync(string datacenterId, CancellationToken ct)
    {
        var datacenter = await datacenters.GetAsync(datacenterId, ct);
        if (datacenter is null)
        {
            var missing = string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, datacenterId);
            return new DatacenterState(datacenterId, null, [], null, missing, [missing]);
        }

        IReadOnlyList<GuestSummary> list;
        try
        {
            list = await inventory.GetGuestsAsync(datacenter, ct);
        }
        catch (ApiException ex)
        {
            var error = string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_DatacenterUnreadable, datacenter.Name, ex.Message);
            return new DatacenterState(datacenterId, datacenter, [], null, error, [error]);
        }

        // Pools read to report a pool that is gone (deleted, renamed); unreadable: nothing is said.
        IReadOnlyList<string>? pools;
        try
        {
            pools = [.. (await proxmox.CreateReader(datacenter).GetAsync<List<PvePoolListItem>>("pools", ct: ct)).Select(p => p.PoolId)];
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Pools de {Datacenter} illisibles : {Message}", datacenter.Name, ex.Message);
            pools = null;
        }

        try
        {
            return new DatacenterState(datacenterId, datacenter, list, await state.GetBackupsAsync(datacenter, ct), null, []) { Pools = pools };
        }
        catch (ApiException ex)
        {
            // Unreadable backups: the VMs remain, without a backup alert (nothing says they are missing).
            return new DatacenterState(datacenterId, datacenter, list, null, null,
                [string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_BackupsUnreadable, datacenter.Name, ex.Message)]) { Pools = pools };
        }
    }

    /// <summary>Uptime Kuma probes (shared reading of the connector); not set up: nothing; unreadable: nothing, with the message.</summary>
    private async Task<MonitorRead> ReadMonitorsAsync(CancellationToken ct)
    {
        var read = await probeSource.ReadAsync(ct);
        if (!read.Configured)
            return new MonitorRead(false, null, null);
        if (read.Monitors is null)
            return new MonitorRead(true, null, string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_UptimeUnreadable, read.Error), Read: read);
        var codes = (await registry.GetAllAsync(ct)).Select(c => c.Code).ToList();
        return new MonitorRead(true, read.Monitors, null, codes, read);
    }

    /// <summary>Last tasks of each client Semaphore project (project of the record, otherwise that of the Integrations).</summary>
    private async Task<SemaphoreTasks> ReadSemaphoreTasksAsync(IReadOnlyList<ClientDto> clients, CancellationToken ct)
    {
        if (!await semaphore.IsConfiguredAsync(ct))
            return new SemaphoreTasks(false, null, new Dictionary<int, IReadOnlyList<SemaphoreTaskDto>>(), null);
        var defaultProject = await semaphore.GetDefaultProjectIdAsync(ct);
        var projects = clients.Select(c => c.SemaphoreProjectId ?? defaultProject).OfType<int>().Distinct().ToList();
        var byProject = new Dictionary<int, IReadOnlyList<SemaphoreTaskDto>>();
        string? error = null;
        foreach (var project in projects)
        {
            try
            {
                byProject[project] = await state.GetSemaphoreTasksAsync(project, ct);
            }
            catch (ApiException ex)
            {
                error = string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_SemaphoreUnreadable, ex.Message);
            }
        }

        return new SemaphoreTasks(true, defaultProject, byProject, error);
    }

    // =========================================================================================== Historique

    // Short detail (the essentials), the rest on hover; line of a VM: its name, the detail and the task on hover.
    /// <summary>Creation date in Proxmox of each VM that has one (meta ctime); an unreadable VM has none (all its audit remains).</summary>
    private async Task<IReadOnlyDictionary<int, DateTimeOffset>> CreatedAtAsync(string datacenterId, IReadOnlyList<int> vmIds, CancellationToken ct)
    {
        var read = await BoundedParallel.MapAsync(vmIds, ParallelReads, async id =>
        {
            try
            {
                return (Id: id, At: await guests.GetCreatedAtAsync(datacenterId, id, ct));
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Création de la VM {VmId} illisible : tout son audit reste ({Message})", id, ex.Message);
                return (Id: id, At: (DateTimeOffset?)null);
            }
        }, ct);
        return read.Where(r => r.At is not null).ToDictionary(r => r.Id, r => r.At!.Value);
    }

    private static ClientHistoryEntryDto AuditEntry(AuditEntryDto entry, string automatic)
    {
        var vmLine = entry.EntityType is not (AuditEntityTypes.Client or AuditEntityTypes.Security);
        return new ClientHistoryEntryDto
        {
            At = entry.Timestamp,
            Source = ClientHistorySource.Audit,
            Title = ClientRules.ActionTitle(entry.Action, entry.Success),
            Detail = vmLine ? entry.EntityName ?? entry.EntityId : ClientHistoryLines.Short(entry.Details),
            Hint = Lines(vmLine ? $"{entry.EntityName} ({entry.EntityId})" : null, entry.Details, entry.Upid),
            User = PersonNames.Display(entry.UserEmail, automatic),
            Automatic = string.IsNullOrWhiteSpace(entry.UserEmail) || PersonNames.IsAutomatic(entry.UserEmail, automatic),
            // Task launched and not finished yet: unknown outcome; otherwise the success of the entry (carried over at the end of the task).
            Success = entry.TaskStatus == nameof(TaskState.Running) ? null : entry.Success,
            Status = entry.TaskStatus,
            VmId = ClientRules.AuditVmId(entry),
            Upid = entry.Upid
        };
    }

    private static ClientHistoryEntryDto ProxmoxEntry(TaskDto task, IReadOnlyDictionary<int, string> names, string automatic)
    {
        var vmId = int.TryParse(task.TargetId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : (int?)null;
        return new ClientHistoryEntryDto
        {
            At = task.StartedAt,
            Source = ClientHistorySource.Proxmox,
            Title = TaskDisplay.Title(task),
            Detail = vmId is { } v && names.TryGetValue(v, out var name) ? name : task.TargetName ?? task.TargetId,
            Hint = Lines(vmId is { } vm ? $"VM {vm.ToString(CultureInfo.InvariantCulture)}" : null, task.ExitStatus, task.Upid),
            User = task.RequestedBy is { } by ? PersonNames.Display(by, automatic)
                : PersonNames.IsAutomatic(task.ProxmoxUser, automatic) ? Messages.Person_Automatic : PersonNames.ProxmoxUser(task.ProxmoxUser),
            Automatic = task.RequestedBy is null,
            Success = task.State switch
            {
                TaskState.Running => null,
                _ => TaskExitRules.Succeeded(task.State, task.ExitStatus)
            },
            Status = task.ExitStatus,
            VmId = vmId,
            Upid = task.Upid
        };
    }

    /// <summary>Task launched from the application: a single line, in the person's name, with its outcome and duration.</summary>
    private static ClientHistoryEntryDto RunEntry(ClientRunRow run, DateTimeOffset now) => new()
    {
        At = run.StartedAt,
        Source = ClientHistorySource.Semaphore,
        Title = run.Label,
        Detail = ClientHistoryLines.Outcome(run.Status, run.StartedAt, run.EndedAt, now),
        Hint = Lines(run.LaunchUnknown ? null : string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_History_SemaphoreTaskFromApp, run.TaskId),
            ClientOperationRules.DisplayLine(run.Values), run.Reason, run.Message),
        User = PersonNames.Display(run.UserEmail),
        Success = run.Status switch
        {
            SemaphoreTaskStatus.Success => true,
            SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped => false,
            SemaphoreTaskStatus.Unknown when run.EndedAt is not null => false,
            _ => null
        },
        Status = ConnectorText.TaskStatus(run.Status),
        SemaphoreTaskId = run.LaunchUnknown ? null : run.TaskId
    };

    private static ClientHistoryEntryDto SemaphoreEntry(SemaphoreTaskDto task, string automatic, DateTimeOffset now) => new()
    {
        At = ClientRules.At(task),
        Source = ClientHistorySource.Semaphore,
        Title = task.TemplateName ?? string.Format(CultureInfo.CurrentCulture, Messages.Clients_History_SemaphoreTemplate, task.TemplateId),
        Detail = ClientHistoryLines.Outcome(task.Status, task.Start ?? task.Created, task.End, now),
        Hint = Lines(string.Format(CultureInfo.CurrentCulture, Messages.Clients_History_SemaphoreTask, task.Id), task.Message),
        User = PersonNames.Display(task.User, automatic),
        Automatic = string.IsNullOrWhiteSpace(task.User) || PersonNames.IsAutomatic(task.User, automatic),
        Success = task.Status switch
        {
            SemaphoreTaskStatus.Success => true,
            SemaphoreTaskStatus.Error or SemaphoreTaskStatus.Stopped => false,
            _ => null
        },
        Status = ConnectorText.TaskStatus(task.Status),
        SemaphoreTaskId = task.Id
    };

    // Tooltip: the filled-in texts, one per line; null if there are none.
    private static string? Lines(params string?[] texts) =>
        texts.Where(t => !string.IsNullOrWhiteSpace(t)).ToList() is { Count: > 0 } lines ? string.Join(Environment.NewLine, lines) : null;

    // =========================================================================================== Refus

    /// <summary>
    ///     Refusal of an operation on a client (recorded as a denied access): the VM is not in the client's pool, or the function is missing
    ///     on the client or on the VM.
    /// </summary>
    private async Task<ApiException> DeniedAsync(AppUser user, ClientDto client, string function, int? vmId, bool notInClient = false,
        string? guestName = null)
    {
        var label = FunctionCatalog.Find(function)?.Label ?? function;
        var message = notInClient
            ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_VmNotInClient, vmId, client.Name)
            : string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionDenied, label,
                guestName is null
                    ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_Scope_Client, client.Name)
                    : string.Format(CultureInfo.CurrentCulture, Messages.Roles_Scope_Guest, guestName));
        return await DeniedAsync(user, client, vmId, message);
    }

    /// <summary>Refusal of an operation on a client, with its reason: recorded as a denied access ("client:acme" or "client:acme/5001").</summary>
    private async Task<ApiException> DeniedAsync(AppUser user, ClientDto client, int? vmId, string message)
    {
        await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, $"client:{client.Code}" + (vmId is { } id ? $"/{id}" : ""),
            new AuditContext { EntityName = client.Name, Success = false, Detail = $"HTTP 403 — {message}" });
        return ApiException.Forbidden(message);
    }

    private static ApiException NotFound(string code) =>
        ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotFound, code));

    private static string ActionLabel(PowerAction action) => action switch
    {
        PowerAction.Start => Messages.Clients_Power_Start,
        PowerAction.Reboot => Messages.Clients_Power_Reboot,
        _ => Messages.Clients_Power_Shutdown
    };

    private sealed record DatacenterState(
        string DatacenterId,
        DatacenterRecord? Datacenter,
        IReadOnlyList<GuestSummary> Guests,
        IReadOnlyDictionary<int, ClientBackupDto>? Backups,
        string? Error,
        IReadOnlyList<string> Notes)
    {
        /// <summary>Pools of the datacenter (null: not read, nothing is said about an absent pool).</summary>
        public IReadOnlyList<string>? Pools { get; init; }
    }

    private sealed record ClientContext(ClientView View, IReadOnlyList<ClientVmDto> Vms, IReadOnlyDictionary<int, string?> HaStates, bool BackupsKnown)
    {
        /// <summary>Client's pool absent from its datacenter, at the head of the alerts.</summary>
        public ClientAlertDto? PoolMissing { get; init; }

        /// <summary>Names of all the VMs of the pool, including those the caller does not see: a VM whose name extends that of an allowed VM does not
        /// take its connections.</summary>
        public IReadOnlyList<string> PoolVmNames { get; init; } = [];
    }

    /// <summary>Probes read, with the codes of all clients (a probe "acme-lyon-db" does not belong to "acme").</summary>
    private sealed record MonitorRead(bool Configured, IReadOnlyList<UptimeMonitorDto>? Monitors, string? Error, IReadOnlyList<string>? Codes = null, ProbeRead? Read = null);

    private sealed record SemaphoreTasks(bool Configured, int? DefaultProject, IReadOnlyDictionary<int, IReadOnlyList<SemaphoreTaskDto>> ByProject, string? Error);
}
