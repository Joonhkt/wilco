using Entities.Interfaces;
using Entities.Models;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo (demo/appsettings.Demo.json, Wilco:DemoHardware section): once the fake datacenters are reachable, one management board per node
///     (fake Redfish of the fake services; fake IPMI for the nodes of IpmiPrefix) and the firmware catalog if it is empty; nothing is
///     replaced. Inactive without an address.
/// </summary>
internal sealed class HardwareDemoSeeder(
    IOptions<HardwareDemoOptions> options,
    IDatacenterRepository datacenters,
    IInventoryService inventory,
    IDbContextFactory<WilcoDbContext> contexts,
    IEncryptionService encryption,
    ISettingsService settings,
    TimeProvider time,
    ILogger<HardwareDemoSeeder> logger) : IHostedService
{
    private const int Attempts = 20;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Address))
            return Task.CompletedTask;
        // The fake Proxmox answer a few seconds after the API: new attempt every 3 s.
        _ = Task.Run(async () =>
        {
            try
            {
                for (var attempt = 0; attempt < Attempts && !await SeedAsync(CancellationToken.None); attempt++)
                    await Task.Delay(TimeSpan.FromSeconds(3), time);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Démo : semis du matériel interrompu");
            }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task<bool> SeedAsync(CancellationToken ct)
    {
        var demo = options.Value;
        try
        {
            var all = await datacenters.GetAllAsync(ct);
            if (all.Count == 0)
                return false;
            await using var db = await contexts.CreateDbContextAsync(ct);
            var added = 0;
            foreach (var datacenter in all)
            {
                foreach (var node in await inventory.GetNodesAsync(datacenter, ct))
                {
                    if (await db.NodeManagementCards.AnyAsync(c => c.DatacenterId == datacenter.Id && c.Node == node.Name, ct))
                        continue;
                    var ilo = !string.IsNullOrEmpty(demo.IloPrefix) && node.Name.StartsWith(demo.IloPrefix, StringComparison.OrdinalIgnoreCase);
                    // Old IPMI-only servers: one fake board per account, the node name (16 characters at most).
                    var ipmi = !string.IsNullOrEmpty(demo.IpmiPrefix) && !string.IsNullOrEmpty(demo.IpmiAddress) && node.Name.Length <= 16
                               && node.Name.StartsWith(demo.IpmiPrefix, StringComparison.OrdinalIgnoreCase);
                    db.NodeManagementCards.Add(ipmi
                        ? new NodeManagementCardRow
                        {
                            DatacenterId = datacenter.Id, Node = node.Name, Kind = ManagementCardKind.Ipmi, Address = demo.IpmiAddress!, Username = node.Name,
                            Password = encryption.Encrypt(demo.IpmiPassword)!, UpdatedAt = time.GetUtcNow(), UpdatedBy = "démo"
                        }
                        : new NodeManagementCardRow
                        {
                            DatacenterId = datacenter.Id, Node = node.Name, Kind = ilo ? ManagementCardKind.Ilo : ManagementCardKind.Idrac,
                            Address = demo.Address!.Replace("{node}", node.Name, StringComparison.Ordinal), Username = demo.Username,
                            Password = encryption.Encrypt(demo.Password)!, UpdatedAt = time.GetUtcNow(), UpdatedBy = "démo"
                        });
                    added++;
                }
            }

            await db.SaveChangesAsync(ct);
            if (!string.IsNullOrWhiteSpace(demo.Catalog) && string.IsNullOrWhiteSpace(settings.GetText(MaterielSettings.FirmwareCatalog)))
                await settings.SetAsync(MaterielSettings.FirmwareCatalog.Key, demo.Catalog, AppUser.Demo, ct);
            logger.LogInformation("Démo : {Count} carte(s) de gestion déclarée(s) (faux Redfish, faux IPMI)", added);
            return true;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogDebug("Démo : cartes de gestion pas encore déclarées ({Message})", ex.Message);
            return false;
        }
    }
}
