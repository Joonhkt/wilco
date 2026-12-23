using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>VM tags (Proxmox configuration) replaced at once; empty: removed; audited.</summary>
    Task<OperationResult> SetTagsAsync(string datacenterId, int vmId, IReadOnlyList<string> tags, AppUser user, CancellationToken ct);

    /// <summary>VM pool changed: moved in one call (allow-move); empty: removed from its pool; audited.</summary>
    Task<OperationResult> SetPoolAsync(string datacenterId, int vmId, string pool, AppUser user, CancellationToken ct);
}

/// <summary>Tags (PUT …/config) and pool (PUT /pools/{pool}) of a VM, by the path of the other operations: audit, tracking, invalidation.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> SetTagsAsync(string datacenterId, int vmId, IReadOnlyList<string> tags, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (ProxmoxValidator.GuestTags(tags) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var form = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (tags.Count == 0)
            form["delete"] = "tags";
        else
            form["tags"] = string.Join(';', tags);
        return await ExecuteAsync(context, user, AuditActions.GuestTags, string.Format(CultureInfo.CurrentCulture, Messages.Task_GuestTags, context.Guest.Name),
            tags.Count == 0 ? "tags retirés" : $"tags={string.Join(';', tags)}", client => client.PutAsync($"{context.Path}/config", form, ct), ct: ct);
    }

    public async Task<OperationResult> SetPoolAsync(string datacenterId, int vmId, string pool, AppUser user, CancellationToken ct)
    {
        pool = (pool ?? "").Trim();
        if (ProxmoxValidator.PoolId(pool) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var old = context.Guest.Pool ?? "";
        var id = vmId.ToString(CultureInfo.InvariantCulture);
        return await ExecuteAsync(context, user, AuditActions.GuestPool, string.Format(CultureInfo.CurrentCulture, Messages.Task_GuestPool, context.Guest.Name),
            $"pool : {(old.Length == 0 ? "-" : old)} → {(pool.Length == 0 ? "-" : pool)}", async client =>
            {
                // Move in a single call (allow-move=1, PVE 8 and 9): the VM is never left without a pool. Without this parameter (old PVE):
                // removal from the old one then addition to the new one, and put back in the old one if the addition is refused.
                if (old == pool)
                    return null;
                if (pool.Length == 0)
                    return await client.PutAsync(PoolPath(old), new Dictionary<string, string?> { ["vms"] = id, ["delete"] = "1" }, ct);
                if (old.Length == 0)
                    return await client.PutAsync(PoolPath(pool), new Dictionary<string, string?> { ["vms"] = id }, ct);
                try
                {
                    return await client.PutAsync(PoolPath(pool), new Dictionary<string, string?> { ["vms"] = id, ["allow-move"] = "1" }, ct);
                }
                catch (ApiException ex) when (MentionsAllowMove(ex))
                {
                    await client.PutAsync(PoolPath(old), new Dictionary<string, string?> { ["vms"] = id, ["delete"] = "1" }, ct);
                    try
                    {
                        return await client.PutAsync(PoolPath(pool), new Dictionary<string, string?> { ["vms"] = id }, ct);
                    }
                    catch (ApiException)
                    {
                        await client.PutAsync(PoolPath(old), new Dictionary<string, string?> { ["vms"] = id }, CancellationToken.None);
                        throw;
                    }
                }
            }, ct: ct);
    }

    private static string PoolPath(string pool) => $"pools/{Uri.EscapeDataString(pool)}";

    /// <summary>Proxmox without "allow-move" (before PVE 8): verification error that names the parameter.</summary>
    private static bool MentionsAllowMove(ApiException ex) =>
        $"{ex.Message} {ex.TechnicalDetails}".Contains("allow-move", StringComparison.Ordinal);
}
