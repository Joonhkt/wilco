using Entities.Models;

namespace Entities.Interfaces;

/// <summary>Clients area: dashboard, client page, Guacamole, probes, history, VM operations, arming, registry.</summary>
public partial interface IProxmoxApiClient
{
    Task<ApiResponse<AccueilClientsDto>> GetAccueilClientsAsync(CancellationToken ct = default);

    /// <summary>Alerts page: the clients' alerts, oldest first; <paramref name="count" />: for the menu badge only.</summary>
    Task<ApiResponse<ClientAlertsDto>> GetClientAlertsAsync(bool count = false, CancellationToken ct = default);

    /// <summary>Support dashboard: operations per day and availability per day of the clients seen in full.</summary>
    Task<ApiResponse<ClientsSupportDto>> GetClientsSupportAsync(CancellationToken ct = default);

    /// <summary>Visible active clients, without their state (Ctrl+K palette).</summary>
    Task<ApiResponse<IReadOnlyList<ClientChoiceDto>>> GetVisibleClientsAsync(CancellationToken ct = default);

    Task<ApiResponse<ClientDetailDto>> GetClientAsync(string code, CancellationToken ct = default);
    Task<ApiResponse<ClientHistoryDto>> GetClientHistoryAsync(string code, CancellationToken ct = default);

    /// <summary>Network block of the client page: client VLAN, OpenTofu state, discrepancies, origin of the machines.</summary>
    Task<ApiResponse<ClientEnvironmentDto>> GetClientEnvironmentAsync(string code, CancellationToken ct = default);

    /// <summary>Clients detected in the VLANs of the clients' datacenters.</summary>
    Task<ApiResponse<DetectedClientsDto>> GetDetectedClientsAsync(CancellationToken ct = default);

    /// <summary>Takes over a detected client: its page only, datacenter armed.</summary>
    Task<ApiResponse<ClientDto>> TakeOverDetectedClientAsync(ClientTakeOverRequest request, CancellationToken ct = default);

    /// <summary>"Compose an environment" (network): allowed datacenters, next free client number, launchers.</summary>
    Task<ApiResponse<ClientNetworkDeploySetupDto>> GetClientNetworkSetupAsync(CancellationToken ct = default);

    /// <summary>What the client's network will create and the collisions, without writing anything.</summary>
    Task<ApiResponse<ClientNetworkDeployPlanDto>> PlanClientNetworkAsync(ClientNetworkDeployRequest request, CancellationToken ct = default);

    /// <summary>Runs the client's network through OpenTofu (plan reviewed, any destruction refused, then apply): the job.</summary>
    Task<ApiResponse<JobDto>> DeployClientNetworkAsync(ClientNetworkDeployRequest request, CancellationToken ct = default);

    /// <summary>Registered application packages (Settings › Clients), withdrawn ones included.</summary>
    Task<ApiResponse<IReadOnlyList<AppPackageDto>>> GetAppPackagesAsync(CancellationToken ct = default);

    /// <summary>Adds a package: downloaded, checksum compared, description read.</summary>
    Task<ApiResponse<AppPackageDto>> AddAppPackageAsync(AppPackageRequest request, CancellationToken ct = default);

    /// <summary>Checks a package's checksum again (different: withdrawn; matching: offered again).</summary>
    Task<ApiResponse<AppPackageDto>> VerifyAppPackageAsync(long id, CancellationToken ct = default);

    /// <summary>Starts, reboots or cleanly shuts down a VM of the client's pool.</summary>
    Task<ApiResponse<OperationResult>> ClientPowerAsync(string code, int vmId, PowerAction action, CancellationToken ct = default);

    /// <summary>Console of a client's VM (Support): single-use session, no arming, traced with the client.</summary>
    Task<ApiResponse<ConsoleTicketDto>> OpenClientConsoleAsync(string code, int vmId, CancellationToken ct = default);

    Task<ApiResponse<ArmingStatusDto>> GetClientArmingAsync(string code, CancellationToken ct = default);
    Task<ApiResponse<ArmingChallengeDto>> GetClientArmingChallengeAsync(string code, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> ArmClientAsync(string code, ArmRequest? request, CancellationToken ct = default);
    Task<ApiResponse<ArmingStatusDto>> DisarmClientAsync(string code, CancellationToken ct = default);

    // --- Client registry ---

    Task<ApiResponse<IReadOnlyList<ClientDto>>> GetClientRegistryAsync(CancellationToken ct = default);
    Task<ApiResponse<IReadOnlyList<DatacenterRef>>> GetClientRegistryDatacentersAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientSemaphoreChoicesDto>> GetClientSemaphoreEnvironmentsAsync(CancellationToken ct = default);
    Task<ApiResponse<ClientImportPreviewDto>> PreviewClientImportAsync(string datacenterId, CancellationToken ct = default);
    Task<ApiResponse<ClientImportResultDto>> ImportClientsAsync(ClientImportRequest request, CancellationToken ct = default);

    /// <summary>Preview of the import from Semaphore: one row per environment of the default project.</summary>
    Task<ApiResponse<ClientImportPreviewDto>> PreviewClientSemaphoreImportAsync(CancellationToken ct = default);

    /// <summary>Imports the chosen Semaphore environments (all importable ones if the list is empty).</summary>
    Task<ApiResponse<ClientImportResultDto>> ImportClientsFromSemaphoreAsync(ClientSemaphoreImportRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientDto>> CreateClientAsync(ClientUpsertRequest request, CancellationToken ct = default);
    Task<ApiResponse<ClientDto>> UpdateClientAsync(string code, ClientUpsertRequest request, CancellationToken ct = default);

    /// <summary>Disables or re-enables a client, without touching the rest of its page.</summary>
    Task<ApiResponse<ClientDto>> SetClientActiveAsync(string code, bool active, CancellationToken ct = default);

    /// <summary>Creates (or links, if it exists) the Semaphore environment of a client that has none.</summary>
    Task<ApiResponse<ClientDto>> CreateClientSemaphoreEnvironmentAsync(string code, CancellationToken ct = default);
}
