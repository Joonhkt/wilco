using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Application templates: management (Tools › App templates), launch on a VM ---

    Task<ApiResponse<IReadOnlyList<AppTemplateDto>>> GetAppTemplatesAsync(CancellationToken ct = default);

    Task<ApiResponse<AppTemplateDto>> SaveAppTemplateAsync(long? id, AppTemplateSaveRequest request, CancellationToken ct = default);

    Task<ApiResponse<bool>> DeleteAppTemplateAsync(long id, CancellationToken ct = default);

    Task<ApiResponse<AppTemplateDto>> UploadAppTemplateFileAsync(long id, string fileName, Stream content, long length, CancellationToken ct = default);

    Task<ApiResponse<IReadOnlyList<AppTemplateLaunchDto>>> GetLaunchableAppTemplatesAsync(CancellationToken ct = default);

    Task<ApiResponse<AppInstallChoicesDto>> GetAppInstallChoicesAsync(string datacenterId, int vmId, CancellationToken ct = default);

    Task<ApiResponse<JobDto>> InstallAppAsync(AppInstallRequest request, CancellationToken ct = default);

    /// <summary>Plan of an installation to sign with a passkey ("Production arming by passkey").</summary>
    Task<ApiResponse<AppInstallPlanDto>> PlanAppInstallAsync(AppInstallRequest request, CancellationToken ct = default);
}
