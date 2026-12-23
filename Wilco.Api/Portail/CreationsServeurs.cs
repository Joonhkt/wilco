using System.Collections.Concurrent;
using Entities.Models;
using Entities.Settings;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Portail;

/// <summary>
///     Creation date of the client servers: a backup is only offered to the portal if it was made since
///     the creation of the current VM (<see cref="SauvegardesServeur" />). Read as when deleting a VM (<see cref="GuestCreationReader" />:
///     log, tasks, "meta: ctime"), kept in memory at the pace of the "securite.portail.creation" setting; a VM that disappeared, was renamed or
///     changed pool is re-read (reused number). Unreadable: unknown date, no backup offered.
/// </summary>
internal sealed class CreationsServeurs(IProxmoxClientFactory proxmox, IAuditRepository audit, ISettingsService reglages, TimeProvider horloge,
    ILogger<CreationsServeurs> journal)
{
    private readonly ConcurrentDictionary<(string Datacenter, int VmId), (DateTimeOffset Lue, string Nom, string? Pool, GuestCreation Creation)> _Lues = new();

    public async Task<IReadOnlyDictionary<int, GuestCreation>> LireAsync(DatacenterRecord datacenter, IReadOnlyList<GuestSummary> serveurs,
        CancellationToken ct)
    {
        var maintenant = horloge.GetUtcNow();
        var age = TimeSpan.FromMinutes(reglages.GetInteger(PortailSettings.CreationMinutes));
        var presents = serveurs.Select(g => g.VmId).ToHashSet();
        foreach (var cle in _Lues.Keys.Where(k => k.Datacenter == datacenter.Id && !presents.Contains(k.VmId)))
            _Lues.TryRemove(cle, out _);
        var vieux = serveurs.Where(g => !g.IsTemplate && (!_Lues.TryGetValue((datacenter.Id, g.VmId), out var lue) || maintenant - lue.Lue >= age
                                                         || lue.Nom != g.Name || lue.Pool != g.Pool)).ToList();
        if (vieux.Count > 0)
        {
            var lecteur = proxmox.CreateReader(datacenter);
            using var porte = new SemaphoreSlim(4);
            await Task.WhenAll(vieux.Select(async g =>
            {
                await porte.WaitAsync(ct);
                try
                {
                    var creation = new GuestCreation(null, null);
                    try
                    {
                        creation = await GuestCreationReader.ReadAsync(lecteur, new GuestContext(datacenter, g), audit, reglages, ct);
                    }
                    catch (ApiException ex)
                    {
                        journal.LogDebug("Portail : date de création de la VM {VmId} illisible ({Message})", g.VmId, ex.Message);
                    }

                    _Lues[(datacenter.Id, g.VmId)] = (maintenant, g.Name, g.Pool, creation);
                }
                finally
                {
                    porte.Release();
                }
            }));
        }

        return serveurs.Where(g => _Lues.ContainsKey((datacenter.Id, g.VmId))).ToDictionary(g => g.VmId, g => _Lues[(datacenter.Id, g.VmId)].Creation);
    }
}
