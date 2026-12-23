using System.Collections.Concurrent;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Portail;

/// <summary>
///     Server capacity pushed to the portal: max CPU and max RAM over 24 h and 30 days (rrddata "day" and "month",
///     MAX consolidation, computation of the pure core <see cref="ClientPartnerRules.Capacity" />), disks read by the client checks. Kept in
///     memory and re-read at most at the pace of the "securite.portail.capacite" setting: a portal view costs no Proxmox read.
/// </summary>
internal sealed class CapaciteServeurs(IProxmoxClientFactory proxmox, ISettingsService reglages, TimeProvider horloge, ILogger<CapaciteServeurs> journal)
{
    private readonly ConcurrentDictionary<(string Datacenter, int VmId), (DateTimeOffset Lue, ServerCapacity Capacite, string Nom, string? Pool)> _Lues = new();

    public ServerCapacity? Lue(string datacenterId, int vmId) => _Lues.TryGetValue((datacenterId, vmId), out var lue) ? lue.Capacite : null;

    /// <summary>
    ///     Re-reads the servers whose capacity is older than the setting (4 at a time); an unreadable server keeps the old one. Like
    ///     <see cref="CreationsServeurs" /> (reused number): a server with another name or another pool is re-read right away, and the numbers that
    ///     are no longer in the datacenter's list are forgotten.
    /// </summary>
    public async Task RafraichirAsync(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> serveurs, Func<int, IEnumerable<ClientDiskDto>> disques,
        CancellationToken ct)
    {
        var maintenant = horloge.GetUtcNow();
        var age = TimeSpan.FromMinutes(reglages.GetInteger(PortailSettings.CapacityMinutes));
        var presents = serveurs.Select(g => g.VmId).ToHashSet();
        foreach (var cle in _Lues.Keys.Where(k => k.Datacenter == datacenter.Id && !presents.Contains(k.VmId)))
            _Lues.TryRemove(cle, out _);
        foreach (var g in serveurs.Where(g => _Lues.TryGetValue((datacenter.Id, g.VmId), out var lue) && (lue.Nom != g.Name || lue.Pool != g.Pool)))
            _Lues.TryRemove((datacenter.Id, g.VmId), out _);
        var vieux = serveurs.Where(g => !g.IsTemplate && (!_Lues.TryGetValue((datacenter.Id, g.VmId), out var lue) || maintenant - lue.Lue >= age)).ToList();
        if (vieux.Count == 0)
            return;
        var lecteur = proxmox.CreateReader(datacenter);
        using var porte = new SemaphoreSlim(4);
        await Task.WhenAll(vieux.Select(async g =>
        {
            await porte.WaitAsync(ct);
            try
            {
                var chemin = $"nodes/{g.Node}/{InventoryMapper.PathSegment(g.Type)}/{g.VmId}/rrddata";
                var jour = await LireAsync(lecteur, chemin, "day", ct);
                var mois = await LireAsync(lecteur, chemin, "month", ct);
                _Lues[(datacenter.Id, g.VmId)] = (maintenant, ClientPartnerRules.Capacity(jour, mois, g.MemTotal, maintenant, disques(g.VmId)), g.Name, g.Pool);
            }
            catch (ApiException ex)
            {
                journal.LogDebug("Portail : capacité de la VM {VmId} illisible ({Message})", g.VmId, ex.Message);
            }
            finally
            {
                porte.Release();
            }
        }));
    }

    private static async Task<IReadOnlyList<RrdPoint>> LireAsync(ProxmoxClient lecteur, string chemin, string periode, CancellationToken ct)
    {
        var points = await lecteur.GetAsync<List<PveRrdPoint>>(chemin, new Dictionary<string, string?> { ["timeframe"] = periode, ["cf"] = "MAX" }, ct);
        return [.. points.Select(p => new RrdPoint { Time = DateTimeOffset.FromUnixTimeSeconds(p.Time), Cpu = p.Cpu, MemUsed = p.Mem, MemTotal = p.MaxMem })];
    }
}
