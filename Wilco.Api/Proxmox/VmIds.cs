using System.Globalization;
using System.Text.Json;
using Entities.Resources;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>VM numbers of the cluster (GET /cluster/nextid): next free one, or check that a chosen number is free.</summary>
internal static class VmIds
{
    /// <summary>Answer of /cluster/nextid: number or text, depending on the Proxmox version.</summary>
    public static int Parse(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number ? value.GetInt32() : int.Parse(value.GetString()!, CultureInfo.InvariantCulture);

    /// <summary>Next free number of the cluster.</summary>
    public static async Task<int> NextAsync(ProxmoxClient reader, CancellationToken ct) =>
        Parse(await reader.GetAsync<JsonElement>("cluster/nextid", ct: ct));

    /// <summary>Is the number free in the cluster, read live (GET /cluster/nextid?vmid=N: 400 if taken)?</summary>
    public static async Task<bool> IsFreeAsync(ProxmoxClient reader, int vmId, CancellationToken ct)
    {
        try
        {
            await reader.GetAsync<JsonElement>("cluster/nextid", new Dictionary<string, string?> { ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture) }, ct);
            return true;
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == StatusCodes.Status400BadRequest)
        {
            return false;
        }
    }

    /// <summary>
    ///     Free number in the cluster (GET /cluster/nextid?vmid=N: 400 "VM N already exists" if taken); taken: "number already
    ///     taken" conflict. <paramref name="onTaken" /> is called first (log).
    /// </summary>
    public static async Task EnsureFreeAsync(ProxmoxClient reader, int vmId, CancellationToken ct, Action<ProxmoxApiException>? onTaken = null)
    {
        try
        {
            await reader.GetAsync<JsonElement>("cluster/nextid", new Dictionary<string, string?> { ["vmid"] = vmId.ToString(CultureInfo.InvariantCulture) }, ct);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == StatusCodes.Status400BadRequest)
        {
            onTaken?.Invoke(ex);
            // The next free number, without saying who holds the taken number (a limited account does not see all VMs); unreadable: the refusal alone.
            var next = await TryNextAsync(reader, ct);
            throw ApiException.Conflict(next is { } free ? F(Messages.NewVm_Refusal_VmIdTakenNext, vmId, free) : F(Messages.NewVm_Refusal_VmIdTaken, vmId));
        }
    }

    private static async Task<int?> TryNextAsync(ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            return await NextAsync(reader, ct);
        }
        catch (ProxmoxApiException)
        {
            return null;
        }
    }
}
