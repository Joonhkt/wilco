namespace Wilco.Services;

/// <summary>Base address of the API as seen by the interface (setting <c>ApiBaseUrl</c>), without a trailing slash: a single spelling for all its readers.</summary>
internal static class ApiBase
{
    public static string Of(IConfiguration configuration) => (configuration["ApiBaseUrl"] ?? "http://localhost:5078/api").TrimEnd('/');
}
