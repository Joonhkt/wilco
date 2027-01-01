using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Services;

/// <summary>
///     Client checks (client management, beta): VPN, application services (Uptime Kuma), certificate and DNS, firewall rules
///     compared to the model, Semaphore configuration compared to the model, version, backups, VM disks, "Client network" block,
///     contacts and maintenance window. Everything is read in the background (<see cref="ClientChecksScheduler" />) and kept in memory: the
///     page only
///     shows that reading. "Check" launches the Semaphore templates of the VPN and of the rules ("Operate the clients" on the whole client,
///     datacenter armed, audited on success as on failure), then reads the client again.
/// </summary>
public interface IClientChecksService
{
    /// <summary>Checks read for the client ("See the clients" on the whole client); not read yet: the reading is requested (Pending).</summary>
    Task<ClientChecksDto> GetAsync(string code, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Launches the verification (Semaphore templates) then reads the client again.</summary>
    Task<ClientChecksDto> CheckAsync(string code, ClientCheckScope scope, AppUser user, EffectiveAccessDto access, CancellationToken ct);

    /// <summary>Summary of the checks read for each client (home), by code.</summary>
    IReadOnlyDictionary<string, ClientCheckSummaryDto> Summaries();

    /// <summary>Reads all active clients again (background reading); number of clients read.</summary>
    Task<int> RefreshAllAsync(CancellationToken ct);

    /// <summary>Reads a client again, active or not (reading requested by a page, end of a launched verification).</summary>
    Task RefreshAsync(string code, CancellationToken ct);

    /// <summary>Reads again the status of the verification tasks launched from the application; when they end, reads their client again.</summary>
    Task<int> WatchLaunchedAsync(CancellationToken ct);
}

/// <summary>Checks read, in memory, reading requests and launched verification tasks waiting for their end.</summary>
internal sealed class ClientChecksStore
{
    private readonly ConcurrentDictionary<string, ClientChecksDto> _Checks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string User, DateTimeOffset At)> _Checked = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Code, int Project, int Task, int Template), byte> _Watched = new();
    private readonly ConcurrentDictionary<string, byte> _Requested = new(StringComparer.Ordinal);
    private readonly Channel<string> _Requests = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    public ChannelReader<string> Requests => _Requests.Reader;

    public ClientChecksDto? Get(string code) => _Checks.GetValueOrDefault(code);

    public IReadOnlyDictionary<string, ClientChecksDto> All => _Checks;

    private readonly ConcurrentDictionary<string, ClientCheckTexts> _Texts = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, int> _Generations = new(StringComparer.Ordinal);
    private readonly Lock _Writing = new();

    /// <summary>To note before reading a client: what a reading started before a <see cref="Forget" /> brings back is not kept.</summary>
    public int Generation(string code) => _Generations.GetValueOrDefault(code);

    /// <summary><see cref="Generation" /> of every client, to note before reading the registry.</summary>
    public IReadOnlyDictionary<string, int> Generations() => new Dictionary<string, int>(_Generations, StringComparer.Ordinal);

    /// <summary>Keeps the client's checks and the messages of their reading in each language, with the first appearance of its problems.</summary>
    /// <param name="checks">Checks read.</param>
    /// <param name="texts">Their messages in each language.</param>
    /// <param name="facts">Values of the client's Semaphore environment.</param>
    /// <param name="seen">First appearance of each problem.</param>
    /// <param name="generation"><see cref="Generation" /> noted before the reading; null: kept in any case.</param>
    public void Set(ClientChecksDto checks, ClientCheckTexts? texts = null, ClientEnvironmentFacts? facts = null, IReadOnlyDictionary<string, DateTimeOffset>? seen = null,
        int? generation = null)
    {
        lock (_Writing)
        {
            if (generation is { } noted && noted != Generation(checks.Code))
                return;
            _Checks[checks.Code] = checks;
            _Texts[checks.Code] = texts ?? new ClientCheckTexts();
            if (facts is not null)
                _Environment[checks.Code] = facts;
            if (seen is not null)
                _Seen[checks.Code] = seen;
        }
    }

    /// <summary>The checks with their messages in the given language (written in French at reading time).</summary>
    public ClientChecksDto InLanguage(ClientChecksDto checks, string language) =>
        _Texts.TryGetValue(checks.Code, out var texts) ? texts.InLanguage(checks, language) : checks;

    /// <summary>Forgets the clients removed from the registry, disabled or destroyed.</summary>
    public void Keep(IReadOnlySet<string> codes)
    {
        foreach (var code in _Checks.Keys.Where(c => !codes.Contains(c)))
        {
            _Checks.TryRemove(code, out _);
            _Texts.TryRemove(code, out _);
        }
    }

    /// <summary>Forgets everything kept about a client (page deleted): a page recreated under the same code starts from scratch.</summary>
    public void Forget(string code)
    {
        lock (_Writing)
        {
            _Generations.AddOrUpdate(code, 1, (_, generation) => generation + 1);
            _Checks.TryRemove(code, out _);
            _Texts.TryRemove(code, out _);
            _Checked.TryRemove(code, out _);
            _Seen.TryRemove(code, out _);
            _Environment.TryRemove(code, out _);
            _Requested.TryRemove(code, out _);
        }
    }

    /// <summary>Requests the reading of a client (only one pending request per client).</summary>
    public void Request(string code)
    {
        if (_Requested.TryAdd(code, 0))
            _Requests.Writer.TryWrite(code);
    }

    public void Served(string code) => _Requested.TryRemove(code, out _);

    public void Watch(string code, int project, int task, int template) => _Watched[(code, project, task, template)] = 0;

    public void Unwatch((string Code, int Project, int Task, int Template) key) => _Watched.TryRemove(key, out _);

    public IReadOnlyList<(string Code, int Project, int Task, int Template)> Watched => [.. _Watched.Keys];

    public void MarkChecked(string code, string user, DateTimeOffset at) => _Checked[code] = (user, at);

    public (string User, DateTimeOffset At)? CheckedBy(string code) => _Checked.TryGetValue(code, out var value) ? value : null;

    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, DateTimeOffset>> _Seen = new(StringComparer.Ordinal);

    /// <summary>First appearance of each problem of the client (red banner: "for 12 min").</summary>
    public IReadOnlyDictionary<string, DateTimeOffset> Seen(string code) =>
        _Seen.TryGetValue(code, out var seen) ? seen : new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, ClientEnvironmentFacts> _Environment = new(StringComparer.Ordinal);

    /// <summary>
    ///     Values of the client's Semaphore environment at the last reading (window, contacts, version): the fallback when the registry record
    ///     does not give them. Kept apart so that the registry record, read again at each display, takes over at once.
    /// </summary>
    public ClientEnvironmentFacts Environment(string code) => _Environment.GetValueOrDefault(code) ?? ClientEnvironmentFacts.None;
}

