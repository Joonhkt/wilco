using Microsoft.Extensions.Options;
using Wilco.Api.Configuration;
using Wilco.Api.Connectors;
using Wilco.Api.Data;

using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     Demo (demo/appsettings.Demo.json): registers the fake datacenters at first startup, if the database is empty.
///     Without a connection test (the fake Proxmox start in parallel). Inactive if the section is absent.
/// </summary>
internal sealed partial class DemoSeeder(
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IRightsService rights,
    ILaboService labo,
    IClientRegistry clients,
    IClientCatalog catalog,
    Microsoft.EntityFrameworkCore.IDbContextFactory<WilcoDbContext> contexts,
    ISemaphoreClient semaphore,
    IUptimeKumaClient uptime,
    ISettingsService settings,
    IAccessResolver access,
    IGuacamoleClient guacamole,
    IAuditRepository auditLog,
    NodeSshService nodeSsh,
    IInventoryService inventory,
    IJobRunner jobs,
    IOptions<AuthenticationModeOptions> authentication,
    IOptions<WilcoOptions> options,
    IOptions<DemoIntegrationOptions> integrations,
    TimeProvider time,
    ILogger<DemoSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Demo written in French, whatever the server language: catalog labels, client tasks and lab
        // jobs kept in the database ("Redémarrer le service de l'application", never "Restart the application service" on a French demo). Follows the background tasks.
        using var french = new Entities.Localization.LanguageScope(Entities.Localization.Languages.French);
        // Demo image: the data comes from the wilco-demo.zip package (DemoPackageLoader); only the state of the fake Proxmox, lost at
        // each restart, is rebuilt here (lab set, joined nodes). Without a package (tests, GenerateDemoPackage): everything is seeded.
        if (File.Exists(options.Value.DemoPackagePath))
        {
            StartFakePveState();
            return;
        }

        await SeedAsync(datacenters, options.Value.DemoDatacenters, "Datacenter", cancellationToken);
        await SeedAsync(pbsServers, options.Value.DemoPbsServers, "Serveur PBS", cancellationToken);
        await SeedAdministrationHistoryAsync(cancellationToken);
        await SeedPeopleAsync(cancellationToken);
        // The lab reads the templates on the fake Proxmox, which starts in parallel: a few attempts, without delaying startup.
        Background(async () =>
        {
            await RetryAsync(_ => SeedLaboAsync(CancellationToken.None));
            // RDP in the browser: the fake Guacamole (and its connector) also arrives after a few seconds.
            await RetryAsync(_ => SeedLaboGuacamoleAsync(CancellationToken.None));
            // Lab set: recreated at each startup if missing from the fake Proxmox (its state does not survive a restart).
            await SeedLaboEnvironmentsWithRetryAsync();
        });
        StartNodeSsh();

        // Finished move: the original VM, read on the first fake datacenter, also answers after a few seconds.
        if (options.Value.DemoDatacenters.Count > 1)
        {
            Background(() => RetryAsync(_ => SeedRelocationAsync(CancellationToken.None)));
        }

        // Clients: the pools of the fake Metz cluster (and the environments of the fake Semaphore) also answer after a few seconds.
        Background(async () =>
        {
            await RetryAsync(last => SeedClientsAsync(last, CancellationToken.None));
            // Operation catalog: proposed from the templates of the fake Semaphore, once (empty catalog).
            await RetryAsync(last => SeedCatalogAsync(last, CancellationToken.None));
            await RetryAsync(last => SeedClientDemoAsync(last, CancellationToken.None));
        });
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Background seeding: an exception is logged (otherwise it disappears with the task without a trace).</summary>
    private void Background(Func<Task> work) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Démo : semis de fond interrompu");
            }
        }, CancellationToken.None);

    /// <summary>Attempts of a seeding that waits for a fake service (Proxmox, Semaphore, Guacamole start in parallel).</summary>
    private const int Attempts = 20;

    /// <summary>
    ///     <paramref name="seed" /> is run again every 3 s as long as it answers "not yet", <see cref="Attempts" /> attempts at most; it
    ///     receives "last attempt" (the one that logs giving up).
    /// </summary>
    private static async Task RetryAsync(Func<bool, Task<bool>> seed)
    {
        for (var attempt = 0; attempt < Attempts && !await seed(attempt == Attempts - 1); attempt++)
            await Task.Delay(TimeSpan.FromSeconds(3));
    }

    /// <summary>State of the fake Proxmox only (data imported from the package): lab set and joined nodes, in the background.</summary>
    private void StartFakePveState()
    {
        Background(SeedLaboEnvironmentsWithRetryAsync);
        StartNodeSsh();
    }

    private Task SeedLaboEnvironmentsWithRetryAsync() => RetryAsync(_ => SeedLaboEnvironmentsAsync(CancellationToken.None));

    /// <summary>Simulated SSH key (Wilco:SimulatedNodeShell): joined nodes, so that the services and links of the VMs are read.</summary>
    private void StartNodeSsh()
    {
        if (!options.Value.SimulatedNodeShell || options.Value.DemoDatacenters.Count == 0)
            return;
        Background(() => RetryAsync(_ => SeedNodeSshAsync(CancellationToken.None)));
    }

    private async Task SeedAsync(IEndpointRepository repository, List<DemoDatacenterOptions> demo, string label, CancellationToken ct)
    {
        if (demo.Count == 0 || (await repository.GetAllAsync(ct)).Count > 0)
            return;

        var now = time.GetUtcNow();
        foreach (var dc in demo.Where(d => !string.IsNullOrWhiteSpace(d.Name) && !string.IsNullOrWhiteSpace(d.ApiUrl)))
        {
            await repository.InsertAsync(new DatacenterRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = dc.Name,
                Description = dc.Description,
                ApiUrl = dc.ApiUrl.TrimEnd('/'),
                TokenId = dc.TokenId,
                TokenSecret = dc.TokenSecret,
                VerifyTls = true,
                Protection = dc.Protection,
                CreatedAt = now,
                UpdatedAt = now,
                CreatedBy = "demo"
            }, ct);
            logger.LogWarning("{Label} de démonstration enregistré : {Name} ({ApiUrl})", label, dc.Name, dc.ApiUrl);
        }
    }
}
