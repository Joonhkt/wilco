using System.Globalization;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Machines of a client environment (pure core, tested): 3 fixed, adjustable models, name <c>clNN-rôle-NN</c>, zones according to the role
///     (firewall on all 3, database on the third, the rest on the second), address <c>.(10 + rang)</c> in the zone's range
///     (<see cref="ClientNetworkPlan" />), configured S / M / L sizes, variables passed to the OpenTofu module (values only) and probes
///     to create at the end.
/// </summary>
public static class ClientMachineRules
{
    /// <summary>Maximum number of machines in an environment.</summary>
    public const int MaxMachines = 12;

    /// <summary>First host number of the machines in each VLAN (<c>.11</c> for the first one).</summary>
    private const int FirstHost = 10;

    /// <summary>The 3 models offered: firewall, Windows application server and database; all Linux in LXC; a single Windows machine.</summary>
    public static IReadOnlyList<IReadOnlyList<ClientMachineRequest>> Models { get; } =
    [
        [
            new() { Role = ClientMachineRole.Firewall, Kind = ClientMachineKind.Vm, System = ClientMachineSystem.Debian13, Size = ClientMachineSize.S },
            new() { Role = ClientMachineRole.Application, Kind = ClientMachineKind.Vm, System = ClientMachineSystem.WindowsServer2025, Size = ClientMachineSize.L },
            new() { Role = ClientMachineRole.Database, Kind = ClientMachineKind.Vm, System = ClientMachineSystem.Debian13, Size = ClientMachineSize.M }
        ],
        [
            new() { Role = ClientMachineRole.Firewall, Kind = ClientMachineKind.Lxc, System = ClientMachineSystem.Debian13, Size = ClientMachineSize.S },
            new() { Role = ClientMachineRole.Web, Kind = ClientMachineKind.Lxc, System = ClientMachineSystem.Debian13, Size = ClientMachineSize.M },
            new() { Role = ClientMachineRole.Database, Kind = ClientMachineKind.Lxc, System = ClientMachineSystem.Debian13, Size = ClientMachineSize.M }
        ],
        [new() { Role = ClientMachineRole.Application, Kind = ClientMachineKind.Vm, System = ClientMachineSystem.WindowsServer2025, Size = ClientMachineSize.M }]
    ];

    public static string Short(ClientMachineRole role) => role switch
    {
        ClientMachineRole.Firewall => "fw",
        ClientMachineRole.Database => "db",
        ClientMachineRole.Web => "web",
        _ => "app"
    };

    public static IReadOnlyList<ClientVlanRole> VlanRoles(ClientMachineRole role) => role switch
    {
        ClientMachineRole.Firewall => ClientEnvironmentRules.Roles,
        ClientMachineRole.Database => [ClientVlanRole.Back],
        _ => [ClientVlanRole.Front]
    };

    public static bool IsWindows(ClientMachineSystem system) => system is ClientMachineSystem.WindowsServer2022 or ClientMachineSystem.WindowsServer2025;

    /// <summary>Key of the system in the variables and in a package's record (<c>debian-13</c>, <c>windows-2025</c>).</summary>
    public static string SystemKey(ClientMachineSystem system) => system switch
    {
        ClientMachineSystem.Debian12 => "debian-12",
        ClientMachineSystem.Debian13 => "debian-13",
        ClientMachineSystem.WindowsServer2022 => "windows-2022",
        _ => "windows-2025"
    };

    public static ClientMachineSystem? SystemOf(string? key) =>
        Enum.GetValues<ClientMachineSystem>().Select(s => (ClientMachineSystem?)s).FirstOrDefault(s => string.Equals(SystemKey(s!.Value), key?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string SystemLabel(ClientMachineSystem system) => system switch
    {
        ClientMachineSystem.Debian12 => "Debian 12",
        ClientMachineSystem.Debian13 => "Debian 13",
        ClientMachineSystem.WindowsServer2022 => "Windows Server 2022",
        _ => "Windows Server 2025"
    };

    /// <summary>Size "cores/GB of RAM/GB of disk" (<c>2/4/40</c>) is readable: three integers from 1 to 4096.</summary>
    public static bool TryParseSize(string? text, out int cores, out int ramGb, out int diskGb)
    {
        (cores, ramGb, diskGb) = (0, 0, 0);
        var parts = (text ?? "").Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length != 3 || !parts.All(p => int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 4096))
            return false;
        (cores, ramGb, diskGb) = (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture),
            int.Parse(parts[2], CultureInfo.InvariantCulture));
        return true;
    }

