using System.Text.Json;
using Entities.Models;
using Entities.Resources;

namespace Wilco.Services;

/// <summary>
///     Opening of a streaming relay to the API (downloads, application files, enrollment, MCP): an unreachable API gives a 502 with
///     the usual JSON error (<see cref="ApiResponse{T}" />), never the interface error page.
/// </summary>
internal static class ApiRelay
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    /// <summary>The API response; null when it does not answer (the 502 is already written) or the browser has left.</summary>
    public static async Task<HttpResponseMessage?> OpenAsync(HttpContext http, Func<Task<HttpResponseMessage>> open)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(open);
        try
        {
            return await open();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException && !http.RequestAborted.IsCancellationRequested)
        {
            await UnreachableAsync(http);
            return null;
        }
    }

    private static async Task UnreachableAsync(HttpContext http)
    {
        http.Response.StatusCode = StatusCodes.Status502BadGateway;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.ContentType = "application/json; charset=utf-8";
        await JsonSerializer.SerializeAsync(http.Response.Body,
            ApiResponse<object>.FailWithDetails(ApiErrorCodes.TransportError, Messages.Error_Network_Connection, null), _Json, http.RequestAborted);
    }
}
