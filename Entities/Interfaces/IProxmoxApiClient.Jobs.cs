using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Job history (in the database) ---

    /// <summary>An operation by its number (full or short): visible audit entries and job; not found or not visible: 404.</summary>
    Task<ApiResponse<OperationDto>> GetOperationAsync(string number, CancellationToken ct = default);

    /// <summary>Filtered and paginated job history, most recent first; the detail of a job remains <see cref="GetJobAsync" />.</summary>
    Task<ApiResponse<JobPage>> GetJobHistoryAsync(JobQuery query, CancellationToken ct = default);
}
