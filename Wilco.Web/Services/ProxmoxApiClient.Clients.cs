using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

/// <summary>Clients area: dashboard, client page, Guacamole, probes, history, VM operations, arming, registry.</summary>
public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<AccueilClientsDto>> GetAccueilClientsAsync(CancellationToken ct = default) => GetAsync<AccueilClientsDto>("/clients/accueil", ct);

    public Task<ApiResponse<ClientAlertsDto>> GetClientAlertsAsync(bool count = false, CancellationToken ct = default) =>
        GetAsync<ClientAlertsDto>(count ? "/clients/alerts?count=true" : "/clients/alerts", ct);

    public Task<ApiResponse<ClientsSupportDto>> GetClientsSupportAsync(CancellationToken ct = default) => GetAsync<ClientsSupportDto>("/clients/support", ct);

    public Task<ApiResponse<IReadOnlyList<ClientChoiceDto>>> GetVisibleClientsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ClientChoiceDto>>("/clients", ct);

    public Task<ApiResponse<ClientDetailDto>> GetClientAsync(string code, CancellationToken ct = default) => GetAsync<ClientDetailDto>($"/clients/{E(code)}", ct);

    public Task<ApiResponse<ClientEnvironmentDto>> GetClientEnvironmentAsync(string code, CancellationToken ct = default) =>
        GetAsync<ClientEnvironmentDto>($"/clients/{E(code)}/environment", ct);

    public Task<ApiResponse<DetectedClientsDto>> GetDetectedClientsAsync(CancellationToken ct = default) =>
        GetAsync<DetectedClientsDto>("/clients-registry/detected", ct);

    public Task<ApiResponse<ClientDto>> TakeOverDetectedClientAsync(ClientTakeOverRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDto>("/clients-registry/detected/take-over", request, ct);

    public Task<ApiResponse<ClientNetworkDeploySetupDto>> GetClientNetworkSetupAsync(CancellationToken ct = default) =>
        GetAsync<ClientNetworkDeploySetupDto>("/clients-network/setup", ct);

    public Task<ApiResponse<ClientNetworkDeployPlanDto>> PlanClientNetworkAsync(ClientNetworkDeployRequest request, CancellationToken ct = default) =>
        PostAsync<ClientNetworkDeployPlanDto>("/clients-network/plan", request, ct);

    public Task<ApiResponse<JobDto>> DeployClientNetworkAsync(ClientNetworkDeployRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>("/clients-network", request, ct);

    public Task<ApiResponse<IReadOnlyList<AppPackageDto>>> GetAppPackagesAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<AppPackageDto>>("/app-packages", ct);

    public Task<ApiResponse<AppPackageDto>> AddAppPackageAsync(AppPackageRequest request, CancellationToken ct = default) =>
        PostAsync<AppPackageDto>("/app-packages", request, ct);

    public Task<ApiResponse<AppPackageDto>> VerifyAppPackageAsync(long id, CancellationToken ct = default) =>
        PostAsync<AppPackageDto>($"/app-packages/{id.ToString(CultureInfo.InvariantCulture)}/verify", new { }, ct);

    public Task<ApiResponse<ClientHistoryDto>> GetClientHistoryAsync(string code, CancellationToken ct = default) =>
        GetAsync<ClientHistoryDto>($"/clients/{E(code)}/history", ct);

    public Task<ApiResponse<OperationResult>> ClientPowerAsync(string code, int vmId, PowerAction action, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/clients/{E(code)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}/power", new ClientPowerRequest { Action = action }, ct);

    public Task<ApiResponse<ConsoleTicketDto>> OpenClientConsoleAsync(string code, int vmId, CancellationToken ct = default) =>
        PostAsync<ConsoleTicketDto>($"/clients/{E(code)}/vms/{vmId.ToString(CultureInfo.InvariantCulture)}/console", new { }, ct);

    public Task<ApiResponse<ArmingStatusDto>> GetClientArmingAsync(string code, CancellationToken ct = default) =>
        GetAsync<ArmingStatusDto>($"/clients/{E(code)}/arming", ct);

    public Task<ApiResponse<ArmingChallengeDto>> GetClientArmingChallengeAsync(string code, CancellationToken ct = default) =>
        PostAsync<ArmingChallengeDto>($"/clients/{E(code)}/arming/challenge", new { }, ct);

    public Task<ApiResponse<ArmingStatusDto>> ArmClientAsync(string code, ArmRequest? request, CancellationToken ct = default) =>
        PostAsync<ArmingStatusDto>($"/clients/{E(code)}/arming", request ?? new ArmRequest(), ct);

    public Task<ApiResponse<ArmingStatusDto>> DisarmClientAsync(string code, CancellationToken ct = default) =>
        SendApiAsync<ArmingStatusDto>(() => http.DeleteAsync(Url($"/clients/{E(code)}/arming"), ct), ct);

    // --- Client registry ---

    public Task<ApiResponse<IReadOnlyList<ClientDto>>> GetClientRegistryAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<ClientDto>>("/clients-registry", ct);

    public Task<ApiResponse<IReadOnlyList<DatacenterRef>>> GetClientRegistryDatacentersAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DatacenterRef>>("/clients-registry/datacenters", ct);

    public Task<ApiResponse<ClientSemaphoreChoicesDto>> GetClientSemaphoreEnvironmentsAsync(CancellationToken ct = default) =>
        GetAsync<ClientSemaphoreChoicesDto>("/clients-registry/semaphore-environments", ct);

    public Task<ApiResponse<ClientImportPreviewDto>> PreviewClientImportAsync(string datacenterId, CancellationToken ct = default) =>
        GetAsync<ClientImportPreviewDto>($"/clients-registry/import/{E(datacenterId)}", ct);

    public Task<ApiResponse<ClientImportResultDto>> ImportClientsAsync(ClientImportRequest request, CancellationToken ct = default) =>
        PostAsync<ClientImportResultDto>("/clients-registry/import", request, ct);

    public Task<ApiResponse<ClientImportPreviewDto>> PreviewClientSemaphoreImportAsync(CancellationToken ct = default) =>
        GetAsync<ClientImportPreviewDto>("/clients-registry/import-semaphore", ct);

    public Task<ApiResponse<ClientImportResultDto>> ImportClientsFromSemaphoreAsync(ClientSemaphoreImportRequest request, CancellationToken ct = default) =>
        PostAsync<ClientImportResultDto>("/clients-registry/import-semaphore", request, ct);

    public Task<ApiResponse<ClientDto>> CreateClientAsync(ClientUpsertRequest request, CancellationToken ct = default) =>
        PostAsync<ClientDto>("/clients-registry", request, ct);

    public Task<ApiResponse<ClientDto>> UpdateClientAsync(string code, ClientUpsertRequest request, CancellationToken ct = default) =>
        SendApiAsync<ClientDto>(() => http.PutAsJsonAsync(Url($"/clients-registry/{E(code)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<ClientDto>> SetClientActiveAsync(string code, bool active, CancellationToken ct = default) =>
        SendApiAsync<ClientDto>(() => http.PutAsJsonAsync(Url($"/clients-registry/{E(code)}/active"), new ClientActiveRequest { Active = active }, _PostOptions, ct), ct);

    public Task<ApiResponse<ClientDto>> CreateClientSemaphoreEnvironmentAsync(string code, CancellationToken ct = default) =>
        PostAsync<ClientDto>($"/clients-registry/{E(code)}/semaphore-environment", new { }, ct);
}
