using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Cloud-init (VM page, team SSH keys) ---

    public Task<ApiResponse<CloudInitDto>> GetCloudInitAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<CloudInitDto>($"{Guest(datacenterId, vmId)}/cloudinit", ct);

    public Task<ApiResponse<CloudInitUserDataDto>> GetCloudInitUserDataAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<CloudInitUserDataDto>($"{Guest(datacenterId, vmId)}/cloudinit/user-data", ct);

    public Task<ApiResponse<NewVmVnetDto>> GetCloudInitNetworkAsync(string datacenterId, int vmId, string bridge, CancellationToken ct = default) =>
        GetAsync<NewVmVnetDto>($"{Guest(datacenterId, vmId)}/cloudinit/network?bridge={Uri.EscapeDataString(bridge)}", ct);

    public Task<ApiResponse<OperationResult>> SetCloudInitAsync(string datacenterId, int vmId, CloudInitUpdateRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/cloudinit"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<OperationResult>> RegenerateCloudInitAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"{Guest(datacenterId, vmId)}/cloudinit/regenerate", new { }, ct);

    public Task<ApiResponse<CloudInitDumpDto>> DumpCloudInitAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<CloudInitDumpDto>($"{Guest(datacenterId, vmId)}/cloudinit/dump", ct);

    public Task<ApiResponse<IReadOnlyList<CloudInitTeamKeyDto>>> GetCloudInitKeysAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<CloudInitTeamKeyDto>>("/cloudinit/keys", ct);

    public Task<ApiResponse<CloudInitTeamKeyDto>> AddCloudInitKeyAsync(CloudInitTeamKeyRequest request, CancellationToken ct = default) =>
        PostAsync<CloudInitTeamKeyDto>("/cloudinit/keys", request, ct);

    public Task<ApiResponse<CloudInitTeamKeyDto>> SetCloudInitKeyDefaultAsync(long id, bool value, CancellationToken ct = default) =>
        SendApiAsync<CloudInitTeamKeyDto>(() => http.PutAsync(Url($"/cloudinit/keys/{id.ToString(CultureInfo.InvariantCulture)}/default?value={Bool(value)}"), null, ct), ct);

    public Task<ApiResponse<bool>> DeleteCloudInitKeyAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/cloudinit/keys/{id.ToString(CultureInfo.InvariantCulture)}"), ct), ct);
}
