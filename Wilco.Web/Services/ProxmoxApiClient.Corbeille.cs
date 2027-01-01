using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Corbeille ---

    public Task<ApiResponse<IReadOnlyList<TrashItemDto>>> GetTrashAsync(CancellationToken ct = default) => GetAsync<IReadOnlyList<TrashItemDto>>("/trash", ct);

    public Task<ApiResponse<TrashRestoreResultDto>> RestoreTrashItemAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<TrashRestoreResultDto>(() => http.PostAsync(Url($"/trash/{id}/restore"), null, ct), ct);

    public Task<ApiResponse<bool>> EraseTrashItemAsync(long id, CancellationToken ct = default) =>
        SendApiAsync<bool>(() => http.DeleteAsync(Url($"/trash/{id}"), ct), ct);

    public Task<ApiResponse<int>> EmptyTrashAsync(long? through = null, CancellationToken ct = default) =>
        SendApiAsync<int>(() => http.DeleteAsync(Url(through is null ? "/trash" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"/trash?through={through}")), ct), ct);
}
