using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Services;

/// <summary>
///     Rules of the snapshot of the Datacenters page cards (without it, several seconds at each opening): to whom it is served, under which
///     key, and when a read is slow enough to be traced.
/// </summary>
internal static class DatacenterSnapshotRules
{
    /// <summary>Threshold of the "lu en … ms" lines (same threshold as the bell).</summary>
    public static readonly TimeSpan SlowRead = TimeSpan.FromMilliseconds(500);

    /// <summary>
    ///     The snapshot (the whole datacenter) is only served to whoever reads the whole datacenter; a partial view (pool, VM) is always read for
    ///     the caller, never taken from a read made for another.
    /// </summary>
    public static bool Kept(AccessScope scope, string datacenterId) => scope.CoversDatacenter(datacenterId);

    /// <summary>Key of the view: list or page (preloaded curves), and inventory generation (a modification changes the key).</summary>
    public static string View(bool sheet, long generation) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(sheet ? "fiche" : "liste")}|{generation}");

    public static bool Slow(TimeSpan elapsed) => elapsed >= SlowRead;
}

/// <summary>
///     Cards of the Datacenters page kept warm: at startup then at the "Datacenters page refresh" interval
///     (at least one minute), the views opened within the hour are re-read and each datacenter not yet kept is read: the first opening
///     no longer waits for Proxmox.
/// </summary>
internal sealed class DatacentersWarmer(INodeService nodes, ISettingsService settings, IHostApplicationLifetime lifetime, TimeProvider time,
    ILogger<DatacentersWarmer> logger)
    : Scheduling.PeriodicReader(settings, lifetime, time, logger, NoeudsSettings.ListRefreshSeconds, seconds => TimeSpan.FromSeconds(Math.Max(60, seconds)),
        "Datacenters : cartes non relues, nouvel essai dans {Interval}")
{
    protected override Task ReadAsync(CancellationToken stoppingToken) => nodes.WarmAsync(stoppingToken);
}
