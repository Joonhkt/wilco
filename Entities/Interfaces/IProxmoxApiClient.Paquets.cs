using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Package updates in VMs ---

    /// <summary>"Update packages" window: targeted VMs, what excludes them, snapshot name.</summary>
    Task<ApiResponse<GuestPackagesPlanDto>> PlanGuestPackagesAsync(GuestPackagesPlanRequest request, CancellationToken ct = default);

    /// <summary>Starts the package update of a datacenter's VMs (one job).</summary>
    Task<ApiResponse<JobDto>> StartGuestPackagesAsync(GuestPackagesRequest request, CancellationToken ct = default);

    /// <summary>VM page: reboot needed, possible action or the reason why not.</summary>
    Task<ApiResponse<GuestPackagesStateDto>> GetGuestPackagesStateAsync(string datacenterId, int vmId, CancellationToken ct = default);

    /// <summary>Outcome of a package update job (VMs to reboot, snapshots kept).</summary>
    Task<ApiResponse<GuestPackagesJobDto>> GetGuestPackagesJobAsync(string jobId, CancellationToken ct = default);

    /// <summary>"Delete the N snapshots" kept by this update job (job page): one job, one step per VM.</summary>
    Task<ApiResponse<JobDto>> DeleteGuestPackagesSnapshotsAsync(string jobId, CancellationToken ct = default);

    /// <summary>Cancels the still scheduled automatic deletion of a pre-update snapshot (it stays, to be deleted by hand).</summary>
    Task<ApiResponse<SnapshotAutoDto>> CancelSnapshotAutoDeleteAsync(long id, CancellationToken ct = default);
}
