using System.Collections.Concurrent;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Services.Scheduling;

namespace Wilco.Api.Services;

/// <summary>
///     Background inventory check: each datacenter re-read as soon as the API is ready, then at the configured interval ("Inventory
///     check"); the pages are only notified (InventoryChanged) if the list changed, or at the figures interval. They
///     serve the last reading: they never wait for Proxmox.
/// </summary>
internal sealed class InventoryScheduler(
    IDatacenterRepository repository,
    IInventoryService inventory,
    IHubNotifier notifier,
    ISettingsService settings,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<InventoryScheduler> logger)
    : PeriodicReader(settings, lifetime, time, logger, InterfaceSettings.InventoryCheckSeconds, seconds => TimeSpan.FromSeconds(Math.Max(15, seconds)),
        "Inventaire : vérification en fond en échec, nouvel essai dans {Interval}")
{
    private readonly ConcurrentDictionary<string, (string Signature, DateTimeOffset Pushed)> _Known = new(StringComparer.Ordinal);

    private readonly ISettingsService _Settings = settings;

    private readonly TimeProvider _Time = time;

    private TimeSpan StatsInterval => TimeSpan.FromMinutes(Math.Max(1, _Settings.GetInteger(InterfaceSettings.InventoryStatsMinutes)));

    protected override async Task ReadAsync(CancellationToken ct)
    {
        var datacenters = await repository.GetAllAsync(ct);
        foreach (var gone in _Known.Keys.Except(datacenters.Select(d => d.Id), StringComparer.Ordinal))
            _Known.TryRemove(gone, out _);
        await Task.WhenAll(datacenters.Select(async dc =>
        {
            var signature = await inventory.CheckListAsync(dc, ct);
            var now = _Time.GetUtcNow();
            var known = _Known.TryGetValue(dc.Id, out var k) ? k : ((string Signature, DateTimeOffset Pushed)?)null;
            if (InventoryChangeRules.ShouldNotify(known?.Signature, signature, known?.Pushed, now, StatsInterval))
            {
                // VM created, deleted or moved in Proxmox: the Datacenters page does not serve its earlier map again.
                if (known is not null && known.Value.Signature != signature)
                    inventory.NoteListChanged(dc.Id);
                await notifier.InventoryChangedAsync(dc.Id);
                _Known[dc.Id] = (signature, now);
            }
            else
                _Known[dc.Id] = (signature, known?.Pushed ?? now);
        }));
    }
}
