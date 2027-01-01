using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo (Wilco:SimulatedDocker with demonstration datacenters): as soon as the services reading has seen Docker in VMs, two
///     of them (from two datacenters if possible) are connected as the administrator would do, account "wilco", folder
///     /opt/stacks; the others stay "to connect". Nothing if a host is already connected. Inactive outside the demo.
/// </summary>
internal sealed class DockerDemoSeeder(IDockerService docker, IDbContextFactory<WilcoDbContext> contexts, IOptions<WilcoOptions> options, TimeProvider time,
    ILogger<DockerDemoSeeder> logger)
    : BackgroundService
{
    /// <summary>Hosts connected by the demo.</summary>
    private const int Hosts = 2;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.SimulatedDocker || options.Value.DemoDatacenters.Count == 0)
            return;
        try
        {
            // The services reading runs one minute after startup: a few attempts, then the demo stays as it is.
            for (var attempt = 0; attempt < 40 && !await SeedAsync(stoppingToken); attempt++)
                await Task.Delay(TimeSpan.FromSeconds(15), time, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // API shutdown.
        }
    }

    private async Task<bool> SeedAsync(CancellationToken ct)
    {
        try
        {
            var overview = await docker.GetOverviewAsync(AppUser.System, ct);
            if (overview.Hosts.Count > 0)
                return true;
            var picked = overview.Candidates.Where(c => c.Address.Length > 0).GroupBy(c => c.DatacenterId).Select(g => g.First())
                .Concat(overview.Candidates.Where(c => c.Address.Length > 0)).DistinctBy(c => (c.DatacenterId, c.VmId)).Take(Hosts).ToList();
            if (picked.Count == 0)
                return false;
            foreach (var candidate in picked)
            {
                await docker.SaveHostAsync(candidate.DatacenterId, candidate.VmId,
                    new DockerHostRequest { Address = candidate.Address, Port = 22, User = "wilco", StacksDir = overview.StacksDir }, AppUser.System, ct);
            }

            // As if the administrator had compared the fingerprints of the fake hosts.
            await using var db = await contexts.CreateDbContextAsync(ct);
            await db.AppSettings.Where(s => s.Key.StartsWith(HostKeys.Dockers)).ExecuteDeleteAsync(ct);

            logger.LogInformation("Démo : {Count} hôte(s) Docker connecté(s)", picked.Count);
            return true;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogDebug("Démo : hôtes Docker pas encore connectés ({Message})", ex.Message);
            return false;
        }
    }
}
