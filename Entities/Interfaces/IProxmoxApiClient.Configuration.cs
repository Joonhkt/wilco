using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Administration › Exporter / Importer ---

    /// <summary>Number of rows of each part of the configuration.</summary>
    Task<ApiResponse<ConfigurationSummaryDto>> GetConfigurationSummaryAsync(CancellationToken ct = default);

    /// <summary>Exports the ticked parts: a base64 .zip.</summary>
    Task<ApiResponse<ConfigurationExportDto>> ExportConfigurationAsync(ConfigurationExportRequest request, CancellationToken ct = default);

    /// <summary>Checks a file (nothing is written).</summary>
    Task<ApiResponse<ConfigurationImportReportDto>> VerifyConfigurationAsync(ConfigurationImportRequest request, CancellationToken ct = default);

    /// <summary>Imports the chosen parts.</summary>
    Task<ApiResponse<ConfigurationImportReportDto>> ImportConfigurationAsync(ConfigurationImportRequest request, CancellationToken ct = default);

    /// <summary>The demo package can be loaded (demo image, empty database).</summary>
    Task<ApiResponse<ConfigurationDemoDto>> GetConfigurationDemoAsync(CancellationToken ct = default);

    /// <summary>Loads the demo package, without arming.</summary>
    Task<ApiResponse<ConfigurationImportReportDto>> LoadConfigurationDemoAsync(CancellationToken ct = default);
}
