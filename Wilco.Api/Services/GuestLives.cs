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

    /// <summary>
    ///     Numbers for which something is kept in the database: after a startup, those absent from the inventory are checked one by one before
    ///     being forgotten. Nothing by default (kept in memory only: read again anyway).
    /// </summary>
    Task<IReadOnlyCollection<int>> KeptGuestsAsync(string datacenterId, CancellationToken ct) => Task.FromResult<IReadOnlyCollection<int>>([]);
}

/// <summary>
///     End of a VM's life under its number (<see cref="GuestLifeRules" />), seen from three sides: deletion or creation started by wilco,
///     successful Proxmox deletion or creation task (outside wilco included), inventory read where the number has changed type, or is missing
///     and free in the cluster. A missing number alone proves nothing: Proxmox leaves out, without an error, the VMs that the token no longer sees.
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

    /// <summary>Numbers missing from the inventory whose end is not proved (yet), per datacenter.</summary>
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<int, Missing>> _Missing = new(StringComparer.Ordinal);

    /// <summary>Wait before asking again about a number that still exists in the cluster but that the token does not see.</summary>
    private static readonly TimeSpan _HiddenWait = TimeSpan.FromMinutes(10);

    /// <summary>Wait before asking again about a number that Proxmox could not answer for.</summary>
    private static readonly TimeSpan _UnansweredWait = TimeSpan.FromMinutes(1);

    /// <summary>Ends that a keeper could not pass on (database not answering): tried again at the next reading of the tasks.</summary>
    private readonly List<Unfinished> _Unfinished = [];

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

    /// <summary>
    ///     Successful inventory read of a datacenter (all its VMs, before any scope). <paramref name="isFree" /> asks the cluster whether a number
    ///     is free, whatever the rights of the token: a VM missing from the read is over only then.
    /// </summary>
    public async Task ObserveAsync(string datacenterId, IReadOnlyList<GuestSummary> guests, Func<int, CancellationToken, Task<bool>> isFree)
    {
        ArgumentNullException.ThrowIfNull(guests);
        ArgumentNullException.ThrowIfNull(isFree);
        var current = new Dictionary<int, GuestType>();
        var names = new Dictionary<int, string>();
        foreach (var guest in guests)
        {
            current[guest.VmId] = guest.Type;
            names[guest.VmId] = guest.Name;
        }

        var now = time.GetUtcNow();
        var missing = _Missing.GetOrAdd(datacenterId, _ => new ConcurrentDictionary<int, Missing>());
        if (!_Seen.TryGetValue(datacenterId, out var previous))
        {
            // No VM read: never taken as "all deleted" (token without rights, empty datacenter), nothing is removed; the next read is the first one.
            if (current.Count == 0 || !_Seen.TryAdd(datacenterId, current))
                return;
            _Names[datacenterId] = names;
            await RetainAsync(datacenterId, current, missing, now, isFree);
            return;
        }

        var previousNames = NamesOf(datacenterId);
        _Seen[datacenterId] = current;
        _Names[datacenterId] = names;
        var ended = new Dictionary<int, string?>();
        foreach (var vmId in GuestLifeRules.Ended(previous, current))
        {
            if (current.ContainsKey(vmId))
                ended[vmId] = previousNames.GetValueOrDefault(vmId);
            else
                missing.TryAdd(vmId, new Missing(previous[vmId], previousNames.GetValueOrDefault(vmId), now, false));
        }

        foreach (var vmId in missing.Keys.Where(current.ContainsKey).ToList())
        {
            // Seen again: the same VM (rights given back), unless it changed type meanwhile.
            if (missing.TryRemove(vmId, out var gone) && gone.Type is { } type && type != current[vmId])
                ended[vmId] = gone.Name;
        }

        foreach (var (vmId, gone) in await FreeAsync(datacenterId, missing, now, isFree))
            ended[vmId] = gone.Name;
        if (ended.Count == 0)
            return;
        IReadOnlyList<int> vmIds = [.. ended.Keys.Order()];
        logger.LogInformation("VM finies dans {Datacenter} (absentes ou d'un autre type) : {VmIds}, ce qui en était gardé est oublié", datacenterId,
            string.Join(", ", vmIds));
        await ForgetAsync(datacenterId, keeper => keeper.ForgetGuestsAsync(datacenterId, vmIds, now, CancellationToken.None),
            ended.Where(e => e.Value is not null).ToDictionary(e => e.Key, e => e.Value!));
    }

    /// <summary>
    ///     First read after startup: leftovers of the VMs deleted while wilco was stopped. Only the numbers free in the cluster are forgotten; the
    ///     others stay kept and are asked about again later.
    /// </summary>
    private async Task RetainAsync(string datacenterId, Dictionary<int, GuestType> current, ConcurrentDictionary<int, Missing> missing, DateTimeOffset now,
        Func<int, CancellationToken, Task<bool>> isFree)
    {
        try
        {
            foreach (var keeper in services.GetServices<IGuestStateKeeper>().Distinct())
            {
                foreach (var vmId in await keeper.KeptGuestsAsync(datacenterId, CancellationToken.None))
                {
                    if (GuestLifeRules.IsGuest(vmId) && !current.ContainsKey(vmId))
                        missing.TryAdd(vmId, new Missing(null, null, now, false));
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // What is kept is unknown: nothing is removed, the next read starts again.
            logger.LogWarning("Restes des VM supprimées de {Datacenter} illisibles : {Message}", datacenterId, ex.Message);
            _Seen.TryRemove(datacenterId, out _);
            return;
        }

        await FreeAsync(datacenterId, missing, now, isFree);
        var alive = current.Keys.Concat(missing.Keys).ToHashSet();
        // Not done by all: the next read starts again.
        if (!await RunAsync(datacenterId, keeper => keeper.RetainGuestsAsync(datacenterId, alive, CancellationToken.None)))
            _Seen.TryRemove(datacenterId, out _);
    }

    /// <summary>
    ///     Missing numbers that the cluster says are free: their VM is over, they are no longer followed. Those still taken belong to VMs that the
    ///     token no longer sees: nothing is forgotten. No answer: asked again later.
    /// </summary>
    private async Task<IReadOnlyList<KeyValuePair<int, Missing>>> FreeAsync(string datacenterId, ConcurrentDictionary<int, Missing> missing, DateTimeOffset now,
        Func<int, CancellationToken, Task<bool>> isFree)
    {
        // Taken in one go, with their next date: another read made meanwhile does not ask about the same ones.
        var due = missing.Where(m => m.Value.NextCheck <= now && missing.TryUpdate(m.Key, m.Value with { NextCheck = now + _UnansweredWait }, m.Value))
            .OrderBy(m => m.Key).ToList();
        var free = new List<KeyValuePair<int, Missing>>();
        var hidden = new List<int>();
        foreach (var (vmId, gone) in due)
        {
            try
            {
                if (await isFree(vmId, CancellationToken.None))
                {
                    if (missing.TryRemove(vmId, out _))
                        free.Add(new KeyValuePair<int, Missing>(vmId, gone));
                    continue;
                }

                if (missing.TryGetValue(vmId, out var kept))
                    missing.TryUpdate(vmId, kept with { NextCheck = now + _HiddenWait, Hidden = true }, kept);
                if (!gone.Hidden)
                    hidden.Add(vmId);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogWarning("VM absentes de l'inventaire de {Datacenter} : le cluster ne dit pas si elles sont supprimées ({Message}), rien n'est oublié",
                    datacenterId, ex.Message);
                break;
            }
        }

        if (hidden.Count > 0)
        {
            logger.LogWarning("VM {VmIds} de {Datacenter} absentes de l'inventaire mais toujours dans le cluster (droits du jeton ?) : rien n'est oublié",
                string.Join(", ", hidden), datacenterId);
        }

        return free;
    }

    /// <summary>Is this VM still in the cluster while the token no longer sees it?</summary>
    public bool IsHidden(string datacenterId, int vmId) => _Missing.TryGetValue(datacenterId, out var missing) && missing.TryGetValue(vmId, out var gone) && gone.Hidden;

    /// <summary>Number missing from the inventory: type and name last seen (null after a startup), when to ask the cluster about it, found still taken.</summary>
    private sealed record Missing(GuestType? Type, string? Name, DateTimeOffset NextCheck, bool Hidden);

    /// <summary>Successful deletion or birth (creation, clone, restore into a new VM) started by wilco under this number.</summary>
    public Task EndedAsync(string datacenterId, int vmId)
    {
        var now = time.GetUtcNow();
        // Deletion: the VM is still in the last read, that is its name; birth: the number was free, or still carries the old VM.
        return ForgetAsync(datacenterId, keeper => keeper.ForgetGuestsAsync(datacenterId, [vmId], now, CancellationToken.None), NamesOf(datacenterId));
    }

    private IReadOnlyDictionary<int, string> NamesOf(string datacenterId) => _Names.TryGetValue(datacenterId, out var names) ? names : _NoName;

    /// <summary>Datacenter tasks (cluster list): each successful deletion or creation of a number, once, after what could not be passed on before.</summary>
    public async Task TasksSeenAsync(string datacenterId, IEnumerable<PveTaskListItem> tasks)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        foreach (var late in TakeUnfinished(datacenterId))
            await ForgetAsync(datacenterId, late.Work, late.Names, late.Keeper);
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
            return;
        await ForgetAsync(datacenterId, async keeper =>
        {
            foreach (var (vmId, before) in ends)
                await keeper.ForgetGuestsAsync(datacenterId, [vmId], before, CancellationToken.None);
        }, destroyed);
    }

    private static DateTimeOffset? At(long? unix) => unix is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;

    private List<Unfinished> TakeUnfinished(string datacenterId)
    {
        lock (_Unfinished)
        {
            var taken = _Unfinished.Where(u => u.DatacenterId == datacenterId).ToList();
            _Unfinished.RemoveAll(taken.Contains);
            return taken;
        }
    }

    /// <summary>An end passed on to the keepers (to <paramref name="only" /> if given); one that fails tries again later, with the same date of the end.</summary>
    private Task<bool> ForgetAsync(string datacenterId, Func<IGuestStateKeeper, Task> work, IReadOnlyDictionary<int, string> names, IGuestStateKeeper? only = null) =>
        RunAsync(datacenterId, work, names, only, keeper =>
        {
            lock (_Unfinished)
                _Unfinished.Add(new Unfinished(datacenterId, keeper, work, names));
        });

    /// <summary>False if a keeper failed (<paramref name="failed" />).</summary>
    private async Task<bool> RunAsync(string datacenterId, Func<IGuestStateKeeper, Task> work, IReadOnlyDictionary<int, string>? names = null,
        IGuestStateKeeper? only = null, Action<IGuestStateKeeper>? failed = null)
    {
        var done = true;
        IReadOnlyList<IGuestStateKeeper> keepers;
        try
        {
            keepers = only is null ? [.. services.GetServices<IGuestStateKeeper>().Distinct()] : [only];
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            logger.LogWarning("Oubli des VM finies de {Datacenter} impossible : {Message}", datacenterId, ex.Message);
            return true;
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
                        done = false;
                        failed?.Invoke(keeper);
                    }
                }
            }
            finally
            {
                Volatile.Write(ref _Ending, _NoName);
            }
        });
        return done;
    }

    private sealed record Unfinished(string DatacenterId, IGuestStateKeeper Keeper, Func<IGuestStateKeeper, Task> Work, IReadOnlyDictionary<int, string> Names);

    private sealed class NoState : IGuestStateKeeper
    {
        public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct) => Task.CompletedTask;

        public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct) => Task.CompletedTask;
    }
}
