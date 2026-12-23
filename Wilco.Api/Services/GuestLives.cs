using System.Collections.Concurrent;
using System.Globalization;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     What wilco keeps per VM number (system read, firewall profiles set, maxima, reads…): forgotten when the VM with that number ends
///     (<see cref="GuestLives" />), so that a new VM taking over the number inherits nothing.
/// </summary>
internal interface IGuestStateKeeper
{
    /// <summary>Forgets what was kept for these VMs before <paramref name="before" /> (what was kept after belongs to the new VM with the number).</summary>
    Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct);

    /// <summary>Only keeps the numbers still in the datacenter inventory (leftovers of VMs deleted while wilco was stopped).</summary>
    Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct);
}

/// <summary>
///     End of a VM's life under its number (<see cref="GuestLifeRules" />), seen from three sides: deletion or creation started by wilco,
///     successful Proxmox deletion or creation task (outside wilco included), inventory read where the number is missing or has changed type.
///     Each end is passed on to all <see cref="IGuestStateKeeper" />. The first complete read of a datacenter after startup
///     removes the leftovers of absent numbers. The forgettings run one after the other, without ever delaying the read that saw them.
/// </summary>
internal sealed class GuestLives(IServiceProvider services, TimeProvider time, ILogger<GuestLives> logger)
{
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<int, GuestType>> _Seen = new(StringComparer.Ordinal);

    /// <summary>Tasks already handled (datacenter|UPID), kept as long as Proxmox lists them.</summary>
    private readonly ConcurrentDictionary<string, byte> _Tasks = new(StringComparer.Ordinal);

    private readonly SerialWork _Order = new();

    /// <summary>VM names at the last inventory read of each datacenter (told in what is removed from a finished VM).</summary>
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<int, string>> _Names = new(StringComparer.Ordinal);

    private static readonly IReadOnlyDictionary<int, string> _NoName = new Dictionary<int, string>();

    /// <summary>Names of the VMs whose end is being passed on to the keepers (the forgettings run one after the other).</summary>
    private IReadOnlyDictionary<int, string> _Ending = _NoName;

    /// <summary>
    ///     Name of the finished VM being forgotten (called by a keeper during <see cref="IGuestStateKeeper.ForgetGuestsAsync" />);
    ///     null if it is not known (VM gone while wilco was stopped, creation seen only through its task).
    /// </summary>
    public string? EndingName(int vmId) => Volatile.Read(ref _Ending).GetValueOrDefault(vmId);

    /// <summary>Keeper with nothing to forget (a replaced service, in test or demo, that keeps nothing per number).</summary>
    public static readonly IGuestStateKeeper Nothing = new NoState();

    /// <summary>Successful inventory read of a datacenter (all its VMs, before any scope).</summary>
    public Task ObserveAsync(string datacenterId, IReadOnlyList<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var current = new Dictionary<int, GuestType>();
        var names = new Dictionary<int, string>();
        foreach (var guest in guests)
        {
            current[guest.VmId] = guest.Type;
            names[guest.VmId] = guest.Name;
        }

        var previous = _Seen.TryGetValue(datacenterId, out var seen) ? seen : null;
        var previousNames = _Names.TryGetValue(datacenterId, out var named) ? named : _NoName;
        _Names[datacenterId] = names;
        if (previous is not null && previous.Count == current.Count && previous.All(p => current.TryGetValue(p.Key, out var t) && t == p.Value))
            return Task.CompletedTask;
        _Seen[datacenterId] = current;
        if (previous is null)
        {
            // No VM read: never taken as "all deleted" (token without rights, empty datacenter), nothing is removed.
            return current.Count == 0 ? Task.CompletedTask : RunAsync(datacenterId, keeper => keeper.RetainGuestsAsync(datacenterId, current.Keys.ToHashSet(), CancellationToken.None));
        }

        var ended = GuestLifeRules.Ended(previous, current);
        if (ended.Count == 0)
            return Task.CompletedTask;
        logger.LogInformation("VM finies dans {Datacenter} (absentes ou d'un autre type) : {VmIds}, ce qui en était gardé est oublié", datacenterId,
            string.Join(", ", ended));
        var now = time.GetUtcNow();
        return RunAsync(datacenterId, keeper => keeper.ForgetGuestsAsync(datacenterId, ended, now, CancellationToken.None), previousNames);
    }

    /// <summary>Successful deletion or birth (creation, clone, restore into a new VM) started by wilco under this number.</summary>
    public Task EndedAsync(string datacenterId, int vmId)
    {
        var now = time.GetUtcNow();
        // Deletion: the VM is still in the last read, that is its name; birth: the number was free, or still carries the old VM.
        return RunAsync(datacenterId, keeper => keeper.ForgetGuestsAsync(datacenterId, [vmId], now, CancellationToken.None), NamesOf(datacenterId));
    }

    private IReadOnlyDictionary<int, string> NamesOf(string datacenterId) => _Names.TryGetValue(datacenterId, out var names) ? names : _NoName;

    /// <summary>Datacenter tasks (cluster list): each successful deletion or creation of a number, once.</summary>
    public Task TasksSeenAsync(string datacenterId, IEnumerable<PveTaskListItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var prefix = datacenterId + "|";
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var ends = new List<(int VmId, DateTimeOffset Before)>();
        // Name told only for a deletion: after a creation, the last read may already carry the new VM with the number.
        var destroyed = new Dictionary<int, string>();
        var lastNames = NamesOf(datacenterId);
        foreach (var task in tasks)
        {
            if (task.Upid is null || !int.TryParse(task.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId)
                || GuestLifeRules.EndOfPreviousLife(task.Type, task.Status, At(task.StartTime), At(task.EndTime)) is not { } before)
                continue;
            var key = prefix + task.Upid;
            listed.Add(key);
            if (!_Tasks.TryAdd(key, 0))
                continue;
            ends.Add((vmId, before));
            if (!GuestCreationRules.CreationTaskTypes.Contains(task.Type!, StringComparer.Ordinal) && lastNames.TryGetValue(vmId, out var name))
                destroyed[vmId] = name;
        }

        foreach (var key in _Tasks.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && !listed.Contains(k)))
            _Tasks.TryRemove(key, out _);
        if (ends.Count == 0)
            return Task.CompletedTask;
        return RunAsync(datacenterId, async keeper =>
        {
            foreach (var (vmId, before) in ends)
                await keeper.ForgetGuestsAsync(datacenterId, [vmId], before, CancellationToken.None);
        }, destroyed);
    }

    private static DateTimeOffset? At(long? unix) => unix is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private async Task RunAsync(string datacenterId, Func<IGuestStateKeeper, Task> work, IReadOnlyDictionary<int, string>? names = null)
    {
        IReadOnlyList<IGuestStateKeeper> keepers;
        try
        {
            keepers = [.. services.GetServices<IGuestStateKeeper>().Distinct()];
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            logger.LogWarning("Oubli des VM finies de {Datacenter} impossible : {Message}", datacenterId, ex.Message);
            return;
        }

        await _Order.Enqueue(async () =>
        {
            Volatile.Write(ref _Ending, names ?? _NoName);
            try
            {
                foreach (var keeper in keepers)
                {
                    try
                    {
                        await work(keeper);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        logger.LogWarning("Oubli des VM finies de {Datacenter} par {Keeper} impossible : {Message}", datacenterId, keeper.GetType().Name, ex.Message);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _Ending, _NoName);
            }
        });
    }

    private sealed class NoState : IGuestStateKeeper
    {
        public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct) => Task.CompletedTask;

        public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct) => Task.CompletedTask;
    }
}
