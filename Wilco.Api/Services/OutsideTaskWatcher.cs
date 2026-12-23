using System.Collections.Concurrent;
using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Hubs;
using Wilco.Api.Proxmox;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Tasks launched outside wilco (Proxmox interface, HA, scheduled backup) pushed live: without this,
///     only the tasks launched by the application would be pushed, the others
///     would wait for the Tasks page re-read (20 s) and would never reach the banner. "cluster/tasks" of each datacenter is read again
///     at the "taches.direct.intervalle" interval; a running task goes out once, its end once (<see cref="OutsideTaskRules" />).
///     Read-only; an unreadable datacenter stops neither the others nor the API. Nobody connected in real time: nothing is read; nothing
///     changed for "taches.direct.tours.calmes" rounds: read at "taches.direct.intervalle.calme" (otherwise 86,000 reads per
///     day and per datacenter).
/// </summary>
internal sealed class OutsideTaskWatcher(
    IDatacenterRepository repository,
    IProxmoxClientFactory clients,
    ITaskTracker tracker,
    IHubNotifier notifier,
    IInventoryService inventory,
    IAccessContext access,
    ISettingsService settings,
    TimeProvider time,
    ILogger<OutsideTaskWatcher> logger,
    ConnexionsActives? connexions = null,
    GuestCreationCache? creations = null,
    UsagePeakCache? peaks = null,
    Data.IEvacuationRepository? evacuations = null,
    GuestLives? lives = null) : BackgroundService
{
    /// <summary>Deletions already seen (datacenter|UPID): their expected return forgotten once; kept as long as Proxmox lists them.</summary>
    private readonly ConcurrentDictionary<string, byte> _Destroyed = new(StringComparer.Ordinal);

    /// <summary>Running tasks already pushed, by datacenter then UPID.</summary>
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, TaskDto>> _Shown = new(StringComparer.Ordinal);

    /// <summary>Consecutive rounds with unreadable status, by datacenter then UPID (only the tasks still in that case remain there).</summary>
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, int>> _Unreadable = new(StringComparer.Ordinal);

    /// <summary>UPIDs of the last reading, by datacenter: a task that appeared and ended between two readings goes out anyway.</summary>
    private readonly ConcurrentDictionary<string, IReadOnlySet<string>> _Listed = new(StringComparer.Ordinal);

    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.OutsidePollSeconds)));

    private TimeSpan Calm => TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(TasksSettings.OutsideCalmSeconds)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        var idle = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            // Nobody to see the banner: no reading; the first connection is served at the normal interval.
            // When someone comes back, the first reading starts from scratch: the tasks finished during the absence do not all go out at once.
            if (connexions is { Nombre: 0 })
            {
                idle = 0;
                _Listed.Clear();
            }
            else
                idle = OutsideTaskRules.Idle(idle, await RefreshAsync(stoppingToken));
            try
            {
                await Task.Delay(OutsideTaskRules.Delay(idle, settings.GetInteger(TasksSettings.OutsideCalmAfter), Interval, Calm), time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    ///     One round: each datacenter in parallel (one reading each), at most the delay of a slow datacenter; true if a task went out.
    /// </summary>
    internal async Task<bool> RefreshAsync(CancellationToken ct)
    {
        try
        {
            var datacenters = await repository.GetAllAsync(ct);
            foreach (var gone in _Shown.Keys.Except(datacenters.Select(d => d.Id), StringComparer.Ordinal).ToList())
            {
                _Shown.TryRemove(gone, out _);
                _Unreadable.TryRemove(gone, out _);
                _Listed.TryRemove(gone, out _);
            }
            var pushed = await Task.WhenAll(datacenters.Select(dc => ReadAsync(dc, ct)));
            return pushed.Any(p => p);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Relecture des tâches lancées hors de Wilco impossible");
            return false;
        }
    }

    /// <summary>
    ///     VM deleted (in wilco or outside wilco): its expected return after an evacuation is forgotten
    ///     (Proxmox gives the number to the next VM). Only the notes from before the deletion; a deletion is processed only once.
    /// </summary>
    private async Task ForgetDestroyedAsync(string datacenterId, IReadOnlyList<PveTaskListItem> list, CancellationToken ct)
    {
        if (evacuations is null)
            return;
        var prefix = datacenterId + "|";
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var task in list.Where(t => EvacuationIdentityRules.IsDestroyTask(t.Type, t.Status) && t.Upid is not null && t.EndTime is not null))
        {
            var key = prefix + task.Upid;
            listed.Add(key);
            if (!int.TryParse(task.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId) || !_Destroyed.TryAdd(key, 0))
                continue;
            try
            {
                await evacuations.ForgetAsync(datacenterId, vmId, ct, DateTimeOffset.FromUnixTimeSeconds(task.EndTime!.Value));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Failed write: the deletion will be processed again at the next round, and the other tasks of this round are processed.
                _Destroyed.TryRemove(key, out _);
                logger.LogWarning("Retour attendu de la VM {VmId} non oublié après sa suppression : {Message}", vmId, ex.Message);
            }
            catch (OperationCanceledException)
            {
                _Destroyed.TryRemove(key, out _);
                throw;
            }
        }

        foreach (var key in _Destroyed.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && !listed.Contains(k)))
            _Destroyed.TryRemove(key, out _);
    }

    private async Task<bool> ReadAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(SlowReads.Limit(settings));
            var reader = clients.CreateReader(datacenter);
            var list = await reader.GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: limit.Token);
            // Creation, deletion or restore of a number (in wilco or outside wilco): its kept creation date is forgotten.
            // Its kept maxima too ("Max 24 h" of a new VM: never those of the old VM of the number).
            var births = list.Where(t => int.TryParse(t.Id, NumberStyles.None, CultureInfo.InvariantCulture, out _)).Select(t => (
                VmId: int.Parse(t.Id!, NumberStyles.None, CultureInfo.InvariantCulture), t.Type, t.Status,
                Start: t.StartTime is { } start ? DateTimeOffset.FromUnixTimeSeconds(start) : (DateTimeOffset?)null,
                End: t.EndTime is { } end ? DateTimeOffset.FromUnixTimeSeconds(end) : (DateTimeOffset?)null)).ToList();
            creations?.Seen(datacenter.Id, births);
            peaks?.Seen(datacenter.Id, births);
            await ForgetDestroyedAsync(datacenter.Id, list, ct);
            // VM deleted or created under a number (in wilco or outside wilco): what wilco kept of the old VM is forgotten.
            if (lives is not null)
                await lives.TasksSeenAsync(datacenter.Id, list);
            var tracked = tracker.GetRecent().Where(t => t.DatacenterId == datacenter.Id).Select(t => t.Upid).ToHashSet(StringComparer.Ordinal);
            var shown = _Shown.GetValueOrDefault(datacenter.Id) ?? new Dictionary<string, TaskDto>(StringComparer.Ordinal);
            // Tasks of the application token (console, task no longer followed): never "outside the application".
            var step = OutsideTaskRules.Next(shown,
                list.Where(t => t.Upid is not null).Select(t => TaskQueryService.ToDto(datacenter, t)).Where(t => !t.ByApplication), tracked.Contains,
                _Listed.GetValueOrDefault(datacenter.Id));
            var running = step.Running.ToDictionary(StringComparer.Ordinal);
            var push = step.Push.ToList();
            var unreadableBefore = _Unreadable.GetValueOrDefault(datacenter.Id) ?? new Dictionary<string, int>(StringComparer.Ordinal);
            var unreadable = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var missing in step.Missing)
            {
                var (ended, stillRunning) = await EndOfAsync(reader, missing, limit.Token);
                if (ended is not null)
                    push.Add(ended);
                else if (stillRunning)
                    running[missing.Upid] = missing;
                else
                {
                    // Unreadable: read again at the next rounds, then ended "unknown outcome" (never left running in the banner).
                    var tries = unreadableBefore.GetValueOrDefault(missing.Upid) + 1;
                    var reason = F(Messages.Tasks_OutsideStatusLost, missing.Node);
                    if (OutsideTaskRules.EndUnknown(missing, tries, settings.GetInteger(TasksSettings.OutsideStatusTries), time.GetUtcNow(), reason) is { } lost)
                        push.Add(lost);
                    else
                    {
                        running[missing.Upid] = missing;
                        unreadable[missing.Upid] = tries;
                    }
                }
            }

            // The three states of the round together, after the re-reads: a timeout during one of them does not leave the list noted as read
            // without the running tasks being so.
            _Unreadable[datacenter.Id] = unreadable;
            _Listed[datacenter.Id] = step.Listed;
            _Shown[datacenter.Id] = running;
            if (push.Count == 0)
                return false;
            var names = await NamesAsync(datacenter, push, ct);
            foreach (var task in push)
                await notifier.TaskUpdatedAsync(TargetNamed(task, names));
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("Tâches de {Datacenter} hors de Wilco non relues : {Message}", datacenter.Name, ex.Message);
            return false;
        }
    }

    /// <summary>Status of a task gone from the list: its end, or still running (read again at the next round); unreadable: neither.</summary>
    private async Task<(TaskDto? Ended, bool StillRunning)> EndOfAsync(ProxmoxClient reader, TaskDto task, CancellationToken ct)
    {
        try
        {
            var status = await reader.GetAsync<PveTaskStatus>(
                $"nodes/{reader.Connection.TaskNode(task.Node)}/tasks/{Uri.EscapeDataString(task.Upid)}/status", ct: ct);
            var state = TaskStateMapper.From(status.Status, status.ExitStatus);
            return state == TaskState.Running ? (null, true) : (task with { State = state, ExitStatus = status.ExitStatus, EndedAt = time.GetUtcNow() }, false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("Statut de la tâche {Upid} illisible : {Message}", task.Upid, ex.Message);
            return (null, false);
        }
    }

    /// <summary>Name of the targeted VMs (cached inventory), read only when a task goes out; unreadable: the tasks go out without a name.</summary>
    private async Task<IReadOnlyDictionary<int, string>> NamesAsync(DatacenterRecord datacenter, IReadOnlyList<TaskDto> tasks, CancellationToken ct)
    {
        if (!tasks.Any(t => !string.IsNullOrEmpty(t.TargetId)))
            return new Dictionary<int, string>();
        try
        {
            using var unrestricted = access.Unrestricted();
            return (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogDebug("Tâches de {Datacenter} : noms des VM illisibles ({Message})", datacenter.Name, ex.Message);
            return new Dictionary<int, string>();
        }
    }

    private static TaskDto TargetNamed(TaskDto task, IReadOnlyDictionary<int, string> names) =>
        task.TargetName is null && int.TryParse(task.TargetId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && names.TryGetValue(id, out var name)
            ? task with { TargetName = name }
            : task;
}
