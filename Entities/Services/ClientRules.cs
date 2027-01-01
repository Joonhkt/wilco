using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Entities.Validation;

namespace Entities.Services;

/// <summary>What a person sees of a client: nothing, everything, or a few VMs ("One VM" scope).</summary>
/// <param name="Visible">The client appears (dashboard, page).</param>
/// <param name="Partial">Seen through VMs only: counts and alerts cover only those.</param>
/// <param name="VmIds">VMs of the pool that the person sees.</param>
public sealed record ClientView(bool Visible, bool Partial, IReadOnlySet<int> VmIds)
{
    public static ClientView None { get; } = new(false, false, new HashSet<int>());

    /// <summary>
    ///     Datacenter unreachable and a person who sees the client only through VMs: impossible to know whether one of them is in its pool.
    ///     The client is not shown (that would mean showing every client of the datacenter), but the person is told that the datacenter is not
    ///     answering rather than "Client not found".
    /// </summary>
    public static ClientView Unconfirmed { get; } = new(false, true, new HashSet<int>()) { IsUnconfirmed = true };

    /// <summary>See <see cref="Unconfirmed" />.</summary>
    public bool IsUnconfirmed { get; private init; }
}

/// <summary>
///     Pure core of the Clients area: preview of the pool import, a person's scope on a client, alerts (VM stopped, backup
///     missing or too old as in Health, probe down), matching with the connectors (Semaphore environment, Guacamole
///     group, Uptime Kuma probes), last update, history.
/// </summary>
public static class ClientRules
{
    /// <summary>
    ///     Address of a client page typed with uppercase letters ("/clients/ACME", "/clients/Acmé"): the same address with the code in lowercase,
    ///     encoded as an address (never the decoded code pasted into an encoded address, which changed nothing and looped); null if the code
    ///     is already lowercase. <paramref name="suffix" /> = query and fragment of the original address, kept.
    /// </summary>
    public static string? LowercaseCodeTarget(string code, string suffix)
    {
        var lower = code.ToLowerInvariant();
        return string.Equals(code, lower, StringComparison.Ordinal) ? null : "/clients/" + Uri.EscapeDataString(lower) + suffix;
    }

