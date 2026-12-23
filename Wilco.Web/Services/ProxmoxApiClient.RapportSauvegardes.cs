using System.Globalization;
using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Reports › Backups and leftovers of a deleted VM ---

    public Task<ApiResponse<BackupsReportDto>> GetBackupsReportAsync(bool refresh = false, CancellationToken ct = default) =>
        refresh ? PostAsync<BackupsReportDto>("/reports/backups/refresh", new { }, ct) : GetAsync<BackupsReportDto>("/reports/backups", ct);

    public Task<ApiResponse<GuestRemainsDto>> GetGuestRemainsAsync(string datacenterId, int vmId, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<GuestRemainsDto>($"{Remains(datacenterId, vmId)}?refresh={Bool(refresh)}", ct);

    public Task<ApiResponse<IReadOnlyList<DeletedGuestDto>>> GetDeletedGuestsAsync(string datacenterId, bool refresh = false, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<DeletedGuestDto>>($"/datacenters/{E(datacenterId)}/deleted-guests?refresh={Bool(refresh)}", ct);

    public Task<ApiResponse<OperationResult>> RemoveLeftoverHaAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        SendApiAsync<OperationResult>(() => http.DeleteAsync(Url($"{Remains(datacenterId, vmId)}/ha"), ct), ct);

    public Task<ApiResponse<IReadOnlyList<GuestLifeEventDto>>> GetGuestLifeAsync(string datacenterId, int vmId, CancellationToken ct = default) =>
        GetAsync<IReadOnlyList<GuestLifeEventDto>>($"/audit/guests/{E(datacenterId)}/{vmId.ToString(CultureInfo.InvariantCulture)}/life", ct);

    private static string Remains(string datacenterId, int vmId) =>
        $"/datacenters/{E(datacenterId)}/remains/{vmId.ToString(CultureInfo.InvariantCulture)}";
}
