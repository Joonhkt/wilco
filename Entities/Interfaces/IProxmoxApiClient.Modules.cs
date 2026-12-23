using Entities.Models;

namespace Entities.Interfaces;

public partial interface IProxmoxApiClient
{
    // --- Modules: a module reads and writes its own API without adding a method here ---

    /// <summary>GET of a route of a module's API ("/exemple", relative to /api).</summary>
    Task<ApiResponse<T>> GetModuleAsync<T>(string path, CancellationToken ct = default);

    /// <summary>POST of a route of a module's API (JSON body).</summary>
    Task<ApiResponse<T>> PostModuleAsync<T>(string path, object body, CancellationToken ct = default);
}
