using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class TemplateReadinessRulesTests
{
    private static CloudTemplateDto Template(int vmId, string name, bool drive = true, bool windows = false, bool agent = true, string node = "pve1",
        bool shared = true) => new()
    {
        VmId = vmId, Name = name, Node = node, Shared = shared, CloudInitDrive = drive, Agent = agent, SerialConsole = true, Windows = windows
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsReady_WhenTheTemplateHasOrLacksACloudInitDrive_ShouldSayReadyOrWhyByHand", IsReady_WhenTheTemplateHasOrLacksACloudInitDrive_ShouldSayReadyOrWhyByHand),
            ("Ordered_WhenReadyAndManualAreMixed_ShouldPutReadyFirstAndPickItByDefault", Ordered_WhenReadyAndManualAreMixed_ShouldPutReadyFirstAndPickItByDefault),
            ("FirstNic_WhenDhcpOrFixed_ShouldWriteTheIpConfigProxmoxExpects", FirstNic_WhenDhcpOrFixed_ShouldWriteTheIpConfigProxmoxExpects),
            ("FreeOctets_WhenAddressesAreUsed_ShouldProposeAFreeOneWithTheSubnetGateway", FreeOctets_WhenAddressesAreUsed_ShouldProposeAFreeOneWithTheSubnetGateway),
            ("ReadyAddress_WhenTheAgentReportsAddresses_ShouldPreferTheFixedOneElseTheFirstIpv4", ReadyAddress_WhenTheAgentReportsAddresses_ShouldPreferTheFixedOneElseTheFirstIpv4),
            ("WaitsForAddress_WhenStartedReadyWithAgentAndAWait_ShouldWait", WaitsForAddress_WhenStartedReadyWithAgentAndAWait_ShouldWait));

        void IsReady_WhenTheTemplateHasOrLacksACloudInitDrive_ShouldSayReadyOrWhyByHand() =>
            Assert.Multiple(() =>
            {
                Assert.That(TemplateReadinessRules.IsReady(Template(1, "debian")), Is.True);
                Assert.That(TemplateReadinessRules.ManualReason(Template(1, "debian")), Is.Null);
                Assert.That(TemplateReadinessRules.IsReady(Template(2, "win", windows: true)), Is.True, "Windows : lecteur cloud-init = cloudbase-init");
                Assert.That(TemplateReadinessRules.ManualReason(Template(3, "old", drive: false)), Does.Contain("cloud-init"));
                Assert.That(TemplateReadinessRules.ManualReason(Template(4, "win-old", drive: false, windows: true)), Does.Contain("cloudbase-init"));
                Assert.That(TemplateReadinessRules.CloneRefusal(Template(3, "old", drive: false, agent: false), "pve1"), Is.Null, "à finir à la main : cloné tel quel");
                Assert.That(TemplateReadinessRules.CloneRefusal(Template(5, "local", node: "pve2", shared: false), "pve1"), Does.Contain("pve2"));
            });

        void Ordered_WhenReadyAndManualAreMixed_ShouldPutReadyFirstAndPickItByDefault()
        {
            CloudTemplateDto[] templates =
            [
                Template(10, "alma-maison", drive: false), Template(11, "zeta-cloud"), Template(12, "beta-local", node: "pve2", shared: false),
                Template(13, "image-debian") with { Model = "debian-13" }
            ];

            Assert.Multiple(() =>
            {
                Assert.That(TemplateReadinessRules.Ordered(templates).Select(t => t.VmId), Is.EqualTo(new[] { 12, 11, 10 }), "prêtes d'abord, images de la page Modèles à part");
                Assert.That(TemplateReadinessRules.DefaultTemplate(templates, "pve1"), Is.EqualTo(11), "la première prête que le nœud peut cloner");
                Assert.That(TemplateReadinessRules.DefaultTemplate([Template(10, "alma-maison", drive: false)], "pve1"), Is.Null, "jamais une à finir à la main d'office");
            });
        }

        void FirstNic_WhenDhcpOrFixed_ShouldWriteTheIpConfigProxmoxExpects()
        {
            var dhcp = TemplateReadinessRules.FirstNic(true, "198.51.100.41/24", "198.51.100.1");
            var fixedIp = TemplateReadinessRules.FirstNic(false, "198.51.100.41/24", "198.51.100.1");

            Assert.Multiple(() =>
            {
                Assert.That(CloudInitRules.IpConfig(dhcp.Mode, dhcp.Address, dhcp.Gateway), Is.EqualTo("ip=dhcp"));
                Assert.That(dhcp.Key, Is.EqualTo("net0"));
                Assert.That(CloudInitRules.IpConfig(fixedIp.Mode, fixedIp.Address, fixedIp.Gateway), Is.EqualTo("ip=198.51.100.41/24,gw=198.51.100.1"));
            });
        }

        void FreeOctets_WhenAddressesAreUsed_ShouldProposeAFreeOneWithTheSubnetGateway()
        {
            var vnet = new NewVmVnetDto { Name = "vnet25", Prefix = "198.51.100", Gateway = 1, PrefixLength = 24 };
            var owners = new Dictionary<string, string>(StringComparer.Ordinal) { ["198.51.100.10"] = "web-01", ["198.51.100.11"] = "pve1" };

            var free = NewVmIpRules.FreeOctets(vnet, new VmIpRange(10, 20), 100, 200, owners, new HashSet<int>());
            var (address, gateway) = NewVmRules.StaticAddress(vnet, free[0]);

            Assert.Multiple(() =>
            {
                Assert.That(free, Does.Not.Contain(10).And.Not.Contain(11).And.Not.Contain(1), "jamais une adresse vue prise, ni la passerelle");
                Assert.That(address, Is.EqualTo("198.51.100.12/24"));
                Assert.That(gateway, Is.EqualTo("198.51.100.1"));
            });
        }

        void ReadyAddress_WhenTheAgentReportsAddresses_ShouldPreferTheFixedOneElseTheFirstIpv4() =>
            Assert.Multiple(() =>
            {
                Assert.That(TemplateReadinessRules.ReadyAddress(["fe80::1", "172.17.0.1", "198.51.100.41"], "198.51.100.41/24"), Is.EqualTo("198.51.100.41"));
                Assert.That(TemplateReadinessRules.ReadyAddress(["127.0.0.1", "169.254.3.4", "fd00::5", "198.51.100.180"], null), Is.EqualTo("198.51.100.180"), "DHCP");
                Assert.That(TemplateReadinessRules.ReadyAddress(["127.0.0.1", "fe80::1"], null), Is.Null, "pas encore d'IP");
            });

        void WaitsForAddress_WhenStartedReadyWithAgentAndAWait_ShouldWait() =>
            Assert.Multiple(() =>
            {
                Assert.That(TemplateReadinessRules.WaitsForAddress(Template(1, "debian"), true, 180), Is.True);
                Assert.That(TemplateReadinessRules.WaitsForAddress(Template(1, "debian"), false, 180), Is.False, "pas démarrée");
                Assert.That(TemplateReadinessRules.WaitsForAddress(Template(1, "debian", agent: false), true, 180), Is.False, "sans agent");
                Assert.That(TemplateReadinessRules.WaitsForAddress(Template(1, "debian", drive: false), true, 180), Is.False, "à finir à la main");
                Assert.That(TemplateReadinessRules.WaitsForAddress(Template(1, "debian"), true, 0), Is.False, "attente réglée à 0");
            });
    }
}
