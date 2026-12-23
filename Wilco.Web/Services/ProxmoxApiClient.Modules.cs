using Entities.Models;

namespace Wilco.Services;

public sealed partial class ProxmoxApiClient
{
    // --- Modules ---

    public Task<ApiResponse<T>> GetModuleAsync<T>(string path, CancellationToken ct = default) => GetAsync<T>(ModulePath(path), ct);

    public Task<ApiResponse<T>> PostModuleAsync<T>(string path, object body, CancellationToken ct = default) => PostAsync<T>(ModulePath(path), body, ct);

    /// <summary>Route relative to /api, without going up or absolute address ("/exemple", "/exemple/test").</summary>
    internal static string ModulePath(string path) =>
        path.StartsWith('/') && !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains("..", StringComparison.Ordinal) && !path.Contains("://", StringComparison.Ordinal)
            ? path
            : throw new ArgumentException("Route d'un module : « /<route> » relative à /api.", nameof(path));
}
