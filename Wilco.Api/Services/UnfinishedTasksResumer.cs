using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     At API startup: the tasks launched before a restart and left "running" in the audit are tracked
///     again, with their author and number (page › Operations closed when they end, My actions and Tasks keep their author). A task that
///     Proxmox no longer knows ends as "tracking interrupted" instead of staying "running".
/// </summary>
internal sealed class UnfinishedTasksResumer(
    IAuditRepository audit,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    ITaskTracker tracker,
    ISettingsService settings,
    TimeProvider time,
    ILogger<UnfinishedTasksResumer> logger) : BackgroundService
{
    /// <summary>Maximum tasks resumed at once (technical margin: a restart only leaves a few).</summary>
    private const int MaxResumed = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await ResumeAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Tâches en cours avant le redémarrage non reprises");
        }
    }

    /// <summary>Resumes tracking of the tasks left "running"; returns their number.</summary>
    public async Task<int> ResumeAsync(CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-Math.Max(1, settings.GetInteger(TasksSettings.ResumeDays)));
        var pending = await audit.GetUnfinishedTasksAsync(since, MaxResumed, ct);
        if (pending.Count == 0)
            return 0;

        var tracked = tracker.GetRecent().Select(t => (t.DatacenterId, t.Upid)).ToHashSet();
        var endpoints = (await datacenters.GetAllAsync(ct)).Concat(await pbsServers.GetAllAsync(ct)).ToDictionary(d => d.Id, StringComparer.Ordinal);
        var resumed = 0;
        foreach (var entry in pending.Where(e => e is { Upid: not null, DatacenterId: not null } && !tracked.Contains((e.DatacenterId, e.Upid)))
                     .DistinctBy(e => (e.DatacenterId, e.Upid)))
        {
            if (!endpoints.TryGetValue(entry.DatacenterId!, out var endpoint))
                continue;
            var user = new AppUser(entry.UserId, entry.UserEmail, [], null, null) { Automated = true };
            var label = AuditDisplay.ActionLabel(entry.Action);
            await tracker.TrackAsync(endpoint, entry.Upid!, string.IsNullOrEmpty(entry.EntityName) ? label : $"{label} {entry.EntityName}", user,
                operationNumber: entry.OperationNumber);
            resumed++;
        }

        if (resumed > 0)
            logger.LogInformation("Suivi repris pour {Count} tâche(s) en cours avant le redémarrage", resumed);
        return resumed;
    }
}
