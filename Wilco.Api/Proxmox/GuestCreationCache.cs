using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Creation date of the VMs kept in memory per (datacenter, number): it does not change for a given VM, hence a single reading by
///     <see cref="GuestCreationReader" /> (configuration, tasks, log) instead of one for every history read (VM page, maxima). Forgotten when a
///     task of the number contradicts it (creation, deletion, restore: <see cref="GuestCreationRules.Outdated" />, seen by
///     <see cref="Services.OutsideTaskWatcher" />) or when the configuration read again carries another "meta: ctime". Limited to the VMs of the
///     inventory (<see cref="Retain" />, at the pace of the maxima).
/// </summary>
internal sealed class GuestCreationCache(TimeProvider time) : Services.IGuestStateKeeper
{
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), Entry> _Entries = new();

    /// <summary>Full creation (configuration included): the kept one, otherwise read by <paramref name="read" /> and kept.</summary>
    public async Task<GuestCreation> GetAsync(string datacenterId, int vmId, Func<CancellationToken, Task<GuestCreation>> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (_Entries.TryGetValue((datacenterId, vmId), out var kept) && kept.Complete)
            return kept.Creation;
        var readAt = time.GetUtcNow();
        var creation = await read(ct);
        _Entries[(datacenterId, vmId)] = new Entry(creation, readAt, true);
        return creation;
    }

    /// <summary>Kept creation (full or drawn from tasks and log only), null if the number is not kept.</summary>
    public GuestCreation? Known(string datacenterId, int vmId) => _Entries.TryGetValue((datacenterId, vmId), out var kept) ? kept.Creation : null;

    /// <summary>Creation read for the whole datacenter (tasks and log, without the configuration): kept if the number is not already.</summary>
    public void Fill(string datacenterId, int vmId, DateTimeOffset? exact, DateTimeOffset readAt) =>
        _Entries.TryAdd((datacenterId, vmId), new Entry(new GuestCreation(exact, null), readAt, false));

    /// <summary>Datacenter tasks (cluster list): forgets each number that a creation, a deletion or a restore contradicts.</summary>
    public void Seen(string datacenterId, IEnumerable<(int VmId, string? Type, string? Status, DateTimeOffset? Start, DateTimeOffset? End)> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        foreach (var task in tasks)
            if (_Entries.TryGetValue((datacenterId, task.VmId), out var kept)
                && GuestCreationRules.Outdated(kept.Creation, kept.ReadAt, task.Type, task.Status, task.Start, task.End))
                _Entries.TryRemove(new KeyValuePair<(string, int), Entry>((datacenterId, task.VmId), kept));
    }

    /// <summary>Configuration read again (VM page): a "meta: ctime" other than the kept one means another VM, the creation is forgotten.</summary>
    public void CheckMeta(string datacenterId, int vmId, DateTimeOffset? meta)
    {
        if (_Entries.TryGetValue((datacenterId, vmId), out var kept) && kept.Complete && kept.Creation.Meta != meta)
            _Entries.TryRemove(new KeyValuePair<(string, int), Entry>((datacenterId, vmId), kept));
    }

    /// <summary>VM born under this number (clone launched by wilco: its task carries the source's number, never seen under its own): creation forgotten.</summary>
    public void Forget(string datacenterId, int vmId) => _Entries.TryRemove((datacenterId, vmId), out _);

    /// <summary>Keeps only the numbers still in the datacenter inventory.</summary>
    public void Retain(string datacenterId, IReadOnlyCollection<int> vmIds)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        var alive = vmIds.ToHashSet();
        foreach (var (key, entry) in _Entries)
            if (key.DatacenterId == datacenterId && GuestLifeRules.IsGuest(key.VmId) && !alive.Contains(key.VmId))
                _Entries.TryRemove(new KeyValuePair<(string, int), Entry>(key, entry));
    }

    /// <summary>Ended VMs (<see cref="Services.GuestLives" />): their kept creation is that of the former VM of the number, forgotten.</summary>
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        foreach (var vmId in vmIds)
        {
            if (_Entries.TryGetValue((datacenterId, vmId), out var kept) && kept.ReadAt < before)
                _Entries.TryRemove(new KeyValuePair<(string, int), Entry>((datacenterId, vmId), kept));
        }

        return Task.CompletedTask;
    }

    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        Retain(datacenterId, [.. alive]);
        return Task.CompletedTask;
    }

    internal int Count => _Entries.Count;

    private sealed record Entry(GuestCreation Creation, DateTimeOffset ReadAt, bool Complete);
}