    /// <summary>Contacts of a client for the search: that of the record and that of its Semaphore environment, without duplicates; null if none.</summary>
    public static string? Contacts(string? registry, string? semaphore)
    {
        var parts = new[] { registry, semaphore }.Select(p => p?.Trim()).Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>Actions offered on a VM from the client page: start, restart, shut down cleanly.</summary>
    public static readonly IReadOnlyList<PowerAction> Actions = [PowerAction.Start, PowerAction.Reboot, PowerAction.Shutdown];

    /// <summary>
    ///     What the client gives over the phone, searched by Ctrl+K without being displayed: the address of its application (in full and its
    ///     host name, "app.citadel.example") and its public IPs, read by the checks; null if no checks were read.
    /// </summary>
    public static string? SearchKeywords(ClientChecksDto? checks)
    {
        if (checks is null)
            return null;
        var words = new List<string>();
        if (checks.AppUrl is { Length: > 0 } url)
        {
            words.Add(url);
            if (Uri.TryCreate(url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url, UriKind.Absolute, out var uri))
                words.Add(uri.Host);
        }

        words.AddRange(checks.Network.PublicIps.Select(e => e.Value));
        return words.Count == 0 ? null : string.Join(' ', words.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Lab pool: never imported as a client.</summary>
    public const string LaboPool = "labo";

    /// <summary>Variable of a Semaphore environment (or task) that carries the client code.</summary>
    public const string CodeVariable = "client_code";

    /// <summary>Variable of the installed version, when the setting is not given (<see cref="ClientChecksSettings.VersionVariable" />).</summary>
    public static string DefaultVersionVariable => ClientChecksSettings.VersionVariable.Default;

    // =========================================================================================== Import

    /// <summary>
    ///     Preview of the import of a datacenter's pools (those of the Proxmox list and those carried by its VMs): each pool becomes a client
    ///     (code = pool in lowercase, company name = pool comment), except the Lab pool (excluded), a pool without VMs (ignored), a pool
    ///     already in the registry (same code, or same pool of the same datacenter) and a name that cannot be used as a code (invalid or reserved),
    ///     with the reason in plain words. Matching with the pool's Semaphore environment (same name, or same <c>client_code</c>) and its wilco
    ///     version, if provided, excluding an environment already attached to a record (two records never write to the same one).
    /// </summary>
    /// <param name="datacenterId">Datacenter of the pools.</param>
    /// <param name="pools">Pools read from Proxmox: identifier and comment.</param>
    /// <param name="guests">VMs of the datacenter (templates not counted).</param>
    /// <param name="known">Registry records.</param>
    /// <param name="environments">Semaphore environments (empty if Semaphore is not configured or unreadable).</param>
    /// <param name="excluded">Pools excluded in addition to "labo" (configured Lab pool).</param>
    /// <param name="versionVariable">Version variable (setting); empty: the default one.</param>
    public static IReadOnlyList<ClientImportItemDto> ImportPreview(string datacenterId, IEnumerable<(string Pool, string? Comment)> pools,
        IEnumerable<GuestSummary> guests, IReadOnlyCollection<ClientDto> known, IReadOnlyCollection<SemaphoreEnvironmentDto> environments,
        IReadOnlyCollection<string>? excluded = null, string? versionVariable = null)
    {
        var comments = pools.Where(p => !string.IsNullOrWhiteSpace(p.Pool)).DistinctBy(p => p.Pool, StringComparer.Ordinal)
            .ToDictionary(p => p.Pool, p => p.Comment, StringComparer.Ordinal);
        var counts = ClientImportRules.PoolCounts(comments.Keys, guests);
        var attached = known.Select(k => k.SemaphoreEnvironmentId).OfType<int>().ToHashSet();
        var candidates = EnvironmentCodes(environments.Where(e => !attached.Contains(e.Id)));
        return counts
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p =>
            {
                var (pool, vmCount) = (p.Key, p.Value);
                var code = pool.ToLowerInvariant();
                var (status, reason) = IsExcludedPool(pool, excluded) ? (ClientImportStatus.Excluded, Messages.ClientImport_Reason_Excluded)
                    : known.Any(k => k.Code == code || (k.DatacenterId == datacenterId && string.Equals(k.Pool, pool, StringComparison.Ordinal)))
                        ? (ClientImportStatus.Known, Messages.ClientImport_Reason_Known)
                    : vmCount == 0 ? (ClientImportStatus.Empty, Messages.ClientImport_Reason_Empty)
                    : ClientImportRules.CodeProblem(code) is { } problem ? problem
                    : ClientValidator.Pool(pool) is not null ? (ClientImportStatus.Invalid, Messages.ClientImport_Reason_InvalidPool)
                    : (ClientImportStatus.New, Messages.ClientImport_Reason_New);
                var environment = Match(candidates, pool);
                return new ClientImportItemDto
                {
                    Pool = pool, Code = code, Name = NameOf(comments.GetValueOrDefault(pool), code), VmCount = vmCount, Status = status, Reason = reason,
                    DatacenterId = datacenterId, SemaphoreEnvironmentId = environment?.Id, SemaphoreEnvironmentName = environment?.Name,
                    AppVersion = environment is null ? null : VersionOf(environment.ExtraVarsJson, versionVariable)
                };
            })
            .ToList();
    }

    /// <summary>
    ///     Lab pool, never a client (neither on import, nor in a record created or edited by hand): "labo", or the configured Lab pool
    ///     on this datacenter (<paramref name="excluded" />). Case-insensitive.
    /// </summary>
    public static bool IsExcludedPool(string pool, IEnumerable<string>? excluded = null) =>
        string.Equals(pool.Trim(), LaboPool, StringComparison.OrdinalIgnoreCase)
        || (excluded ?? []).Any(e => string.Equals(e.Trim(), pool.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Names of the "Client datacenters" setting: separated by commas or semicolons, without the empty ones.</summary>
    public static IReadOnlyList<string> ClientDatacenters(string? setting) =>
        [.. (setting ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    ///     Does the datacenter host clients ("Client datacenters" setting, case-insensitive)? Only its pools enter
    ///     the registry, and the actions of a client's page target only its VMs: an infrastructure or lab datacenter is never one.
    /// </summary>
    public static bool IsClientDatacenter(string? setting, string? datacenterName) =>
        !string.IsNullOrWhiteSpace(datacenterName)
        && ClientDatacenters(setting).Any(n => string.Equals(n, datacenterName.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Suggested company name: the pool comment (first line, 200 characters at most), otherwise the code; the code too if Ansible would
    ///     read the comment as a template.</summary>
    public static string NameOf(string? comment, string code)
    {
        var line = (comment ?? "").Split('\n', 2)[0].Trim();
        if (line.Length > 200)
            line = line[..200].TrimEnd();
        return line.Length >= 2 && ClientOperationRules.TemplateMarker(line) is null ? line : code;
    }

    /// <summary>
    ///     Semaphore environment of a client: the one named after its pool or its code, otherwise the one whose
    ///     <c>client_code</c> variable carries it (case-insensitive), excluding ".regles".
    /// </summary>
    public static SemaphoreEnvironmentDto? MatchEnvironment(IEnumerable<SemaphoreEnvironmentDto> environments, string pool) =>
        Match(EnvironmentCodes(environments), pool);

    /// <summary>Version read from the variables of an environment (configured variable, otherwise <see cref="DefaultVersionVariable" />), if it is valid.</summary>
    public static string? VersionOf(string? json, string? variable = null) => Variable(json, string.IsNullOrWhiteSpace(variable) ? DefaultVersionVariable : variable) is { } version && ClientValidator.Version(version) is null ? version : null;

    // Candidate environments (excluding those starting with ".") and their client_code variable, read only once.
    private static List<(SemaphoreEnvironmentDto Environment, string? Code)> EnvironmentCodes(IEnumerable<SemaphoreEnvironmentDto> environments) =>
        [.. environments.Where(e => !e.Name.StartsWith('.')).Select(e => (e, Variable(e.ExtraVarsJson, CodeVariable)))];

    private static SemaphoreEnvironmentDto? Match(List<(SemaphoreEnvironmentDto Environment, string? Code)> candidates, string pool) =>
        candidates.FirstOrDefault(c => Same(c.Environment.Name, pool)).Environment ?? candidates.FirstOrDefault(c => Same(c.Code, pool)).Environment;

    /// <summary>Text (or number) value of a top-level variable of a JSON object of Semaphore variables, or null.</summary>
    public static string? Variable(string? json, string name)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(name, out var value))
                return null;
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text : null,
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // =========================================================================================== Scope

    /// <summary>Does the function apply to the whole client: everything, its datacenter, or the client itself?</summary>
    public static bool CoversClient(IEnumerable<AccessGrant> grants, string capability, ClientDto client) =>
        AccessRules.Allows(grants, capability, ScopeType.Client, client.Code, client.DatacenterId);

    /// <summary>Does the function apply to this VM of the client: the whole client, or the VM itself ("A VM" scope)?</summary>
    public static bool AllowsVm(IReadOnlyCollection<AccessGrant> grants, string capability, ClientDto client, int vmId) =>
        CoversClient(grants, capability, client)
        || grants.Any(g => g.Capability == capability && g.ScopeType == ScopeType.Vm
                           && string.Equals(g.ScopeId, AccessRules.VmScopeId(client.DatacenterId, vmId), StringComparison.Ordinal));

    /// <summary>
    ///     Can the client be seen, before reading its VMs: "See the clients" on it (or its datacenter, or everything), or on a VM of its
    ///     datacenter (to be confirmed by <see cref="View" /> once its VMs are read). Used to filter the list before any Proxmox read.
    /// </summary>
    public static bool MaySee(IReadOnlyCollection<AccessGrant> grants, ClientDto client) =>
        CoversClient(grants, Constants.Capabilities.ClientsView, client)
        || grants.Any(g => g.Capability == Constants.Capabilities.ClientsView && g.ScopeType == ScopeType.Vm
                           && string.Equals(AccessRules.DatacenterOf(g.ScopeType, g.ScopeId), client.DatacenterId, StringComparison.Ordinal));

    /// <summary>What the person sees of the client, once its VMs are read: everything, a few VMs ("A VM" scope), or nothing.</summary>
    public static ClientView View(IReadOnlyCollection<AccessGrant> grants, ClientDto client, IEnumerable<int> poolVmIds)
    {
        var vmIds = poolVmIds.ToHashSet();
        if (CoversClient(grants, Constants.Capabilities.ClientsView, client))
            return new ClientView(true, false, vmIds);
        var seen = vmIds.Where(id => AllowsVm(grants, Constants.Capabilities.ClientsView, client, id)).ToHashSet();
        return seen.Count > 0 ? new ClientView(true, true, seen) : ClientView.None;
    }

    /// <summary>
    ///     What the person sees of the client when its datacenter does not answer (VMs unknown): the client, without VMs, if "See the clients"
    ///     covers it entirely; <see cref="ClientView.Unconfirmed" /> if they see it only through VMs of this datacenter (nothing says
    ///     that they are in its pool); nothing otherwise.
    /// </summary>
    public static ClientView ViewWhenUnreadable(IReadOnlyCollection<AccessGrant> grants, ClientDto client) =>
        CoversClient(grants, Constants.Capabilities.ClientsView, client) ? new ClientView(true, false, new HashSet<int>())
        : MaySee(grants, client) ? ClientView.Unconfirmed
        : ClientView.None;

    // =========================================================================================== VMs and alerts

    /// <summary>Role of the client's application VM (tag "app", "application" or the one from Settings).</summary>
    public const string ApplicationRole = "Application";

    /// <summary>Role of a VM of the client's web front end (tag "web").</summary>
    public const string WebRole = "Web";

    /// <summary>
    ///     Role of a VM read from its tags ("app", "mariadb", "web"…), or null; <paramref name="applicationTag" />:
    ///     <see cref="Settings.ClientsSettings.ApplicationTag" />.
    /// </summary>
    public static string? RoleOf(IEnumerable<string> tags, string? applicationTag = null)
    {
        foreach (var tag in tags)
        {
            if (!string.IsNullOrWhiteSpace(applicationTag) && string.Equals(tag, applicationTag.Trim(), StringComparison.OrdinalIgnoreCase))
                return ApplicationRole;
            var role = tag.ToLowerInvariant() switch
            {
                "app" or "application" => ApplicationRole,
                "mariadb" => "MariaDB",
                "postgresql" or "postgres" => "PostgreSQL",
                "web" => WebRole,
                _ => null
            };
            if (role is not null)
                return role;
        }

        return null;
    }

    /// <summary>VM of the client as the client page and the dashboard show it (excluding templates: see <see cref="PoolGuests" />).</summary>
    public static ClientVmDto Vm(GuestSummary guest, ClientBackupDto? backup, bool canOperate, IReadOnlyList<string>? ipAddresses = null,
        string? applicationTag = null) => new()
    {
        VmId = guest.VmId, Name = guest.Name, Type = guest.Type, Node = guest.Node, Status = guest.Status, Lock = guest.Lock, CpuUsage = guest.CpuUsage,
        CpuCores = guest.CpuCores, MemUsed = guest.MemUsed, MemTotal = guest.MemTotal, UptimeSeconds = guest.UptimeSeconds, Tags = guest.Tags,
        Role = RoleOf(guest.Tags, applicationTag), OsLabel = guest.OsLabel, OsSupport = guest.OsSupport, IpAddresses = ipAddresses ?? [], LastBackup = backup, BackupExpected = BackupPolicy.Expected(guest),
        AllowedActions = [.. GuestPowerRules.Allowed(guest.Type, guest.Status, isTemplate: guest.IsTemplate).Where(Actions.Contains)],
        CanOperate = canOperate
    };

    /// <summary>"Debian 11: end of support since 31/08/2026"; without a date, "End of support"; if no system was read, the sentence alone.</summary>
    public static string OsEndedMessage(string? osLabel, DateOnly? since)
    {
        var sentence = since is { } date
            ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_Alert_OsEndedSince, date.ToString("d", CultureInfo.CurrentCulture))
            : Messages.Clients_AlertKind_OsEnded;
        return string.IsNullOrWhiteSpace(osLabel) ? sentence : string.Format(CultureInfo.CurrentCulture, Messages.Clients_Alert_OsLabelled, osLabel, sentence);
    }

    /// <summary>VMs of the client's pool in the inventory of its datacenter (templates excluded), by VMID.</summary>
    public static IReadOnlyList<GuestSummary> PoolGuests(IEnumerable<GuestSummary> guests, ClientDto client) =>
        [.. guests.Where(g => !g.IsTemplate && string.Equals(g.Pool, client.Pool, StringComparison.Ordinal)).OrderBy(g => g.VmId)];

    /// <summary>
    ///     Alerts of a client: VM stopped (unless the stop was requested from HA), backup missing or older than <paramref name="maxAgeDays" />
    ///     for a VM that expects one (same rule as Health), Uptime Kuma probe down. In order: VMs (by VMID), then probes.
    /// </summary>
    public static IReadOnlyList<ClientAlertDto> Alerts(IEnumerable<ClientVmDto> vms, IEnumerable<UptimeMonitorDto> monitors, DateTimeOffset now,
        int maxAgeDays, IReadOnlyDictionary<int, string?>? haStates = null, string? families = null)
    {
        var alerts = new List<ClientAlertDto>();
        foreach (var vm in vms.OrderBy(v => v.VmId))
        {
            if (!vm.IsRunning && haStates?.GetValueOrDefault(vm.VmId) is not ("stopped" or "disabled"))
            {
                alerts.Add(new ClientAlertDto
                {
                    Kind = ClientAlertKind.VmStopped, VmId = vm.VmId, Subject = vm.Name,
                    Message = string.Format(CultureInfo.CurrentCulture, Messages.Clients_Alert_VmStopped, GuestFacts.StatusLabel(vm.Status))
                });
            }

            // End of support already read in the inventory (same value as the Vulnerabilities square), "soon" does not count.
            if (vm.OsSupport is { State: OsSupportState.Ended } os)
            {
                alerts.Add(new ClientAlertDto
                {
                    Kind = ClientAlertKind.OsEnded, VmId = vm.VmId, Subject = vm.Name,
                    Message = OsEndedMessage(vm.OsLabel, os.Date)
                });
            }

            if (!vm.BackupExpected)
                continue;
            if (vm.LastBackup is null)
            {
                alerts.Add(new ClientAlertDto { Kind = ClientAlertKind.BackupMissing, VmId = vm.VmId, Subject = vm.Name, Message = Messages.Clients_Alert_BackupMissing });
            }
            else if (vm.LastBackup.At < now.AddDays(-maxAgeDays))
            {
                alerts.Add(new ClientAlertDto
                {
                    Kind = ClientAlertKind.BackupOld, VmId = vm.VmId, Subject = vm.Name, AgeDays = AgeDays(vm.LastBackup.At, now),
                    Message = string.Format(CultureInfo.CurrentCulture, Messages.Clients_Alert_BackupOld, AgeDays(vm.LastBackup.At, now), maxAgeDays)
                });
            }
        }

        alerts.AddRange(monitors.Where(m => m.Status == UptimeStatus.Down).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).Select(m =>
            new ClientAlertDto
            {
                Kind = ClientAlertKind.MonitorDown, Subject = m.Name, Family = ClientCheckRules.Family(m.Name, families),
                Message = string.IsNullOrWhiteSpace(m.Message)
                    ? Messages.Clients_Alert_MonitorDown
                    : string.Format(CultureInfo.CurrentCulture, Messages.Clients_Alert_MonitorDownWith, m.Message)
            }));
        return alerts;
    }

    /// <summary>
    ///     Client pool missing from the pool list of its datacenter (<paramref name="pools" />: null if unreadable, nothing is said): an
    ///     alert, otherwise the client page shows only "no VMs" and the home page "0/0" without reporting anything.
    /// </summary>
    public static ClientAlertDto? PoolMissing(ClientDto client, IReadOnlyCollection<string>? pools, string datacenterName)
    {
        ArgumentNullException.ThrowIfNull(client);
        return pools is null || pools.Contains(client.Pool, StringComparer.OrdinalIgnoreCase)
            ? null
            : new ClientAlertDto
            {
                Kind = ClientAlertKind.PoolMissing, Subject = client.Pool,
                Message = string.Format(CultureInfo.CurrentCulture, Messages.Clients_Alert_PoolMissing, client.Pool, datacenterName)
            };
    }

    /// <summary>Age of a backup, in whole days.</summary>
    public static int AgeDays(DateTimeOffset at, DateTimeOffset now) => Math.Max(0, (int)Math.Floor((now - at).TotalDays));

    // =========================================================================================== Connecteurs

    /// <summary>
    ///     Uptime Kuma probes of the client: configured filter (exact group name or start of the probe name); without a filter, the group named
    ///     after the company name, or the probes whose name starts with the code ("acme · app", "acme-db"). Case-insensitive.
    /// </summary>
    /// <param name="monitors">Probes read.</param>
    /// <param name="client">Client.</param>
    /// <param name="tagName">
    ///     Client tag (setting "Uptime Kuma client tag"): a probe that has it with the client code as its value also
    ///     belongs to the client, whatever its group or name. Empty: filter only.
    /// </param>
    /// <param name="codes">
    ///     Codes of all clients: a probe whose name starts with the longer code of another client ("acme-lyon-db" for
    ///     "acme-lyon") belongs to that one, not to "acme". Null: without this rule.
    /// </param>
    public static IReadOnlyList<UptimeMonitorDto> Monitors(IEnumerable<UptimeMonitorDto> monitors, ClientDto client, string? tagName = null,
        IReadOnlyCollection<string>? codes = null)
    {
        var filter = client.UptimeFilter?.Trim();
        var tag = tagName?.Trim();
        var longer = (codes ?? []).Where(c => c.Length > client.Code.Length && !Same(c, client.Code)).ToList();
        return
        [
            .. monitors.Where(m => ((string.IsNullOrEmpty(filter)
                                        ? Same(m.GroupName, client.Name) || StartsWithCode(m.Name, client.Code)
                                        : Same(m.GroupName, filter) || m.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
                                    && !longer.Any(c => StartsWithCode(m.Name, c)))
                                   || (!string.IsNullOrEmpty(tag) && m.Tags.Any(t => Same(t.Name, tag) && Same(t.Value, client.Code))))
        ];
    }

    /// <summary>
    ///     Guacamole connections of the client: configured group (name or identifier of the parent group); without a group, the group named after
    ///     the company name, or the connections whose name starts with the code ("acme-app-01 (RDP)"); as for probes, a connection that
    ///     starts with the longer code of another client ("acme-lyon-01" for "acme-lyon") belongs to that one, not to "acme" (<paramref name="codes" />,
    ///     null: without this rule).
    /// </summary>
    public static IReadOnlyList<GuacamoleConnectionDto> GuacamoleConnections(IEnumerable<GuacamoleConnectionDto> connections, ClientDto client,
        IReadOnlyCollection<string>? codes = null)
    {
        var group = client.GuacamoleGroup?.Trim();
        var longer = (codes ?? []).Where(c => c.Length > client.Code.Length && !Same(c, client.Code)).ToList();
        return
        [
            .. connections.Where(c => string.IsNullOrEmpty(group)
                    ? Same(c.GroupName, client.Name) || (StartsWithCode(c.Name, client.Code) && !longer.Any(l => StartsWithCode(c.Name, l)))
                    : Same(c.GroupName, group) || string.Equals(c.ParentIdentifier, group, StringComparison.Ordinal))
                .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
        ];
    }

    /// <summary>
    ///     Connections of some of the client's VMs ("One VM" scope): those whose name starts with the name of one of these VMs.
    ///     <paramref name="allVmNames" /> (all the client's VMs) rules out the connection of another VM whose name extends that of an allowed VM.
    /// </summary>
    public static IReadOnlyList<GuacamoleConnectionDto> ConnectionsOfVms(IEnumerable<GuacamoleConnectionDto> connections, IEnumerable<string> vmNames,
        IEnumerable<string>? allVmNames = null)
    {
        var names = Names(vmNames);
        var others = OtherNames(names, allVmNames);
        return [.. connections.Where(c => BelongsTo(c.Name, names, others))];
    }

    /// <summary>
    ///     Probes of some of the client's VMs (partial view, "A VM" scope): those whose name starts with the name of one of these VMs
    ///     ("acme-db-01", "acme-db-01 · MariaDB"); the probes of the whole client ("acme · app") are not shown.
    /// </summary>
    public static IReadOnlyList<UptimeMonitorDto> MonitorsOfVms(IEnumerable<UptimeMonitorDto> monitors, IEnumerable<string> vmNames, IEnumerable<string>? allVmNames = null)
    {
        var names = Names(vmNames);
        var others = OtherNames(names, allVmNames);
        return [.. monitors.Where(m => BelongsTo(m.Name, names, others))];
    }

    private static List<string> Names(IEnumerable<string> vmNames) => [.. vmNames.Where(n => !string.IsNullOrWhiteSpace(n))];

    /// <summary>
    ///     Names of the client's other VMs (not in <paramref name="allowed" />): a longer name that extends an allowed name takes its connections
    ///     and probes from it.
    /// </summary>
    private static List<string> OtherNames(IReadOnlyCollection<string> allowed, IEnumerable<string>? allVmNames) =>
        [.. (allVmNames ?? []).Where(n => !string.IsNullOrWhiteSpace(n) && !allowed.Any(a => Same(a, n)))];

    private static bool BelongsTo(string name, IReadOnlyCollection<string> allowed, IReadOnlyCollection<string> others) =>
        allowed.Any(n => StartsWithCode(name, n) && !others.Any(o => o.Length > n.Length && StartsWithCode(name, o)));

    /// <summary>The record as shown: seen through a few of its VMs only, without the people, the notes nor the versions of the whole client.</summary>
    public static ClientDto Shown(ClientDto client, bool partial) =>
        partial ? client with { Contact = null, Notes = null, AppVersion = null, InstalledVersion = null } : client;

    /// <summary>State of a client's probes: the worst one (down, pending, no measurement, maintenance, up); null without a probe.</summary>
    public static ClientUptimeDto? Uptime(IReadOnlyCollection<UptimeMonitorDto> monitors) =>
        monitors.Count == 0
            ? null
            : new ClientUptimeDto
            {
                Status = monitors.Select(m => m.Status).MaxBy(Severity), Up = monitors.Count(m => m.Status == UptimeStatus.Up), Total = monitors.Count
            };

    private static int Severity(UptimeStatus status) => status switch
    {
        UptimeStatus.Down => 4,
        UptimeStatus.Pending => 3,
        UptimeStatus.Unknown => 2,
        UptimeStatus.Maintenance => 1,
        _ => 0
    };

    /// <summary>
    ///     Does the Semaphore task concern this client: launched with its environment, or with its variables ("client_code" or "pool"
    ///     equal to its code or its pool)?
    /// </summary>
    public static bool BelongsTo(SemaphoreTaskDto task, ClientDto client)
    {
        if (client.SemaphoreEnvironmentId is { } environment && task.EnvironmentId == environment)
            return true;
        var code = Variable(task.ExtraVarsJson, CodeVariable);
        if (code is not null)
            return string.Equals(code, client.Code, StringComparison.OrdinalIgnoreCase);
        var pool = Variable(task.ExtraVarsJson, "pool");
        return pool is not null && string.Equals(pool, client.Pool, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Last successful update of the client: the most recent successful Semaphore task whose template starts with
    ///     <paramref name="templatePrefix" /> ("Mettre à jour"), or null.
    /// </summary>
    public static SemaphoreTaskDto? LastUpdate(IEnumerable<SemaphoreTaskDto> tasks, ClientDto client, string templatePrefix) =>
        string.IsNullOrWhiteSpace(templatePrefix)
            ? null
            : tasks.Where(t => t.Status == SemaphoreTaskStatus.Success && (t.TemplateName ?? "").StartsWith(templatePrefix.Trim(), StringComparison.OrdinalIgnoreCase)
                               && BelongsTo(t, client))
                .MaxBy(At);

    /// <summary>Time of a Semaphore task: its end, otherwise its start, otherwise its creation.</summary>
    public static DateTimeOffset At(SemaphoreTaskDto task) => task.End ?? task.Start ?? task.Created ?? DateTimeOffset.MinValue;

    // =========================================================================================== Historique, tableau de bord, labo

    /// <summary>
    ///     History: all sources mixed, most recent first, <paramref name="limit" /> rows at most. The same Proxmox task
    ///     (same UPID) appears only once: the first source that mentions it wins (<paramref name="sources" /> in order of priority:
    ///     the operation launched from the client page, then the VM's audit row, then the task read from Proxmox).
    /// </summary>
    public static IReadOnlyList<ClientHistoryEntryDto> Merge(int limit, params IEnumerable<ClientHistoryEntryDto>[] sources)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return
        [
            .. sources.SelectMany(s => s).Where(e => e.Upid is null || seen.Add(e.Upid))
                .OrderByDescending(e => e.At).ThenBy(e => e.Source).Take(Math.Max(0, limit))
        ];
    }

    /// <summary>
    ///     Audit rows of a client's history that the person can read: those of the VMs they see, those of the client (record, operations
    ///     from the page) and the refusals that target it (<c>client:&lt;code&gt;</c> or <c>client:&lt;code&gt;/&lt;vmid&gt;</c>, Security module).
    ///     In partial view ("One VM" scope): the rows of the record, the operations from the page whose task (UPID) is that of a
    ///     VM they see, the refusals on a VM they see; nothing about the client's other VMs (a failed operation without a task stays visible
    ///     through the row of its VM).
    /// </summary>
    public static IReadOnlyList<AuditEntryDto> HistoryAudit(IEnumerable<AuditEntryDto> entries, ClientDto client, ClientView view)
    {
        var list = entries.ToList();
        var vmLines = list.Where(e => e.EntityType is AuditEntityTypes.VirtualMachine or AuditEntityTypes.Container
                                      && AuditVmId(e) is { } id && view.VmIds.Contains(id)).ToList();
        var upids = vmLines.Select(e => e.Upid).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return
        [
            .. list.Where(e => e.EntityType switch
            {
                AuditEntityTypes.VirtualMachine or AuditEntityTypes.Container => vmLines.Contains(e),
                AuditEntityTypes.Client => e.EntityId == client.Code
                                           && (!view.Partial
                                               || (!RunActions.Contains(e.Action)
                                                   && (e.Action != AuditActions.ClientOperation || (e.Upid is { } upid && upids.Contains(upid))))),
                AuditEntityTypes.Security => RefusalTarget(e.EntityId, client.Code) is { } target
                                             && (!view.Partial || (target.VmId is { } vm && view.VmIds.Contains(vm))),
                _ => false
            })
        ];
    }

    /// <summary>
    ///     Audit rows of the Semaphore tasks launched for the client (catalog operations, deployment, destruction): they concern the
    ///     whole client, never shown in partial view.
    /// </summary>
    public static IReadOnlySet<string> RunActions { get; } = new HashSet<string>(
        [
            AuditActions.ClientRun, AuditActions.ClientRunEnd, AuditActions.ClientRunStop, AuditActions.ClientDeploy, AuditActions.ClientDestroy,
            AuditActions.ClientDeployRetry, AuditActions.ClientCheck
        ],
        StringComparer.Ordinal);

    /// <summary>
    ///     Audit row that repeats a task launched from the application (successful launch, end): the history shows the task itself, only
    ///     once; a refused launch (without a task) stays.
    /// </summary>
    public static bool DuplicatesRun(AuditEntryDto entry) =>
        entry.EntityType == AuditEntityTypes.Client
        && (entry.Action == AuditActions.ClientRunEnd
            || (entry.Success && entry.Action is AuditActions.ClientRun or AuditActions.ClientDeploy or AuditActions.ClientDestroy or AuditActions.ClientDeployRetry));

    /// <summary>
    ///     Tolerated gap between the launch of a creation logged in the audit and the creation date Proxmox writes in the configuration
    ///     (a few seconds): a technical margin, not a setting (as in VM page › Operations).
    /// </summary>
    public static readonly TimeSpan CreationSlack = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     Reused VMID: Proxmox gives free numbers out again, so the audit of an old VM with the same number (destroyed, from another client or
    ///     from the Lab) does not go into the new one's history. For a VM, only its rows later than its creation in Proxmox are kept
    ///     ("meta: ctime=" in its configuration, <paramref name="createdAt" />, minus <see cref="CreationSlack" />); unknown date: everything is kept.
    ///     Judged by number and date, never by name: a rename loses nothing. The other rows (client, refusals) do not change.
    /// </summary>
    public static IReadOnlyList<AuditEntryDto> SinceCreation(IEnumerable<AuditEntryDto> entries, IReadOnlyDictionary<int, DateTimeOffset> createdAt)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(createdAt);
        return
        [
            .. entries.Where(e => e.EntityType is not (AuditEntityTypes.VirtualMachine or AuditEntityTypes.Container)
                                  || AuditVmId(e) is not { } id || !createdAt.TryGetValue(id, out var created)
                                  || e.Timestamp >= created - CreationSlack)
        ];
    }

    /// <summary>VM of an audit row in the history: the identifier of a VM or container, the VM targeted by a refusal, otherwise null.</summary>
    public static int? AuditVmId(AuditEntryDto entry) => entry.EntityType switch
    {
        AuditEntityTypes.VirtualMachine or AuditEntityTypes.Container =>
            int.TryParse(entry.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null,
        AuditEntityTypes.Security when entry.EntityId.StartsWith("client:", StringComparison.Ordinal) =>
            int.TryParse(entry.EntityId[(entry.EntityId.LastIndexOf('/') + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var vm)
            && entry.EntityId.Contains('/', StringComparison.Ordinal)
                ? vm
                : null,
        _ => null
    };

    /// <summary>Target of a refusal logged on a client: "client:acme" (the client), "client:acme/5001" (one of its VMs); null otherwise.</summary>
    private static (string Code, int? VmId)? RefusalTarget(string entityId, string code)
    {
        var prefix = "client:" + code;
        if (string.Equals(entityId, prefix, StringComparison.Ordinal))
            return (code, null);
        return entityId.StartsWith(prefix + "/", StringComparison.Ordinal)
               && int.TryParse(entityId[(prefix.Length + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var vm)
            ? (code, vm)
            : null;
    }

    /// <summary>
    ///     Label of an audit action in a client's history ("Restart", "Page changed"); without a label of its own, that of the
    ///     audit log ("VM created"), never the raw code when either one exists.
    /// </summary>
    public static string ActionTitle(string action) =>
        Messages.ResourceManager.GetString("Clients_History_" + action, CultureInfo.CurrentCulture) is { Length: > 0 } label ? label : AuditDisplay.ActionLabel(action);

    /// <summary>Label of an audit row in the history: a refused operation (lock, rights) is not "Operation started".</summary>
    public static string ActionTitle(string action, bool success) =>
        !success && action == AuditActions.ClientRun ? Messages.Clients_History_ClientRunRefused : ActionTitle(action);

    /// <summary>
    ///     Dashboard filter: text searched in the company name, code, pool, datacenter, version and the name of its channel
    ///     ("bêta", "early"), ignoring case and accents; "alerts only".
    /// </summary>
    public static IReadOnlyList<ClientSummaryDto> Search(IEnumerable<ClientSummaryDto> clients, string? text, bool alertsOnly, int certificateWarningDays,
        AppChannels? channels = null) =>
    [
        .. clients.Where(c => !alertsOnly || ClientBoard.HasAlert(c, certificateWarningDays))
            .Where(c => Matches(text, [c.Name, c.Code, c.Pool, c.DatacenterName, c.AppVersion, .. ChannelNames(channels, c.AppVersion)]))
    ];

    /// <summary>True if the searched text (empty: everything) is in one of the values, ignoring case and accents.</summary>
    public static bool Matches(string? text, IEnumerable<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var needle = Fold(text?.Trim() ?? "");
        return needle.Length == 0 || values.Any(v => v is not null && Fold(v).Contains(needle, StringComparison.Ordinal));
    }

    /// <summary>Name of a version's channel, as configured and as displayed (translated); none without a channel.</summary>
    public static IEnumerable<string?> ChannelNames(AppChannels? channels, string? version) =>
        channels?.Of(version) is { } channel ? [channel.Name, AppChannels.Label(channel)] : [];

    /// <summary>Note of the "Reproduce in the Lab" button: "Reproduction for ACME Industrie (version 1.3.0)".</summary>
    public static string ReproduceNote(ClientDto client) =>
        string.IsNullOrWhiteSpace(client.AppVersion)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Clients_ReproduceNote, client.Name)
            : string.Format(CultureInfo.CurrentCulture, Messages.Clients_ReproduceNoteVersion, client.Name, client.AppVersion);

    /// <summary>Address of the Lab's "New environment" with the reproduction note.</summary>
    public static string ReproduceLink(ClientDto client) => AppLinks.LaboNew(ReproduceNote(client), client.AppVersion);

    // Lowercase without accents: the search depends neither on the case nor on the accents typed.
    private static string Fold(string text) => TextFold.Fold(text);

    private static bool Same(string? value, string? expected) =>
        !string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(expected) && string.Equals(value.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Does the name start with the code, followed by a separator ("acme · app", "acme-app-01") or by nothing?</summary>
    private static bool StartsWithCode(string name, string code) =>
        name.StartsWith(code, StringComparison.OrdinalIgnoreCase) && (name.Length == code.Length || !char.IsLetterOrDigit(name[code.Length]));
}
