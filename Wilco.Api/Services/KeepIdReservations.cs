using System.Collections.Concurrent;

namespace Wilco.Api.Services;

/// <summary>
///     IDs reserved to keep an old cloud template, for jobs not yet at the cloning stage: a second refresh does not take
///     the same ID. A reservation is forgotten as soon as the inventory shows the VM, its job is finished, or its start failed.
/// </summary>
internal sealed class KeepIdReservations
{
    private readonly ConcurrentDictionary<(string Datacenter, int VmId), string?> _Held = new();

    /// <summary>Reserves the ID; false if it already is.</summary>
    public bool TryReserve(string datacenter, int vmId) => _Held.TryAdd((datacenter, vmId), null);

    /// <summary>The job holding the reservation is started: the reservation holds as long as it runs.</summary>
    public void Attach(string datacenter, int vmId, string jobId) => _Held[(datacenter, vmId)] = jobId;

    /// <summary>Returns the ID (failure before the job was started).</summary>
    public void Release(string datacenter, int vmId)
    {
        _Held.TryRemove((datacenter, vmId), out _);
    }

    /// <summary>Forgets the datacenter's reservations whose VM is in the inventory or whose job (if started) no longer runs.</summary>
    public void Prune(string datacenter, IReadOnlySet<int> inInventory, Func<string, bool> jobRunning)
    {
        foreach (var (key, jobId) in _Held.Where(h => h.Key.Datacenter == datacenter))
        {
            if (inInventory.Contains(key.VmId) || (jobId is not null && !jobRunning(jobId)))
                _Held.TryRemove(key, out _);
        }
    }
}
