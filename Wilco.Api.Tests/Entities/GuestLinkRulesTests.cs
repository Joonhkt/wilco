using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Named services and links: script probe, naming, links of VMs, Docker and firewalls, diagram.</summary>
[TestFixture]
public sealed class GuestLinkRulesTests
{
    private const string Probe =
        """
        LISTEN 0      511          0.0.0.0:8080        0.0.0.0:*    users:(("docker-proxy",pid=2301,fd=4))
        LISTEN 0      128          0.0.0.0:22          0.0.0.0:*    users:(("sshd",pid=801,fd=3))
        conn=0      0      172.21.9.217:8080    172.21.3.2:51234    users:(("docker-proxy",pid=2301,fd=9))
        conn=0      0      172.21.9.217:43210   172.21.9.216:3389   users:(("guacd",pid=3001,fd=12))
        conn=0      0      172.17.0.1:40000    172.17.0.2:8080    users:(("docker-proxy",pid=2301,fd=10))
        conn=0      0      172.21.9.217:50000   93.184.216.34:443  users:(("curl",pid=4000,fd=3))
        conn=tcp        0      0 172.21.9.217:22          172.21.9.1:60000         ESTABLISHED 801/sshd
        title=8080 Apache Guacamole &amp; RDP
        db=pg postgres
        db=pg crm
        docker=guacamole|guacamole/guacamole:1.5.5|0.0.0.0:8080->8080/tcp, :::8080->8080/tcp|guacamole|guacamole|guacd:service_started:false,postgres:service_healthy:false
        docker=guacd|guacamole/guacd:1.5.5|4822/tcp|guacamole|guacd|
        docker=postgres|postgres:16|5432/tcp|guacamole|postgres|<no value>
        env=postgres POSTGRES_DB=guacamole_db
        env=postgres POSTGRES_PASSWORD=secret
        pgconn=postgres: crm_app crm 172.21.9.214(43210) idle
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Name_WhenDockerAndDatabases_ShouldNamePublishedPortsAndAddInternalOnes", Name_WhenDockerAndDatabases_ShouldNamePublishedPortsAndAddInternalOnes),
            ("Parse_WhenProbeLines_ShouldReadTitlesDatabasesContainersAndConnections", Parse_WhenProbeLines_ShouldReadTitlesDatabasesContainersAndConnections),
            ("Name_WhenTheImageGivesTheKindOfAPortPublishedElsewhere_ShouldFollowItForReviewAndLink", Name_WhenTheImageGivesTheKindOfAPortPublishedElsewhere_ShouldFollowItForReviewAndLink),
            ("ParsePfSense_WhenStates_ShouldReadEstablishedTcpAndNat", ParsePfSense_WhenStates_ShouldReadEstablishedTcpAndNat),
            ("ParseConntrack_WhenDnat_ShouldKeepRealServerAndPortBeforeNat", ParseConntrack_WhenDnat_ShouldKeepRealServerAndPortBeforeNat),
            ("FromFirewall_WhenConnections_ShouldKeepThoseTouchingAVmAndCollapseInternet", FromFirewall_WhenConnections_ShouldKeepThoseTouchingAVmAndCollapseInternet),
            ("Name_WhenPostgresOnTheVm_ShouldListItsDatabases", Name_WhenPostgresOnTheVm_ShouldListItsDatabases),
            ("FromVm_WhenConnections_ShouldTellInboundFromOutboundAndSkipBridgesAndSelf", FromVm_WhenConnections_ShouldTellInboundFromOutboundAndSkipBridgesAndSelf),
            ("Layout_WhenChain_ShouldPlaceBoxesByLongestPath", Layout_WhenChain_ShouldPlaceBoxesByLongestPath),
            ("ParseWindowsConnections_WhenNetstat_ShouldKeepEstablishedWithProgram", ParseWindowsConnections_WhenNetstat_ShouldKeepEstablishedWithProgram),
            ("FromVm_WhenPostgresClient_ShouldNameTheDatabase", FromVm_WhenPostgresClient_ShouldNameTheDatabase),
            ("ParseStormshield_WhenConnectionLines_ShouldSkipUdp", ParseStormshield_WhenConnectionLines_ShouldSkipUdp),
            ("Parse_WhenListenOutputOfVersion5_ShouldKeepPortsAndProbe", Parse_WhenListenOutputOfVersion5_ShouldKeepPortsAndProbe),
            ("FromDocker_WhenDependsOn_ShouldLinkContainersOnTheirPortWithDatabase", FromDocker_WhenDependsOn_ShouldLinkContainersOnTheirPortWithDatabase),
            ("FromVm_WhenDockerBridgeOrEphemeralPort_ShouldIgnoreThem", FromVm_WhenDockerBridgeOrEphemeralPort_ShouldIgnoreThem),
            ("NamedAddresses_WhenSetting_ShouldReadNameAndAddressPairs", NamedAddresses_WhenSetting_ShouldReadNameAndAddressPairs),
            ("FromVm_WhenNoAddress_ShouldReturnNothing", FromVm_WhenNoAddress_ShouldReturnNothing),
            ("""IsPublic_WhenAddress_ShouldTellInternet ("203.0.113.10", true)""", () => IsPublic_WhenAddress_ShouldTellInternet("203.0.113.10", true)),
            ("""IsPublic_WhenAddress_ShouldTellInternet ("2a01:4f8::1", true)""", () => IsPublic_WhenAddress_ShouldTellInternet("2a01:4f8::1", true)),
            ("""IsPublic_WhenAddress_ShouldTellInternet ("172.21.9.211", false)""", () => IsPublic_WhenAddress_ShouldTellInternet("172.21.9.211", false)),
            ("""IsPublic_WhenAddress_ShouldTellInternet ("100.64.0.1", false)""", () => IsPublic_WhenAddress_ShouldTellInternet("100.64.0.1", false)),
            ("""IsPublic_WhenAddress_ShouldTellInternet ("fe80::1", false)""", () => IsPublic_WhenAddress_ShouldTellInternet("fe80::1", false)));

        void Name_WhenDockerAndDatabases_ShouldNamePublishedPortsAndAddInternalOnes()
        {
            var probe = GuestProbeParser.Parse(Probe);
            var listeners = GuestListenParser.ParseUnix(Probe);
            var services = GuestServiceNaming.Name(GuestServiceRules.Describe("172.21.9.217", listeners), probe);

            var web = services.Single(s => s.Port == 8080);
            var guacd = services.Single(s => s.Port == 4822);
            var db = services.Single(s => s.Port == 5432);
            Assert.Multiple(() =>
            {
                Assert.That((web.Name, web.Title, web.Container, web.Image, web.Internal), Is.EqualTo(("Apache Guacamole", "Apache Guacamole & RDP", "guacamole",
                    "guacamole/guacamole:1.5.5", false)));
                Assert.That(GuestServiceNaming.Label(web), Is.EqualTo("Apache Guacamole & RDP"));
                Assert.That(GuestServiceNaming.Sub(web), Is.EqualTo("conteneur guacamole · guacamole/guacamole:1.5.5 · HTTP 8080"));
                Assert.That((guacd.Name, guacd.Internal, guacd.Family), Is.EqualTo(("Passerelle RDP", true, GuestServiceFamily.Remote)));
                Assert.That((db.Name, db.Internal), Is.EqualTo(("PostgreSQL", true)));
                Assert.That(db.Databases, Is.EqualTo(new[] { "guacamole_db" }));
                Assert.That(GuestServiceNaming.Label(db), Is.EqualTo("Base : guacamole_db"));
            });
        }

        void Parse_WhenProbeLines_ShouldReadTitlesDatabasesContainersAndConnections()
        {
            var probe = GuestProbeParser.Parse(Probe);

            Assert.Multiple(() =>
            {
                Assert.That(probe.Titles[8080], Is.EqualTo("Apache Guacamole & RDP"));
                Assert.That(probe.Databases, Is.EqualTo(new[] { new GuestDatabase("pg", "crm") }), "postgres est une base du système");
                Assert.That(probe.Containers.Select(c => c.Name), Is.EqualTo(new[] { "guacamole", "guacd", "postgres" }));
                Assert.That(probe.Containers[0].Ports, Is.EqualTo(new[] { new DockerPort(8080, 8080) }), "un port publié en IPv4 et IPv6 : une fois");
                Assert.That(probe.Containers[0].DependsOn, Is.EqualTo(new[] { "guacd", "postgres" }));
                Assert.That(probe.Containers[1].Ports, Is.EqualTo(new[] { new DockerPort(4822, null) }));
                Assert.That(probe.Containers[2].Databases, Is.EqualTo(new[] { "guacamole_db" }), "seules les variables qui nomment une base");
                Assert.That(probe.Containers[2].Project, Is.EqualTo("guacamole"));
                Assert.That(probe.Connections, Has.Count.EqualTo(5));
                Assert.That(probe.Connections[4], Is.EqualTo(new GuestConnection("172.21.9.217", 22, "172.21.9.1", 60000, "sshd")));
                Assert.That(probe.DatabaseClients, Is.EqualTo(new[] { new DatabaseClient("crm", "172.21.9.214") }));
            });
        }

        void Name_WhenTheImageGivesTheKindOfAPortPublishedElsewhere_ShouldFollowItForReviewAndLink()
        {
            var probe = GuestProbeParser.Parse(
                """
                docker=pg|postgres:16|0.0.0.0:15432->5432/tcp|app|pg|
                docker=web|nginx:1.27|0.0.0.0:8081->80/tcp|app|web|
                """);
            var services = GuestServiceNaming.Name(GuestServiceRules.Describe("172.21.9.217",
                [new GuestListener(15432, "0.0.0.0", "docker-proxy"), new GuestListener(8081, "0.0.0.0", "docker-proxy")]), probe);

            var db = services.Single(s => s.Port == 15432);
            var web = services.Single(s => s.Port == 8081);
            Assert.Multiple(() =>
            {
                Assert.That((db.Name, db.Family, db.Review), Is.EqualTo(("PostgreSQL", GuestServiceFamily.Data, true)), "base ouverte à tout le réseau");
                Assert.That((web.Kind, web.Protocol, web.Url), Is.EqualTo((GuestServiceKind.Web, "HTTP", (string?)null)));
                Assert.That(GuestServiceRules.NeedsWebProbe(web), Is.True, "lien cherché ensuite en https puis http");
            });
        }

        void ParsePfSense_WhenStates_ShouldReadEstablishedTcpAndNat()
        {
            using var json = JsonDocument.Parse(
                """
                { "code": 200, "data": [
                  { "protocol": "tcp", "source": "198.51.100.77:50000", "destination": "172.21.102.104:80 (198.51.100.20:443)", "state": "ESTABLISHED:ESTABLISHED" },
                  { "protocol": "tcp", "source": "172.21.103.105:50001", "destination": "172.21.102.104:5432", "state": "ESTABLISHED:ESTABLISHED" },
                  { "protocol": "udp", "source": "172.22.0.10:53122", "destination": "172.22.0.1:53", "state": "MULTIPLE:SINGLE" },
                  { "protocol": "tcp", "source": "172.21.103.105:50002", "destination": "172.21.102.104:5432", "state": "SYN_SENT:CLOSED" }
                ] }
                """);

            Assert.That(GuestLinkRules.ParsePfSense(json.RootElement), Is.EqualTo(new[]
            {
                new FirewallConnection("198.51.100.77", "172.21.102.104", 80, 443),
                new FirewallConnection("172.21.103.105", "172.21.102.104", 5432)
            }));
        }

        void ParseConntrack_WhenDnat_ShouldKeepRealServerAndPortBeforeNat()
        {
            var connections = GuestLinkRules.ParseConntrack(
                """
                tcp      6 431999 ESTABLISHED src=198.51.100.77 dst=198.51.100.20 sport=50000 dport=443 src=172.21.102.104 dst=198.51.100.77 sport=80 dport=50000 [ASSURED] mark=0 use=1
                tcp      6 431999 ESTABLISHED src=172.21.103.105 dst=172.21.102.104 sport=50001 dport=5432 src=172.21.102.104 dst=172.21.103.105 sport=5432 dport=50001 [ASSURED] mark=0 use=1
                tcp      6 117 TIME_WAIT src=172.21.103.105 dst=172.21.102.104 sport=50002 dport=5432 src=172.21.102.104 dst=172.21.103.105 sport=5432 dport=50002 mark=0 use=1
                conntrack v1.4.7 (conntrack-tools): 3 flow entries have been shown.
                """);

            Assert.That(connections, Is.EqualTo(new[]
            {
                new FirewallConnection("198.51.100.77", "172.21.102.104", 80, 443),
                new FirewallConnection("172.21.103.105", "172.21.102.104", 5432)
            }));
        }

        void FromFirewall_WhenConnections_ShouldKeepThoseTouchingAVmAndCollapseInternet()
        {
            var links = GuestLinkRules.FromFirewall("pfsense-lyon",
            [
                new FirewallConnection("198.51.100.77", "172.21.102.104", 80, 443),
                new FirewallConnection("198.51.100.78", "172.21.102.104", 80, 443),
                new FirewallConnection("10.9.9.9", "10.9.9.10", 22)
            ], ip => ip.StartsWith("172.21.", StringComparison.Ordinal));

            Assert.That(links, Is.EqualTo(new[]
            {
                new LinkObservation(GuestLinkRules.Internet, "", "172.21.102.104", "", 80, LinkSource.Firewall, "pfsense-lyon", NatPort: 443)
            }));
        }

        void Name_WhenPostgresOnTheVm_ShouldListItsDatabases()
        {
            var probe = GuestProbeParser.Parse("db=pg crm\ndb=pg rh");
            var services = GuestServiceNaming.Name(
                GuestServiceRules.Describe("172.21.9.213", [new GuestListener(5432, "0.0.0.0", "postgres"), new GuestListener(80, "0.0.0.0", "nginx")]), probe);

            Assert.Multiple(() =>
            {
                Assert.That(GuestServiceNaming.Label(services.Single(s => s.Port == 5432)), Is.EqualTo("Bases : crm, rh"));
                Assert.That(GuestServiceNaming.Label(services.Single(s => s.Port == 80)), Is.EqualTo("nginx"), "sans titre lu : le nom");
                Assert.That(GuestServiceNaming.Sub(services.Single(s => s.Port == 5432)), Is.EqualTo("PostgreSQL · 5432"));
            });
        }

        void FromVm_WhenConnections_ShouldTellInboundFromOutboundAndSkipBridgesAndSelf()
        {
            var probe = GuestProbeParser.Parse(Probe);

            var links = GuestLinkRules.FromVm("172.21.9.217", ["172.21.9.217"], new HashSet<int> { 22, 8080 }, probe);

            Assert.That(links, Is.EquivalentTo(new[]
            {
                new LinkObservation("172.21.3.2", "", "172.21.9.217", "", 8080, LinkSource.Vm),
                new LinkObservation("172.21.9.217", "", "172.21.9.216", "", 3389, LinkSource.Vm),
                new LinkObservation("172.21.9.217", "", GuestLinkRules.Internet, "", 443, LinkSource.Vm),
                new LinkObservation("172.21.9.1", "", "172.21.9.217", "", 22, LinkSource.Vm)
            }));
        }

        void Layout_WhenChain_ShouldPlaceBoxesByLongestPath()
        {
            static LinkEndDto Vm(string name) => new() { Kind = LinkEndKind.Vm, DatacenterId = "dc", VmId = name.Length, Name = name, Address = name };
            var internet = new LinkEndDto { Kind = LinkEndKind.Internet, Name = "Internet" };
            GuestLinkDto Link(LinkEndDto from, LinkEndDto to) => new() { From = from, To = to, Port = 80 };
            var (web, app, db, extra1, extra2) = (Vm("w"), Vm("ap"), Vm("dbx"), Vm("four"), Vm("fivex"));

            var boxes = GuestLinkRules.Layout([Link(internet, web), Link(web, app), Link(app, db), Link(db, extra1), Link(extra1, extra2), Link(db, app)]);

            var columns = boxes.ToDictionary(b => b.End.Name, b => b.Column);
            Assert.That(columns, Is.EqualTo(new Dictionary<string, int> { ["Internet"] = 0, ["w"] = 1, ["ap"] = 2, ["dbx"] = 3, ["four"] = 3, ["fivex"] = 3 }),
                "colonnes bornées à 4, une boucle n'empêche rien");
        }

        void ParseWindowsConnections_WhenNetstat_ShouldKeepEstablishedWithProgram()
        {
            var connections = GuestProbeParser.ParseWindowsConnections(
                """
                  TCP    0.0.0.0:3389           0.0.0.0:0              LISTENING       1168
                  TCP    172.21.9.216:3389       172.21.9.217:50122      ESTABLISHED     1168
                  TCP    172.21.9.216:49687      203.0.113.185:443      TIME_WAIT       0
                """, new Dictionary<string, string> { ["1168"] = "svchost" });

            Assert.That(connections, Is.EqualTo(new[] { new GuestConnection("172.21.9.216", 3389, "172.21.9.217", 50122, "svchost") }));
        }

        void FromVm_WhenPostgresClient_ShouldNameTheDatabase()
        {
            var probe = GuestProbeParser.Parse(
                """
                conn=0      0      172.21.9.213:5432    172.21.9.214:43210    users:(("postgres",pid=990,fd=9))
                pgconn=postgres: crm_app crm 172.21.9.214(43210) idle
                """);

            var links = GuestLinkRules.FromVm("172.21.9.213", [], new HashSet<int> { 5432 }, probe);

            Assert.That(links, Is.EqualTo(new[] { new LinkObservation("172.21.9.214", "", "172.21.9.213", "", 5432, LinkSource.Vm, Database: "crm") }));
        }

        void ParseStormshield_WhenConnectionLines_ShouldSkipUdp()
        {
            var connections = GuestLinkRules.ParseStormshield(
            [
                new Dictionary<string, string> { ["proto"] = "tcp", ["src"] = "172.24.0.10", ["dst"] = "172.24.0.20", ["dstport"] = "5432" },
                new Dictionary<string, string> { ["proto"] = "udp", ["src"] = "172.24.0.10", ["dst"] = "172.24.0.1", ["dstport"] = "53" },
                new Dictionary<string, string> { ["proto"] = "http", ["src"] = "172.24.0.11", ["dst"] = "172.24.0.20", ["dstport"] = "80" }
            ]);

            Assert.That(connections, Is.EqualTo(new[] { new FirewallConnection("172.24.0.10", "172.24.0.20", 5432), new FirewallConnection("172.24.0.11", "172.24.0.20", 80) }));
        }

        void Parse_WhenListenOutputOfVersion5_ShouldKeepPortsAndProbe()
        {
            var reads = GuestListenParser.Parse($"guest=217\ntype=lxc\n{Probe}\nguest-end=217");

            Assert.Multiple(() =>
            {
                Assert.That(reads[0].Listeners.Select(l => l.Port), Is.EqualTo(new[] { 22, 8080 }), "les lignes ajoutées ne sont pas des ports");
                Assert.That(reads[0].Probe.Containers, Has.Count.EqualTo(3));
            });
        }

        void FromDocker_WhenDependsOn_ShouldLinkContainersOnTheirPortWithDatabase()
        {
            var links = GuestLinkRules.FromDocker("172.21.9.217", GuestProbeParser.Parse(Probe));

            Assert.That(links, Is.EqualTo(new[]
            {
                new LinkObservation("172.21.9.217", "guacamole", "172.21.9.217", "guacd", 4822, LinkSource.Docker),
                new LinkObservation("172.21.9.217", "guacamole", "172.21.9.217", "postgres", 5432, LinkSource.Docker, Database: "guacamole_db")
            }));
        }

        void FromVm_WhenDockerBridgeOrEphemeralPort_ShouldIgnoreThem()
        {
            var probe = GuestProbeParser.Parse(
                """
                conn=0      0      172.17.0.1:40000    172.17.0.2:8080    users:(("docker-proxy",pid=2301,fd=10))
                conn=0      0      172.21.9.217:41000   172.21.9.216:45000  users:(("java",pid=1,fd=3))
                """);

            Assert.That(GuestLinkRules.FromVm("172.21.9.217", ["172.21.9.217", "172.17.0.1"], new HashSet<int> { 8080 }, probe), Is.Empty);
        }

        void NamedAddresses_WhenSetting_ShouldReadNameAndAddressPairs()
        {
            var names = GuestLinkRules.NamedAddresses("wilco=172.21.3.2, Guacamole=172.21.3.5;sans adresse=;x=pas-une-ip");

            Assert.That(names, Is.EqualTo(new Dictionary<string, string> { ["172.21.3.2"] = "wilco", ["172.21.3.5"] = "Guacamole" }));
        }

        void FromVm_WhenNoAddress_ShouldReturnNothing() =>
            Assert.That(GuestLinkRules.FromVm(null, [], new HashSet<int>(), GuestProbeParser.Parse(Probe)), Is.Empty);

        void IsPublic_WhenAddress_ShouldTellInternet(string address, bool expected) =>
            Assert.That(GuestLinkRules.IsPublic(address), Is.EqualTo(expected));
    }
}
