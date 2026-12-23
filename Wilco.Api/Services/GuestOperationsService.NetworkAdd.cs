using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>New network card of a VM or container: <c>PUT …/config</c> with the netN line at the first free number.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> AddNetworkAsync(string datacenterId, int vmId, AddNetworkRequest request, AppUser user, CancellationToken ct)
    {
        if (ProxmoxValidator.AddNetwork(request) is { } error)
            throw ApiException.Validation(error);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var choices = await ReadNetworkChoicesOrNoneAsync(datacenterId, vmId, ct);
        // Network missing on the node: refused (Proxmox would only say so at start); unreadable list: Proxmox decides.
        if (choices.Count > 0 && choices.All(c => c.Name != request.Bridge))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Network_NotOnNode, request.Bridge, context.Guest.Node));
        if (request.VlanTag is not null && choices.Count > 0 && !GuestNetworkChoices.TakesVlan(choices, request.Bridge))
            throw ApiException.Validation(Messages.Network_VlanOnVnet);
        var raw = await clients.RawConfigAsync(context, ct);
        var key = NicAddRules.NextKey(raw.Keys) ?? throw ApiException.Conflict(Messages.Network_NoFreeSlot);
        var lines = raw.Where(p => p.Key.StartsWith("net", StringComparison.Ordinal)).Select(p => p.Value).ToList();
        var value = NicAddRules.Value(context.Guest.Type, NicAddRules.LxcName(key, lines), request.Bridge, request.VlanTag, request.Model, request.Firewall);
        return await ExecuteAsync(context, user, AuditActions.AddNetwork,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_AddNetwork, context.Guest.Name, key, request.Bridge),
            $"{key} = {value}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { [key] = value }, ct), ct: ct);
    }
}
