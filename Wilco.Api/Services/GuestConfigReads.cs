using System.Text.Json;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Read of a guest's configuration from Proxmox, shared by the services that re-read it before acting.</summary>
internal static class GuestConfigReads
{
    /// <summary>Raw configuration of the guest (key → value), re-read from Proxmox by the read client of its datacenter.</summary>
    public static async Task<Dictionary<string, string>> RawConfigAsync(this IProxmoxClientFactory clients, GuestContext context, CancellationToken ct) =>
        PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
}
