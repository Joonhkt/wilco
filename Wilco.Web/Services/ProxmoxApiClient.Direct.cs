using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    public Task<ApiResponse<MyLiveWindowDto>> GetMyLiveWindowAsync(CancellationToken ct = default) => GetAsync<MyLiveWindowDto>("/me/live-window", ct);

    public Task<ApiResponse<MyLiveWindowDto>> SetMyLiveWindowAsync(int? minutes, CancellationToken ct = default) =>
        SendApiAsync<MyLiveWindowDto>(() => http.PutAsJsonAsync(Url("/me/live-window"), new MyLiveWindowRequest { Minutes = minutes }, _PostOptions, ct), ct);
}
