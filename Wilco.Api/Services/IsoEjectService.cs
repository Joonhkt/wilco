using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     ISO page: "Eject everywhere" (one ISO, from all the VMs that have it in a drive) and "Eject all" (all ISOs, from all the
///     VMs of the datacenter). One job, one step per VM, each audited by <see cref="IGuestOperationsService.SetCdromAsync" />; a drive
///     emptied in the meantime is skipped. Only the VMs in the person's "Configuration" scope are targeted.
/// </summary>
public interface IIsoEjectService
{
    Task<JobDto> EjectAsync(string datacenterId, IsoEjectRequest request, AppUser user, CancellationToken ct);
}

internal sealed class IsoEjectService(IInventoryService inventory, IIsoService isos, IGuestOperationsService guests, IJobRunner jobs, IAccessContext access)
    : IIsoEjectService
{
    public async Task<JobDto> EjectAsync(string datacenterId, IsoEjectRequest request, AppUser user, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var datacenter = await inventory.GetDatacenterAsync(datacenterId, ct);
        var library = await isos.GetLibraryAsync(datacenterId, ct);
        var files = library.Files.Where(f => request.VolId is null || f.VolId == request.VolId).ToList();
        var loaded = files.SelectMany(f => f.UsedBy).DistinctBy(v => v.VmId).OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (loaded.Count == 0)
            throw ApiException.Validation(Messages.Iso_NothingToEject);
        // Eject from a drive: "Configuration" on the VM, as on its page; VMs outside this scope are not touched.
        var scope = access.Scope(Capabilities.VmConfig);
        var pools = (await inventory.GetGuestsAsync(datacenter, ct)).ToDictionary(g => g.VmId, g => g.Pool);
        var vms = loaded.Where(v => pools.TryGetValue(v.VmId, out var pool) && scope.CoversGuest(datacenter.Id, v.VmId, pool)).ToList();
        if (vms.Count == 0)
            throw ApiException.Forbidden(Messages.Iso_Eject_NoRight);

        // Identity gate: each VM seen at start time (name, markers), re-checked just before emptying its drive; another machine under the
        // ID (VM recreated in the meantime) is skipped, its drive is never touched.
        var gate = await guests.ConfirmShownAsync([.. vms.Select(vm => new GuestTarget { DatacenterId = datacenterId, VmId = vm.VmId, Name = vm.Name })], ct);
        var steps = vms.Select(vm => new JobStep(F(Messages.Iso_Eject_Step, vm.Name), async (context, token) =>
        {
            try
            {
                await gate.PassAsync(new GuestTarget { DatacenterId = datacenterId, VmId = vm.VmId, Name = vm.Name }, token);
            }
            catch (ApiException ex)
            {
                context.Warn(F(Messages.Iso_Eject_OtherVm, vm.Name, vm.VmId, ex.Message));
                return null;
            }

            try
            {
                return (await guests.SetCdromAsync(datacenterId, vm.VmId, new GuestCdromRequest { Only = request.VolId }, user, token)).Upid;
            }
            catch (ApiException ex) when (ex.Message == Messages.Iso_NothingToEject)
            {
                await context.ReportAsync(Messages.Iso_Eject_AlreadyEmpty);
                return null;
            }
        })).ToList();
        var title = request.VolId is null
            ? F(Messages.Iso_Eject_JobAll, vms.Count)
            : F(Messages.Iso_Eject_JobOne, files.FirstOrDefault()?.Name ?? request.VolId, vms.Count);
        return await jobs.StartAsync(ToolIds.IsoEject, title, datacenter, user, steps, 1, $"/isos?dc={Uri.EscapeDataString(datacenterId)}");
    }
}
