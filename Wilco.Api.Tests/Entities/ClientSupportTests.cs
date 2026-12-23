using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientSupportTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly _Today = new(2026, 10, 13);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("State_ShouldSayIncidentWatchOrFine", State_ShouldSayIncidentWatchOrFine),
            ("RunsByDay_ShouldCountEachFamilyPerDayAndFillEmptyDays", RunsByDay_ShouldCountEachFamilyPerDayAndFillEmptyDays),
            ("WorstDays_AndAverage_ShouldIgnoreDaysWithoutReading", WorstDays_AndAverage_ShouldIgnoreDaysWithoutReading),
            ("ClientDays_ShouldKeepTheWorstServiceOfEachDay", ClientDays_ShouldKeepTheWorstServiceOfEachDay));

        void State_ShouldSayIncidentWatchOrFine()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientSupport.State(Client()), Is.EqualTo(ClientCheckLevel.Ok));
                Assert.That(ClientSupport.State(Client() with { Alerts = [new ClientAlertDto { Kind = ClientAlertKind.BackupOld }] }),
                    Is.EqualTo(ClientCheckLevel.Warning));
                Assert.That(ClientSupport.State(Client() with { Checks = new ClientCheckSummaryDto { Certificate = ClientCheckLevel.Warning } }),
                    Is.EqualTo(ClientCheckLevel.Warning));
                Assert.That(ClientSupport.State(Client() with { Alerts = [new ClientAlertDto { Kind = ClientAlertKind.MonitorDown }] }),
                    Is.EqualTo(ClientCheckLevel.Critical));
                Assert.That(ClientSupport.State(Client() with { Checks = new ClientCheckSummaryDto { Vpn = ClientCheckLevel.Critical } }),
                    Is.EqualTo(ClientCheckLevel.Critical));
                Assert.That(ClientSupport.State(Client() with { Error = "illisible" }), Is.EqualTo(ClientCheckLevel.Critical));
            });
        }

        void RunsByDay_ShouldCountEachFamilyPerDayAndFillEmptyDays()
        {
            var days = ClientSupport.RunsByDay(
            [
                (_Now, ClientOperationCategory.Maintenance), (_Now.AddHours(-1), ClientOperationCategory.Update),
                (_Now.AddDays(-1), ClientOperationCategory.Maintenance), (_Now.AddDays(-20), ClientOperationCategory.Maintenance)
            ], _Now, TimeZoneInfo.Utc, 14);

            Assert.Multiple(() =>
            {
                Assert.That(days, Has.Count.EqualTo(14));
                Assert.That(days[^1], Is.EqualTo(new ClientRunDayDto(_Today, 1, 1)));
                Assert.That(days[^2], Is.EqualTo(new ClientRunDayDto(_Today.AddDays(-1), 0, 1)));
                Assert.That(days.Sum(d => d.Total), Is.EqualTo(3), "au-delà de 14 jours : écarté");
            });
        }

        void WorstDays_AndAverage_ShouldIgnoreDaysWithoutReading()
        {
            IReadOnlyList<ClientDaysDto> clients = [new("a", "A", [1, null, 0.9]), new("b", "B", [0.98, null, null])];

            Assert.Multiple(() =>
            {
                Assert.That(ClientSupport.WorstDays(clients), Is.EqualTo(new double?[] { 0.98, null, 0.9 }));
                Assert.That(ClientSupport.Average([1, null, 0.9]), Is.EqualTo(0.95).Within(1e-9));
                Assert.That(ClientSupport.Average([null, null]), Is.Null);
                Assert.That(ClientSupport.WorstDays([]), Is.Empty);
            });
        }

        void ClientDays_ShouldKeepTheWorstServiceOfEachDay()
        {
            var days = ClientSupport.ClientDays(
            [
                new ClientUptimeDay(1, _Today, 1), new ClientUptimeDay(2, _Today, 0.95), new ClientUptimeDay(1, _Today.AddDays(-2), 0.99)
            ], _Today, 3);

            Assert.That(days, Is.EqualTo(new double?[] { 0.99, null, 0.95 }));
        }
    }

    private static ClientSummaryDto Client() => new() { Code = "acme", Name = "Acme", DatacenterId = "dc" };
}
