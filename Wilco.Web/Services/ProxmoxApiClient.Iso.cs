using System.Net.Http.Headers;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- ISO (ISO page, CD drive of a VM) ---

    public Task<ApiResponse<IsoLibraryDto>> GetIsosAsync(string datacenterId, bool fresh = true, CancellationToken ct = default) =>
        GetAsync<IsoLibraryDto>($"/datacenters/{E(datacenterId)}/isos{(fresh ? "?fresh=true" : "")}", ct);

    public Task<ApiResponse<string>> CheckIsoUploadAsync(string datacenterId, string fileName, string? node, long length, CancellationToken ct = default) =>
        PostAsync<string>($"/datacenters/{E(datacenterId)}/isos/upload/check?fileName={E(fileName)}&length={length}{(string.IsNullOrEmpty(node) ? "" : $"&node={E(node)}")}",
            new { }, ct);

    public Task<ApiResponse<OperationResult>> UploadIsoAsync(string datacenterId, string fileName, string? node, Stream content, long length,
        TimeSpan timeout, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post,
                Url($"/datacenters/{E(datacenterId)}/isos/upload?fileName={E(fileName)}{(string.IsNullOrEmpty(node) ? "" : $"&node={E(node)}")}"));
            var body = new StreamContent(content, 81920);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Headers.ContentLength = length;
            request.Content = body;
            request.Options.Set(ApiTimeoutHandler.Timeout, timeout);
            return http.SendAsync(request, ct);
        }, ct);

    public Task<ApiResponse<OperationResult>> DownloadIsoAsync(string datacenterId, IsoDownloadRequest request, CancellationToken ct = default) =>
        PostAsync<OperationResult>($"/datacenters/{E(datacenterId)}/isos/download", request, ct);

    public Task<ApiResponse<OperationResult>> DeleteIsoAsync(string datacenterId, string volId, string? node, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(
            Url($"/datacenters/{E(datacenterId)}/isos?volId={E(volId)}{(string.IsNullOrEmpty(node) ? "" : $"&node={E(node)}")}"), ct), ct);

    public Task<ApiResponse<IsoRenameResultDto>> RenameIsoAsync(string datacenterId, IsoRenameRequest request, CancellationToken ct = default) =>
        PostAsync<IsoRenameResultDto>($"/datacenters/{E(datacenterId)}/isos/rename", request, ct);

    public Task<ApiResponse<IReadOnlyList<IsoFileDto>>> GetGuestIsosAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<IsoFileDto>>($"{Guest(datacenterId, vmId)}/isos", ct);

    public Task<ApiResponse<OperationResult>> SetCdromAsync(string datacenterId, int vmId, GuestCdromRequest request, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.PutAsJsonAsync(Url($"{Guest(datacenterId, vmId)}/cdrom"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<JobDto>> MoveIsosAsync(string datacenterId, IsoMoveRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/isos/move", request, ct);

    public Task<ApiResponse<JobDto>> EjectIsosAsync(string datacenterId, IsoEjectRequest request, CancellationToken ct = default) =>
        PostAsync<JobDto>($"/datacenters/{E(datacenterId)}/isos/eject", request, ct);
}
