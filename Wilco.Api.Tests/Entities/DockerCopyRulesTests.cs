using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Copying a stack to another host: free name and port suggested, ports, volumes and variables read, files rewritten.</summary>
[TestFixture]
public sealed class DockerCopyRulesTests
{
    private const string Compose = """
                                   services:
                                     redis:
                                       image: redis:7-alpine
                                       volumes:
                                         - redis-data:/data
                                     adminer:
                                       image: adminer
                                       ports:
                                         - "8082:8080"
                                         - 127.0.0.1:9000:9000/tcp
                                         - 8443
                                       environment:
                                         ADMINER_DESIGN: ${ADMINER_DESIGN}
                                   volumes:
                                     redis-data:
                                       driver: local
                                     cache:
                                   """;

    [TestCase("volumes:\n  db-data: {}\n  cache:\n", new[] { "db-data", "cache" })]
    [TestCase("volumes:\n  a: null\n  b: ~\n  c: {}  # vide\n  d:\n    driver: local\n", new[] { "a", "b", "c", "d" })]
    public void Volumes_WhenDeclaredWithEmptyBracesNullOrTilde_ShouldListThem(string compose, string[] expected) =>
        Assert.That(DockerCopyRules.Volumes("services:\n  x:\n    image: y\n" + compose), Is.EqualTo(expected));

    [Test]
    public void Variables_WhenANameIsDefinedTwice_ShouldKeepTheLastValueOnce()
    {
        var variables = DockerCopyRules.Variables("MODE=a\nTZ=UTC\nMODE=b\n");

        Assert.That(variables.Select(v => (v.Name, v.Value)), Is.EqualTo(new[] { ("MODE", "b"), ("TZ", "UTC") }));
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("OtherHostRefusal_WhenTheSourceIsTheOnlyHost_ShouldSayThereIsNoOtherHost", OtherHostRefusal_WhenTheSourceIsTheOnlyHost_ShouldSayThereIsNoOtherHost),
            ("Variables_ShouldReadTheEnvAndFlagSecrets", Variables_ShouldReadTheEnvAndFlagSecrets),
            ("WithPorts_ShouldChangeOnlyTheHostPortOfTheChosenLines", WithPorts_ShouldChangeOnlyTheHostPortOfTheChosenLines),
            ("FreeName_WhenTheNameIsTaken_ShouldProposeTheNextFreeOne", FreeName_WhenTheNameIsTaken_ShouldProposeTheNextFreeOne),
            ("TakenPorts_ShouldBeThePublishedPortsOfTheHostContainers", TakenPorts_ShouldBeThePublishedPortsOfTheHostContainers),
            ("Ports_ShouldListPublishedPortsByServiceWithTheirLine", Ports_ShouldListPublishedPortsByServiceWithTheirLine),
            ("FreePort_WhenThePortIsTaken_ShouldProposeTheNextFreeOne", FreePort_WhenThePortIsTaken_ShouldProposeTheNextFreeOne),
            ("Volumes_ShouldListTopLevelNamedVolumesOnly", Volumes_ShouldListTopLevelNamedVolumesOnly));

        void OtherHostRefusal_WhenTheSourceIsTheOnlyHost_ShouldSayThereIsNoOtherHost()
        {
            DockerHostDto Host(string dc, int vm) => new() { DatacenterId = dc, DatacenterName = dc, VmId = vm, VmName = "v", Address = "10.0.0.1", User = "root", StacksDir = "/opt/stacks" };
            var source = Host("labo", 213);

            Assert.Multiple(() =>
            {
                Assert.That(DockerCopyRules.OtherHostRefusal([source], source), Is.Not.Null.And.Contain("Aucun autre hôte"));
                Assert.That(DockerCopyRules.OtherHostRefusal([source, Host("labo", 214)], source), Is.Null, "un autre hôte du même datacenter suffit");
                Assert.That(DockerCopyRules.OtherHostRefusal([source, Host("paris", 213)], source), Is.Null, "même n° de VM, autre datacenter");
            });
        }

        void Variables_ShouldReadTheEnvAndFlagSecrets()
        {
            const string env = "# réglages\nADMINER_DESIGN=pepa-linha\nREDIS_PASSWORD=s3cr3t\n\nexport API_TOKEN=abc\n";
            var variables = DockerCopyRules.Variables(env);
            var rewritten = DockerCopyRules.WithVariables(env, new Dictionary<string, string> { ["ADMINER_DESIGN"] = "nette" });

            Assert.Multiple(() =>
            {
                Assert.That(variables.Select(v => (v.Name, v.Secret)), Is.EqualTo(new[] { ("ADMINER_DESIGN", false), ("REDIS_PASSWORD", true), ("API_TOKEN", true) }));
                Assert.That(rewritten, Is.EqualTo("# réglages\nADMINER_DESIGN=nette\nREDIS_PASSWORD=s3cr3t\n\nexport API_TOKEN=abc\n"), "secrets et commentaires gardés");
            });
        }

        void WithPorts_ShouldChangeOnlyTheHostPortOfTheChosenLines()
        {
            var copied = DockerCopyRules.WithPorts(Compose, new Dictionary<int, int> { [8] = 8083, [9] = 9001 });

            Assert.Multiple(() =>
            {
                Assert.That(copied, Does.Contain("- \"8083:8080\"").And.Contain("- 127.0.0.1:9001:9000/tcp"));
                Assert.That(DockerCopyRules.Ports(copied).Select(p => p.HostPort), Is.EqualTo(new[] { 8083, 9001 }));
                Assert.That(copied.Replace("8083", "8082", StringComparison.Ordinal).Replace("9001", "9000", StringComparison.Ordinal), Is.EqualTo(Compose), "le reste tel quel");
            });
        }

        void FreeName_WhenTheNameIsTaken_ShouldProposeTheNextFreeOne()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DockerCopyRules.FreeName("outils", ["web"]), Is.EqualTo("outils"));
                Assert.That(DockerCopyRules.FreeName("outils", ["outils", "outils-2"]), Is.EqualTo("outils-3"));
            });
        }

        void TakenPorts_ShouldBeThePublishedPortsOfTheHostContainers() =>
            Assert.That(DockerCopyRules.TakenPorts([
                    new DockerContainerDto { Id = "a", Name = "a", Ports = [new DockerPortDto { HostPort = 8082, ContainerPort = 8080 }, new DockerPortDto { ContainerPort = 6379 }] }
                ]),
                Is.EquivalentTo(new[] { 8082 }));

        void Ports_ShouldListPublishedPortsByServiceWithTheirLine()
        {
            var ports = DockerCopyRules.Ports(Compose);

            Assert.That(ports, Is.EqualTo(new[] { new ComposePort("adminer", 8082, 8080, 8), new ComposePort("adminer", 9000, 9000, 9) }));
        }

        void FreePort_WhenThePortIsTaken_ShouldProposeTheNextFreeOne() =>
            Assert.That(DockerCopyRules.FreePort(8082, [8080, 8081, 8082]), Is.EqualTo(8083));

        void Volumes_ShouldListTopLevelNamedVolumesOnly() =>
            Assert.That(DockerCopyRules.Volumes(Compose), Is.EqualTo(new[] { "redis-data", "cache" }));
    }
}
