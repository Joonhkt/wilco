using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     "Plug back in" / "Unplug" a network card: rewriting of the netN line on real Proxmox VE configuration lines
///     (VM and container), declared addresses of the card and running machines that already carry them.
/// </summary>
[TestFixture]
public sealed class NicLinkRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CardIps_WhenAVmWithCloudInit_ShouldTakeTheIpconfigOfTheSameNumber", CardIps_WhenAVmWithCloudInit_ShouldTakeTheIpconfigOfTheSameNumber),
            ("CardIps_WhenAContainer_ShouldTakeTheIpOfItsLineWithoutTheMask", CardIps_WhenAContainer_ShouldTakeTheIpOfItsLineWithoutTheMask),
            ("Conflicts_WhenARunningMachineDeclaresTheSameAddress_ShouldNameIt", Conflicts_WhenARunningMachineDeclaresTheSameAddress_ShouldNameIt),
            ("AllIps_ShouldGatherEveryCardAndCloudInitAddress", AllIps_ShouldGatherEveryCardAndCloudInitAddress),
            ("WithLink_WhenReconnectingAPluggedOutCard_ShouldWriteLinkDown0InPlaceAndKeepTheRestOfTheLine", WithLink_WhenReconnectingAPluggedOutCard_ShouldWriteLinkDown0InPlaceAndKeepTheRestOfTheLine),
            ("WithLink_WhenUnplugging_ShouldAppendLinkDown1AndKeepModelMacAndOptions", WithLink_WhenUnplugging_ShouldAppendLinkDown1AndKeepModelMacAndOptions),
            ("WithLink_WhenAContainerLine_ShouldKeepTheAddressAndHardwareAddress", WithLink_WhenAContainerLine_ShouldKeepTheAddressAndHardwareAddress),
            ("WithLink_WhenStrayBlanks_ShouldTrimThePartsAndNotDuplicateTheOption", WithLink_WhenStrayBlanks_ShouldTrimThePartsAndNotDuplicateTheOption),
            ("WithLink_WhenARestoredCopyHasNoMac_ShouldKeepTheBareModel", WithLink_WhenARestoredCopyHasNoMac_ShouldKeepTheBareModel),
            ("Conflicts_WhenTheCardHasNoFixedAddress_ShouldWarnOfNothing", Conflicts_WhenTheCardHasNoFixedAddress_ShouldWarnOfNothing),
            ("""IsLinkDown_ShouldReadLinkDownOfTheLine ("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,link_down=1", true)""", () => IsLinkDown_ShouldReadLinkDownOfTheLine("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,link_down=1", true)),
            ("""IsLinkDown_ShouldReadLinkDownOfTheLine ("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,link_down=0", false)""", () => IsLinkDown_ShouldReadLinkDownOfTheLine("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1,link_down=0", false)),
            ("""IsLinkDown_ShouldReadLinkDownOfTheLine ("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1", false)""", () => IsLinkDown_ShouldReadLinkDownOfTheLine("virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=1", false)),
            ("""IsLinkDown_ShouldReadLinkDownOfTheLine ("name=eth0,bridge=vmbr0,hwaddr=BC:24:11:AA:BB:CC,ip=10.0.0.5/24,type=veth,link_down=true", true)""", () => IsLinkDown_ShouldReadLinkDownOfTheLine("name=eth0,bridge=vmbr0,hwaddr=BC:24:11:AA:BB:CC,ip=10.0.0.5/24,type=veth,link_down=true", true)),
            ("""IsLinkDown_ShouldReadLinkDownOfTheLine ("virtio,bridge=vmbr0,link_down=1", true)""", () => IsLinkDown_ShouldReadLinkDownOfTheLine("virtio,bridge=vmbr0,link_down=1", true)),
            ("""IsLinkDown_ShouldReadLinkDownOfTheLine ("", false)""", () => IsLinkDown_ShouldReadLinkDownOfTheLine("", false)));

        void CardIps_WhenAVmWithCloudInit_ShouldTakeTheIpconfigOfTheSameNumber()
        {
            var config = new Dictionary<string, string>
            {
                ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0,link_down=1",
                ["net1"] = "virtio=BC:24:11:00:00:02,bridge=vmbr1",
                ["ipconfig0"] = "ip=10.30.0.12/24,gw=10.30.0.254",
                ["ipconfig1"] = "ip=dhcp,ip6=auto"
            };

            Assert.Multiple(() =>
            {
                Assert.That(NicLinkRules.CardIps(config, "net0"), Is.EqualTo(new[] { "10.30.0.12" }));
                Assert.That(NicLinkRules.CardIps(config, "net1"), Is.Empty);
            });
        }

        void CardIps_WhenAContainer_ShouldTakeTheIpOfItsLineWithoutTheMask()
        {
            var config = new Dictionary<string, string>
            {
                ["net0"] = "name=eth0,bridge=vmbr0,gw=10.0.0.1,hwaddr=BC:24:11:AA:BB:CC,ip=10.0.0.5/24,type=veth",
                ["net1"] = "name=eth1,bridge=vmbr1,ip=dhcp,type=veth"
            };

            Assert.Multiple(() =>
            {
                Assert.That(NicLinkRules.CardIps(config, "net0"), Is.EqualTo(new[] { "10.0.0.5" }));
                Assert.That(NicLinkRules.CardIps(config, "net1"), Is.Empty, "dhcp n'est pas une adresse");
            });
        }

        void Conflicts_WhenARunningMachineDeclaresTheSameAddress_ShouldNameIt()
        {
            var original = new Dictionary<string, string> { ["ipconfig0"] = "ip=10.30.0.12/24,gw=10.30.0.254", ["net0"] = "virtio=BC:24:11:00:00:09,bridge=vmbr0" };
            var other = new Dictionary<string, string> { ["ipconfig0"] = "ip=10.30.0.40/24" };
            var copy = new Dictionary<string, string> { ["ipconfig0"] = "ip=10.30.0.12/24,gw=10.30.0.254", ["net0"] = "virtio,bridge=vmbr0,link_down=1" };

            var conflicts = NicLinkRules.Conflicts(NicLinkRules.CardIps(copy, "net0"),
                [(150, "autre", null, NicLinkRules.AllIps(other)), (104, "compta", "clientA", NicLinkRules.AllIps(original))]);

            Assert.That(conflicts.Select(c => (c.VmId, c.Name, c.Pool)), Is.EqualTo(new[] { (104, "compta", "clientA") }));
        }

        void AllIps_ShouldGatherEveryCardAndCloudInitAddress() =>
            Assert.That(NicLinkRules.AllIps(new Dictionary<string, string>
            {
                ["name"] = "ip=ceci-n-est-pas-une-carte", ["net1"] = "name=eth1,bridge=vmbr1,ip=192.168.1.9/24", ["net0"] = "name=eth0,bridge=vmbr0,ip=10.0.0.5/24,ip6=fd00::5/64",
                ["ipconfig0"] = "ip=10.0.0.5/24"
            }), Is.EqualTo(new[] { "10.0.0.5", "fd00::5", "192.168.1.9" }));

        void WithLink_WhenReconnectingAPluggedOutCard_ShouldWriteLinkDown0InPlaceAndKeepTheRestOfTheLine() =>
            Assert.That(NicLinkRules.WithLink("virtio=BC:24:11:00:00:01,bridge=vmbr0,link_down=1,tag=20,firewall=1", connected: true),
                Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,link_down=0,tag=20,firewall=1"));

        void WithLink_WhenUnplugging_ShouldAppendLinkDown1AndKeepModelMacAndOptions() =>
            Assert.That(NicLinkRules.WithLink("e1000=BC:24:11:00:00:02,bridge=vnet1,firewall=1,mtu=1500", connected: false),
                Is.EqualTo("e1000=BC:24:11:00:00:02,bridge=vnet1,firewall=1,mtu=1500,link_down=1"));

        void WithLink_WhenAContainerLine_ShouldKeepTheAddressAndHardwareAddress() =>
            Assert.That(NicLinkRules.WithLink("name=eth0,bridge=vmbr0,gw=10.0.0.1,hwaddr=BC:24:11:AA:BB:CC,ip=10.0.0.5/24,type=veth", connected: false),
                Is.EqualTo("name=eth0,bridge=vmbr0,gw=10.0.0.1,hwaddr=BC:24:11:AA:BB:CC,ip=10.0.0.5/24,type=veth,link_down=1"));

        void WithLink_WhenStrayBlanks_ShouldTrimThePartsAndNotDuplicateTheOption() =>
            Assert.That(NicLinkRules.WithLink(" virtio=BC:24:11:00:00:01 , bridge=vmbr0 ,link_down=0 ", connected: false),
                Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,link_down=1"));

        void WithLink_WhenARestoredCopyHasNoMac_ShouldKeepTheBareModel() =>
            Assert.That(NicLinkRules.WithLink("virtio,bridge=vmbr0,firewall=1,link_down=1", connected: true), Is.EqualTo("virtio,bridge=vmbr0,firewall=1,link_down=0"));

        void Conflicts_WhenTheCardHasNoFixedAddress_ShouldWarnOfNothing() =>
            Assert.That(NicLinkRules.Conflicts([], [(104, "compta", null, ["10.30.0.12"])]), Is.Empty);

        void IsLinkDown_ShouldReadLinkDownOfTheLine(string line, bool expected) => Assert.That(NicLinkRules.IsLinkDown(line), Is.EqualTo(expected));
    }
}
