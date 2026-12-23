using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Wall screens ---

    public Task<ApiResponse<IReadOnlyList<WallDto>>> GetWallsAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<WallDto>>("/walls", ct);

    public Task<ApiResponse<WallExtras>> GetWallExtrasAsync(CancellationToken ct = default) => GetAsync<WallExtras>("/wall-extras", ct);

    public Task<ApiResponse<WallExtras>> GetWallExtrasAsync(IReadOnlyList<string> windows, CancellationToken ct = default) =>
        GetAsync<WallExtras>(windows.Count == 0 ? "/wall-extras" : $"/wall-extras?windows={E(string.Join(',', windows))}", ct);

    public Task<ApiResponse<WallDto>> GetWallAsync(string name, CancellationToken ct = default) => GetAsync<WallDto>($"/walls/{E(name)}", ct);

    public Task<ApiResponse<WallDto>> CreateWallAsync(WallSaveRequest request, CancellationToken ct = default) =>
        SendApiAsync<WallDto>(() => http.PostAsJsonAsync(Url("/walls"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<WallDto>> SaveWallAsync(string name, WallSaveRequest request, CancellationToken ct = default) =>
        SendApiAsync<WallDto>(() => http.PutAsJsonAsync(Url($"/walls/{E(name)}"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> DeleteWallAsync(string name, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/walls/{E(name)}"), ct), ct);

    public Task<ApiResponse<WallDto>> DuplicateWallAsync(string name, CancellationToken ct = default) =>
        SendApiAsync<WallDto>(() => http.PostAsync(Url($"/walls/{E(name)}/duplicate"), null, ct), ct);

    public Task<ApiResponse<IReadOnlyList<WallLinkDto>>> GetWallLinksAsync(string name, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<WallLinkDto>>($"/walls/{E(name)}/links", ct);

    public Task<ApiResponse<IReadOnlyDictionary<int, int>>> GetWallLinkCountsAsync(CancellationToken ct = default) =>
        GetAsync<IReadOnlyDictionary<int, int>>("/wall-links/counts", ct);

    public Task<ApiResponse<WallLinkCreatedDto>> CreateWallLinkAsync(string name, WallLinkCreateRequest request, CancellationToken ct = default) =>
        SendApiAsync<WallLinkCreatedDto>(() => http.PostAsJsonAsync(Url($"/walls/{E(name)}/links"), request, _PostOptions, ct), ct);

    public Task<ApiResponse<bool>> RevokeWallLinkAsync(string name, long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/walls/{E(name)}/links/{id}"), ct), ct);
}
