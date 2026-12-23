using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>
///     Pending config changes read again in the background for the inventory: at startup, then at the set interval ("Pending config changes
///     read again"). Per datacenter, one GET …/pending per running VM (excluding templates), a few at a time
///     ("Simultaneous reads of the pending config"); an unreadable VM counts for nothing. Read-only; the page is notified only if
///     a change appears, disappears or changes value (the tooltip of "pending config" lists them).
/// </summary>
internal sealed class PendingConfigWatcher(
    IDatacenterRepository repository,
    IInventoryService inventory,
    IProxmoxClientFactory clients,
    PendingConfigStore store,
    IHubNotifier notifier,
    ISettingsService settings,
    ILogger<PendingConfigWatcher> logger) : BackgroundService
{
    private TimeSpan Interval => TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ConfigAttenteSettings.RefreshMinutes)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            await RefreshAsync(stoppingToken);
            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Reads all datacenters again; an error stops neither the reading of the following ones, nor the API.</summary>
    internal async Task RefreshAsync(CancellationToken ct)
    {
        try
        {
            foreach (var datacenter in await repository.GetAllAsync(ct))
            {
                try
                {
                    await ReadAsync(datacenter, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Config en attente de {Datacenter} non relue", datacenter.Name);
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Relecture de la config en attente impossible");
        }
    }

    /// <summary>
    ///     Facts of the balloon of a running VM: <c>memory</c> and <c>balloon</c> from the config (current values of /pending), then
    ///     status/current only when a margin is set (otherwise the state does not depend on the statistics): no extra call for the others.
    /// </summary>
    private static async Task<BalloonReading?> ReadBalloonAsync(ProxmoxClient reader, GuestSummary guest, IReadOnlyList<PendingConfigItem> items, CancellationToken ct)
    {
        string? Value(string key) => items.FirstOrDefault(i => i.Key == key)?.Value;
        var memory = long.TryParse(Value("memory"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 512;
        long? balloon = long.TryParse(Value("balloon"), NumberStyles.None, CultureInfo.InvariantCulture, out var b) ? b : null;
        var hasStats = false;
        if (balloon is > 0 && balloon < memory)
        {
            var status = await reader.GetAsync<PveGuestStatus>($"nodes/{guest.Node}/qemu/{guest.VmId}/status/current", ct: ct);
            hasStats = BalloonRules.HasStats(status.Ballooninfo);
        }

        return new BalloonReading(memory, balloon, hasStats);
    }

    private async Task ReadAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        // Running (excluding templates): changes and ostype; stopped or template: its ostype only, once (the small system icon).
        var guests = (await inventory.GetGuestsAsync(datacenter, ct))
            .Where(g => g is { IsRunning: true, IsTemplate: false } || !store.KnowsOs(datacenter.Id, g.VmId)).ToList();
        var reader = clients.CreateReader(datacenter);
        using var gate = new SemaphoreSlim((int)Math.Max(1, settings.GetInteger(ConfigAttenteSettings.ParallelReads)));
        var reads = await Task.WhenAll(guests.Select(async g =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var data = await reader.GetAsync<JsonElement>($"nodes/{g.Node}/{InventoryMapper.PathSegment(g.Type)}/{g.VmId}/pending", ct: ct);
                var items = PendingConfigParser.Parse(data);
                var os = items.FirstOrDefault(i => i.Key == "ostype")?.Value;
                var uuid = OsLabelRules.SmbiosUuid(items.FirstOrDefault(i => i.Key == "smbios1")?.Value);
                var running = g is { IsRunning: true, IsTemplate: false };
                BalloonReading? balloon = null;
                var balloonRead = true;
                if (running && g.Type == GuestType.Qemu)
                {
                    try
                    {
                        balloon = await ReadBalloonAsync(reader, g, items, ct);
                    }
                    catch (ApiException ex)
                    {
                        balloonRead = false;
                        logger.LogDebug("Ballon de la VM {VmId} ({Datacenter}) illisible : {Message}", g.VmId, datacenter.Name, ex.Message);
                    }
                }

                // Missing ostype: noted empty (known, never read again on each round for a stopped VM).
                return (g.VmId, Read: true, Changes: running ? PendingConfigRules.Changes(items, running: true) : [], Os: string.IsNullOrWhiteSpace(os) ? "" : os,
                    BalloonRead: balloonRead, Balloon: balloon, Uuid: uuid);
            }
            catch (ApiException ex)
            {
                // Unreadable this round: what was known stays (nothing is erased or announced to the pages).
                logger.LogDebug("Config en attente de la VM {VmId} ({Datacenter}) illisible : {Message}", g.VmId, datacenter.Name, ex.Message);
                return (g.VmId, Read: false, Changes: (IReadOnlyList<PendingConfigItem>)[], Os: (string?)null, BalloonRead: false, Balloon: (BalloonReading?)null,
                    Uuid: (string?)null);
            }
            finally
            {
                gate.Release();
            }
        }));
        var changed = store.Replace(datacenter.Id, reads.Where(r => r.Read).ToDictionary(r => r.VmId, r => r.Changes),
            reads.Where(r => !r.Read).Select(r => r.VmId).ToHashSet());
        changed |= store.SetOsTypes(datacenter.Id, reads.Where(r => r.Os is not null).ToDictionary(r => r.VmId, r => r.Os!));
        store.SetUuids(datacenter.Id, reads.Where(r => r.Uuid is not null).ToDictionary(r => r.VmId, r => r.Uuid!));
        changed |= store.SetBalloons(datacenter.Id, reads.Where(r => r.BalloonRead).ToDictionary(r => r.VmId, r => r.Balloon));
        if (changed)
            await notifier.InventoryChangedAsync(datacenter.Id);
    }
}
