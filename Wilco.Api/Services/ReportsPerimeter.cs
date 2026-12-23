using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Reports of an account limited to pools or VMs of a datacenter ("reports only on their resources"):
///     their VMs only; never a node, the cluster, Ceph, the capacity or a counter of the whole datacenter (no oracle), nor the text of a
///     read error (addresses, nodes). The infrastructure reports (capacity on failure, updates, Ceph, network, availability)
///     stay with the readers of the whole datacenter.
/// </summary>
internal static class ReportsPerimeter
{
    /// <summary>Numbers of the caller's VMs in each datacenter of which they only read a part (pool, VM, object group); empty otherwise.</summary>
    public static async Task<Dictionary<string, HashSet<int>>> PartialAsync(AccessScope read, IDatacenterRepository datacenters, IInventoryService inventory,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        var result = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        if (read.IsEverything || read.IsEmpty)
            return result;
        foreach (var dc in (await datacenters.GetAllAsync(ct)).Where(d => !read.CoversDatacenter(d.Id) && read.TouchesDatacenter(d.Id)))
            result[dc.Id] = await GuestsAsync(read, dc, inventory, ct);
        return result;
    }

    /// <summary>Numbers of the caller's VMs in a datacenter; inventory unreadable: none (never an error that would name the infrastructure).</summary>
    public static async Task<HashSet<int>> GuestsAsync(AccessScope read, DatacenterRecord datacenter, IInventoryService inventory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(inventory);
        try
        {
            return [.. read.Filter(await inventory.GetGuestsAsync(datacenter, ct)).Select(g => g.VmId)];
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            return [];
        }
    }

    /// <summary>Load and optimization: the block reduced to the VMs of <paramref name="mine" /> (VM numbers of the block's datacenter).</summary>
    public static LoadDatacenterDto Reduce(LoadDatacenterDto block, Func<int, bool> mine)
    {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(mine);
        var empty = new LoadDatacenterDto { DatacenterId = block.DatacenterId, DatacenterName = block.DatacenterName, Partial = true };
        if (block.Error is not null)
            return empty with { Error = Messages.Load_Perimeter_Unreadable };
        return empty with
        {
            CoveredFrom = block.CoveredFrom, CoveredTo = block.CoveredTo, CoveredSeconds = block.CoveredSeconds, CoverageShort = block.CoverageShort,
            StepSeconds = block.StepSeconds,
            Saturated = [.. block.Saturated.Where(s => mine(s.VmId))],
            CpuGuests = [.. block.CpuGuests.Where(g => mine(g.VmId))],
            MemoryGuests = [.. block.MemoryGuests.Where(g => mine(g.VmId))],
            MemoryAboveAllocated = [.. block.MemoryAboveAllocated.Where(g => mine(g.VmId))]
        };
    }
}
