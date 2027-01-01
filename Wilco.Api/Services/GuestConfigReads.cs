using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Read of a guest's configuration from Proxmox, shared by the services that re-read it before acting.</summary>
internal static class GuestConfigReads
{
    /// <summary>Raw configuration of the guest (key → value), re-read from Proxmox by the read client of its datacenter.</summary>
    public static async Task<Dictionary<string, string>> RawConfigAsync(this IProxmoxClientFactory clients, GuestContext context, CancellationToken ct) =>
        PveJson.TextMap(await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config", ct: ct));

    /// <summary>
    ///     Configuration that a move copies: the running values of a VM (Proxmox leaves its pending changes behind), those of the next start for a
    ///     container (stopped first), with <see cref="RelocationSafetyRules.RawLxc" /> if it has raw lines.
    /// </summary>
    public static async Task<Dictionary<string, string>> MovedConfigAsync(this IProxmoxClientFactory clients, GuestContext context, CancellationToken ct)
    {
        var read = await clients.CreateReader(context.Datacenter).GetAsync<JsonElement>($"{context.Path}/config",
            context.Guest.Type == GuestType.Qemu ? new Dictionary<string, string?> { ["current"] = "1" } : null, ct);
        var config = PveJson.TextMap(read);
        if (read.ValueKind == JsonValueKind.Object && read.TryGetProperty("lxc", out var raw) && raw is { ValueKind: JsonValueKind.Array } && raw.GetArrayLength() > 0)
            config[RelocationSafetyRules.RawLxc] = "";
        return config;
    }
}
