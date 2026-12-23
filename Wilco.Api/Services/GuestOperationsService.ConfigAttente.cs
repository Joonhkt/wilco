using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     "Keep current" (Reboot window of the page): the pending change of this key is canceled (PUT …/config revert=key),
    ///     under the arming veto, audited (success and failure).
    /// </summary>
    Task<OperationResult> RevertPendingConfigAsync(string datacenterId, int vmId, string key, AppUser user, CancellationToken ct);
}

/// <summary>Pending config changes of a running VM: GET …/pending (page read) and revert of a key.</summary>
internal sealed partial class GuestOperationsService
{
    /// <summary>
    ///     Pending changes read for the page; a refused read gives "cannot read" (a grey line in Resources). The
    ///     changes read update the inventory (notified if they change).
    /// </summary>
    private async Task<PendingConfigDto> ReadPendingConfigAsync(GuestContext context, ProxmoxClient reader, CancellationToken ct)
    {
        try
        {
            var changes = PendingConfigRules.Changes(PendingConfigParser.Parse(await reader.GetAsync<JsonElement>($"{context.Path}/pending", ct: ct)), running: true);
            if (pendingConfig.Set(context.Datacenter.Id, context.Guest.VmId, changes))
                await notifier.InventoryChangedAsync(context.Datacenter.Id);
            return new PendingConfigDto { Changes = changes };
        }
        catch (ApiException ex)
        {
            logger.LogDebug(ex, "Config en attente de {Path} illisible", context.Path);
            return new PendingConfigDto { Readable = false };
        }
    }

    public async Task<OperationResult> RevertPendingConfigAsync(string datacenterId, int vmId, string key, AppUser user, CancellationToken ct)
    {
        if (!PendingConfigRules.IsValidKey(key))
            throw ApiException.Validation(Messages.PendingConfig_InvalidKey);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var changes = PendingConfigRules.Changes(PendingConfigParser.Parse(await reader.GetAsync<JsonElement>($"{context.Path}/pending", ct: ct)), running: true);
        if (PendingConfigRules.Find(changes, key) is null)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.PendingConfig_NothingToRevert, key, context.Guest.Name));
        var result = await ExecuteAsync(context, user, AuditActions.PendingRevert,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_PendingRevert, context.Guest.Name, PendingConfigRules.Label(key)), $"revert={key}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["revert"] = key }, ct), ct: ct);
        pendingConfig.Set(context.Datacenter.Id, vmId, [.. changes.Where(c => !string.Equals(c.Key, key, StringComparison.Ordinal))]);
        return result;
    }
}
