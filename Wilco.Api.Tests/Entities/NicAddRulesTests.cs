using Entities.Models;
using Entities.Services;
using Entities.Validation;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Add a network device" (VM page): first free netN, line of the new card (VM and container), shared validation.</summary>
[TestFixture]
public sealed class NicAddRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("NextKey_WhenNet0IsTaken_ShouldGiveNet1", NextKey_WhenNet0IsTaken_ShouldGiveNet1),
            ("NextKey_WhenThereIsAHole_ShouldFillTheFirstFreeNumber", NextKey_WhenThereIsAHole_ShouldFillTheFirstFreeNumber),
            ("NextKey_WhenAllThirtyTwoAreTaken_ShouldGiveNull", NextKey_WhenAllThirtyTwoAreTaken_ShouldGiveNull),
            ("Value_ForAVm_ShouldWriteTheModelBridgeFirewallAndTagWithoutMac", Value_ForAVm_ShouldWriteTheModelBridgeFirewallAndTagWithoutMac),
            ("Value_ForAVmWithoutOptions_ShouldBeVirtioOnTheBridgeOnly", Value_ForAVmWithoutOptions_ShouldBeVirtioOnTheBridgeOnly),
            ("Value_ForAContainer_ShouldNameTheInterfaceAndTakeDhcp", Value_ForAContainer_ShouldNameTheInterfaceAndTakeDhcp),
            ("LxcName_WhenTheNameOfTheKeyIsTaken_ShouldPickAFreeOne", LxcName_WhenTheNameOfTheKeyIsTaken_ShouldPickAFreeOne),
            ("LxcName_WhenFree_ShouldFollowTheKey", LxcName_WhenFree_ShouldFollowTheKey),
            ("""AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel ("vmbr0", null, "virtio", true)""", () => AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel("vmbr0", null, "virtio", true)),
            ("""AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel ("vmbr0", 4094, "vmxnet3", true)""", () => AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel("vmbr0", 4094, "vmxnet3", true)),
            ("""AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel ("vmbr0", 0, "virtio", false)""", () => AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel("vmbr0", 0, "virtio", false)),
            ("""AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel ("vmbr0", 4095, "virtio", false)""", () => AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel("vmbr0", 4095, "virtio", false)),
            ("""AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel ("vmbr0", null, "ne2k", false)""", () => AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel("vmbr0", null, "ne2k", false)),
            ("""AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel ("1bad", null, "virtio", false)""", () => AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel("1bad", null, "virtio", false)),
            ("""AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel ("", null, "virtio", false)""", () => AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel("", null, "virtio", false)),
            ("NextKey_WhenNoCard_ShouldGiveNet0", NextKey_WhenNoCard_ShouldGiveNet0));

        void NextKey_WhenNet0IsTaken_ShouldGiveNet1() =>
            Assert.That(NicAddRules.NextKey(["name", "net0", "scsi0"]), Is.EqualTo("net1"));

        void NextKey_WhenThereIsAHole_ShouldFillTheFirstFreeNumber() =>
            Assert.That(NicAddRules.NextKey(["net0", "net2", "net3"]), Is.EqualTo("net1"));

        void NextKey_WhenAllThirtyTwoAreTaken_ShouldGiveNull() =>
            Assert.That(NicAddRules.NextKey(Enumerable.Range(0, 32).Select(i => $"net{i}")), Is.Null);

        void Value_ForAVm_ShouldWriteTheModelBridgeFirewallAndTagWithoutMac() =>
            Assert.That(NicAddRules.Value(GuestType.Qemu, null, "vmbr1", 20, "e1000", true), Is.EqualTo("e1000,bridge=vmbr1,firewall=1,tag=20"));

        void Value_ForAVmWithoutOptions_ShouldBeVirtioOnTheBridgeOnly() =>
            Assert.That(NicAddRules.Value(GuestType.Qemu, null, "vmbr0", null, "", false), Is.EqualTo("virtio,bridge=vmbr0"));

        void Value_ForAContainer_ShouldNameTheInterfaceAndTakeDhcp() =>
            Assert.That(NicAddRules.Value(GuestType.Lxc, "eth1", "vmbr0", 30, "virtio", false), Is.EqualTo("name=eth1,bridge=vmbr0,tag=30,ip=dhcp"));

        void LxcName_WhenTheNameOfTheKeyIsTaken_ShouldPickAFreeOne() =>
            Assert.That(NicAddRules.LxcName("net1", ["name=eth1,bridge=vmbr0,ip=dhcp", "name=eth0,bridge=vmbr0"]), Is.EqualTo("eth2"));

        void LxcName_WhenFree_ShouldFollowTheKey() =>
            Assert.That(NicAddRules.LxcName("net1", ["name=eth0,bridge=vmbr0"]), Is.EqualTo("eth1"));

        void AddNetwork_ShouldAcceptOnlyAKnownBridgeVlanAndModel(string bridge, int? vlan, string model, bool valid) =>
            Assert.That(ProxmoxValidator.AddNetwork(new AddNetworkRequest { Bridge = bridge, VlanTag = vlan, Model = model }) is null, Is.EqualTo(valid));

        void NextKey_WhenNoCard_ShouldGiveNet0() => Assert.That(NicAddRules.NextKey(["name", "cores"]), Is.EqualTo("net0"));
    }
}
