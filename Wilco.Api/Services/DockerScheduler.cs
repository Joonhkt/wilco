using Entities.Settings;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Background read of the Docker hosts (like the VM inventory): each connected host re-read as soon as the API is ready, then at the
///     configured interval ("Docker: background re-read"). The Docker pages serve the last read: they never wait for SSH.
/// </summary>
internal sealed class DockerScheduler(
    IDockerService docker,
    ISettingsService settings,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<DockerScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, DockerSettings.BackgroundSeconds, seconds => TimeSpan.FromSeconds(Math.Max(15, seconds)),
        "Docker : lecture en fond en échec, nouvel essai dans {Interval}")
{
    protected override Task ReadAsync(CancellationToken stoppingToken) => docker.RefreshAllAsync(stoppingToken);
}
