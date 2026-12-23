using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientAlertsBoardTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 20, 10, 0, 0, TimeSpan.Zero);

    private static ClientSummaryDto[] Clients() =>
    [
        new()
        {
            Code = "delta", Name = "Delta Santé", DatacenterId = "metz",
            Checks = new ClientCheckSummaryDto { Vpn = ClientCheckLevel.Critical, VpnSince = _Now.AddHours(-4), CertificateDays = 3 }
        },
        new()
        {
            Code = "boreal", Name = "Boréal", DatacenterId = "metz",
            Alerts = [new() { Kind = ClientAlertKind.BackupOld, Subject = "boreal-db-01", AgeDays = 9 }]
        },
        new()
        {
            Code = "fjord", Name = "Fjord", DatacenterId = "metz",
            Alerts = [new() { Kind = ClientAlertKind.BackupMissing, Subject = "fjord-db-01" }]
        },
        new()
        {
            Code = "cobalt", Name = "Cobalt", DatacenterId = "metz",
            Alerts =
            [
                new() { Kind = ClientAlertKind.VmStopped, Subject = "cob-old", StoppedAt = _Now.AddDays(-2), StoppedBy = "Julie Martin" },
                new() { Kind = ClientAlertKind.MonitorDown, Subject = "cobalt · portail", Family = "Web" }
            ]
        },
        new() { Code = "acme", Name = "ACME", DatacenterId = "metz" }
    ];

    private static IReadOnlyList<ClientAlertItemDto> Build() => ClientAlertsBoard.Build(Clients(), 14, 7, _Now);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenAlertsAreListed_ShouldSayWhatSinceWhenAndWhichTab", Build_WhenAlertsAreListed_ShouldSayWhatSinceWhenAndWhichTab),
            ("Build_WhenCertificateFarOrVpnFine_ShouldNotAlert", Build_WhenCertificateFarOrVpnFine_ShouldNotAlert),
            ("Build_WhenClientsHaveAlerts_ShouldListWhatUsersFeelFirstThenOldestFirst", Build_WhenClientsHaveAlerts_ShouldListWhatUsersFeelFirstThenOldestFirst),
            ("Count_WhenFilteredByType_ShouldMatchTheRingAndThePills", Count_WhenFilteredByType_ShouldMatchTheRingAndThePills));

        void Build_WhenAlertsAreListed_ShouldSayWhatSinceWhenAndWhichTab()
        {
            var items = Build();
            var backup = items.Single(i => i.Code == "boreal");
            var stopped = items.Single(i => i.Category == ClientAlertCategory.VmStopped);
            var vpn = items.Single(i => i.Code == "delta" && i.Since is not null);
            var probe = items.Single(i => i.Code == "cobalt" && i.Category == ClientAlertCategory.Check);

            Assert.Multiple(() =>
            {
                Assert.That((backup.Label, backup.Hint, backup.Subject, backup.Tab), Is.EqualTo((
                    string.Format(CultureInfo.CurrentCulture, Messages.ClientAlerts_BackupOld, 9), string.Format(CultureInfo.CurrentCulture, Messages.ClientAlerts_Threshold, 7),
                    "boreal-db-01", ClientAlertsBoard.SynthesisTab)));
                Assert.That(stopped.Hint, Is.EqualTo("depuis 2j · par Julie Martin"));
                Assert.That((vpn.Label, vpn.Hint, vpn.Tab), Is.EqualTo((Messages.ClientProblem_VpnDown, "depuis 4h", ClientAlertsBoard.ChecksTab)));
                Assert.That((probe.Label, probe.Tab), Is.EqualTo((string.Format(CultureInfo.CurrentCulture, Messages.ClientProblem_ServiceDown, "Web"), ClientAlertsBoard.ChecksTab)));
                Assert.That(items.Single(i => i.Code == "fjord").Label, Is.EqualTo(Messages.ClientAlerts_BackupMissing));
                Assert.That(ClientAlertsBoard.Link(backup), Is.EqualTo("/clients/boreal?tab=synthese"));
                Assert.That(ClientAlertsBoard.Link(vpn), Is.EqualTo("/clients/delta?tab=controles"));
            });
        }

        void Build_WhenCertificateFarOrVpnFine_ShouldNotAlert()
        {
            ClientSummaryDto[] clients =
            [
                new()
                {
                    Code = "acme", Name = "ACME", DatacenterId = "metz",
                    Checks = new ClientCheckSummaryDto { Vpn = ClientCheckLevel.Ok, CertificateDays = 60 }
                },
                new()
                {
                    Code = "eole", Name = "Éole", DatacenterId = "metz", Checks = new ClientCheckSummaryDto { CertificateDays = -1 }
                }
            ];

            var items = ClientAlertsBoard.Build(clients, 14, 7, _Now);

            Assert.That(items.Select(i => (i.Code, i.Label)), Is.EqualTo(new[] { ("eole", Messages.ClientProblem_CertificateExpired) }));
        }

        void Build_WhenClientsHaveAlerts_ShouldListWhatUsersFeelFirstThenOldestFirst()
        {
            var items = Build();

            Assert.That(items.Select(i => (i.Code, i.Category)), Is.EqualTo(new[]
            {
                ("delta", ClientAlertCategory.Check), // VPN down for 4 h: users see it
                ("cobalt", ClientAlertCategory.Check), // probe down: start unknown, but seen from the users
                ("boreal", ClientAlertCategory.Backup), // last backup 9 d ago
                ("cobalt", ClientAlertCategory.VmStopped), // stopped for 2 d
                ("delta", ClientAlertCategory.Check), // certificate: start unknown
                ("fjord", ClientAlertCategory.Backup) // no backup: start unknown
            }));
        }

        void Count_WhenFilteredByType_ShouldMatchTheRingAndThePills()
        {
            var items = Build();

            Assert.Multiple(() =>
            {
                Assert.That(ClientAlertsBoard.Count(items, null), Is.EqualTo(6));
                Assert.That(ClientAlertsBoard.Categories.Select(c => ClientAlertsBoard.Count(items, c)), Is.EqualTo(new[] { 2, 3, 1 }));
                Assert.That(ClientAlertsBoard.Filter(items, ClientAlertCategory.Backup).Select(i => i.Code), Is.EqualTo(new[] { "boreal", "fjord" }), "ordre gardé");
                Assert.That(ClientAlertsBoard.Filter(items, null), Has.Count.EqualTo(6));
            });
        }
    }
}
