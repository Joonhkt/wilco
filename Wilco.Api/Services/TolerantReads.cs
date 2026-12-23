using System.Text.Json;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Tolerant reads of Proxmox or PBS: a refusal (API endpoint absent on this version, missing permission, silent node) does not throw.</summary>
internal static class TolerantReads
{
    /// <summary>Optional read: a refusal returns null, we do without.</summary>
    public static async Task<T?> OptionalAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (ApiException)
        {
            return null;
        }
    }

    /// <summary>Optional read of a path (single node without a cluster, no SDN, VM gone): empty rather than an error.</summary>
    public static async Task<JsonElement> OptionalAsync(ProxmoxClient reader, string path, CancellationToken ct)
    {
        try
        {
            return await reader.GetAsync<JsonElement>(path, ct: ct);
        }
        catch (ApiException)
        {
            return default;
        }
    }

    /// <summary>Read of a part of a screen: a refusal is returned with its message, not thrown.</summary>
    public static async Task<(T? Value, string? Error)> TryAsync<T>(Func<Task<T>> read)
    {
        try
        {
            return (await read(), null);
        }
        catch (ApiException ex)
        {
            return (default, ex.Message);
        }
    }
}
