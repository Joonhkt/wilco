using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>
///     VM package updates, in memory (like the software: read again after an API restart): pending updates read
///     with the software, reboot required observed (badge of the page until the restart), summary of each job.
/// </summary>
public interface IGuestPackageStore
{
    void RecordPending(string datacenterId, PackagePendingRead read, DateTimeOffset at);

    (PackagePendingRead Read, DateTimeOffset At)? Pending(string datacenterId, int vmId);

    void MarkReboot(string datacenterId, int vmId, string? reason, DateTimeOffset at);

    void ClearReboot(string datacenterId, int vmId);

    (string? Reason, DateTimeOffset Since)? Reboot(string datacenterId, int vmId);

    void RecordOutcome(string jobId, GuestPackagesOutcomeDto outcome);

    IReadOnlyList<GuestPackagesOutcomeDto> Outcomes(string jobId);
}

internal sealed class GuestPackageStore : IGuestPackageStore, IGuestStateKeeper
{
    /// <summary>Summaries kept: those of the latest jobs only (an old job page already shows an empty summary after a restart).</summary>
    private const int KeptOutcomes = 500;

    private readonly ConcurrentDictionary<(string, int), (PackagePendingRead, DateTimeOffset)> _Pending = new();
    private readonly ConcurrentDictionary<(string, int), (string?, DateTimeOffset)> _Reboots = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<(string, int), GuestPackagesOutcomeDto>> _Outcomes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _OutcomeJobs = new();

    /// <summary>Deleted VM (number reused): its pending updates and its reboot do not pass to the new VM with the same number.</summary>
    public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct)
    {
        foreach (var vmId in vmIds)
        {
            if (_Pending.TryGetValue((datacenterId, vmId), out var pending) && pending.Item2 < before)
                _Pending.TryRemove((datacenterId, vmId), out _);
            if (_Reboots.TryGetValue((datacenterId, vmId), out var reboot) && reboot.Item2 < before)
                _Reboots.TryRemove((datacenterId, vmId), out _);
        }

        return Task.CompletedTask;
    }

    public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct)
    {
        foreach (var key in _Pending.Keys.Where(k => k.Item1 == datacenterId && !alive.Contains(k.Item2)))
            _Pending.TryRemove(key, out _);
        foreach (var key in _Reboots.Keys.Where(k => k.Item1 == datacenterId && !alive.Contains(k.Item2)))
            _Reboots.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public void RecordPending(string datacenterId, PackagePendingRead read, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(read);
        _Pending[(datacenterId, read.VmId)] = (read, at);
        if (read.RebootRequired)
            _Reboots.AddOrUpdate((datacenterId, read.VmId), (read.RebootReason, at), (_, old) => (read.RebootReason ?? old.Item1, old.Item2));
        else if (!read.Failed)
            _Reboots.TryRemove((datacenterId, read.VmId), out _);
    }

    public (PackagePendingRead Read, DateTimeOffset At)? Pending(string datacenterId, int vmId) =>
        _Pending.TryGetValue((datacenterId, vmId), out var found) ? found : null;

    public void MarkReboot(string datacenterId, int vmId, string? reason, DateTimeOffset at) => _Reboots[(datacenterId, vmId)] = (reason, at);

    public void ClearReboot(string datacenterId, int vmId) => _Reboots.TryRemove((datacenterId, vmId), out _);

    public (string? Reason, DateTimeOffset Since)? Reboot(string datacenterId, int vmId) =>
        _Reboots.TryGetValue((datacenterId, vmId), out var found) ? found : null;

    public void RecordOutcome(string jobId, GuestPackagesOutcomeDto outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        // "Added" is decided by TryAdd (a single winner): the factory of a GetOrAdd can run twice and double the queue.
        var fresh = new ConcurrentDictionary<(string, int), GuestPackagesOutcomeDto>();
        var added = _Outcomes.TryAdd(jobId, fresh);
        (added ? fresh : _Outcomes.GetOrAdd(jobId, fresh))[(outcome.DatacenterId, outcome.VmId)] = outcome;
        if (!added)
            return;
        _OutcomeJobs.Enqueue(jobId);
        while (_OutcomeJobs.Count > KeptOutcomes && _OutcomeJobs.TryDequeue(out var oldest))
            _Outcomes.TryRemove(oldest, out _);
    }

    public IReadOnlyList<GuestPackagesOutcomeDto> Outcomes(string jobId) =>
        _Outcomes.TryGetValue(jobId, out var found) ? [.. found.Values.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)] : [];
}
