using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     PCI or USB device passed to a VM through a datacenter mapping: <c>PUT …/config</c> with hostpciN or usbN
///     on the first free slot. Refused under HA (the device ties the VM to a node) and for a mapping absent from the VM's node.
/// </summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> AddDeviceAsync(string datacenterId, int vmId, GuestDeviceAddRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var reader = clients.CreateReader(context.Datacenter);
        var mappings = (await NodeDevicesService.ReadMappingsAsync(reader, ct)).Mappings;
        if (NodeDeviceRules.AddRefusal(request, context.Guest.Type, context.Guest.Name, context.Guest.HaState, context.Guest.Node, mappings) is { } refusal)
            throw ApiException.InvalidState(refusal);
        var raw = PveJson.TextMap(await reader.GetAsync<JsonElement>($"{context.Path}/config", ct: ct));
        var key = NodeDeviceRules.NextSlot(raw.Keys, request.Type) ?? throw ApiException.Conflict(Messages.Device_NoSlot);
        var value = NodeDeviceRules.DeviceValue(request);
        return await ExecuteAsync(context, user, AuditActions.GuestDeviceAdd,
            string.Format(CultureInfo.CurrentCulture, Messages.Task_AddDevice, context.Guest.Name, key, request.Mapping),
            $"{key} = {value}",
            client => client.PutAsync($"{context.Path}/config", new Dictionary<string, string?> { [key] = value }, ct), ct: ct);
    }
}
