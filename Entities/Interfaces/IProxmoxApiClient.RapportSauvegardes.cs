using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Reports › Backups and leftovers of a deleted VM ---

    /// <summary>Reports › Backups: the last background reading; <paramref name="refresh" /> reads again first ("Read now").</summary>
    Task<ApiResponse<BackupsReportDto>> GetBackupsReportAsync(bool refresh = false, CancellationToken ct = default);

    /// <summary>
    ///     What remains of a deleted VM (backups, scheduled backups that mention it, HA resource, client page), read on call;
    ///     the backup lists come from the shared reading, read again only with <paramref name="refresh" />.
    /// </summary>
    Task<ApiResponse<GuestRemainsDto>> GetGuestRemainsAsync(string datacenterId, int vmId, bool refresh = false, CancellationToken ct = default);

    /// <summary>Deleted VMs of the datacenter that still have a backup (inventory, greyed-out rows).</summary>
    Task<ApiResponse<IReadOnlyList<DeletedGuestDto>>> GetDeletedGuestsAsync(string datacenterId, bool refresh = false, CancellationToken ct = default);

    /// <summary>"Clean up" the HA resource left by a deleted VM (arming required in production).</summary>
    Task<ApiResponse<OperationResult>> RemoveLeftoverHaAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Life of a deleted VM read from the log (creation, migrations, deletion), most recent first.</summary>
    Task<ApiResponse<IReadOnlyList<GuestLifeEventDto>>> GetGuestLifeAsync(string datacenterId, int vmId, CancellationToken ct = default);
}
