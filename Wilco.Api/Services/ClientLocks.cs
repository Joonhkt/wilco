using System.Collections.Concurrent;
using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Connectors;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Lock of a client ("operator view" page): an operation in progress ("Restart all / stop all / start all" sequence, Semaphore
///     task launched for them, Proxmox task on one of their VMs) blocks all their actions until it ends; the API refuses them (409) with a
///     message that names it, like the page banner.
/// </summary>
public interface IClientLocks
{
    /// <summary>Operation in progress on the client, null if there is none (unreadable datacenter: only the tasks known to the application
    /// count).</summary>
    Task<ClientLockDto?> FindAsync(ClientDto client, DatacenterRecord? datacenter, CancellationToken ct);

    /// <summary>
    ///     Semaphore tasks launched for the client that nothing tracks any more (Semaphore connector turned off): they no longer lock the client,
    ///     the page shows them in a grey banner; empty if Semaphore is set up.
    /// </summary>
    Task<IReadOnlyList<ClientRunDto>> UnfollowedAsync(ClientDto client, CancellationToken ct);
}

/// <summary>Sequences in progress, one per client at most ("Restart all" is not launched twice).</summary>
internal sealed class ClientSequenceStore
{
    private readonly ConcurrentDictionary<string, ClientLockDto> _Running = new(StringComparer.Ordinal);

    public ClientLockDto? Get(string code) => _Running.GetValueOrDefault(code);

    /// <summary>Reserves the client for a sequence; false if another one is already running.</summary>
    public bool TryStart(string code, ClientLockDto state) => _Running.TryAdd(code, state);

    public void Update(string code, ClientLockDto state) => _Running[code] = state;

    public void End(string code) => _Running.TryRemove(code, out _);

    private readonly ConcurrentDictionary<long, byte> _Unfollowed = new();

    /// <summary>True the first time a task is seen as untracked (its unlocking is recorded once).</summary>
    public bool MarkUnfollowed(long runId) => _Unfollowed.TryAdd(runId, 0);

    private readonly ConcurrentDictionary<string, byte> _Launching = new(StringComparer.Ordinal);

    /// <summary>
    ///     Reserves the client for the time of a launch (lock read again, task launched and recorded): two people who click in the same second do not
    ///     launch two tasks; null if another launch is in progress. Released by Dispose.
    /// </summary>
    public IDisposable? TryReserve(string code) => _Launching.TryAdd(code, 0) ? new Reservation(this, code) : null;

    private sealed class Reservation(ClientSequenceStore store, string code) : IDisposable
    {
        public void Dispose() => store._Launching.TryRemove(code, out _);
    }
}

internal sealed class ClientLocks(
    IDbContextFactory<WilcoDbContext> contexts,
    ClientSequenceStore sequences,
    IInventoryService inventory,
    IProxmoxClientFactory proxmox,
    ITaskTracker tracker,
    ISemaphoreClient semaphore,
    IAuditService audit,
    TimeProvider time,
    ILogger<ClientLocks> logger) : IClientLocks
{
    /// <summary>Previous successful tasks read to estimate the usual duration of a template.</summary>
    private const int TypicalSamples = 10;

    public async Task<ClientLockDto?> FindAsync(ClientDto client, DatacenterRecord? datacenter, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (sequences.Get(client.Code) is { } sequence)
            return sequence;

        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var running = await db.ClientRuns.AsNoTracking().Where(r => r.ClientCode == client.Code && r.EndedAt == null).ToListAsync(ct);
            // Semaphore connector turned off: these tasks will no longer be read or stopped; they do not block the client indefinitely, but
            // never silently (grey banner on the page, unlocking recorded).
            if (running.Count > 0 && !await semaphore.IsConfiguredAsync(ct))
            {
                await TraceUnfollowedAsync(client, running);
                running = [];
            }

            if (running.Count > 0)
            {
                var typical = new Dictionary<int, TimeSpan>();
                foreach (var template in running.Select(r => r.TemplateId).Distinct())
                {
                    var durations = await db.ClientRuns.AsNoTracking()
                        .Where(r => r.TemplateId == template && r.EndedAt != null && r.Status == SemaphoreTaskStatus.Success)
                        .OrderByDescending(r => r.Id).Take(TypicalSamples).Select(r => new { r.StartedAt, r.EndedAt }).ToListAsync(ct);
                    if (ClientLockRules.Typical(durations.Select(d => d.EndedAt!.Value - d.StartedAt)) is { } duration)
                        typical[template] = duration;
                }

                return ClientLockRules.Compute(null, running.Select(r => r.ToDto()), typical, [], now);
            }
        }

        return ClientLockRules.Compute(null, [], new Dictionary<int, TimeSpan>(), await RunningTasksAsync(client, datacenter, ct), now);
    }

    public async Task<IReadOnlyList<ClientRunDto>> UnfollowedAsync(ClientDto client, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var running = await db.ClientRuns.AsNoTracking().Where(r => r.ClientCode == client.Code && r.EndedAt == null).OrderByDescending(r => r.Id).ToListAsync(ct);
        if (running.Count == 0 || await semaphore.IsConfiguredAsync(ct))
            return [];
        await TraceUnfollowedAsync(client, running);
        return [.. running.Select(r => r.ToDto())];
    }

    /// <summary>Unlocking by a task no longer tracked: recorded in the client's name, once per task.</summary>
    private async Task TraceUnfollowedAsync(ClientDto client, IEnumerable<ClientRunRow> runs)
    {
        foreach (var run in runs.Where(r => sequences.MarkUnfollowed(r.Id)))
        {
            await audit.LogAsync(AppUser.System, AuditActions.ClientRun, AuditEntityTypes.Client, client.Code, new AuditContext
            {
                EntityName = client.Name, Success = false,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_Client_Unfollowed), run.Label, run.ShownTaskId, run.UserEmail)
            });
        }
    }

    /// <summary>Proxmox tasks in progress on the VMs of the client's pool (/cluster/tasks), with the application's label when it tracks them.</summary>
    private async Task<IReadOnlyList<TaskDto>> RunningTasksAsync(ClientDto client, DatacenterRecord? datacenter, CancellationToken ct)
    {
        if (datacenter is null)
            return [];
        try
        {
            var ids = ClientRules.PoolGuests(await inventory.GetGuestsAsync(datacenter, ct), client)
                .Select(g => g.VmId.ToString(CultureInfo.InvariantCulture)).ToHashSet(StringComparer.Ordinal);
            if (ids.Count == 0)
                return [];
            var tracked = tracker.GetRecent().Where(t => t.DatacenterId == datacenter.Id).ToDictionary(t => t.Upid, StringComparer.Ordinal);
            var items = await proxmox.CreateReader(datacenter).GetAsync<List<PveTaskListItem>>("cluster/tasks", ct: ct);
            return
            [
                .. items.Where(t => t.Upid is not null && t.Id is not null && ids.Contains(t.Id))
                    .Select(t => TaskQueryService.ToDto(datacenter, t))
                    .Select(t => tracked.TryGetValue(t.Upid, out var known) ? TaskDisplay.Merge(t, known) : t)
                    .Where(t => t.State == TaskState.Running)
            ];
        }
        catch (ApiException ex)
        {
            logger.LogDebug("Tâches Proxmox du client {Client} illisibles : {Message}", client.Code, ex.Message);
            return [];
        }
    }

    /// <summary>Refusal of an action during an operation in progress (409): "Operation in progress on ACME (Restart of the application services):
    /// …".</summary>
    public static ApiException Refusal(ClientDto client, ClientLockDto running) =>
        ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Messages.ClientLock_Error_Busy, client.Name, running.Title));
}
