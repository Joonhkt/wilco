using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>Remains of a deleted VM (page "VM deleted"): its HA resource left without a VM, removed through the single point of passage.</summary>
internal sealed partial class GuestOperationsService
{
    public async Task<OperationResult> RemoveLeftoverHaAsync(string datacenterId, int vmId, AppUser user, CancellationToken ct)
    {
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        await EnsureGoneAsync(datacenterId, vmId, ct);
        var name = (await auditLog.GetGuestDeletionAsync(datacenterId, vmId, ct))?.Name ?? vmId.ToString(CultureInfo.InvariantCulture);
        var resources = await clients.CreateReader(datacenter).GetAsync<List<PveHaResource>>("cluster/ha/resources", ct: ct);
        var sid = resources.Select(r => r.Sid).FirstOrDefault(s => s == $"vm:{vmId}" || s == $"ct:{vmId}");
        // Context without a node: the VM no longer exists, no lock to read (ExecuteAsync); the audit keeps its name and number.
        var context = new GuestContext(datacenter, new GuestSummary
        {
            DatacenterId = datacenter.Id, DatacenterName = datacenter.Name, VmId = vmId, Name = name,
            Type = sid?.StartsWith("ct:", StringComparison.Ordinal) == true ? GuestType.Lxc : GuestType.Qemu
        });
        if (sid is null)
            throw await RefusedAsync(context, user, AuditActions.HaRemove,
                ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Remains_NoHa, name)));

        return await ExecuteAsync(context, user, AuditActions.HaRemove, "", $"sid={sid}; VM supprimée",
            client => client.DeleteAsync($"cluster/ha/resources/{Uri.EscapeDataString(sid)}", ct: ct), ct: ct);
    }

    /// <summary>Refuses if the VM still exists (read again without cache): its remains are only cleaned once it is gone.</summary>
    private async Task EnsureGoneAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        try
        {
            var context = await inventory.FindFreshGuestAsync(datacenterId, vmId, ct);
            throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Remains_GuestExists, context.DisplayName));
        }
        catch (ApiException ex) when (ex.Code == ApiErrorCodes.NotFound)
        {
            // Gone: its remains can be cleaned.
        }
    }
}
