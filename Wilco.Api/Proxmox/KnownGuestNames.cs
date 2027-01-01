using System.Collections.Concurrent;
using System.Globalization;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Last names read of the VMs of each datacenter: a VM of an unreachable node, which Proxmox no longer names (fallback name
///     "qemu-101" of <see cref="InventoryMapper.Guests" />), keeps the known name; its node is always given by Proxmox.
/// </summary>
internal sealed class KnownGuestNames(TimeProvider? time = null, Func<TimeSpan>? templatedGrace = null)
{
    /// <summary>
    ///     Time during which a finished template conversion stays displayed if Proxmox still shows it as a VM: the setting
    ///     "How long a just-converted template is shown" (<see cref="InventaireSettings.TemplatedGraceMinutes" />), read again at each reading.
    /// </summary>
    private TimeSpan TemplatedGrace => (templatedGrace ?? DefaultGrace)();

    private static TimeSpan DefaultGrace() => TimeSpan.FromMinutes(double.Parse(InventaireSettings.TemplatedGraceMinutes.Default, CultureInfo.InvariantCulture));

    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), string> _Names = new();
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), GuestType> _Types = new();
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), DateTimeOffset> _Templated = new();
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), (string Status, DateTimeOffset At)> _Power = new();

    /// <summary>Time to wait for the running state that Proxmox publishes late: at most one minute, never more than the delay of converted templates.</summary>
    private TimeSpan PowerGrace => TimeSpan.FromSeconds(Math.Min(60, TemplatedGrace.TotalSeconds));

    /// <summary>
    ///     VMs gone from their datacenter's list (deleted): their name stays known (<see cref="Known" />), but a new VM that
    ///     takes the number does not inherit it (clone no. 109 named like VM no. 109 deleted seven minutes earlier).
    /// </summary>
    private readonly ConcurrentDictionary<(string DatacenterId, int VmId), byte> _Gone = new();

    /// <summary>Each name read of a VM of each datacenter, with its last number (masking of past names for a limited account).</summary>
    private readonly ConcurrentDictionary<(string DatacenterId, string Name), int> _Past = new();

    /// <summary>Names the VMs of the datacenter have carried since startup (deleted, renamed, reused numbers included).</summary>
    public IReadOnlyList<(int VmId, string Name)> Past(string datacenterId) =>
        [.. _Past.Where(p => p.Key.DatacenterId == datacenterId).Select(p => (p.Value, p.Key.Name))];
    private readonly TimeProvider _Time = time ?? TimeProvider.System;

    /// <summary>
    ///     A template conversion has just finished successfully: the cluster list (pvestatd reading, up to one minute late) still shows
    ///     a VM (Start buttons…); the VM is returned as a template until Proxmox says so, or during <see cref="TemplatedGrace" />.
    /// </summary>
    public void MarkTemplated(string datacenterId, int vmId) => _Templated[(datacenterId, vmId)] = _Time.GetUtcNow();

    /// <summary>
    ///     Start or stop finished successfully: the cluster list (pvestatd reading) shows the old state for about ten seconds; the VM is
    ///     returned in its new state until Proxmox says so, or during <see cref="PowerGrace" />.
    /// </summary>
    public void MarkPower(string datacenterId, int vmId, string status) => _Power[(datacenterId, vmId)] = (status, _Time.GetUtcNow());

    /// <summary>
    ///     Does the VM list, read again from the source for a number missing from the cache (or without a read name), learn anything: VM appeared,
    ///     moved, or finally named? Otherwise (number that does not exist, name still not given), the datacenter caches do not need to be cleared.
    /// </summary>
    public static bool LearnsFromReRead(GuestSummary? cached, GuestSummary? fresh) =>
        fresh is not null && (cached is null || !IsFallbackName(fresh) || !string.Equals(fresh.Node, cached.Node, StringComparison.Ordinal));

    /// <summary>Fallback name set by <see cref="InventoryMapper.Guests" /> when Proxmox gives none.</summary>
    public static bool IsFallbackName(GuestSummary guest) =>
        guest.Name == $"{InventoryMapper.PathSegment(guest.Type)}-{guest.VmId.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    ///     Name of a VM for which the cluster list still only has the fallback name: that of its configuration (always up to date), otherwise the VM
    ///     as is.
    /// </summary>
    public static GuestSummary WithConfiguredName(GuestSummary guest, string? configuredName)
    {
        ArgumentNullException.ThrowIfNull(guest);
        return IsFallbackName(guest) && !string.IsNullOrWhiteSpace(configuredName) ? guest with { Name = configuredName.Trim() } : guest;
    }

    /// <summary>Last name read of a VM, even if deleted since (failed task of a vanished VM); null if wilco has never seen it.</summary>
    public string? Known(string datacenterId, int vmId) => _Names.TryGetValue((datacenterId, vmId), out var name) ? name : null;

    /// <summary>VM or container, read along with this name; null if never seen.</summary>
    public GuestType? KnownType(string datacenterId, int vmId) => _Types.TryGetValue((datacenterId, vmId), out var type) ? type : null;

    /// <summary>
    ///     Remembers the names read and gives VMs without a name the one we knew for them, as long as they have not left the list in between
    ///     (<paramref name="guests" />: whole list of the datacenters it contains).
    /// </summary>
    public IReadOnlyList<GuestSummary> Apply(IReadOnlyList<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var listed = guests.Select(g => (g.DatacenterId, g.VmId)).ToHashSet();
        var datacenters = guests.Select(g => g.DatacenterId).ToHashSet(StringComparer.Ordinal);
        foreach (var key in _Names.Keys.Where(k => datacenters.Contains(k.DatacenterId) && !listed.Contains(k)))
            _Gone[key] = 0;

        var result = new List<GuestSummary>(guests.Count);
        foreach (var guest in guests)
        {
            var key = (guest.DatacenterId, guest.VmId);
            var current = WithPower(WithTemplated(guest, key), key);
            if (!IsFallbackName(guest))
            {
                _Names[key] = guest.Name;
                _Types[key] = guest.Type;
                _Past[(guest.DatacenterId, guest.Name)] = guest.VmId;
                _Gone.TryRemove(key, out _);
                result.Add(current);
            }
            else
                result.Add(!_Gone.ContainsKey(key) && _Names.TryGetValue(key, out var known) ? current with { Name = known } : current);
        }

        return result;
    }

    private GuestSummary WithPower(GuestSummary guest, (string DatacenterId, int VmId) key)
    {
        if (!_Power.TryGetValue(key, out var expected))
            return guest;
        if (guest.Status == expected.Status || guest.IsTemplate || _Time.GetUtcNow() - expected.At > PowerGrace)
        {
            _Power.TryRemove(key, out _);
            return guest;
        }

        return guest with { Status = expected.Status };
    }

    private GuestSummary WithTemplated(GuestSummary guest, (string DatacenterId, int VmId) key)
    {
        if (!_Templated.TryGetValue(key, out var at))
            return guest;
        if (guest.IsTemplate || _Time.GetUtcNow() - at > TemplatedGrace)
        {
            _Templated.TryRemove(key, out _);
            return guest;
        }

        return guest with { IsTemplate = true };
    }
}
