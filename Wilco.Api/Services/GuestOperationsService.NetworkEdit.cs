using Entities.Settings;
using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Existing network card of a VM or container: modified (<c>PUT …/config</c> with the netN line rebuilt, unknown
///     options kept) or removed (<c>delete=netN</c>, with the VM's <c>ipconfigN</c> if it exists).
/// </summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> UpdateNetworkAsync(string datacenterId, int vmId, string key, UpdateNetworkRequest request, AppUser user, CancellationToken ct)
    {
        if (!NicEditRules.IsKey(key))
            throw ApiException.Validation(Messages.Validation_NetKey);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        if (ProxmoxValidator.UpdateNetwork(request, context.Guest.Type) is { } error)
            throw ApiException.Validation(error);
        var choices = await ReadNetworkChoicesOrNoneAsync(datacenterId, vmId, ct);
        if (choices.Count > 0 && choices.All(c => c.Name != request.Bridge))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Network_NotOnNode, request.Bridge, context.Guest.Node));
        if (request.VlanTag is not null && choices.Count > 0 && !GuestNetworkChoices.TakesVlan(choices, request.Bridge))
            throw ApiException.Validation(Messages.Network_VlanOnVnet);
        var raw = await clients.RawConfigAsync(context, ct);
        if (!raw.TryGetValue(key, out var current))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Network_NotFound, key));
        if (!NicEditRules.IsShown(current, request.ShownMac))
            throw await RefusedAsync(context, user, AuditActions.NetworkEdit, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Network_ShownChanged, key)));
        // Two cards on the same MAC address: refused before sending (Proxmox accepts it and the VM's network gets scrambled).
        if (!string.IsNullOrEmpty(request.Mac) && NicEditRules.CardWithMac(raw, request.Mac, key) is not null)
            throw ApiException.Validation(Messages.Network_MacTaken);
        // Same address as another machine of the datacenter: refused too (Proxmox accepts it silently, the network gets scrambled). Only if the
        // MAC changes: two machines that already have it (clones that keep their addresses, container conversion) remain editable.
        if (NicEditRules.ChangesMac(current, request.Mac) && await MacOwnerAsync(context, request.Mac!, ct) is { } owner)
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Network_MacTakenBy, owner.Name, owner.VmId));
        var value = NicEditRules.Value(context.Guest.Type, current, request);
        return await ExecuteAsync(context, user, AuditActions.NetworkEdit,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_NetworkEdit, context.Guest.Name, key), $"{key} = {value}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { [key] = value }, ct), ct: ct);
    }

    /// <summary>
    ///     Other VM or container of the datacenter that already carries this MAC (configurations read in parallel, an unreadable one is ignored:
    ///     nothing is asserted), null if none.
    /// </summary>
    private async Task<GuestSummary?> MacOwnerAsync(GuestContext context, string mac, CancellationToken ct)
    {
        var others = (await inventory.GetDashboardAsync(context.Datacenter.Id, false, ct)).Guests
            .Where(g => g.DatacenterId == context.Datacenter.Id && g.VmId != context.Guest.VmId).OrderBy(g => g.VmId).ToList();
        var reader = clients.CreateReader(context.Datacenter);
        var found = new System.Collections.Concurrent.ConcurrentBag<GuestSummary>();
        await Parallel.ForEachAsync(others, new ParallelOptions { MaxDegreeOfParallelism = (int)Math.Max(1, settings.GetInteger(OperationsSettings.BulkParallelism)), CancellationToken = ct },
            async (guest, token) =>
            {
                try
                {
                    var config = PveJson.TextMap(await reader.GetAsync<JsonElement>(
                        $"nodes/{Uri.EscapeDataString(guest.Node)}/{InventoryMapper.PathSegment(guest.Type)}/{guest.VmId}/config", ct: token));
                    if (NicEditRules.CardWithMac(config, mac) is not null)
                        found.Add(guest);
                }
                catch (ApiException ex)
                {
                    logger.LogDebug("Configuration de {Guest} illisible pour la MAC : {Message}", guest.Name, ex.Message);
                }
            });
        return found.OrderBy(g => g.VmId).FirstOrDefault();
    }

    public async Task<OperationResult> RemoveNetworkAsync(string datacenterId, int vmId, string key, AppUser user, CancellationToken ct, string? shownMac = null)
    {
        if (!NicEditRules.IsKey(key))
            throw ApiException.Validation(Messages.Validation_NetKey);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var raw = await clients.RawConfigAsync(context, ct);
        if (!raw.TryGetValue(key, out var line))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Network_NotFound, key));
        if (!NicEditRules.IsShown(line, shownMac))
            throw await RefusedAsync(context, user, AuditActions.NetworkRemove, ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.Network_ShownChanged, key)));
        // The last card may go: a VM without network is allowed, the dialog says so beforehand.
        var delete = NicEditRules.DeleteList(key, raw.Keys);
        return await ExecuteAsync(context, user, AuditActions.NetworkRemove,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_NetworkRemove, context.Guest.Name, key), line,
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { ["delete"] = delete }, ct), ct: ct);
    }
}
