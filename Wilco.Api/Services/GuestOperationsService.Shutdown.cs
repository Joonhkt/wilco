using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     State of a VM read at the source (not the cached inventory): running, clean shutdown in progress, bytes written since QEMU
///     started (null if Proxmox does not give it).
/// </summary>
public sealed record GuestLiveState(bool Running, bool ShuttingDown, long? DiskWrite = null);

public partial interface IGuestOperationsService
{
    /// <summary>
    ///     State read again from Proxmox (status/current) and clean shutdown in progress (qmshutdown or vzshutdown task in the cluster list): during
    ///     the shutdown, the VM still says it is running; a start skipped on the faith of the cache would leave it stopped. Shutdown in progress
    ///     false if the tasks are unreadable.
    /// </summary>
    Task<GuestLiveState> LiveStateAsync(string datacenterId, int vmId, CancellationToken ct);
}

internal sealed partial class GuestOperationsService
{
    public async Task<GuestLiveState> LiveStateAsync(string datacenterId, int vmId, CancellationToken ct)
    {
        var context = await inventory.FindGuestAsync(datacenterId, vmId, ct);
        var status = await clients.CreateReader(context.Datacenter).GetAsync<PveGuestStatus>($"{context.Path}/status/current", ct: ct);
        var running = (status.Status ?? context.Guest.Status) == "running";
        return new GuestLiveState(running, running && await ShutdownRunningAsync(context, ct), status.Diskwrite);
    }
}
