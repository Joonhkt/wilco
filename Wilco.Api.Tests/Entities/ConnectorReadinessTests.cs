using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class ConnectorReadinessTests
{
    private const string Rules = """
        {"vmid_base":5000,"vmid_step":10,"vm_name":"{code}-{role}-01","roles":["app","db"],"pool":"{code}","vlan_base":100,
         "template_app":"tpl-win2022-app","template_db":"tpl-debian12-mariadb","storage":"ceph-vm","datacenter":"Metz"}
        """;

    private static readonly SemaphoreExpectations _Expected = new(
        ["Contrôler le tunnel VPN", "Lire les règles du pare-feu", "Essai de restauration", "Relancer les services", "Relancer le tunnel VPN"], "Mettre à jour", ".reference",
        ".regles");

    private static readonly SemaphoreTemplateDto[] _AllTemplates =
    [
        Template(1, "Contrôler le tunnel VPN"), Template(2, "Lire les règles du pare-feu"), Template(3, "Essai de restauration"), Template(4, "Relancer les services"),
        Template(5, "Relancer le tunnel VPN"), Template(6, "Mettre à jour l'application")
    ];

    private static readonly SemaphoreEnvironmentDto[] _AllEnvironments =
        [Environment(10, ".reference", "{}"), Environment(11, ".regles", Rules), Environment(12, "acme", "{}")];

    private static SemaphoreTemplateDto Template(int id, string name) => new() { Id = id, ProjectId = 1, Name = name };

    private static SemaphoreEnvironmentDto Environment(int id, string name, string json) => new() { Id = id, ProjectId = 1, Name = name, ExtraVarsJson = json };

    private static ClientDto Client(string code, string name, string? group = null) => new()
    {
        Code = code, Name = name, DatacenterId = "metz", Pool = code, GuacamoleGroup = group
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ClientsWithConnectionsAndMonitors_ShouldCountClientsMatchedByTheirRules", ClientsWithConnectionsAndMonitors_ShouldCountClientsMatchedByTheirRules),
            ("DeployVariables_WhenPresentButRefusedByTheDeployment_ShouldMarkThemToFixWithTheReason", DeployVariables_WhenPresentButRefusedByTheDeployment_ShouldMarkThemToFixWithTheReason),
            ("DeployVariables_WhenARequiredVariableIsMissing_ShouldMarkItToFixAndAnOptionalOneAsInfo", DeployVariables_WhenARequiredVariableIsMissing_ShouldMarkItToFixAndAnOptionalOneAsInfo),
            ("Semaphore_WhenEverythingIsPresent_ShouldFindEveryExpectedName", Semaphore_WhenEverythingIsPresent_ShouldFindEveryExpectedName),
            ("UptimeKuma_WhenTagsAndCertificatesArePublished_ShouldFindBoth", UptimeKuma_WhenTagsAndCertificatesArePublished_ShouldFindBoth),
            ("UptimeKuma_WhenThePageHidesThem_ShouldMarkBothToFix", UptimeKuma_WhenThePageHidesThem_ShouldMarkBothToFix),
            ("Semaphore_WhenNamesDifferByCaseOrSpaces_ShouldStillFindThem", Semaphore_WhenNamesDifferByCaseOrSpaces_ShouldStillFindThem),
            ("UptimeKuma_WhenOtherTagsAreShownButNotTheClientOne_ShouldMarkItMissing", UptimeKuma_WhenOtherTagsAreShownButNotTheClientOne_ShouldMarkItMissing),
            ("FindTemplate_WhenWantedIsANumber_ShouldMatchTheIdentifier", FindTemplate_WhenWantedIsANumber_ShouldMatchTheIdentifier),
            ("Semaphore_WhenDeployEnvironmentIsMissing_ShouldMarkItWithoutListingItsVariables", Semaphore_WhenDeployEnvironmentIsMissing_ShouldMarkItWithoutListingItsVariables),
            ("DeployVariables_WhenJsonIsUnreadableOrRolesEmpty_ShouldMarkEveryRequiredVariableToFix", DeployVariables_WhenJsonIsUnreadableOrRolesEmpty_ShouldMarkEveryRequiredVariableToFix),
            ("UnknownDatacenters_ShouldListNamesThatNameNoDatacenter", UnknownDatacenters_ShouldListNamesThatNameNoDatacenter),
            ("Semaphore_WhenATemplateIsMissing_ShouldMarkItToFix", Semaphore_WhenATemplateIsMissing_ShouldMarkItToFix),
            ("Semaphore_WhenNoTemplateStartsWithThePrefix_ShouldMarkThePrefixToFix", Semaphore_WhenNoTemplateStartsWithThePrefix_ShouldMarkThePrefixToFix),
            ("Semaphore_WhenANameSettingIsEmpty_ShouldNotExpectIt", Semaphore_WhenANameSettingIsEmpty_ShouldNotExpectIt),
            ("Matched_ShouldSayIfEveryClientIsRecognized (3, 3, ReadinessState.Ok)", () => Matched_ShouldSayIfEveryClientIsRecognized(3, 3, ReadinessState.Ok)),
            ("Matched_ShouldSayIfEveryClientIsRecognized (0, 0, ReadinessState.Ok)", () => Matched_ShouldSayIfEveryClientIsRecognized(0, 0, ReadinessState.Ok)),
            ("Matched_ShouldSayIfEveryClientIsRecognized (1, 3, ReadinessState.Info)", () => Matched_ShouldSayIfEveryClientIsRecognized(1, 3, ReadinessState.Info)),
            ("Matched_ShouldSayIfEveryClientIsRecognized (0, 3, ReadinessState.ToFix)", () => Matched_ShouldSayIfEveryClientIsRecognized(0, 3, ReadinessState.ToFix)));

        void ClientsWithConnectionsAndMonitors_ShouldCountClientsMatchedByTheirRules()
        {
            var clients = new[] { Client("acme", "ACME Industrie"), Client("boreal", "Boréal", group: "Groupe Boréal"), Client("citadel", "Citadel") };
            var connections = new[]
            {
                new GuacamoleConnectionDto { Identifier = "1", Name = "acme-app-01 (RDP)" },
                new GuacamoleConnectionDto { Identifier = "2", Name = "srv-01", GroupName = "Groupe Boréal" },
                new GuacamoleConnectionDto { Identifier = "3", Name = "citadelle-01" }
            };
            var monitors = new[]
            {
                new UptimeMonitorDto { Id = 1, Name = "acme · app" },
                new UptimeMonitorDto { Id = 2, Name = "Web", Tags = [new UptimeTagDto("Client", "CITADEL")] }
            };

            Assert.Multiple(() =>
            {
                Assert.That(ConnectorReadiness.ClientsWithConnections(connections, clients), Is.EqualTo(2));
                Assert.That(ConnectorReadiness.ClientsWithMonitors(monitors, clients, "client"), Is.EqualTo(2));
                Assert.That(ConnectorReadiness.ClientsWithMonitors(monitors, clients, null), Is.EqualTo(1), "sans étiquette : filtre seul");
            });
        }

        void DeployVariables_WhenPresentButRefusedByTheDeployment_ShouldMarkThemToFixWithTheReason()
        {
            var json = """{"vmid_base":5000,"vmid_step":1,"vm_name":"{code}-srv","roles":["app","db"],"pool":"clients","vlan_base":5000}""";

            var checks = ConnectorReadiness.DeployVariables(json).ToDictionary(c => c.Name);

            Assert.Multiple(() =>
            {
                Assert.That(checks.Values.Where(c => c.State == ReadinessState.ToFix).Select(c => c.Name),
                    Is.EquivalentTo(new[] { "vmid_step", "vm_name", "pool", "vlan_base" }), "même verdict que le déploiement");
                Assert.That(checks["vm_name"].Hint, Is.EqualTo(Messages.ClientDeploy_Rules_VmName));
                Assert.That(checks["vmid_step"].Hint, Does.Contain("(1)"), "pas plus petit que le nombre de rôles");
                Assert.That(checks["vmid_base"] is { State: ReadinessState.Ok, Hint: null }, Is.True);
                Assert.That(ClientDeployPlanner.Parse(json).Problems, Has.Count.EqualTo(4));
            });
        }

        void DeployVariables_WhenARequiredVariableIsMissing_ShouldMarkItToFixAndAnOptionalOneAsInfo()
        {
            var checks = ConnectorReadiness.DeployVariables("""{"vmid_step":10,"vm_name":"{code}-{role}-01","roles":["app"],"pool":"","vlan_base":100}""");

            Assert.Multiple(() =>
            {
                Assert.That(checks.Single(c => c.Name == "vmid_base").State, Is.EqualTo(ReadinessState.ToFix));
                Assert.That(checks.Single(c => c.Name == "vmid_step").State, Is.EqualTo(ReadinessState.Ok));
                Assert.That(checks.Single(c => c.Name == "template_app").State, Is.EqualTo(ReadinessState.Info), "template du rôle absent");
                Assert.That(checks.Single(c => c.Name == "pool").State, Is.EqualTo(ReadinessState.Info), "vide : absente");
                Assert.That(checks.Single(c => c.Name == "storage").State, Is.EqualTo(ReadinessState.Info));
                Assert.That(checks.Single(c => c.Name == "vlan_base").State, Is.EqualTo(ReadinessState.Ok));
            });
        }

        void Semaphore_WhenEverythingIsPresent_ShouldFindEveryExpectedName()
        {
            var checks = ConnectorReadiness.Semaphore(_AllTemplates, _AllEnvironments, _Expected);

            Assert.Multiple(() =>
            {
                Assert.That(checks.Where(c => c.Kind == ReadinessKind.Template).Select(c => c.Name), Is.EqualTo(_Expected.Templates));
                Assert.That(checks.Where(c => c.Kind == ReadinessKind.Environment).Select(c => c.Name), Is.EqualTo(new[] { ".reference", ".regles" }));
                Assert.That(checks.Single(c => c.Kind == ReadinessKind.UpdatePrefix).Name, Is.EqualTo("Mettre à jour"));
                Assert.That(checks.Where(c => c.Kind == ReadinessKind.Variable).Select(c => c.Name),
                    Is.EqualTo(new[] { "vmid_base", "vmid_step", "vm_name", "roles", "template_app", "template_db", "pool", "vlan_base", "storage", "datacenter" }));
                Assert.That(checks.All(c => c.State == ReadinessState.Ok), Is.True, string.Join(", ", checks.Where(c => c.State != ReadinessState.Ok)));
            });
        }

        void UptimeKuma_WhenTagsAndCertificatesArePublished_ShouldFindBoth()
        {
            var monitors = new[]
            {
                new UptimeMonitorDto { Id = 1, Name = "acme · app", Tags = [new UptimeTagDto("client", "acme")], CertExpiryDays = 40 },
                new UptimeMonitorDto { Id = 2, Name = "acme-db" }
            };

            var checks = ConnectorReadiness.UptimeKuma(monitors, "client");

            Assert.That(checks, Is.EqualTo(new[]
            {
                new ReadinessCheckDto(ReadinessKind.Tags, "client", ReadinessState.Ok), new ReadinessCheckDto(ReadinessKind.Certificates, "", ReadinessState.Ok)
            }));
        }

        void UptimeKuma_WhenThePageHidesThem_ShouldMarkBothToFix()
        {
            var checks = ConnectorReadiness.UptimeKuma([new UptimeMonitorDto { Id = 1, Name = "acme" }], "client");

            Assert.Multiple(() =>
            {
                Assert.That(checks.Select(c => c.State), Is.All.EqualTo(ReadinessState.ToFix));
                Assert.That(checks[0].Name, Is.Empty, "aucune étiquette affichée");
                Assert.That(ConnectorReadiness.UptimeKuma([], "client"), Is.Empty, "sans sonde : rien à juger");
                Assert.That(ConnectorReadiness.UptimeKuma([new UptimeMonitorDto { Id = 1, Name = "acme" }], "")[0].State, Is.EqualTo(ReadinessState.Info),
                    "sans étiquette du client réglée");
            });
        }

        void Semaphore_WhenNamesDifferByCaseOrSpaces_ShouldStillFindThem()
        {
            var templates = new[] { Template(1, "  contrôler le TUNNEL vpn "), Template(2, "mettre à jour les serveurs") };
            var environments = new[] { Environment(10, ".REFERENCE", "{}") };

            var checks = ConnectorReadiness.Semaphore(templates, environments, _Expected with { DeployEnvironment = "" });

            Assert.Multiple(() =>
            {
                Assert.That(checks.Single(c => c.Name == "Contrôler le tunnel VPN").State, Is.EqualTo(ReadinessState.Ok));
                Assert.That(checks.Single(c => c.Kind == ReadinessKind.UpdatePrefix).State, Is.EqualTo(ReadinessState.Ok), "« Mettre à jour » sans tenir compte de la casse");
                Assert.That(checks.Single(c => c.Name == ".reference").State, Is.EqualTo(ReadinessState.Ok));
            });
        }

        void UptimeKuma_WhenOtherTagsAreShownButNotTheClientOne_ShouldMarkItMissing()
        {
            var monitors = new[] { new UptimeMonitorDto { Id = 1, Name = "acme", Tags = [new UptimeTagDto("prod", null), new UptimeTagDto("web", null)] } };

            Assert.Multiple(() =>
            {
                Assert.That(ConnectorReadiness.UptimeKuma(monitors, "client")[0], Is.EqualTo(new ReadinessCheckDto(ReadinessKind.Tags, "client", ReadinessState.ToFix)));
                Assert.That(ConnectorReadiness.UptimeKuma(monitors, "PROD")[0].State, Is.EqualTo(ReadinessState.Ok), "sans tenir compte de la casse");
                Assert.That(ConnectorReadiness.UptimeKuma(monitors, "")[0], Is.EqualTo(new ReadinessCheckDto(ReadinessKind.Tags, "", ReadinessState.Ok)));
            });
        }

        void FindTemplate_WhenWantedIsANumber_ShouldMatchTheIdentifier()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConnectorReadiness.FindTemplate(_AllTemplates, "3")?.Name, Is.EqualTo("Essai de restauration"));
                Assert.That(ConnectorReadiness.FindTemplate(_AllTemplates, "42"), Is.Null);
                Assert.That(ConnectorReadiness.FindTemplate(_AllTemplates, " "), Is.Null);
            });
        }

        void Semaphore_WhenDeployEnvironmentIsMissing_ShouldMarkItWithoutListingItsVariables()
        {
            var checks = ConnectorReadiness.Semaphore(_AllTemplates, [Environment(10, ".reference", "{}")], _Expected);

            Assert.Multiple(() =>
            {
                Assert.That(checks.Single(c => c.Name == ".regles").State, Is.EqualTo(ReadinessState.ToFix));
                Assert.That(checks.Where(c => c.Kind == ReadinessKind.Variable), Is.Empty);
            });
        }

        void DeployVariables_WhenJsonIsUnreadableOrRolesEmpty_ShouldMarkEveryRequiredVariableToFix()
        {
            foreach (var json in new[] { "pas du json", """{"vmid_base":1,"vmid_step":1,"vm_name":"x","roles":[]}""" })
            {
                var checks = ConnectorReadiness.DeployVariables(json);
                Assert.That(checks.Where(c => c.State == ReadinessState.ToFix).Select(c => c.Name),
                    json.StartsWith('{') ? Is.EqualTo(new[] { "vmid_base", "vm_name", "roles" }) : Is.EqualTo(ConnectorReadiness.RequiredDeployVariables), json);
            }
        }

        void UnknownDatacenters_ShouldListNamesThatNameNoDatacenter()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ConnectorReadiness.UnknownDatacenters("Metz, labo ; Ancien", ["metz", "Labo", "Infra"]), Is.EqualTo(new[] { "Ancien" }));
                Assert.That(ConnectorReadiness.UnknownDatacenters("", ["Metz"]), Is.Empty);
            });
        }

        void Semaphore_WhenATemplateIsMissing_ShouldMarkItToFix()
        {
            var checks = ConnectorReadiness.Semaphore(_AllTemplates.Where(t => t.Name != "Essai de restauration").ToList(), _AllEnvironments, _Expected);

            Assert.That(checks.Single(c => c.Name == "Essai de restauration"), Is.EqualTo(new ReadinessCheckDto(ReadinessKind.Template, "Essai de restauration",
                ReadinessState.ToFix)));
            Assert.That(ConnectorReadiness.ToFix(checks), Is.EqualTo(1));
        }

        void Semaphore_WhenNoTemplateStartsWithThePrefix_ShouldMarkThePrefixToFix()
        {
            var checks = ConnectorReadiness.Semaphore([Template(1, "Mise à jour de l'application")], _AllEnvironments, _Expected);

            Assert.That(checks.Single(c => c.Kind == ReadinessKind.UpdatePrefix), Is.EqualTo(new ReadinessCheckDto(ReadinessKind.UpdatePrefix, "Mettre à jour",
                ReadinessState.ToFix)));
        }

        void Semaphore_WhenANameSettingIsEmpty_ShouldNotExpectIt()
        {
            var checks = ConnectorReadiness.Semaphore([], [], new SemaphoreExpectations(["", "  "], "", " ", ""));

            Assert.That(checks, Is.Empty);
        }

        void Matched_ShouldSayIfEveryClientIsRecognized(int matched, int total, ReadinessState expected) =>
            Assert.That(ConnectorReadiness.Matched(matched, total), Is.EqualTo(expected));
    }
}
