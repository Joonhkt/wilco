using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientsToHandleTests
{
    private static ClientSummaryDto Client(string name, params ClientAlertKind[] alerts) => new()
    {
        Code = name.ToLowerInvariant(), Name = name, DatacenterId = "dc", Alerts = [.. alerts.Select(k => new ClientAlertDto { Kind = k, Subject = "vm" })]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ToHandle_WhenClientsAreMixed_ShouldKeepIncidentsThenWatchedWorstFirstAndSkipHealthyOnes", ToHandle_WhenClientsAreMixed_ShouldKeepIncidentsThenWatchedWorstFirstAndSkipHealthyOnes),
            ("SupportLayout_ShouldPlaceTheWidgetAndRespectTheCatalog", SupportLayout_ShouldPlaceTheWidgetAndRespectTheCatalog),
            ("ToHandleLink_WhenOneStatePresent_ShouldFilterOnItElseOpenTheWholeList", ToHandleLink_WhenOneStatePresent_ShouldFilterOnItElseOpenTheWholeList));

        void ToHandle_WhenClientsAreMixed_ShouldKeepIncidentsThenWatchedWorstFirstAndSkipHealthyOnes()
        {
            var clients = new[]
            {
                Client("Zeta"), Client("Bravo", ClientAlertKind.BackupOld), Client("Alpha", ClientAlertKind.BackupOld, ClientAlertKind.OsEnded),
                Client("Delta", ClientAlertKind.VmStopped), Client("Charlie", ClientAlertKind.MonitorDown)
            };

            var (items, total) = ClientSupport.ToHandle(clients, 3);

            Assert.Multiple(() =>
            {
                Assert.That(total, Is.EqualTo(4), "Zeta est sans souci");
                Assert.That(items.Select(i => i.Client.Name), Is.EqualTo(new[] { "Charlie", "Delta", "Alpha" }), "incidents par nom, puis le plus d'alertes");
                Assert.That(items.Select(i => i.Level), Is.EqualTo(new[] { ClientCheckLevel.Critical, ClientCheckLevel.Critical, ClientCheckLevel.Warning }));
            });
        }

        void SupportLayout_ShouldPlaceTheWidgetAndRespectTheCatalog()
        {
            var layout = DashboardLayouts.Support();

            Assert.Multiple(() =>
            {
                Assert.That(layout.Select(w => w.Type), Does.Contain(DashboardCatalog.ClientsToHandle));
                Assert.That(DashboardCatalog.Find(DashboardCatalog.ClientsToHandle), Is.Not.Null);
                Assert.That(DashboardLayouts.Validate(layout, 30), Is.Null);
            });
        }

        void ToHandleLink_WhenOneStatePresent_ShouldFilterOnItElseOpenTheWholeList()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientStateLinks.ToHandleLink([ClientCheckLevel.Critical, ClientCheckLevel.Ok]), Is.EqualTo("/clients?state=incident"));
                Assert.That(ClientStateLinks.ToHandleLink([ClientCheckLevel.Warning, ClientCheckLevel.Warning]), Is.EqualTo("/clients?state=watch"));
                Assert.That(ClientStateLinks.ToHandleLink([ClientCheckLevel.Warning, ClientCheckLevel.Critical]), Is.EqualTo("/clients"));
            });
        }
    }
}
