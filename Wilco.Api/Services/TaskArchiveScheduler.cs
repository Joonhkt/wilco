using Entities.Settings;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Background collection of the task archive (<see cref="ITaskArchiveCollector" />): as soon as the API is ready, then at the set interval
///     ("Task history: collection"), counted from the start of the previous collection; a changed interval wakes the wait.
/// </summary>
internal sealed class TaskArchiveScheduler(ITaskArchiveCollector collector, ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time,
    ILogger<TaskArchiveScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, TasksSettings.ArchiveIntervalMinutes, minutes => TimeSpan.FromMinutes(Math.Max(1, minutes)),
        "Archive des tâches : collecte en échec, nouvel essai dans {Interval}")
{
    protected override Task ReadAsync(CancellationToken stoppingToken) => collector.CollectAllAsync(stoppingToken);
}
