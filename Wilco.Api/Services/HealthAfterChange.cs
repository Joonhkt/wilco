using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Reruns in the background the Health of the datacenter touched after an action that changes the checked state
///     (<see cref="HealthRefreshRules" />, lock removed). Health is resolved on demand: it itself depends on the tools and jobs that report
///     their actions here.
/// </summary>
internal sealed class HealthAfterChange(IServiceProvider services)
{
    /// <summary>Reruns the Health of this datacenter (without waiting, one run at a time).</summary>
    public void Request(string? datacenterId)
    {
        if (!string.IsNullOrEmpty(datacenterId))
            services.GetService<IHealthService>()?.RefreshAfterChange(datacenterId);
    }

    /// <summary>End of the last check that found this datacenter or PBS server unreachable, otherwise null.</summary>
    public DateTimeOffset? UnreachableAt(string endpointId) => services.GetService<IHealthService>()?.UnreachableAt(endpointId);

    /// <summary>End of the last check that found a failed or stopped service in this datacenter, otherwise null.</summary>
    public DateTimeOffset? ServiceFailedAt(string endpointId) => services.GetService<IHealthService>()?.ServiceFailedAt(endpointId);

    /// <summary>
    ///     Datacenter or PBS server just added: its block checked at once, without waiting for the scheduled run (24 h by default),
    ///     unless the automatic startup checks are turned off ("Check at startup", turned off by the integration tests).
    /// </summary>
    public void AfterAdd(string endpointId)
    {
        if (services.GetService<ISettingsService>() is { } settings && settings.GetBoolean(HealthSettings.RunOnStartup))
            Request(endpointId);
    }

    /// <summary>Job finished: rerun if its action changes the checked state.</summary>
    public void AfterJob(JobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (HealthRefreshRules.AfterJob(job.Tool))
            Request(job.DatacenterId);
    }
}
