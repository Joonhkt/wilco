namespace Entities.Services;

/// <summary>Displayed vCPUs of a VM or a container, as Proxmox really gives them. Pure core, tested.</summary>
public static class GuestCpuRules
{
    /// <summary>
    ///     Displayed vCPUs: sockets × cores; VM with "vcpus" (active vCPUs, CPU hotplug): that number, out of the sockets × cores maximum;
    ///     container without "cores" (<paramref name="cores" /> at 0): no limit, it takes all the host cores (<paramref name="hostCpus" />,
    ///     the inventory maxcpu; 0 if unknown).
    /// </summary>
    public static GuestCpuShown Shown(bool container, int sockets, int cores, int hostCpus, int? vcpus = null)
    {
        if (container && cores <= 0)
            return new GuestCpuShown(Math.Max(0, hostCpus), true);
        var max = Math.Max(1, sockets) * Math.Max(1, cores);
        return !container && vcpus is > 0 and var active && active < max ? new GuestCpuShown(active, false, max) : new GuestCpuShown(max, false);
    }

    /// <summary>
    ///     What the VM really uses: the configuration read (pending changes included) may announce 2 cores while the running VM still has 1
    ///     (<paramref name="runningCpus" />, the inventory maxcpu). The current number is shown, the next one in
    ///     <see cref="GuestCpuShown.AfterRestart" />. Container, stopped VM, limited active vCPUs or unknown current number: unchanged.
    /// </summary>
    public static GuestCpuShown Running(GuestCpuShown configured, bool container, bool isRunning, int runningCpus)
    {
        ArgumentNullException.ThrowIfNull(configured);
        return container || !isRunning || runningCpus <= 0 || configured.Unlimited || configured.Of is not null || configured.Vcpus == runningCpus
            ? configured
            : configured with { Vcpus = runningCpus, AfterRestart = configured.Vcpus };
    }
}

/// <summary>
///     vCPUs to display; <paramref name="Unlimited" />: container without a core limit (all those of the host); <paramref name="Of" />:
///     sockets × cores maximum when only <paramref name="Vcpus" /> are active ("vcpus"), null otherwise.
/// </summary>
public sealed record GuestCpuShown(int Vcpus, bool Unlimited, int? Of = null)
{
    /// <summary>Running VM whose cores have a pending change: the number that will apply on restart (<see cref="Vcpus" /> remains the current one).</summary>
    public int? AfterRestart { get; init; }
}
