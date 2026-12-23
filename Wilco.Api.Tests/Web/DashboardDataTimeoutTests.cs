extern alias WilcoWeb;

using Entities.Interfaces;
using Wilco.Api.Tests.FakePve;
using Entities.Models;
using Entities.Services;
using WilcoWeb::Wilco.Shared.Components.Widgets;

namespace Wilco.Api.Tests.Web;

/// <summary>Dashboard: a source that does not answer in time keeps its last reading, instead of an endless "Loading".</summary>
[TestFixture]
public sealed class DashboardDataTimeoutTests
{
    [Test]
    public async Task LoadAsync_WhenASourceDoesNotAnswerInTime_ShouldKeepItsLastReadingAndSayItIsStale()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        var labo = new DatacenterHealth { Datacenter = new DatacenterRef("dc-1", "Labo", DatacenterProtection.Test), Reachable = false };
        api.GetDashboardAsync(Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(ApiResponse<DashboardDto>.Ok(new DashboardDto { Datacenters = [labo] })));
        var before = ApiResponse<HealthReportDto>.Ok(new HealthReportDto { CheckedAt = new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.Zero) });
        var health = new TaskCompletionSource<ApiResponse<HealthReportDto>>();
        api.GetHealthAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult(before), health.Task);
        WidgetPlacement[] widgets = [new() { Id = "h", Type = DashboardCatalog.Health }];
        var data = new DashboardData();
        var first = new DateTimeOffset(2026, 11, 18, 9, 0, 5, TimeSpan.Zero);

        await data.LoadAsync(api, widgets, null, slow: true, readsInventory: true, first, timeout: TimeSpan.FromMilliseconds(300));
        var firstTimedOut = data.TimedOut;
        var started = DateTimeOffset.UtcNow;
        await data.LoadAsync(api, widgets, null, slow: true, readsInventory: true, first.AddMinutes(5), timeout: TimeSpan.FromMilliseconds(300));
        var waited = DateTimeOffset.UtcNow - started;
        var slowAfterTimeout = data.SlowLoadedAt;

        Assert.Multiple(() =>
        {
            Assert.That(firstTimedOut, Is.False, "lecture complète : rien de périmé");
            Assert.That(data.TimedOut, Is.True, "la santé n'a pas répondu dans le délai");
            Assert.That(waited, Is.LessThan(TimeSpan.FromSeconds(5)), "pas d'attente sans fin");
            Assert.That(data.Health, Is.SameAs(before), "dernière lecture gardée, pas un « Chargement »");
            Assert.That(data.LoadedAt, Is.EqualTo(first), "heure des données = lecture complète d'avant");
            Assert.That(slowAfterTimeout, Is.EqualTo(first), "source lente relue au tour suivant");
            Assert.That(data.Unreachable, Is.EqualTo(new[] { "Labo" }), "le datacenter injoignable est nommé");
            Assert.That(data.Dashboard(null)?.Data, Is.Not.Null, "le reste s'affiche");
        });
    }

    [Test]
    public void Pages_WhenASourceMayBeStale_ShouldShowTheDataFromBanner()
    {
        // Same banner (StaleDataBanner) on the dashboard and on Reports, Capacity included; the dashboard passes its adjustable delay.
        var dashboard = RepositoryFiles.ReadSource(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Dashboard.razor"));
        var reports = RepositoryFiles.ReadSource(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Reports", "ReportsPage.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(dashboard, Does.Contain("<StaleDataBanner").And.Contain("DashboardSettings.LoadTimeoutSeconds"));
            Assert.That(System.Text.RegularExpressions.Regex.Count(reports, "<StaleDataBanner"), Is.EqualTo(2), "accueil et rapport ouvert");
        });
    }
}
