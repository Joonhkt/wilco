using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Pending config changes per VM, from the last background read (<see cref="PendingConfigWatcher" />) or the last
///     page opened; the inventory sets them on each VM (<see cref="Apply" />), for "pending config" and its tooltip. In memory
///     only.
/// </summary>
internal sealed class PendingConfigStore : IGuestStateKeeper
{
    private readonly ConcurrentDictionary<string, Dictionary<int, IReadOnlyList<PendingConfigItem>>> _Changes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string, int), string> _OsTypes = new();
    private readonly ConcurrentDictionary<(string, int), BalloonReading> _Balloons = new();
    private readonly ConcurrentDictionary<(string, int), string> _Uuids = new();
    private readonly Lock _Lock = new();

    /// <summary>The VM with its pending changes (none: VM without change, or stopped).</summary>
    public GuestSummary Apply(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        var changes = guest.IsRunning && !guest.IsTemplate && _Changes.TryGetValue(guest.DatacenterId, out var byVm)
            ? Read(byVm, guest.VmId)
            : [];
        return ReferenceEquals(changes, guest.PendingChanges) || (changes.Count == 0 && guest.PendingChanges.Count == 0)
            ? guest
            : guest with { PendingChanges = changes };
    }

    /// <summary>The VM with its ostype (read in the background with its pending changes); unchanged while it is not read.</summary>
    public GuestSummary WithOs(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return _OsTypes.TryGetValue((guest.DatacenterId, guest.VmId), out var osType) && osType.Length > 0 && osType != guest.OsType
            ? guest with { OsType = osType }
            : guest;
    }

    /// <summary>The VM with the facts of its balloon (read in the background); unchanged while they are not.</summary>
    public GuestSummary WithBalloon(GuestSummary guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return _Balloons.TryGetValue((guest.DatacenterId, guest.VmId), out var balloon) && balloon != guest.Balloon ? guest with { Balloon = balloon } : guest;
    }

    /// <summary>Balloons read for VMs of a datacenter; a VM read without a balloon (stopped, container) is forgotten; true if one changed.</summary>
    public bool SetBalloons(string datacenterId, IReadOnlyDictionary<int, BalloonReading?> balloons)
    {
        ArgumentNullException.ThrowIfNull(balloons);
        var changed = false;
        foreach (var (vmId, reading) in balloons)
        {
            if (reading is null)
                changed |= _Balloons.TryRemove((datacenterId, vmId), out _);
            else if (!_Balloons.TryGetValue((datacenterId, vmId), out var before) || before != reading)
            {
                _Balloons[(datacenterId, vmId)] = reading;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>Unique identifier (smbios1 uuid) read for a VM; null while it is not read.</summary>
    public string? UuidOf(string datacenterId, int vmId) => _Uuids.GetValueOrDefault((datacenterId, vmId));

    /// <summary>Unique identifiers read for VMs of a datacenter (the others keep theirs).</summary>
    public void SetUuids(string datacenterId, IReadOnlyDictionary<int, string> uuids)
    {
        ArgumentNullException.ThrowIfNull(uuids);
        foreach (var (vmId, uuid) in uuids)
            _Uuids[(datacenterId, vmId)] = uuid;
    }

    /// <summary>Is this ostype already known? Otherwise the background read also reads this VM, stopped or template (once).</summary>
    public bool KnowsOs(string datacenterId, int vmId) => _OsTypes.ContainsKey((datacenterId, vmId));

    /// <summary>
    ///     Ostypes read for VMs of a datacenter (the others keep theirs); empty: read, but the VM has none (known, no icon); true if
    ///     one changed on screen.
    /// </summary>
    public bool SetOsTypes(string datacenterId, IReadOnlyDictionary<int, string> osTypes)
    {
        ArgumentNullException.ThrowIfNull(osTypes);
        var changed = false;
        foreach (var (vmId, osType) in osTypes)
        {
            if (_OsTypes.TryGetValue((datacenterId, vmId), out var before) && before == osType)
                continue;
            _OsTypes[(datacenterId, vmId)] = osType;
            changed |= osType.Length > 0 || before is { Length: > 0 };
        }

        return changed;
    }

    /// <summary>Changes read for one VM (page); true if they changed.</summary>
    public bool Set(string datacenterId, int vmId, IReadOnlyList<PendingConfigItem> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        lock (_Lock)
        {
            var byVm = _Changes.GetOrAdd(datacenterId, _ => []);
            var before = byVm.GetValueOrDefault(vmId) ?? [];
            if (changes.Count > 0)
                byVm[vmId] = changes;
            else
                byVm.Remove(vmId);
            return !before.SequenceEqual(changes);
        }
    }

    /// <summary>
    ///     New read of a whole datacenter (VMs not read: nothing pending; <paramref name="unreadable" />: unreadable this round, they keep
    ///     what was known); true if something changed.
    /// </summary>
    public bool Replace(string datacenterId, IReadOnlyDictionary<int, IReadOnlyList<PendingConfigItem>> changes, IReadOnlySet<int>? unreadable = null)
    {
        ArgumentNullException.ThrowIfNull(changes);
        var next = changes.Where(c => c.Value.Count > 0).ToDictionary(c => c.Key, c => c.Value);
        lock (_Lock)
        {
            var before = _Changes.GetValueOrDefault(datacenterId) ?? [];
            foreach (var vmId in unreadable ?? new HashSet<int>())
                if (!next.ContainsKey(vmId) && before.TryGetValue(vmId, out var kept))
                    next[vmId] = kept;
            var changed = before.Count != next.Count || next.Any(c => !(before.GetValueOrDefault(c.Key) ?? []).SequenceEqual(c.Value));
            _Changes[datacenterId] = next;
            return changed;
        }
    }

    /// <summary>
    ///     VMs that are over (<see cref="GuestLives" />): ostype, unique identifier, balloon and changes read are those of the former VM with that number (a
    ///     known ostype was no longer read again: the new stopped VM kept that of the former one), forgotten and read again.
    /// </summary>
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        foreach (var vmId in vmIds)
            ForgetGuest(datacenterId, vmId);
        return Task.CompletedTask;
    }

    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        var gone = _OsTypes.Keys.Concat(_Uuids.Keys).Concat(_Balloons.Keys)
            .Where(k => k.Item1 == datacenterId && GuestLifeRules.IsGuest(k.Item2) && !alive.Contains(k.Item2)).Select(k => k.Item2).Distinct().ToList();
        foreach (var vmId in gone)
            ForgetGuest(datacenterId, vmId);
        return Task.CompletedTask;
    }

    private void ForgetGuest(string datacenterId, int vmId)
    {
        _OsTypes.TryRemove((datacenterId, vmId), out _);
        _Uuids.TryRemove((datacenterId, vmId), out _);
        _Balloons.TryRemove((datacenterId, vmId), out _);
        Set(datacenterId, vmId, []);
    }

    /// <summary>Restart launched by wilco: Proxmox applies the changes, the VM has none anymore.</summary>
    public bool Forget(string datacenterId, int vmId) => Set(datacenterId, vmId, []);

    private IReadOnlyList<PendingConfigItem> Read(Dictionary<int, IReadOnlyList<PendingConfigItem>> byVm, int vmId)
    {
        lock (_Lock)
            return byVm.GetValueOrDefault(vmId) ?? [];
    }
}
