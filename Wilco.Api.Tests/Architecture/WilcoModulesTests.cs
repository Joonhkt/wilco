using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wilco.Api.Data;
using Wilco.Api.Modules;
using Wilco.Api.Modules.Journaux;
using Wilco.Api.Modules.Rapports;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Architecture;

/// <summary>Modular monolith: each module registers its services with a single call.</summary>
[TestFixture]
public sealed class WilcoModulesTests
{
    private static ServiceCollection Registered<TModule>() where TModule : IWilcoModule
    {
        var services = new ServiceCollection();
        services.AddWilcoModule<TModule>();
        return services;
    }

    private static bool Has(ServiceCollection services, Type service, Type implementation) =>
        services.Any(d => d.ServiceType == service && d.ImplementationType == implementation);

    [Test]
    public void AddWilcoModule_WhenJournaux_ShouldRegisterPageAlertsAndDirectStore()
    {
        var services = Registered<JournauxModule>();

        Assert.Multiple(() =>
        {
            Assert.That(JournauxModule.Name, Is.EqualTo("Journaux"));
            Assert.That(Has(services, typeof(ILogsService), typeof(LogsService)), Is.True);
            Assert.That(Has(services, typeof(ILogStore), typeof(LokiLogStore)), Is.True);
            Assert.That(Has(services, typeof(DirectLogStore), typeof(DirectLogStore)), Is.True);
            Assert.That(Has(services, typeof(ILogAlertService), typeof(LogAlertService)), Is.True);
            Assert.That(Has(services, typeof(LogReadCache), typeof(LogReadCache)), Is.True);
            Assert.That(Has(services, typeof(IHostedService), typeof(LogAlertScheduler)), Is.True);
        });
    }

    [Test]
    public void AddWilcoModule_WhenJournaux_ShouldKeepPageAndStoreScoped()
    {
        var services = Registered<JournauxModule>();

        Assert.That(services.Where(d => d.ServiceType == typeof(ILogsService) || d.ServiceType == typeof(ILogStore)).Select(d => d.Lifetime),
            Is.All.EqualTo(ServiceLifetime.Scoped));
    }

    [Test]
    public void AddWilcoModule_WhenRapports_ShouldRegisterTheSixReports()
    {
        var services = Registered<RapportsModule>();

        Assert.Multiple(() =>
        {
            Assert.That(RapportsModule.Name, Is.EqualTo("Rapports"));
            Assert.That(Has(services, typeof(ILoadReportService), typeof(LoadReportService)), Is.True, "Charge");
            Assert.That(Has(services, typeof(IAvailabilityService), typeof(AvailabilityService)), Is.True, "Disponibilité");
            Assert.That(Has(services, typeof(IVulnerabilityService), typeof(VulnerabilityService)), Is.True, "Failles et Installés");
            Assert.That(Has(services, typeof(IVulnerabilityScanService), typeof(VulnerabilityScanService)), Is.True, "Failles");
            Assert.That(Has(services, typeof(IGuestServicesService), typeof(GuestServicesService)), Is.True, "Services");
            Assert.That(Has(services, typeof(INetworkService), typeof(NetworkService)), Is.True, "Réseau");
            Assert.That(Has(services, typeof(INetworkStore), typeof(NetworkStore)), Is.True, "Réseau en base");
        });
    }

    [Test]
    public void AddWilcoModule_WhenRapports_ShouldStartTheirBackgroundReads()
    {
        var hosted = Registered<RapportsModule>().Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType).ToList();

        Assert.That(hosted, Is.EquivalentTo(new[] { typeof(NetworkScheduler), typeof(GuestServicesScheduler), typeof(VulnerabilityScheduler), typeof(VulnerabilitySnapshotWarmer), typeof(LoadReportWarmer) }));
    }

    [Test]
    public void AddWilcoModule_WhenRapports_ShouldRegisterEachServiceOnce()
    {
        // Keepers of finished VMs (GuestLives): several by design, read together (GetServices).
        var duplicates = Registered<RapportsModule>().Where(d => d.ServiceType != typeof(IHostedService) && d.ServiceType != typeof(IGuestStateKeeper)
                && !d.ServiceType.Namespace!.StartsWith("Microsoft.", StringComparison.Ordinal)
                && !d.ServiceType.Namespace!.StartsWith("System.", StringComparison.Ordinal))
            .GroupBy(d => d.ServiceType).Where(g => g.Count() > 1).Select(g => g.Key.Name).ToList();

        Assert.That(duplicates, Is.Empty);
    }

    [Test]
    public void AddWilcoModules_WhenAModuleIsAlreadyRegistered_ShouldAddOnlyTheOthersOnce()
    {
        var services = new ServiceCollection();
        services.AddWilcoModule<JournauxModule>();
        var journaux = services.Count;

        services.AddWilcoModules();
        services.AddWilcoModules();

        Assert.Multiple(() =>
        {
            Assert.That(services.Count(d => d.ServiceType == typeof(ILogAlertService)), Is.EqualTo(1), "Journaux pas enregistré deux fois");
            Assert.That(services.Count(d => d.ServiceType == typeof(WilcoModuleMark)), Is.EqualTo(typeof(IWilcoModule).Assembly.GetTypes()
                .Count(t => t is { IsClass: true, IsAbstract: false } && t.GetInterfaces().Contains(typeof(IWilcoModule)))), "chaque module une fois");
            Assert.That(services.Count, Is.GreaterThan(journaux));
        });
    }
}
