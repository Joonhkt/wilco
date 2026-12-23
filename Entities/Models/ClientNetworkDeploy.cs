using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>What runs OpenTofu for a client's network: Semaphore (by default) or Terrakube; the state stays in Terrakube.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OpenTofuLauncher>))]
public enum OpenTofuLauncher
{
    Semaphore,
    Terrakube
}

/// <summary>A VLAN that the client's network will create: number, zone rank, VNet, range, gateway, zone name and suffix.</summary>
public sealed record ClientNetworkDeployVlanDto(int Tag, ClientVlanRole Role, string Vnet, string Cidr, string Gateway, string Zone, string Suffix);

/// <summary>An OpenTofu runner: ready, otherwise why not (integration not configured, template or organization not found).</summary>
public sealed record OpenTofuLauncherDto(OpenTofuLauncher Launcher, bool Ready, string? Problem);

/// <summary>"Compose an environment" page (network): allowed client datacenters, next free client number, runners.</summary>
public sealed record ClientNetworkDeploySetupDto
{
    public IReadOnlyList<DatacenterRef> Datacenters { get; init; } = [];
    public int? NextFreeCc { get; init; }
    public IReadOnlyList<OpenTofuLauncherDto> Launchers { get; init; } = [];

    /// <summary>Configured S, M, L sizes (Settings › Clients).</summary>
    public IReadOnlyList<ClientMachineSizeDto> Sizes { get; init; } = [];

    /// <summary>Client addressing plan (zones, VLAN base, range prefix), set in Settings › Clients.</summary>
    public Services.ClientNetworkPlan Network { get; init; } = Services.ClientNetworkPlan.Default;

    /// <summary>Application packages offered (verified, not withdrawn).</summary>
    public IReadOnlyList<AppPackageDto> Packages { get; init; } = [];

    /// <summary>Thresholds, time and duration offered at the Monitoring step (Settings › Clients).</summary>
    public ClientMonitoringDefaultsDto Defaults { get; init; } = new(90, 90, 85, "", "02:00", 14);

    /// <summary>What prevents composing (no client datacenter, missing right), or null.</summary>
    public string? Error { get; init; }
}

/// <summary>The client to compose: datacenter, code, name, client number (null: the next free one), runner, code typed again at launch.</summary>
public sealed record ClientNetworkDeployRequest
{
    public string DatacenterId { get; init; } = "";
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public int? Cc { get; init; }
    public OpenTofuLauncher Launcher { get; init; } = OpenTofuLauncher.Semaphore;
    public string? ConfirmCode { get; init; }

    /// <summary>Wanted machines (step 2); empty: the network only.</summary>
    public IReadOnlyList<ClientMachineRequest> Machines { get; init; } = [];

    /// <summary>Ticked application packages (step 3).</summary>
    public IReadOnlyList<ClientAppChoice> Applications { get; init; } = [];

    /// <summary>Monitoring (step 4); null: no probe.</summary>
    public ClientMonitoringRequest? Monitoring { get; init; }

    /// <summary>Backups (step 4); null: none.</summary>
    public ClientBackupRequest? Backups { get; init; }

    /// <summary>A snapshot of the machine before each package installation, removed once the installation succeeded (yes by default).</summary>
    public bool SnapshotBeforeInstall { get; init; } = true;
}

/// <summary>
///     What the client's network will create (pool, 3 VLANs and their ranges, Terrakube workspace) and the collisions found in Proxmox,
///     the registry and the detected clients; nothing is done yet.
/// </summary>
public sealed record ClientNetworkDeployPlanDto
{
    public required DatacenterRef Datacenter { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public int Cc { get; init; }
    public int? NextFreeCc { get; init; }
    public string Pool { get; init; } = "";
    public string Workspace { get; init; } = "";
    public IReadOnlyList<ClientNetworkDeployVlanDto> Vlans { get; init; } = [];
    public IReadOnlyList<string> Collisions { get; init; } = [];

    /// <summary>Machines created by OpenTofu (name, size, VLANs, address).</summary>
    public IReadOnlyList<ClientMachinePlanDto> Machines { get; init; } = [];

    /// <summary>Packages installed by Ansible (Semaphore), in order.</summary>
    public IReadOnlyList<ClientAppPlanDto> Applications { get; init; } = [];

    /// <summary>Gatus probes created at the end.</summary>
    public IReadOnlyList<ClientProbePlanDto> Probes { get; init; } = [];

    /// <summary>Scheduled backup of the pool, created before the probes; null: none.</summary>
    public ClientBackupPlanDto? Backup { get; init; }

    /// <summary>Who to notify when a probe raises an alert (team's Teams, on-call email); null: nobody.</summary>
    public ProbeClientAlerts? Alerts { get; init; }

    /// <summary>Snapshot of the machine before each installation (kept if it fails); false without an installation.</summary>
    public bool SnapshotBeforeInstall { get; init; }

    /// <summary>Code to type again before launching ("alu-38").</summary>
    public string ConfirmCode { get; init; } = "";

    public bool CanDeploy => Collisions.Count == 0;
}

/// <summary>Kind of change of a resource in an OpenTofu plan.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OpenTofuChange>))]
public enum OpenTofuChange
{
    Create,
    Update,
    Replace,
    Destroy
}

/// <summary>A resource of the plan (OpenTofu address) and what happens to it.</summary>
public sealed record OpenTofuPlanLine(string Address, OpenTofuChange Change);

/// <summary>Summary of an OpenTofu plan read from its output: to create, to change, to destroy (a replacement counts too), and the lines.</summary>
public sealed record OpenTofuPlanSummary(int Add, int Change, int Destroy, IReadOnlyList<OpenTofuPlanLine> Lines);