/// <summary>Maintenance window, contacts and application version read from a client's Semaphore environment (null: absent).</summary>
internal sealed record ClientEnvironmentFacts(string? Window, string? Contact, string? Version)
{
    public static readonly ClientEnvironmentFacts None = new(null, null, null);
}

internal sealed class ClientChecksService(
    IClientRegistry registry,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IProxmoxClientFactory proxmox,
    IClientState state,
    ISemaphoreClient semaphore,
    IProbeSourceService probeSource,
    IClientVpnReader vpnReader,
    ClientCheckTasks tasks,
    IHostAddressResolver dns,
    IArmingService arming,
    IAuditService audit,
    ISettingsService settings,
    ClientChecksStore store,
    IDbContextFactory<WilcoDbContext> contexts,
    IClientLocks locks,
    ClientSequenceStore sequences,
    TimeProvider time,
    ILogger<ClientChecksService> logger) : IClientChecksService
{
    private const string CodeVariable = "client_code";

    // =========================================================================================== Reading by the page

    public async Task<ClientChecksDto> GetAsync(string code, EffectiveAccessDto access, CancellationToken ct)
    {
        var client = await FindAsync(code, access, ct);
        var canCheck = CanCheck(client, access, await datacenters.GetAsync(client.DatacenterId, ct));
        if (store.Get(client.Code) is { } checks)
            return Personal(WithRegistry(store.InLanguage(checks, HealthTexts.Current), client, store.Environment(client.Code)), canCheck);
        store.Request(client.Code);
        return new ClientChecksDto { Code = client.Code, Pending = true, CanCheck = canCheck };
    }

    public IReadOnlyDictionary<string, ClientCheckSummaryDto> Summaries() =>
        // Version: that of the environment read; the record, read again by the caller, takes precedence (never an old value of the kept record).
        store.All.ToDictionary(c => c.Key, c => ClientCheckRules.Summary(c.Value, time.GetLocalNow().DateTime) with { InstalledVersion = store.Environment(c.Key).Version },
            StringComparer.Ordinal);

    // =========================================================================================== Check

    public async Task<ClientChecksDto> CheckAsync(string code, ClientCheckScope scope, AppUser user, EffectiveAccessDto access, CancellationToken ct)
    {
        ClientDto client;
        try
        {
            client = await FindAsync(code, access, ct);
        }
        catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, "client:" + code, new AuditContext
            {
                Success = false, Detail = "HTTP 404 — " + AuditDetail.Of(nameof(Messages.AuditText_Client_Http404Check), ex.Message)
            });
            throw;
        }

        if (!ClientRules.CoversClient(access.Grants, Capabilities.ClientsOperate, client))
        {
            var label = FunctionCatalog.Find(Capabilities.ClientsOperate)?.Label ?? Capabilities.ClientsOperate;
            var message = string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionDenied, label,
                string.Format(CultureInfo.CurrentCulture, Messages.Clients_Scope_Client, client.Name));
            await audit.LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, "client:" + client.Code,
                new AuditContext { EntityName = client.Name, Success = false, Detail = $"HTTP 403 — {message}" });
            throw ApiException.Forbidden(message);
        }

        var datacenter = await datacenters.GetAsync(client.DatacenterId, ct)
                         ?? throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_NotFound, client.DatacenterId));
        var what = Scope(scope);
        if (client.IsDestroyed)
            throw await RefusedAsync(user, client, datacenter, what, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_Destroyed, client.Name)));
        if (!IsClientDatacenter(datacenter))
            throw await RefusedAsync(user, client, datacenter, what,
                ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotClientDatacenter, datacenter.Name)));
        if (!await semaphore.IsConfiguredAsync(ct))
            throw await RefusedAsync(user, client, datacenter, what, ApiException.ConnectorNotConfigured(Messages.ClientChecks_SemaphoreNotConfigured));
        if (await tasks.ProjectAsync(client, ct) is not { } project)
            throw await RefusedAsync(user, client, datacenter, what, ApiException.Validation(Messages.Clients_Semaphore_NoProject));
        if (client.SemaphoreEnvironmentId is not { } environment)
            throw await RefusedAsync(user, client, datacenter, what,
                ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.ClientOps_Error_NoEnvironment, client.Name)));

        // As for the other actions: the client's datacenter must be armed for the caller (a test datacenter is armed by default).
        if (!arming.IsArmed(user.ArmingId, datacenter))
            throw await RefusedAsync(user, client, datacenter, what,
                ApiException.Locked(string.Format(CultureInfo.CurrentCulture, Messages.Error_Datacenter_Locked, datacenter.Name), datacenter.Name));

        // Reserved for the time of the launch (two clicks in the same second: a single verification); operation in progress on the client (restart,
        // sequence, Proxmox task): nothing else until it ends.
        using var reservation = sequences.TryReserve(client.Code) ?? throw await RefusedAsync(user, client, datacenter, what,
            ClientLocks.Refusal(client, new ClientLockDto { Title = Messages.ClientLock_Launching }));
        if (await locks.FindAsync(client, datacenter, ct) is { } running)
            throw await RefusedAsync(user, client, datacenter, what, ClientLocks.Refusal(client, running));

        var templates = new List<(SettingDefinition Setting, SemaphoreTemplateDto Template)>();
        foreach (var setting in Templates(scope))
        {
            if (await tasks.TemplateAsync(project, setting, ct) is { } template)
                templates.Add((setting, template));
            else if (scope != ClientCheckScope.All)
                throw await RefusedAsync(user, client, datacenter, what, ApiException.Validation(ClientCheckMessages.TemplateMissing(setting, project)));
        }

        var launched = new List<string>();
        var variables = JsonSerializer.Serialize(new Dictionary<string, string> { [CodeVariable] = client.Code });
        foreach (var (_, template) in templates)
        {
            SemaphoreTaskDto task;
            try
            {
                task = await semaphore.StartTaskAsync(project, template.Id, environment, variables, ct);
            }
            catch (OperationCanceledException) when (launched.Count > 0)
            {
                // Request cut between two launches: the first template is already running (and watched), we keep its trace before rethrowing the cancellation.
                store.MarkChecked(client.Code, user.Email, time.GetUtcNow());
                await audit.LogAsync(user, AuditActions.ClientCheck, AuditEntityTypes.Client, client.Code, new AuditContext
                {
                    EntityName = client.Name, Datacenter = datacenter,
                    Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_CheckLaunched), what, ObjectList.Block(launched))
                });
                throw;
            }
            catch (ApiException ex)
            {
                // Without a clear answer, the task may be running: the tasks of the template are read again at the next reading.
                var unknown = ex is SemaphoreLaunchUnknownException;
                if (unknown)
                    tasks.Forget(project, template.Id);
                await audit.LogAsync(user, AuditActions.ClientCheck, AuditEntityTypes.Client, client.Code, new AuditContext
                {
                    EntityName = client.Name, Datacenter = datacenter, Success = false,
                    Detail = (unknown
                                 ? AuditDetail.Of(nameof(Messages.AuditText_Client_RunUnknown), what, template.Name, ex.Message)
                                 : AuditDetail.Of(nameof(Messages.AuditText_Client_CheckNotLaunched), what, template.Name, ex.Message))
                             + (launched.Count == 0 ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Client_CheckAlready), ObjectList.Block(launched)))
                });
                throw;
            }

            tasks.Forget(project, template.Id);
            store.Watch(client.Code, project, task.Id, template.Id);
            launched.Add(string.Create(CultureInfo.InvariantCulture, $"« {template.Name} » (tâche Semaphore {task.Id})"));
        }

        var now = time.GetUtcNow();
        store.MarkChecked(client.Code, user.Email, now);
        await audit.LogAsync(user, AuditActions.ClientCheck, AuditEntityTypes.Client, client.Code, new AuditContext
        {
            EntityName = client.Name, Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_CheckLaunched), what,
                launched.Count == 0 ? (object)(AuditDetail.Verbatim(" ") + AuditDetail.Of(nameof(Messages.AuditText_Client_CheckNone))) : ObjectList.Block(launched))
        });

        var (checks, texts) = await ComputeAsync(client, null, ct);
        return Personal(texts.InLanguage(checks, HealthTexts.Current), CanCheck(client, access, datacenter));
    }

    private static IEnumerable<SettingDefinition> Templates(ClientCheckScope scope) => scope switch
    {
        ClientCheckScope.Vpn => [ClientChecksSettings.VpnTemplate],
        ClientCheckScope.Firewall => [ClientChecksSettings.FirewallTemplate],
        _ => [ClientChecksSettings.VpnTemplate, ClientChecksSettings.FirewallTemplate]
    };

    private static string Scope(ClientCheckScope scope) => scope switch
    {
        ClientCheckScope.Vpn => "Vérification du VPN",
        ClientCheckScope.Firewall => "Lecture des règles du pare-feu",
        _ => "Vérification complète"
    };

    private async Task<ApiException> RefusedAsync(AppUser user, ClientDto client, DatacenterRecord datacenter, string what, ApiException refusal)
    {
        await audit.LogAsync(user, AuditActions.ClientCheck, AuditEntityTypes.Client, client.Code, new AuditContext
        {
            EntityName = client.Name, Datacenter = datacenter, Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_CheckRefused), what, refusal.Message)
        });
        return refusal;
    }

    // =========================================================================================== Lecture de fond

    public async Task<int> RefreshAllAsync(CancellationToken ct)
    {
        // Noted before the registry is read: a client forgotten since then is not put back by this reading.
        var noted = store.Generations();
        var all = await registry.GetAllAsync(ct);
        var active = all.Where(c => c.Active && !c.IsDestroyed).ToList();
        store.Keep(active.Select(c => c.Code).ToHashSet(StringComparer.Ordinal));
        var versions = await KnownVersionsAsync(ct);
        var read = 0;
        foreach (var client in active)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await ComputeAsync(client, versions, ct, noted.GetValueOrDefault(client.Code));
                read++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Contrôles du client {Client} non lus", client.Code);
            }
        }

        return read;
    }

    public async Task RefreshAsync(string code, CancellationToken ct)
    {
        // Client disabled, being deployed or destroyed: outside the background reading, but read on request of their page (otherwise "first
        // reading in progress" without end).
        var noted = store.Generation(code);
        if (await registry.FindAsync(code, ct) is { } client)
            await ComputeAsync(client, null, ct, noted);
    }

    public async Task<int> WatchLaunchedAsync(CancellationToken ct)
    {
        var finished = 0;
        foreach (var watched in store.Watched)
        {
            try
            {
                var task = await semaphore.GetTaskAsync(watched.Project, watched.Task, ct);
                if (!task.IsFinished)
                    continue;
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                logger.LogDebug("Tâche de vérification {Task} du client {Client} introuvable : abandonnée", watched.Task, watched.Code);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Tâche de vérification {Task} du client {Client} illisible pour le moment : {Message}", watched.Task, watched.Code, ex.Message);
                continue;
            }

            store.Unwatch(watched);
            // The template's task list, kept for a minute, still showed this one as running.
            tasks.Forget(watched.Project, watched.Template);
            finished++;
            await RefreshAsync(watched.Code, ct);
        }

        return finished;
    }

    // =========================================================================================== Calcul

    /// <summary>
    ///     All the checks of a client, read then kept (unless its page was deleted in the meantime); an unreadable source gives an "unknown" check with its reason, never an error. The messages
    ///     are written in French, their versions in the other languages beside them (<see cref="ClientCheckTexts" />): the kept reading serves
    ///     everyone, each reads it in their language.
    /// </summary>
    private async Task<(ClientChecksDto Checks, ClientCheckTexts Texts)> ComputeAsync(ClientDto client, IReadOnlyList<string?>? registryVersions, CancellationToken ct,
        int? noted = null)
    {
        var generation = noted ?? store.Generation(client.Code);
        var texts = new ClientCheckTexts();
        var now = time.GetUtcNow();
        var datacenter = await datacenters.GetAsync(client.DatacenterId, ct);
        var vpnTask = vpnReader.ReadAsync(client, texts, ct);
        var environments = await EnvironmentsAsync(client, texts, ct);
        var vms = await VmsAsync(client, datacenter, texts, ct);
        var network = Network(environments.Client, vms.Addresses);
        var monitors = await MonitorsAsync(client, texts, ct);
        var firewall = await FirewallAsync(client, texts, ct);
        // Latest of the channel: same computation as the Lab (registry and Lab environments, configured version), plus the model's version.
        var proposed = AppVersions.Proposed(settings);
        var known = (registryVersions ?? await KnownVersionsAsync(ct))
            .Append(ClientNetworkRules.Text(environments.Model?.ExtraVarsJson, settings.GetText(ClientChecksSettings.VersionVariable))).ToList();
        var facts = new ClientEnvironmentFacts(
            ClientNetworkRules.Text(environments.Client?.ExtraVarsJson, settings.GetText(ClientChecksSettings.MaintenanceWindowVariable)),
            ClientNetworkRules.Text(environments.Client?.ExtraVarsJson, settings.GetText(ClientChecksSettings.ContactsVariable)),
            ClientNetworkRules.Text(environments.Client?.ExtraVarsJson, settings.GetText(ClientChecksSettings.VersionVariable)));
        var installed = client.AppVersion ?? facts.Version;
        var availability = await AvailabilityAsync(client, monitors.Services, ct);
        var checks = new ClientChecksDto
        {
            Code = client.Code,
            ReadAt = now,
            Vpn = await vpnTask,
            Services = monitors.Services,
            Certificate = await CertificateAsync(environments.Client, monitors.Monitors, monitors.Source, network, texts, ct),
            Firewall = firewall,
            Configuration = Configuration(client, environments, texts),
            Version = AppChannels.Parse(settings.GetText(ClientsSettings.Channels)).Version(installed, proposed, known),
            Disks = vms.Disks,
            Backups = vms.Backups,
            RestoreTest = await RestoreTestAsync(client, now, texts, ct),
            Network = network with { Message = environments.Message },
            Maintenance = Maintenance(TextRules.NullIfBlank(client.MaintenanceWindow) ?? facts.Window, TextRules.NullIfBlank(client.Contact) ?? facts.Contact, TextRules.NullIfBlank(client.Notes)),
            VpnTemplateFound = await TemplateFoundAsync(client, ClientChecksSettings.VpnTemplate, ct),
            FirewallTemplateFound = await TemplateFoundAsync(client, ClientChecksSettings.FirewallTemplate, ct),
            AppUrl = ClientOperatorRules.AppUrl(ClientNetworkRules.Text(environments.Client?.ExtraVarsJson, settings.GetText(ClientChecksSettings.UrlVariable))),
            Units = ClientNetworkRules.Text(environments.Client?.ExtraVarsJson, settings.GetText(ClientsOperatorSettings.UnitsVariable)),
            Availability = availability
        };
        var (problems, seen) = ClientOperatorRules.Date(ClientOperatorRules.Problems(checks), store.Seen(client.Code), now);
        checks = checks with { Lines = ClientCheckRules.Lines(checks), Problems = problems };
        store.Set(checks, texts, facts, seen, generation);
        return (checks, texts);
    }

    /// <summary>
    ///     Availability per day: keeps the 24-hour availability of each service for today (the last reading of the day wins), deletes
    ///     days that are too old, then returns one bar per day. Unreadable database: the current reading alone, without blocking the checks.
    /// </summary>
    private async Task<IReadOnlyList<ClientServiceAvailabilityDto>> AvailabilityAsync(ClientDto client, ClientServicesDto services, CancellationToken ct)
    {
        var days = (int)settings.GetInteger(ClientsOperatorSettings.AvailabilityDays);
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var first = today.AddDays(1 - days);
        try
        {
            return await AvailabilityDaysAsync(client, services, today, days, first, now, ct);
        }
        catch (Exception ex) when (UniqueViolation.Is(ex))
        {
            // Two readings of the first pass of the day: the other wrote the row before us, ours updates it.
            try
            {
                return await AvailabilityDaysAsync(client, services, today, days, first, now, ct);
            }
            catch (DbUpdateException retry)
            {
                logger.LogWarning(retry, "Disponibilité par jour du client {Client} non gardée", client.Code);
                return ClientAvailability.Build(services.Services, [], today, days);
            }
        }
        catch (DbUpdateException ex)
        {
            logger.LogWarning(ex, "Disponibilité par jour du client {Client} non gardée", client.Code);
            return ClientAvailability.Build(services.Services, [], today, days);
        }
    }

    private async Task<IReadOnlyList<ClientServiceAvailabilityDto>> AvailabilityDaysAsync(ClientDto client, ClientServicesDto services, DateOnly today, int days,
        DateOnly first, DateTimeOffset now, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        foreach (var service in services.Services.Where(s => s.Uptime24h is not null))
        {
            var row = await db.ClientServiceDays.FindAsync([client.Code, service.MonitorId, today], ct);
            if (row is null)
                db.ClientServiceDays.Add(new ClientServiceDayRow { ClientCode = client.Code, MonitorId = service.MonitorId, Day = today, Uptime = service.Uptime24h!.Value, ReadAt = now });
            else
                (row.Uptime, row.ReadAt) = (service.Uptime24h!.Value, now);
        }

        await db.SaveChangesAsync(ct);
        // Before deleting a day, add it to the average of its month: neither lost nor counted twice.
        var monthCount = (int)settings.GetInteger(ClientsOperatorSettings.AvailabilityMonths);
        var firstMonth = ClientAvailability.MonthOf(today).AddMonths(1 - monthCount);
        await ClientAvailabilityFolder.FoldAndPurgeAsync(contexts, client.Code, first, firstMonth, ct);

        var rows = await db.ClientServiceDays.AsNoTracking().Where(r => r.ClientCode == client.Code && r.Day >= first)
            .Select(r => new ClientUptimeDay(r.MonitorId, r.Day, r.Uptime)).ToListAsync(ct);
        var months = await db.ClientServiceMonths.AsNoTracking().Where(r => r.ClientCode == client.Code && r.Month >= firstMonth)
            .Select(r => new ClientUptimeMonth(r.MonitorId, r.Month, r.Sum, r.Count)).ToListAsync(ct);
        return ClientAvailability.WithMonths(ClientAvailability.Build(services.Services, rows, today, days), months, rows, today, monthCount);
    }

    private sealed record Environments(SemaphoreEnvironmentDto? Client, SemaphoreEnvironmentDto? Model, string? ModelName, string? Message, bool NotConfigured = false);

    private async Task<Environments> EnvironmentsAsync(ClientDto client, ClientCheckTexts texts, CancellationToken ct)
    {
        var modelName = TextRules.NullIfBlank(settings.GetText(ClientChecksSettings.ModelEnvironment));
        try
        {
            if (!await semaphore.IsConfiguredAsync(ct))
                return new Environments(null, null, modelName, null, true); // said once at the top of the page
            if (await tasks.ProjectAsync(client, ct) is not { } project)
                return new Environments(null, null, modelName, texts.Say(new LocalText(() => Messages.Clients_Semaphore_NoProject)));
            var all = await tasks.EnvironmentsAsync(project, ct);
            var mine = client.SemaphoreEnvironmentId is { } id ? all.FirstOrDefault(e => e.Id == id) : all.FirstOrDefault(e => e.Name == client.Code);
            var model = modelName is null ? null : all.FirstOrDefault(e => string.Equals(e.Name, modelName, StringComparison.OrdinalIgnoreCase));
            var message = mine is null ? texts.Say(LocalText.Format(() => Messages.ClientOps_Error_NoEnvironment, client.Name))
                : model is null && modelName is not null ? texts.Say(LocalText.Format(() => Messages.ClientChecks_ModelNotFound, modelName, project))
                : null;
            return new Environments(mine, model, modelName, message);
        }
        catch (ApiException ex)
        {
            return new Environments(null, null, modelName, texts.Say(LocalText.Format(() => Messages.ClientChecks_SemaphoreUnreadable, ex.Message)));
        }
    }

    private sealed record VmFacts(IReadOnlyList<ClientVmAddressDto> Addresses, ClientDisksDto Disks, ClientBackupsDto Backups);

    /// <summary>VMs of the pool: addresses and volumes (QEMU agent of running VMs), last backup of each one.</summary>
    private async Task<VmFacts> VmsAsync(ClientDto client, DatacenterRecord? datacenter, ClientCheckTexts texts, CancellationToken ct)
    {
        var warning = (int)settings.GetInteger(ClientChecksSettings.DiskWarningPercent);
        var critical = (int)settings.GetInteger(ClientChecksSettings.DiskCriticalPercent);
        var maxAge = (int)settings.GetInteger(HealthSettings.BackupMaxAgeDays);
        var emptyDisks = new ClientDisksDto { WarningPercent = warning, CriticalPercent = critical };
        if (datacenter is null)
        {
            var missing = texts.Say(LocalText.Format(() => Messages.Error_Datacenter_NotFound, client.DatacenterId));
            return new VmFacts([], emptyDisks, new ClientBackupsDto { MaxAgeDays = maxAge, Message = missing });
        }

        IReadOnlyList<GuestSummary> pool;
        try
        {
            pool = ClientRules.PoolGuests(await inventory.GetGuestsAsync(datacenter, ct), client);
        }
        catch (ApiException ex)
        {
            var error = texts.Say(LocalText.Format(() => Messages.Clients_Error_DatacenterUnreadable, datacenter.Name, ex.Message));
            return new VmFacts([], emptyDisks, new ClientBackupsDto { MaxAgeDays = maxAge, Message = error });
        }

        IReadOnlyDictionary<int, ClientBackupDto>? backups = null;
        ILookup<int, BackupCopyDto>? copies = null;
        string? backupError = null;
        try
        {
            backups = await state.GetBackupsAsync(datacenter, ct);
            // Same cached reading as the previous line: no new reading on the Proxmox side.
            copies = (await state.GetCopiesAsync(datacenter, false, ct))?.ToLookup(c => c.VmId);
        }
        catch (ApiException ex)
        {
            backupError = texts.Say(LocalText.Format(() => Messages.Clients_Error_BackupsUnreadable, datacenter.Name, ex.Message));
        }

        var reader = proxmox.CreateReader(datacenter);
        var timeout = settings.AgentTimeout();
        var agent = await Task.WhenAll(pool.Where(g => g is { IsRunning: true, Type: GuestType.Qemu }).Select(async guest =>
        {
            var path = $"nodes/{guest.Node}/qemu/{guest.VmId.ToString(CultureInfo.InvariantCulture)}/agent";
            try
            {
                var ips = GuestIpParser.FromAgent(await reader.GetAsync<JsonElement>($"{path}/network-get-interfaces", null, timeout, ct));
                IReadOnlyList<GuestFileSystem> volumes;
                try
                {
                    volumes = GuestFsParser.FromAgent(await reader.GetAsync<JsonElement>($"{path}/get-fsinfo", null, timeout, ct));
                }
                catch (ApiException ex)
                {
                    logger.LogDebug("Volumes de la VM {VmId} illisibles : {Message}", guest.VmId, ex.Message);
                    volumes = [];
                }

                return (Guest: guest, Ips: ips, Volumes: volumes, Read: true);
            }
            catch (ApiException ex)
            {
                logger.LogDebug("Agent QEMU de la VM {VmId} sans réponse : {Message}", guest.VmId, ex.Message);
                return (Guest: guest, Ips: (IReadOnlyList<string>)[], Volumes: (IReadOnlyList<GuestFileSystem>)[], Read: false);
            }
        }));

        var disks = agent.SelectMany(a => a.Volumes.Select(v =>
        {
            var disk = new ClientDiskDto { DatacenterId = a.Guest.DatacenterId, VmId = a.Guest.VmId, VmName = a.Guest.Name, Mount = v.Mount, FileSystem = v.Type, TotalBytes = v.TotalBytes, UsedBytes = v.UsedBytes };
            return disk with { Level = ClientCheckRules.DiskLevel(disk.Fraction, warning, critical) };
        })).ToList();
        var now = time.GetUtcNow();
        var backupLines = pool.Select(g =>
        {
            var vm = ClientRules.Vm(g, backups?.GetValueOrDefault(g.VmId), canOperate: false, applicationTag: settings.GetText(ClientsSettings.ApplicationTag));
            return new ClientBackupLineDto
            {
                VmId = g.VmId, VmName = g.Name, LastBackup = vm.LastBackup?.At, Storage = vm.LastBackup?.Storage, Expected = vm.BackupExpected,
                Level = backups is null ? ClientCheckLevel.Unknown : ClientCheckRules.BackupLevel(vm.BackupExpected, vm.LastBackup?.At, now, maxAge),
                Copies = copies is null ? [] : [.. copies[g.VmId].OrderByDescending(c => c.At).Select(c => new ClientBackupDto { At = c.At, Storage = c.Storage, SizeBytes = c.Size })]
            };
        }).ToList();
        return new VmFacts(
            [.. agent.SelectMany(a => a.Ips.Select(ip => new ClientVmAddressDto(a.Guest.VmId, a.Guest.Name, ip)))],
            emptyDisks with
            {
                Disks = disks, Level = ClientCheckRules.Worst(disks.Select(d => d.Level)),
                Unread = [.. agent.Where(a => !a.Read || a.Volumes.Count == 0).Select(a => a.Guest.Name)]
            },
            new ClientBackupsDto
            {
                Vms = backupLines, MaxAgeDays = maxAge, Message = backupError,
                Level = backups is null ? ClientCheckLevel.Unknown : ClientCheckRules.Worst(backupLines.Select(b => b.Level))
            });
    }

    private ClientNetworkDto Network(SemaphoreEnvironmentDto? environment, IReadOnlyList<ClientVmAddressDto> vmAddresses)
    {
        var json = environment?.ExtraVarsJson;
        return new ClientNetworkDto
        {
            PublicIps = ClientNetworkRules.Entries(json, settings.GetText(ClientChecksSettings.PublicIpsVariable)),
            Nat = ClientNetworkRules.Entries(json, settings.GetText(ClientChecksSettings.NatVariable)),
            Whitelist = ClientNetworkRules.Entries(json, settings.GetText(ClientChecksSettings.WhitelistVariable)),
            VpnPeers = ClientNetworkRules.Entries(json, settings.GetText(ClientChecksSettings.VpnPeersVariable)),
            VmAddresses = vmAddresses
        };
    }

    private sealed record MonitorFacts(IReadOnlyList<UptimeMonitorDto> Monitors, ClientServicesDto Services, ProbeSource Source = ProbeSource.None);

    private async Task<MonitorFacts> MonitorsAsync(ClientDto client, ClientCheckTexts texts, CancellationToken ct)
    {
        try
        {
            var read = await probeSource.ReadAsync(ct);
            if (!read.Configured)
                return new MonitorFacts([], new ClientServicesDto
                {
                    State = ClientConnectorState.NotConfigured, Message = texts.Say(new LocalText(() => ProbeSourceRules.NoProbeMessage(read.Source)))
                });
            if (read.Monitors is null)
                throw ApiException.InvalidState(read.Error ?? "");
            var codes = (await registry.GetAllAsync(ct)).Select(c => c.Code).ToList();
            var monitors = probeSource.OfClient(read, client, codes);
            var uptime30 = monitors.Count == 0 ? new Dictionary<int, double>() : await probeSource.GetUptime30dAsync(read, [.. monitors.Select(m => m.Id)], ct);
            var families = settings.GetText(ClientChecksSettings.ServiceFamilies);
            var services = monitors.Select(m => new ClientServiceDto
            {
                MonitorId = m.Id, Name = m.Name, Family = ClientCheckRules.Family(m.Name, families), Status = m.Status, PingMs = m.PingMs,
                LastDownAt = m.LastDownAt, DownSince = m.DownSince, Uptime24h = m.Uptime24h, Uptime30d = uptime30.TryGetValue(m.Id, out var value) ? value : null, Message = m.Message
            }).ToList();
            return new MonitorFacts(monitors,
                new ClientServicesDto
                {
                    State = ClientConnectorState.Ok, Services = services, Level = ClientCheckRules.ServicesLevel(services),
                    Message = monitors.Count == 0 ? texts.Say(new LocalText(() => ProbeSourceRules.NoProbeMessage(read.Source))) : null
                }, read.Source);
        }
        catch (ApiException ex)
        {
            return new MonitorFacts([], new ClientServicesDto
            {
                State = ClientConnectorState.Unavailable, Message = texts.Say(LocalText.Format(() => Messages.Clients_Error_UptimeUnreadable, ex.Message))
            });
        }
    }

    /// <summary>
    ///     Certificate: nearest expiry among the client's HTTPS probes (Uptime Kuma); domain read from their Semaphore
    ///     environment (otherwise the address of that probe), resolved by the server's DNS and compared with its public IPs and those of its VMs.
    /// </summary>
    private async Task<ClientCertificateDto> CertificateAsync(SemaphoreEnvironmentDto? environment, IReadOnlyList<UptimeMonitorDto> monitors, ProbeSource source,
        ClientNetworkDto network, ClientCheckTexts texts, CancellationToken ct)
    {
        var warning = (int)settings.GetInteger(ClientChecksSettings.CertificateWarningDays);
        var critical = (int)settings.GetInteger(ClientChecksSettings.CertificateCriticalDays);
        var monitor = monitors.Where(m => m.CertExpiryDays is not null).MinBy(m => m.CertExpiryDays);
        var host = ClientNetworkRules.Host(ClientNetworkRules.Text(environment?.ExtraVarsJson, settings.GetText(ClientChecksSettings.UrlVariable)))
                   ?? ClientNetworkRules.Host(monitor?.Url ?? monitors.FirstOrDefault(m => m.Url is not null)?.Url);
        IReadOnlyList<string> addresses = [];
        bool? matches = null;
        string? dnsMessage = null;
        if (host is not null)
        {
            try
            {
                addresses = await dns.ResolveAsync(host, ct);
                var expected = network.PublicIps.Concat(network.Nat).Select(e => e.Value).Concat(network.VmAddresses.Select(a => a.Address)).ToList();
                matches = ClientNetworkRules.DnsMatches(addresses, expected);
                if (expected.Count == 0)
                    dnsMessage = texts.Say(new LocalText(() => Messages.ClientChecks_DnsNothingToCompare));
            }
            catch (SocketException ex)
            {
                dnsMessage = texts.Say(LocalText.Format(() => Messages.ClientChecks_DnsUnresolved, host, ex.Message));
            }
            catch (ArgumentException ex)
            {
                dnsMessage = texts.Say(LocalText.Format(() => Messages.ClientChecks_DnsUnresolved, host, ex.Message));
            }
        }

        return new ClientCertificateDto
        {
            Host = host, DaysLeft = monitor?.CertExpiryDays, Valid = monitor?.CertValid, Monitor = monitor?.Name, DnsAddresses = addresses, DnsMatches = matches,
            DnsMessage = dnsMessage, WarningDays = warning, CriticalDays = critical,
            Level = ClientCheckRules.CertificateLevel(monitor?.CertExpiryDays, monitor?.CertValid, matches, warning, critical),
            Message = monitor is null ? texts.Say(new LocalText(() => ProbeSourceRules.NoCertificateMessage(source))) : null
        };
    }

    private async Task<ClientFirewallDto> FirewallAsync(ClientDto client, ClientCheckTexts texts, CancellationToken ct)
    {
        try
        {
            if (!await semaphore.IsConfiguredAsync(ct))
                return new ClientFirewallDto();
            if (await tasks.ProjectAsync(client, ct) is not { } project)
                return new ClientFirewallDto { Message = texts.Say(new LocalText(() => Messages.Clients_Semaphore_NoProject)) };
            if (await tasks.TemplateAsync(project, ClientChecksSettings.FirewallTemplate, ct) is not { } template)
                return new ClientFirewallDto { Message = texts.Say(ClientCheckMessages.TemplateMissingText(ClientChecksSettings.FirewallTemplate, project)) };
            var (finished, running) = await tasks.LastAsync(project, template.Id, client, ct);
            if (finished is null)
            {
                return new ClientFirewallDto
                {
                    RunningTaskId = running?.Id, Message = texts.Say(LocalText.Format(() => Messages.ClientChecks_NeverChecked, template.Name))
                };
            }

            var rules = ClientFirewallRules.FromOutput(await tasks.OutputAsync(project, finished, ct));
            return rules is null
                ? new ClientFirewallDto
                {
                    CheckedAt = ClientRules.At(finished), TaskId = finished.Id, RunningTaskId = running?.Id, Level = ClientCheckLevel.Unknown,
                    Message = texts.Say(LocalText.Format(() => Messages.ClientChecks_FirewallMarkers, finished.Id))
                }
                : new ClientFirewallDto
                {
                    CheckedAt = ClientRules.At(finished), TaskId = finished.Id, RunningTaskId = running?.Id, Rules = rules, Level = ClientFirewallRules.Level(rules)
                };
        }
        catch (ApiException ex)
        {
            return new ClientFirewallDto { Message = texts.Say(LocalText.Format(() => Messages.ClientChecks_SemaphoreUnreadable, ex.Message)) };
        }
    }

    /// <summary>Last successful restore test: last successful task, for this client, of the configured template (never launched by the
    /// application).</summary>
    private async Task<ClientRestoreTestDto> RestoreTestAsync(ClientDto client, DateTimeOffset now, ClientCheckTexts texts, CancellationToken ct)
    {
        var warning = (int)settings.GetInteger(ClientChecksSettings.RestoreWarningDays);
        try
        {
            if (!await semaphore.IsConfiguredAsync(ct))
                return new ClientRestoreTestDto { WarningDays = warning };
            if (await tasks.ProjectAsync(client, ct) is not { } project)
                return new ClientRestoreTestDto { WarningDays = warning, Message = texts.Say(new LocalText(() => Messages.Clients_Semaphore_NoProject)) };
            if (await tasks.TemplateAsync(project, ClientChecksSettings.RestoreTemplate, ct) is not { } template)
                return new ClientRestoreTestDto { WarningDays = warning, Message = texts.Say(ClientCheckMessages.TemplateMissingText(ClientChecksSettings.RestoreTemplate, project)) };
            return ClientCheckRules.RestoreTest(await tasks.ForClientAsync(project, template.Id, client, ct), now, warning);
        }
        catch (ApiException ex)
        {
            return new ClientRestoreTestDto
            {
                WarningDays = warning, Message = texts.Say(LocalText.Format(() => Messages.ClientChecks_SemaphoreUnreadable, ex.Message))
            };
        }
    }

    private ClientConfigurationDto Configuration(ClientDto client, Environments environments, ClientCheckTexts texts)
    {
        if (environments.Client is null || environments.Model is null)
        {
            return new ClientConfigurationDto
            {
                ModelEnvironment = environments.ModelName, ClientEnvironment = environments.Client?.Name ?? client.SemaphoreEnvironmentName,
                Message = environments.Message ?? (environments.ModelName is null && !environments.NotConfigured ? texts.Say(new LocalText(() => Messages.ClientChecks_ModelNotSet)) : null)
            };
        }

        try
        {
            var (lines, compared) = ConfigDrift.Compare(environments.Model.ExtraVarsJson, environments.Client.ExtraVarsJson,
                settings.GetText(ClientChecksSettings.IgnoredVariables));
            return new ClientConfigurationDto
            {
                ModelEnvironment = environments.Model.Name, ClientEnvironment = environments.Client.Name, Lines = lines, Compared = compared,
                Level = ConfigDrift.Level(lines)
            };
        }
        catch (JsonException ex)
        {
            return new ClientConfigurationDto
            {
                ModelEnvironment = environments.Model.Name, ClientEnvironment = environments.Client.Name,
                Message = texts.Say(LocalText.Format(() => Messages.ClientChecks_ConfigUnreadable, ex.Message))
            };
        }
    }

    /// <summary>
    ///     Checks read in the background, corrected with the registry record as it is now: contact, maintenance window (and "within the
    ///     window" at the current time) and installed version follow a save to the registry or a successful update without waiting for the
    ///     next background reading (fallback: the Semaphore environment of the last reading).
    /// </summary>
    private ClientChecksDto WithRegistry(ClientChecksDto checks, ClientDto client, ClientEnvironmentFacts facts)
    {
        // Followed channel too: an update to another channel compares right away with the latest of that channel.
        // Never the kept version of the last reading: the emptied (or recreated) record does not keep the old value of the record.
        var installed = TextRules.NullIfBlank(client.AppVersion) ?? facts.Version;
        var channel = AppChannels.Parse(settings.GetText(ClientsSettings.Channels)).Of(installed);
        var latest = channel == checks.Version.Channel ? checks.Version.Latest : checks.Version.Channels.FirstOrDefault(c => c.Channel == channel)?.Version ?? checks.Version.Latest;
        var version = ClientCheckRules.Version(installed, latest) with { Channel = channel, Channels = checks.Version.Channels };
        var updated = checks with
        {
            Maintenance = Maintenance(TextRules.NullIfBlank(client.MaintenanceWindow) ?? facts.Window, TextRules.NullIfBlank(client.Contact) ?? facts.Contact, TextRules.NullIfBlank(client.Notes)),
            Version = version
        };
        return updated with { Lines = ClientCheckRules.Lines(updated), Problems = ClientOperatorRules.InLanguage(updated) };
    }

    private ClientMaintenanceDto Maintenance(string? window, string? contact, string? notes)
    {
        var slots = MaintenanceWindow.Parse(window);
        return new ClientMaintenanceDto
        {
            Contact = contact, Notes = notes, Window = window, WindowText = slots is null ? null : MaintenanceWindow.Describe(slots),
            InWindow = slots is null ? null : MaintenanceWindow.IsOpen(slots, time.GetLocalNow().DateTime)
        };
    }

    // =========================================================================================== Droits

    /// <summary>Client seen in full by the caller ("See the clients" on the client, its datacenter or everything); otherwise unknown to them
    /// (404).</summary>
    private async Task<ClientDto> FindAsync(string code, EffectiveAccessDto access, CancellationToken ct) =>
        await registry.FindAsync(code, ct) is { } client && ClientRules.CoversClient(access.Grants, Capabilities.ClientsView, client)
            ? client
            : throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Clients_Error_NotFound, code));

    // Without a Semaphore environment, the verification is refused: no button rather than a click that fails.
    private bool CanCheck(ClientDto client, EffectiveAccessDto access, DatacenterRecord? datacenter) =>
        !client.IsDestroyed && client.SemaphoreEnvironmentId is not null && IsClientDatacenter(datacenter) && ClientRules.CoversClient(access.Grants, Capabilities.ClientsOperate, client);

    private bool IsClientDatacenter(DatacenterRecord? datacenter) =>
        ClientRules.IsClientDatacenter(settings.GetText(ClientsSettings.Datacenters), datacenter?.Name);

    private ClientChecksDto Personal(ClientChecksDto checks, bool canCheck)
    {
        var checkedBy = store.CheckedBy(checks.Code);
        return checks with
        {
            CanCheck = canCheck, CheckedBy = checkedBy?.User, CheckedAt = checkedBy?.At
        };
    }

    /// <summary>Does the parameter's template exist in the client's Semaphore project (otherwise its button is greyed out)?</summary>
    private async Task<bool> TemplateFoundAsync(ClientDto client, SettingDefinition setting, CancellationToken ct)
    {
        try
        {
            return await semaphore.IsConfiguredAsync(ct) && await tasks.ProjectAsync(client, ct) is { } project
                                                         && await tasks.TemplateAsync(project, setting, ct) is not null;
        }
        catch (ApiException)
        {
            return false;
        }
    }

    private async Task<IReadOnlyList<string?>> KnownVersionsAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await AppVersions.KnownAsync(db, ct);
    }
}
