using System.Collections.Concurrent;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     Software read inside a VM by "listen" (along with its services): what was read, its ports, those of its sites, the time; or
///     the reason for a failure (node script too old, PowerShell too slow, VM unreadable).
/// </summary>
public sealed record GuestSoftwareRecord(
    string DatacenterId,
    int VmId,
    string Name,
    string? AgentOs,
    GuestSoftwareRead? Read,
    IReadOnlyList<GuestListener> Listeners,
    IReadOnlySet<int> WebPorts,
    DateTimeOffset ReadAt,
    string? Error,
    string? OsFull = null,
    string? Kernel = null,
    string? Node = null,
    Entities.Models.GuestType? Type = null);

/// <summary>Last software reading of each VM (in memory, like the services: read again one minute after startup).</summary>
public interface IGuestSoftwareStore
{
    void Record(GuestSoftwareRecord record);

    GuestSoftwareRecord? Get(string datacenterId, int vmId);

    IReadOnlyList<GuestSoftwareRecord> All();

    /// <summary>Changes at each retained reading: the vulnerabilities of a new VM are requested within the minute.</summary>
    long Version { get; }
}

internal sealed class GuestSoftwareStore : IGuestSoftwareStore, IGuestStateKeeper
{
    private readonly ConcurrentDictionary<(string, int), GuestSoftwareRecord> _Records = new();
    private long _Version;

    public long Version => Interlocked.Read(ref _Version);

    public void Record(GuestSoftwareRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        // A failure does not make the last successful reading forgotten: it stays shown, with the reason. Never that of a VM of another type
        // with the same number (container deleted, new VM: inherited "Debian 12").
        if (record.Read is null && _Records.TryGetValue((record.DatacenterId, record.VmId), out var previous) && previous.Read is not null
            && (previous.Type is null || record.Type is null || previous.Type == record.Type))
            record = previous with { Error = record.Error };
        _Records[(record.DatacenterId, record.VmId)] = record;
        Interlocked.Increment(ref _Version);
    }

    public GuestSoftwareRecord? Get(string datacenterId, int vmId) => _Records.GetValueOrDefault((datacenterId, vmId));

    public IReadOnlyList<GuestSoftwareRecord> All() => [.. _Records.Values];

    /// <summary>Finished VMs (<see cref="GuestLives" />): readings made before the end, those of the old VM with the number, forgotten.</summary>
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vmIds);
        foreach (var vmId in vmIds)
        {
            if (_Records.TryGetValue((datacenterId, vmId), out var record) && record.ReadAt < before
                && _Records.TryRemove(new KeyValuePair<(string, int), GuestSoftwareRecord>((datacenterId, vmId), record)))
                Interlocked.Increment(ref _Version);
        }

        return Task.CompletedTask;
    }

    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(alive);
        foreach (var (key, record) in _Records)
        {
            if (key.Item1 == datacenterId && record.Node is null && GuestLifeRules.IsGuest(key.Item2) && !alive.Contains(key.Item2)
                && _Records.TryRemove(new KeyValuePair<(string, int), GuestSoftwareRecord>(key, record)))
                Interlocked.Increment(ref _Version);
        }

        return Task.CompletedTask;
    }
}
