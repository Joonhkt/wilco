using System.Globalization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;

namespace Wilco.Api.Services;

/// <summary>Page of a run and mail of runs: each VM of a run read from the logs of its tasks.</summary>
internal sealed partial class BackupPlannerService
{
    public async Task<BackupRunReportDto?> GetRunAsync(string datacenterId, string? jobId, long? scheduledAt, string? upid, CancellationToken ct)
    {
        var plan = await GetAsync(false, ct);
        var run = plan.Runs.FirstOrDefault(r => r.DatacenterId == datacenterId && (upid is not null
            ? r.Tasks.Any(t => t.Upid == upid)
            : r.JobId == jobId && r.ScheduledAt.ToUnixTimeSeconds() == scheduledAt));
        return run is null ? null : await ReportAsync(datacenterId, run, plan, ct);
    }

    public async Task<BackupRunReportDto> ReportAsync(string datacenterId, BackupRunDto run, CancellationToken ct) =>
        await ReportAsync(datacenterId, run, await GetAllAsync(ct), ct);

    private async Task<BackupRunReportDto> ReportAsync(string datacenterId, BackupRunDto run, BackupPlannerDto plan, CancellationToken ct)
    {
        var dc = await datacenters.GetAsync(datacenterId, ct) ?? throw new InvalidOperationException($"Datacenter {datacenterId} inconnu");
        var job = plan.Jobs.FirstOrDefault(j => j.DatacenterId == datacenterId && j.Job.Id == run.JobId);
        var head = plan.Datacenters.FirstOrDefault(d => d.Id == datacenterId);
        var report = new BackupRunReportDto
        {
            DatacenterId = datacenterId, DatacenterName = dc.Name, Color = head?.Color ?? "", JobName = run.Manual || job is null ? null : BackupPlannerRules.Name(job.Job),
            Target = job?.TargetLabel, Run = run
        };
        if (run.Missed || run.Tasks.Count == 0)
            return report;

        var reader = clients.CreateReader(dc);
        var lines = settings.GetInteger(PbsSettings.VzdumpLogLines).ToString(CultureInfo.InvariantCulture);
        var logs = await Task.WhenAll(run.Tasks.Select(t => GuestLogAsync(reader, t, run.End is not null, lines, ct)));
        IReadOnlyList<GuestSummary> inventoryGuests;
        try
        {
            inventoryGuests = await inventory.GetGuestsAsync(dc, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogInformation("Planificateur : VM de {Datacenter} illisibles pour les noms : {Message}", dc.Name, ex.Message);
            inventoryGuests = [];
        }

        var names = inventoryGuests.GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First().Name);
        var guests = logs.OfType<IReadOnlyList<string>>().SelectMany(BackupReportRules.Guests)
            .Select(g => new BackupRunGuestDto(g.VmId, names.GetValueOrDefault(g.VmId) is { Length: > 0 } name ? name : $"VM {g.VmId}", g.State, g.Message, g.Seconds, g.Bytes))
            .OrderBy(g => g.State == BackupGuestState.Ok).ThenBy(g => g.Name, StringComparer.CurrentCulture).ToList();
        var problems = logs.OfType<IReadOnlyList<string>>().SelectMany(l => l)
            .Where(l => l.Contains("ERROR:", StringComparison.Ordinal) || l.Contains("WARN:", StringComparison.Ordinal)).ToList();
        return report with { Guests = guests, Problems = problems, Complete = logs.All(l => l is not null) };
    }

    /// <summary>Log of a task; that of a finished task (it no longer changes) is kept for a day, like the history facts.</summary>
    private async Task<IReadOnlyList<string>?> GuestLogAsync(Proxmox.ProxmoxClient reader, BackupRunTaskDto task, bool finished, string lines, CancellationToken ct)
    {
        var key = $"planificateur-journal:{task.Upid}";
        if (facts.TryGetValue(key, out IReadOnlyList<string>? cached))
            return cached;
        var log = await ReadLogAsync(reader, task.Node, task.Upid, lines, ct);
        if (log is not null && finished)
            facts.Set(key, log, new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromDays(1), Size = 1 });
        return log;
    }
}
