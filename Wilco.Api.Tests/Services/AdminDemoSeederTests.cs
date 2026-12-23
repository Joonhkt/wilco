using Entities.Models;
using Wilco.Api.Configuration;
using Wilco.Demo;

namespace Wilco.Api.Tests.Services;

/// <summary>Demo history, Administration area: a week of audit log and a month of notification log.</summary>
[TestFixture]
public sealed class AdminDemoSeederTests
{
    private const string Presenter = "claire.dubois@example.com";

    private static readonly DateTimeOffset _Now = new(2026, 10, 9, 9, 30, 0, TimeSpan.Zero);

    private static readonly Dictionary<DemoSeeder.HistoryEndpoint, (string Id, string Name)> _Endpoints = new()
    {
        [DemoSeeder.HistoryEndpoint.Paris] = ("dc1", "Paris DC1"),
        [DemoSeeder.HistoryEndpoint.Lyon] = ("dc2", "Lyon Lab"),
        [DemoSeeder.HistoryEndpoint.Metz] = ("dc3", "Metz"),
        [DemoSeeder.HistoryEndpoint.Pbs] = ("pbs1", "PBS Paris")
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NotificationHistory_WhenBuilt_ShouldGiveAMonthOfSendsWithOneFailureAndNoTestMessage", NotificationHistory_WhenBuilt_ShouldGiveAMonthOfSendsWithOneFailureAndNoTestMessage),
            ("AdministrationHistory_WhenEveryEndpointIsKnown_ShouldGiveAWeekOfVariedActivityInOrder", AdministrationHistory_WhenEveryEndpointIsKnown_ShouldGiveAWeekOfVariedActivityInOrder),
            ("TestMessage_WhenEachSeededType_ShouldGiveTheMessageOfARealSuccessfulTest", TestMessage_WhenEachSeededType_ShouldGiveTheMessageOfARealSuccessfulTest),
            ("AdministrationHistory_WhenADatacenterIsMissing_ShouldSkipItsEntries", AdministrationHistory_WhenADatacenterIsMissing_ShouldSkipItsEntries));

        void NotificationHistory_WhenBuilt_ShouldGiveAMonthOfSendsWithOneFailureAndNoTestMessage()
        {
            var history = IntegrationsDemoSeeder.NotificationHistory(_Now, "it@example.com", "teams.example.com", "http://odoo.example.com:8090/odoo",
                Presenter);

            Assert.Multiple(() =>
            {
                Assert.That(history, Has.Count.EqualTo(31));
                Assert.That(history.Count(n => n.Channel == NotificationChannel.Email), Is.EqualTo(18));
                Assert.That(history.Count(n => n.Channel == NotificationChannel.Teams), Is.EqualTo(9));
                Assert.That(history.Count(n => n.Channel == NotificationChannel.Odoo), Is.EqualTo(4));
                Assert.That(history.Single(n => n.Status == NotificationStatus.Failed).Channel, Is.EqualTo(NotificationChannel.Teams), "un envoi refusé, puis renvoyé");
                Assert.That(history.Where(n => n.Channel == NotificationChannel.Odoo).Select(n => n.Reference), Is.Unique.And.All.Not.Null);
                Assert.That(history.Select(n => n.CreatedAt), Is.Ordered);
                Assert.That(history.All(n => n.CreatedAt < _Now && n.CreatedAt > _Now.AddDays(-31)), Is.True);
                Assert.That(history.Any(n => n.Subject.Contains("test", StringComparison.OrdinalIgnoreCase)), Is.False, "aucun message de test");
                Assert.That(history.Where(n => n.Channel == NotificationChannel.Email).All(n => n.Recipient.EndsWith("@example.com", StringComparison.Ordinal)),
                    Is.True);
            });
        }

        void AdministrationHistory_WhenEveryEndpointIsKnown_ShouldGiveAWeekOfVariedActivityInOrder()
        {
            var history = DemoSeeder.AdministrationHistory(_Now, Presenter, _Endpoints);

            Assert.Multiple(() =>
            {
                Assert.That(history, Has.Count.GreaterThanOrEqualTo(25));
                Assert.That(history.Select(r => r.Timestamp), Is.Ordered, "de la plus ancienne à la plus récente : le journal suit l'ordre d'écriture");
                Assert.That(history.All(r => r.Timestamp < _Now && r.Timestamp >= _Now.AddDays(-8)), Is.True, "une semaine, rien dans le futur");
                Assert.That(history.Select(r => r.UserEmail).Distinct().Count(), Is.GreaterThanOrEqualTo(5), "plusieurs personnes");
                Assert.That(history.Count(r => !r.Success && r.Action != AuditActions.AccessDenied), Is.EqualTo(1), "une action en échec");
                Assert.That(history.Single(r => r.Action == AuditActions.AccessDenied).UserEmail, Is.EqualTo("sophie.laurent"));
                Assert.That(history.Where(r => r.UserEmail == Presenter).Select(r => r.UserId).Distinct(), Is.EqualTo(new[] { "dev-" + Presenter }),
                    "la personne qui présente, sous son identifiant du mode Dev");
                Assert.That(history.Where(r => r.Action is AuditActions.Start or AuditActions.Migrate or AuditActions.Backup).All(r => r.DurationMs > 0), Is.True,
                    "des durées réelles");
                Assert.That(history.Where(r => r.DatacenterId is not null).Select(r => r.DatacenterId).Distinct(), Is.SubsetOf(_Endpoints.Values.Select(e => e.Id)));
            });
        }

        void TestMessage_WhenEachSeededType_ShouldGiveTheMessageOfARealSuccessfulTest()
        {
            var demo = new DemoIntegrationOptions { ItRecipients = "it@example.com", OdooDatabase = "example" };

            Assert.Multiple(() =>
            {
                Assert.That(Enum.GetValues<IntegrationType>().Where(t => IntegrationsDemoSeeder.TestMessage(t, demo).Length == 0), Is.Empty);
                Assert.That(IntegrationsDemoSeeder.TestMessage(IntegrationType.Smtp, demo), Does.Contain("it@example.com"));
                Assert.That(IntegrationsDemoSeeder.TestMessage(IntegrationType.UptimeKuma, demo), Does.StartWith("Uptime Kuma"));
            });
        }

        void AdministrationHistory_WhenADatacenterIsMissing_ShouldSkipItsEntries()
        {
            var withoutLyon = _Endpoints.Where(e => e.Key != DemoSeeder.HistoryEndpoint.Lyon).ToDictionary(e => e.Key, e => e.Value);

            var history = DemoSeeder.AdministrationHistory(_Now, Presenter, withoutLyon);

            Assert.Multiple(() =>
            {
                Assert.That(history, Is.Not.Empty);
                Assert.That(history.Any(r => r.DatacenterName == "Lyon Lab"), Is.False);
            });
        }
    }
}
