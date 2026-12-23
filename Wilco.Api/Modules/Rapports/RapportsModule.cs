using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Rapports;

/// <summary>
///     Reports module (modular monolith): Load, Availability, Vulnerabilities, Services, Network and Installed, registered in a single
///     call. The services remain those of the core (VM page, Health, MCP and dashboards read them too); only their wiring is here.
/// </summary>
public sealed class RapportsModule : IWilcoModule
{
    public static string Name => "Rapports";

    public static void Register(IServiceCollection services)
    {
        AddCharge(services);
        AddDisponibilite(services);
        AddReseau(services);
        AddServices(services);
        AddFaillesEtInstalles(services);
        // Reports in the database: each run written in the background, read by "History" and at startup.
        services.AddSingleton<IReportHistory, ReportHistoryService>();
    }

    /// <summary>Load: analysis, report and its progress, capacity plan, AI advice.</summary>
    private static void AddCharge(IServiceCollection services)
    {
        services.AddSingleton<ILoadAnalysisService, LoadAnalysisService>();
        services.AddSingleton<ILoadReportService, LoadReportService>();
        services.AddHostedService<LoadReportWarmer>();
        services.AddSingleton<LoadReportEtaStore>();
        services.AddSingleton<LoadReportProgressStore>();
        services.AddSingleton<ILoadCapacityPlanStore, LoadCapacityPlanStore>();
        services.AddSingleton<ILoadAdviceService, LoadAdviceService>();
    }

    /// <summary>Availability (SLA), also read by the dashboards.</summary>
    private static void AddDisponibilite(IServiceCollection services) => services.AddSingleton<IAvailabilityService, AvailabilityService>();

    /// <summary>
    ///     Network: read in the background at startup then at the interval of the Settings (NetworkScheduler); devices, tunnels and VLANs in the database. Node
    ///     hops ("route" command of the SSH key) collected after each background read.
    /// </summary>
    private static void AddReseau(IServiceCollection services)
    {
        services.AddSingleton<INetworkStore, NetworkStore>();
        services.AddSingleton<INetworkService, NetworkService>();
        // Addresses, VNets and agent read for the former VM of a reused number: no longer served to the new VM (GuestLives).
        services.AddSingleton(sp => sp.GetRequiredService<INetworkService>() as IGuestStateKeeper ?? GuestLives.Nothing);
        services.AddHostedService<NetworkScheduler>();
    }

    /// <summary>VM services: listening ports read by the nodes (SSH key), in the background then on demand; host software read with them.</summary>
    private static void AddServices(IServiceCollection services)
    {
        services.AddSingleton<IGuestServicesService, GuestServicesService>();
        // Last services read of a finished VM (reused number): forgotten with the rest (GuestLives).
        services.AddSingleton(sp => sp.GetRequiredService<IGuestServicesService>() as IGuestStateKeeper ?? GuestLives.Nothing);
        services.AddHostedService<GuestServicesScheduler>();
        services.AddSingleton<IHostSoftwareReader, HostSoftwareReader>();
        services.AddSingleton<IServicesDetectionService, ServicesDetectionService>();
    }

    /// <summary>
    ///     Vulnerabilities and Installed: OSV vulnerabilities and end-of-support dates from endoflife.date (addresses and timeout from the
    ///     Settings; fake services in
    ///     demo and test), kept in the database and re-read every night; the Installed search reads the same software.
    /// </summary>
    private static void AddFaillesEtInstalles(IServiceCollection services)
    {
        foreach (var name in new[] { VulnerabilityHttp.OsvClient, VulnerabilityHttp.EndOfLifeClient, MsrcClient.ClientName, KevClient.ClientName, EpssClient.ClientName, DebianTrackerClient.ClientName })
        {
            services.AddHttpClient(name, (sp, client) =>
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd(Entities.Constants.Product.Id);
                // Timeout of each call: that of the Settings (VulnerabilityHttp); the client's one only bounds it.
                client.Timeout = TimeSpan.FromMinutes(10);
                OutboundHttp.Bound(sp, client);
            }).RemoveAllLoggers();
        }

        services.AddSingleton<IOsvClient, OsvClient>();
        services.AddSingleton<IEndOfLifeClient, EndOfLifeClient>();
        services.AddSingleton<IMsrcClient, MsrcClient>();
        // "Real risk" sorting: CISA's KEV list and FIRST's EPSS (addresses from the Settings; fake ones in demo and test).
        services.AddSingleton<IKevClient, KevClient>();
        services.AddSingleton<IEpssClient, EpssClient>();
        // Vulnerabilities without a published fix: advisories of the Debian security tracker (address from the Settings; fake in demo and test).
        services.AddSingleton<IDebianTrackerClient, DebianTrackerClient>();
        services.AddSingleton<IVulnerabilityService, VulnerabilityService>();
        // Kept system of a finished VM (reused number): forgotten with the rest (GuestLives).
        services.AddSingleton(sp => sp.GetRequiredService<IVulnerabilityService>() as IGuestStateKeeper ?? GuestLives.Nothing);
        services.AddSingleton<IVulnerabilityScanService, VulnerabilityScanService>();
        services.AddHostedService<VulnerabilityScheduler>();
        services.AddHostedService<VulnerabilitySnapshotWarmer>();
        services.AddOptions<VulnerabilityDemoOptions>().BindConfiguration(VulnerabilityDemoOptions.SectionName);
        // Database addresses (Settings › Vulnerabilities) through the outbound guard, internal hosts allowed by setting.
        foreach (var name in (string[])[VulnerabilityHttp.OsvClient, VulnerabilityHttp.EndOfLifeClient, MsrcClient.ClientName, KevClient.ClientName,
                     EpssClient.ClientName, DebianTrackerClient.ClientName])
            services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var settings = sp.GetRequiredService<ISettingsService>();
                return Wilco.Api.Integrations.WebhookSender.CreateFeedHandler(host =>
                    Entities.Services.OutboundAddressRules.IsAllowedInternal(host, settings.GetText(Entities.Settings.FaillesSettings.InternalHosts)));
            });
    }
}