    /// <summary>Configured size "cores/GB of RAM/GB of disk" (<c>2/4/40</c>); an unreadable setting keeps the original value.</summary>
    public static ClientMachineSizeDto ParseSize(ClientMachineSize size, string? text)
    {
        if (TryParseSize(text, out var cores, out var ram, out var disk))
            return new ClientMachineSizeDto(size, cores, ram, disk);
        return size switch
        {
            ClientMachineSize.S => new ClientMachineSizeDto(size, 1, 2, 20),
            ClientMachineSize.M => new ClientMachineSizeDto(size, 2, 4, 40),
            _ => new ClientMachineSizeDto(size, 4, 8, 80)
        };
    }

    /// <summary>Input: 12 machines at most; Windows always as a VM (an LXC only exists for Linux); null if all is well.</summary>
    public static string? Validate(IReadOnlyList<ClientMachineRequest> machines)
    {
        ArgumentNullException.ThrowIfNull(machines);
        if (machines.Count > MaxMachines)
            return F(Messages.ClientMachines_Validation_Count, MaxMachines);
        return machines.FirstOrDefault(m => m.Kind == ClientMachineKind.Lxc && IsWindows(m.System)) is { } lxc
            ? F(Messages.ClientMachines_Validation_LxcWindows, SystemLabel(lxc.System))
            : null;
    }

