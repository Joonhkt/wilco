using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ClientBoardTests
{
    private static ClientDto Client(string code, string name, bool active = true) =>
        new() { Code = code, Name = name, DatacenterId = "metz", Pool = code, Active = active, SemaphoreEnvironmentId = 1, Contact = "Paul Girard · DSI" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("List_WhenNoFilterOrAFilter_ShouldPutActiveFirstThenSortByName", List_WhenNoFilterOrAFilter_ShouldPutActiveFirstThenSortByName),
            ("AlertGroups_WhenKindsDiffer_ShouldKeepTheOrderOfTheFirstAlertOfEachKind", AlertGroups_WhenKindsDiffer_ShouldKeepTheOrderOfTheFirstAlertOfEachKind),
            ("AlertGroups_WhenAlertsShareAKind_ShouldGroupThemWithTheOldestAgeAndACount", AlertGroups_WhenAlertsShareAKind_ShouldGroupThemWithTheOldestAgeAndACount),
            ("FieldStates_WhenTheFicheIsCompleteOrNot_ShouldSayFilledAutoOrMissing", FieldStates_WhenTheFicheIsCompleteOrNot_ShouldSayFilledAutoOrMissing),
            ("ClientsWithAlerts_WhenADatacenterIsUnreadable_ShouldCountItsClients", ClientsWithAlerts_WhenADatacenterIsUnreadable_ShouldCountItsClients),
            ("ClientsWithAlerts_WhenVpnIsDownOrCertificateExpiresSoon_ShouldCountThemLikeTheTiles", ClientsWithAlerts_WhenVpnIsDownOrCertificateExpiresSoon_ShouldCountThemLikeTheTiles),
            ("WithoutCode_WhenTheMonitorNameStartsWithTheCodeOrNot_ShouldStripOnlyAWholeCode", WithoutCode_WhenTheMonitorNameStartsWithTheCodeOrNot_ShouldStripOnlyAWholeCode),
            ("StateOf_WhenTheFicheIsActiveDeployingFailedDisabledOrDestroyed_ShouldGiveItsState", StateOf_WhenTheFicheIsActiveDeployingFailedDisabledOrDestroyed_ShouldGiveItsState),
            ("Counts_WhenTheRegistryMixesStates_ShouldCountEachTileAndOnlyActiveFichesToComplete", Counts_WhenTheRegistryMixesStates_ShouldCountEachTileAndOnlyActiveFichesToComplete),
            ("Toggle_WhenTheSameTileIsClickedTwice_ShouldRemoveTheFilter", Toggle_WhenTheSameTileIsClickedTwice_ShouldRemoveTheFilter),
            ("AlertGroups_WhenTheProbeHasNoFamily_ShouldNameItWithoutTheClientCode", AlertGroups_WhenTheProbeHasNoFamily_ShouldNameItWithoutTheClientCode),
            ("AlertGroups_WhenThereIsNoAlert_ShouldBeEmpty", AlertGroups_WhenThereIsNoAlert_ShouldBeEmpty));

        void List_WhenNoFilterOrAFilter_ShouldPutActiveFirstThenSortByName()
        {
            ClientDto[] clients =
            [
                Client("iris", "Iris Mutuelle", false) with { DestroyedAt = DateTimeOffset.UnixEpoch },
                Client("helios", "Hélios Conseil", false),
                Client("eole", "Éole Énergie"),
                Client("gamma", "Gamma Transports", false) with { DeployState = ClientDeployState.Failed },
                Client("acme", "ACME Industrie"),
                Client("fjord", "Fjord Logistique") with { Contact = "" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.List(clients, null).Select(c => c.Code), Is.EqualTo(new[] { "acme", "eole", "fjord", "gamma", "helios", "iris" }));
                Assert.That(ClientBoard.List(clients, ClientRegistryFilter.ToComplete).Select(c => c.Code), Is.EqualTo(new[] { "fjord" }));
                Assert.That(ClientBoard.List(clients, ClientRegistryFilter.Disabled).Select(c => c.Code), Is.EqualTo(new[] { "helios" }));
                Assert.That(ClientBoard.List(clients, ClientRegistryFilter.Destroyed).Select(c => c.Code), Is.EqualTo(new[] { "iris" }));
                Assert.That(ClientBoard.List(clients, ClientRegistryFilter.DeployFailed).Select(c => c.Code), Is.EqualTo(new[] { "gamma" }));
                Assert.That(ClientBoard.List(clients, ClientRegistryFilter.Active), Has.Count.EqualTo(3));
            });
        }

        void AlertGroups_WhenKindsDiffer_ShouldKeepTheOrderOfTheFirstAlertOfEachKind()
        {
            ClientAlertDto[] alerts =
            [
                new() { Kind = ClientAlertKind.VmStopped, Subject = "delta-web-01", Message = "VM arrêtée (stopped)" },
                new() { Kind = ClientAlertKind.BackupMissing, Subject = "delta-db-01", Message = "aucune sauvegarde" },
                new() { Kind = ClientAlertKind.BackupOld, Subject = "delta-app-01", AgeDays = 1 },
                new() { Kind = ClientAlertKind.MonitorDown, Subject = "delta · app", Message = "sonde en panne : HTTP 503", Family = "Web" }
            ];

            var groups = ClientBoard.AlertGroups(alerts, "delta");

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Kind),
                    Is.EqualTo(new[] { ClientAlertKind.VmStopped, ClientAlertKind.BackupMissing, ClientAlertKind.BackupOld, ClientAlertKind.MonitorDown }));
                Assert.That(groups.Select(g => g.Label), Is.EqualTo(new[] { "VM arrêtée", "Sans sauvegarde", "Sauvegarde 1 j", "Web en panne" }), "mêmes mots que la fiche");
                Assert.That(groups[3].Title, Is.EqualTo($"Sonde en panne{Environment.NewLine}delta · app : sonde en panne : HTTP 503"));
            });
        }

        // ------------------------------------------------------------------------------------------- Accueil
        void AlertGroups_WhenAlertsShareAKind_ShouldGroupThemWithTheOldestAgeAndACount()
        {
            ClientAlertDto[] alerts =
            [
                new() { Kind = ClientAlertKind.BackupOld, Subject = "boreal-app-01", Message = "dernière sauvegarde il y a 9 j (seuil : 7 j)", AgeDays = 9 },
                new() { Kind = ClientAlertKind.BackupOld, Subject = "boreal-db-01", Message = "dernière sauvegarde il y a 8 j (seuil : 7 j)", AgeDays = 8 }
            ];

            var groups = ClientBoard.AlertGroups(alerts, "boreal");

            Assert.Multiple(() =>
            {
                Assert.That(groups, Has.Count.EqualTo(1));
                Assert.That(groups[0].Label, Is.EqualTo("Sauvegarde 9 j × 2"));
                Assert.That(groups[0].Count, Is.EqualTo(2));
                Assert.That(groups[0].Title, Does.StartWith("Sauvegarde ancienne"));
                Assert.That(groups[0].Title, Does.Contain("boreal-app-01 : dernière sauvegarde il y a 9 j").And.Contain("boreal-db-01"));
            });
        }

        void FieldStates_WhenTheFicheIsCompleteOrNot_ShouldSayFilledAutoOrMissing()
        {
            var complete = Client("citadel", "Citadelle") with { GuacamoleGroup = "Citadelle", UptimeFilter = "citadel · " };
            var bare = Client("fjord", "Fjord") with { SemaphoreEnvironmentId = null, Contact = " " };

            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.Semaphore(complete), Is.EqualTo(ClientFieldState.Filled));
                Assert.That(ClientBoard.Guacamole(complete), Is.EqualTo(ClientFieldState.Filled));
                Assert.That(ClientBoard.Uptime(complete), Is.EqualTo(ClientFieldState.Filled));
                Assert.That(ClientBoard.Contact(complete), Is.EqualTo(ClientFieldState.Filled));
                Assert.That(ClientBoard.Semaphore(bare), Is.EqualTo(ClientFieldState.Missing));
                Assert.That(ClientBoard.Guacamole(bare), Is.EqualTo(ClientFieldState.Auto));
                Assert.That(ClientBoard.Uptime(bare), Is.EqualTo(ClientFieldState.Auto));
                Assert.That(ClientBoard.Contact(bare), Is.EqualTo(ClientFieldState.Missing));
            });
        }

        void ClientsWithAlerts_WhenADatacenterIsUnreadable_ShouldCountItsClients()
        {
            ClientSummaryDto[] clients =
            [
                new() { Code = "acme", Name = "ACME", DatacenterId = "metz", DatacenterName = "Metz" },
                new() { Code = "eole", Name = "Éole", DatacenterId = "metz", DatacenterName = "Metz", Alerts = [new() { Kind = ClientAlertKind.VmStopped }] },
                new() { Code = "fjord", Name = "Fjord", DatacenterId = "lyon", DatacenterName = "Lyon", Error = "Lyon ne répond pas" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.ClientsWithAlerts(clients, 14), Is.EqualTo(2));
                Assert.That(ClientBoard.Datacenters(clients), Is.EqualTo(new[] { "Lyon", "Metz" }));
            });
        }

        void ClientsWithAlerts_WhenVpnIsDownOrCertificateExpiresSoon_ShouldCountThemLikeTheTiles()
        {
            ClientSummaryDto[] clients =
            [
                new() { Code = "acme", Name = "ACME", DatacenterId = "metz", Checks = new() { Vpn = ClientCheckLevel.Ok, CertificateDays = 60 } },
                new() { Code = "boreal", Name = "Boréal", DatacenterId = "metz", Checks = new() { Vpn = ClientCheckLevel.Critical, CertificateDays = 71 } },
                new() { Code = "citadel", Name = "Citadelle", DatacenterId = "metz", Checks = new() { Vpn = ClientCheckLevel.Ok, CertificateDays = 5 } }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.ClientsWithAlerts(clients, 14), Is.EqualTo(2));
                Assert.That(ClientRules.Search(clients, null, true, 14).Select(c => c.Code), Is.EqualTo(new[] { "boreal", "citadel" }));
            });
        }

        void WithoutCode_WhenTheMonitorNameStartsWithTheCodeOrNot_ShouldStripOnlyAWholeCode()
        {
            var fautes = new List<string>();
            foreach (var (subject, code, expected) in WithoutCode_WhenTheMonitorNameStartsWithTheCodeOrNot_ShouldStripOnlyAWholeCodeCases)
            {
                try { Check(subject, code, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({subject}, {code}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string subject, string code, string expected)
            {
                Assert.That(ClientBoard.WithoutCode(subject, code), Is.EqualTo(expected));
            }
        }

        // ------------------------------------------------------------------------------------------- Registre
        void StateOf_WhenTheFicheIsActiveDeployingFailedDisabledOrDestroyed_ShouldGiveItsState()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.StateOf(Client("acme", "ACME")), Is.EqualTo(ClientRegistryState.Active));
                Assert.That(ClientBoard.StateOf(Client("new", "Neuf", false) with { DeployState = ClientDeployState.Running }), Is.EqualTo(ClientRegistryState.Deploying));
                Assert.That(ClientBoard.StateOf(Client("gamma", "Gamma", false) with { DeployState = ClientDeployState.Failed }), Is.EqualTo(ClientRegistryState.DeployFailed));
                Assert.That(ClientBoard.StateOf(Client("helios", "Hélios", false)), Is.EqualTo(ClientRegistryState.Disabled));
                Assert.That(ClientBoard.StateOf(Client("iris", "Iris", false) with { DestroyedAt = DateTimeOffset.UnixEpoch, DeployState = ClientDeployState.Failed }),
                    Is.EqualTo(ClientRegistryState.Destroyed), "détruit l'emporte");
                Assert.That(ClientBoard.StateLabel(ClientRegistryState.DeployFailed), Is.EqualTo("déploiement en échec"));
            });
        }

        void Counts_WhenTheRegistryMixesStates_ShouldCountEachTileAndOnlyActiveFichesToComplete()
        {
            ClientDto[] clients =
            [
                Client("acme", "ACME Industrie"),
                Client("eole", "Éole Énergie") with { Contact = null },
                Client("fjord", "Fjord Logistique") with { SemaphoreEnvironmentId = null, Contact = null },
                Client("gamma", "Gamma Transports", false) with { DeployState = ClientDeployState.Failed, Contact = null },
                Client("helios", "Hélios Conseil", false) with { Contact = null },
                Client("iris", "Iris Mutuelle", false) with { DestroyedAt = DateTimeOffset.UnixEpoch }
            ];

            Assert.That(ClientBoard.Counts(clients), Is.EqualTo(new ClientRegistryCounts(3, 2, 1, 1, 1, 6)));
        }

        void Toggle_WhenTheSameTileIsClickedTwice_ShouldRemoveTheFilter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientBoard.Toggle(null, ClientRegistryFilter.Active), Is.EqualTo(ClientRegistryFilter.Active));
                Assert.That(ClientBoard.Toggle(ClientRegistryFilter.Active, ClientRegistryFilter.Active), Is.Null);
                Assert.That(ClientBoard.Toggle(ClientRegistryFilter.Active, ClientRegistryFilter.Destroyed), Is.EqualTo(ClientRegistryFilter.Destroyed));
            });
        }

        void AlertGroups_WhenTheProbeHasNoFamily_ShouldNameItWithoutTheClientCode()
        {
            ClientAlertDto[] alerts = [new() { Kind = ClientAlertKind.MonitorDown, Subject = "citadel · app", Message = "sonde en panne" }];

            Assert.That(ClientBoard.AlertGroups(alerts, "citadel").Single().Label, Is.EqualTo("app en panne"));
        }

        void AlertGroups_WhenThereIsNoAlert_ShouldBeEmpty() => Assert.That(ClientBoard.AlertGroups([], "acme"), Is.Empty);
    }

    private static readonly (string subject, string code, string expected)[] WithoutCode_WhenTheMonitorNameStartsWithTheCodeOrNot_ShouldStripOnlyAWholeCodeCases =
    [
        ("citadel · app", "citadel", "app"),
        ("CITADEL-db", "citadel", "db"),
        ("citadel2-db", "citadel", "citadel2-db"),
        ("citadel", "citadel", "citadel"),
        ("citadel · ", "citadel", "citadel · "),
        ("Site public", "citadel", "Site public"),
    ];
}
