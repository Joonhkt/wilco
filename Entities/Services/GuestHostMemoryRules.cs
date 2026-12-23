using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Footprint of a VM on the RAM of its host (pure core, tested), basis of every placement computation: rebalancing, maintenance (target
///     reserve), evacuation, capacity simulation, Load. Proxmox's "RAM used" is as seen from the guest (balloon driver): the QEMU process,
///     however, keeps the allocated RAM as long as the balloon does not give it back. The display keeps the used RAM (PO rule).
/// </summary>
public static class GuestHostMemoryRules
{
    /// <summary>
    ///     RAM that the VM occupies on the host, as it arrives on a target: the balloon does not give its RAM back at the instant of a
    ///     migration, so never the guest's used RAM nor the balloon's minimum memory. 0 if it is stopped; the allocated RAM (cautious: the
    ///     balloon size is not read);
    ///     for a container (no balloon, cgroup), or a VM whose allocated RAM is unknown (0), its used RAM.
    /// </summary>
    public static long Footprint(bool running, long used, long allocated, bool container = false)
    {
        if (!running)
            return 0;
        if (container || allocated <= 0)
            return Math.Max(0, used);

        return allocated;
    }

    /// <summary>Footprint of a VM or a container of the inventory (paused: it keeps its memory).</summary>
    public static long Footprint(GuestSummary guest) =>
        Footprint(guest.IsRunning || guest.IsPaused, guest.MemUsed, guest.MemTotal, container: guest.Type == GuestType.Lxc);

    /// <summary>
    ///     Breakdown of the used RAM of a node: footprint of the running VMs, then the rest (system, cache, Ceph), never negative (a host that
    ///     swaps may have VMs exceeding its used RAM).
    /// </summary>
    public static (long Guests, long Others) NodeSplit(long nodeUsed, IEnumerable<long> footprints)
    {
        var guests = footprints.Sum();
        return (guests, Math.Max(0, nodeUsed - guests));
    }
}