    /// <summary>Machines of the plan: names numbered by role, resources from the size, VLAN from the role, address in the first VLAN.</summary>
    public static IReadOnlyList<ClientMachinePlanDto> Machines(ClientNetworkPlan network, int cc, IReadOnlyList<ClientMachineRequest> requests,
        IReadOnlyList<ClientMachineSizeDto> sizes)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(requests);
        ArgumentNullException.ThrowIfNull(sizes);
        var counts = new Dictionary<ClientMachineRole, int>();
        var machines = new List<ClientMachinePlanDto>();
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            var n = counts[request.Role] = counts.GetValueOrDefault(request.Role) + 1;
            var size = sizes.FirstOrDefault(s => s.Size == request.Size) ?? ParseSize(request.Size, null);
            var roles = VlanRoles(request.Role);
            machines.Add(new ClientMachinePlanDto
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"cl{cc:00}-{Short(request.Role)}-{n:00}"), Role = request.Role, Kind = request.Kind,
                System = request.System, Size = request.Size, Cores = size.Cores, MemoryGb = size.MemoryGb, DiskGb = size.DiskGb,
                Vlans = [.. roles.Select(r => network.Tag(cc, r))], Address = Address(network, cc, roles[0], i)
            });
        }

        return machines;
    }

    /// <summary>
    ///     <c>machines</c> variable of the module (one entry per name): role, <c>vm</c> or <c>lxc</c>, system, Windows or not, cores, RAM in MB,
    ///     disk in GB, and one interface per VLAN (zone suffix, address as /24, gateway <c>.1</c>).
    /// </summary>
    public static JsonObject Variables(ClientNetworkPlan network, int cc, IReadOnlyList<ClientMachinePlanDto> machines)
    {
        ArgumentNullException.ThrowIfNull(network);
        ArgumentNullException.ThrowIfNull(machines);
        var result = new JsonObject();
        for (var i = 0; i < machines.Count; i++)
        {
            var machine = machines[i];
            var networks = new JsonArray();
            foreach (var role in VlanRoles(machine.Role))
            {
                networks.Add(new JsonObject
                {
                    ["vlan"] = network.Zone(role).Suffix, ["vnet"] = network.Vnet(cc, role),
                    ["address"] = Address(network, cc, role, i) + "/24", ["gateway"] = network.Gateway(cc, role)
                });
            }

            result[machine.Name] = new JsonObject
            {
                ["role"] = Short(machine.Role), ["kind"] = machine.Kind == ClientMachineKind.Lxc ? "lxc" : "vm", ["os"] = SystemKey(machine.System),
                ["windows"] = IsWindows(machine.System), ["cores"] = machine.Cores, ["memory"] = machine.MemoryGb * 1024, ["disk"] = machine.DiskGb,
                ["networks"] = networks
            };
        }

        return result;
    }

    /// <summary>
    ///     Probes of a machine: ping of each machine, port of each package that declares one, response of the site and its certificate (alert
    ///     30 days before it ends).
    /// </summary>
    public static IReadOnlyList<ClientProbePlanDto> Probes(IReadOnlyList<ClientMachinePlanDto> machines, IEnumerable<(string Machine, int Port)> ports,
        ClientMonitoringRequest? monitoring)
    {
        ArgumentNullException.ThrowIfNull(machines);
        ArgumentNullException.ThrowIfNull(ports);
        if (monitoring is null)
            return [];
        var probes = new List<ClientProbePlanDto>();
        if (monitoring.Ping)
            probes.AddRange(machines.Select(m => new ClientProbePlanDto(F(Messages.ClientEnv_Probe_Ping, m.Name), ProbeType.Icmp, m.Address)));
        if (monitoring.Ports)
        {
            foreach (var (name, port) in ports.Distinct())
            {
                if (machines.FirstOrDefault(m => m.Name == name) is { } machine)
                    probes.Add(new ClientProbePlanDto(F(Messages.ClientEnv_Probe_Port, name, port), ProbeType.Tcp,
                        string.Create(CultureInfo.InvariantCulture, $"{machine.Address}:{port}")));
            }
        }

        // Resources: one heartbeat per machine (metrics agent), with the thresholds stated in its name; without an agent installed the probe stays paused.
        if (ResourcesLabel(monitoring) is { Length: > 0 } resources)
            probes.AddRange(machines.Select(m => new ClientProbePlanDto(F(Messages.ClientEnv_Probe_Resources, m.Name, resources), ProbeType.External, m.Address)));
        if (monitoring.SiteUrl?.Trim() is { Length: > 0 } site)
        {
            probes.Add(new ClientProbePlanDto(Messages.ClientEnv_Probe_Site, ProbeType.Http, site));
            if (monitoring.Certificate && Uri.TryCreate(site, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
                probes.Add(new ClientProbePlanDto(Messages.ClientEnv_Probe_Certificate, ProbeType.CertificateExpiration, site));
        }

        return probes;
    }

    /// <summary>"CPU 90%, RAM 90%, disk 85%" (only the monitored ones); empty: no resource monitored.</summary>
    public static string ResourcesLabel(ClientMonitoringRequest? monitoring)
    {
        if (monitoring is null)
            return "";
        List<string> parts = [];
        if (monitoring.CpuPercent > 0)
            parts.Add(F(Messages.ClientEnv_Resource_Cpu, monitoring.CpuPercent));
        if (monitoring.RamPercent > 0)
            parts.Add(F(Messages.ClientEnv_Resource_Ram, monitoring.RamPercent));
        if (monitoring.DiskPercent > 0)
            parts.Add(F(Messages.ClientEnv_Resource_Disk, monitoring.DiskPercent));
        return string.Join(", ", parts);
    }

    /// <summary>Who to notify: the team's Teams channel, the on-call email; null: nobody.</summary>
    public static ProbeClientAlerts? Alerts(string code, ClientMonitoringRequest? monitoring) =>
        monitoring is null || (!monitoring.Teams && string.IsNullOrWhiteSpace(monitoring.MailTo))
            ? null
            : new ProbeClientAlerts { ClientCode = code, Teams = monitoring.Teams, EmailTo = string.IsNullOrWhiteSpace(monitoring.MailTo) ? null : monitoring.MailTo.Trim() };

    /// <summary>Threshold ticked then cleared (null): refused, not taken as 0; null if all are filled in.</summary>
    public static string? ThresholdsError(params int?[] percents) => percents.Any(p => p is null) ? Messages.ClientEnv_Validation_PercentEmpty : null;

    /// <summary>Resource thresholds: 0 (not monitored) to 100%.</summary>
    public static string? ResourcesError(ClientMonitoringRequest? monitoring) =>
        monitoring is null || new[] { monitoring.CpuPercent, monitoring.RamPercent, monitoring.DiskPercent }.All(v => v is >= 0 and <= 100) ? null : Messages.ClientEnv_Validation_Percent;

    /// <summary>Backups: time "HH:mm" (empty: the one from the setting) and 0 (the one from the setting) to 365 days; null if all is well.</summary>
    public static string? BackupError(ClientBackupRequest? backup)
    {
        if (backup is null)
            return null;
        if (backup.Time?.Trim() is { Length: > 0 } time && !TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            return Messages.ClientEnv_Validation_BackupTime;
        return backup.KeepDays is < 0 or > 365 ? Messages.ClientEnv_Validation_BackupDays : null;
    }

    /// <summary>Backup of the plan: the answers, completed by the settings (time, days); null if no backup was requested.</summary>
    public static ClientBackupPlanDto? BackupPlan(ClientBackupRequest? backup, string storage, string settingTime, int settingDays, string pool) =>
        backup is null
            ? null
            : new ClientBackupPlanDto(storage, backup.Time?.Trim() is { Length: > 0 } time ? time : settingTime, backup.KeepDays > 0 ? backup.KeepDays : settingDays, pool);

    /// <summary>The scheduled backup of the client pool: every night, in snapshot mode, daily retention.</summary>
    public static BackupJobRequest BackupJob(string code, string name, ClientBackupPlanDto plan) => new()
    {
        Id = "wilco-" + code.Replace('_', '-'), Schedule = plan.Time, Storage = plan.Storage, Mode = "snapshot", Compress = "zstd", Selection = BackupSelection.Pool,
        Pool = plan.Pool, KeepDaily = plan.KeepDays, Comment = F(Messages.ClientEnv_Backup_Comment, name)
    };

    /// <summary>Compose: at least one machine (a client without a machine is not deployed); null if all is well.</summary>
    public static string? Required(IReadOnlyList<ClientMachineRequest> machines)
    {
        ArgumentNullException.ThrowIfNull(machines);
        return machines.Count == 0 ? Messages.ClientMachines_Validation_None : null;
    }

    /// <summary>The on-call email: a valid address, otherwise the message; null if empty or valid.</summary>
    public static string? MailError(string? mail) =>
        mail?.Trim() is not { Length: > 0 } text ? null
        : Validation.ProbeValidator.HasVariable(text) ? Messages.Validation_Probe_Email
        : Validation.IntegrationValidator.Email(text);

    /// <summary>
    ///     The site: an absolute http(s) address that the probe will accept (no space nor "$NAME", 500 characters at most), otherwise the message;
    ///     null if empty or valid (it would otherwise be refused at the last step of the deployment, with everything else done).
    /// </summary>
    public static string? SiteError(string? site) =>
        site?.Trim() is not { Length: > 0 } text
        || (text.Length <= Validation.ProbeValidator.MaxTarget && !text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) && !Validation.ProbeValidator.HasVariable(text)
            && Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            ? null
            : Messages.ClientEnv_Validation_Site;

    /// <summary>Conditions of a probe set up by the deployment of a client environment, according to its type.</summary>
    public static IReadOnlyList<string> ProbeConditions(ProbeType type) => type switch
    {
        ProbeType.Http => ["[STATUS] == 200"],
        ProbeType.CertificateExpiration => ["[CERTIFICATE_EXPIRATION] > 720h"],
        ProbeType.External => [],
        _ => ["[CONNECTED] == true"]
    };

    private static string Address(ClientNetworkPlan network, int cc, ClientVlanRole role, int index) => network.Address(cc, role, FirstHost + index + 1);

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>Name of the snapshot taken before installing a package: "avant-install-JJMM-HHMMSS", local time.</summary>
    public static string InstallSnapshotName(DateTimeOffset localNow) =>
        "avant-install-" + localNow.ToString("ddMM-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
}
