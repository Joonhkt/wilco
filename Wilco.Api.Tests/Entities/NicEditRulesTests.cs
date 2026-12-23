using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Editing or removing a network card of a VM or container: netN line rebuilt, MAC, rate, MTU, removal.</summary>
[TestFixture]
public sealed class NicEditRulesTests
{
    private static UpdateNetworkRequest Req(string bridge = "vmbr0", int? tag = null, string model = "", string? mac = null, int? rate = null, int? mtu = null, bool firewall = false) =>
        new() { Bridge = bridge, VlanTag = tag, Model = model, Mac = mac, RateMbps = rate, Mtu = mtu, Firewall = firewall };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("IsKey_ShouldAcceptOnlyNet0ToNet31", IsKey_ShouldAcceptOnlyNet0ToNet31),
            ("Value_WhenAVmChangesModelAndMac_ShouldReplaceTheFirstOptionAndKeepTheOthers", Value_WhenAVmChangesModelAndMac_ShouldReplaceTheFirstOptionAndKeepTheOthers),
            ("Value_WhenNothingNewIsGiven_ShouldKeepTheModelAndTheMacAndUnknownOptions", Value_WhenNothingNewIsGiven_ShouldKeepTheModelAndTheMacAndUnknownOptions),
            ("Value_WhenRateAndMtuAreCleared_ShouldDropThem", Value_WhenRateAndMtuAreCleared_ShouldDropThem),
            ("Value_WhenTheModelIsNotVirtio_ShouldNotWriteTheMtu", Value_WhenTheModelIsNotVirtio_ShouldNotWriteTheMtu),
            ("Value_WhenAContainerCardChanges_ShouldKeepItsNameAndAddress", Value_WhenAContainerCardChanges_ShouldKeepItsNameAndAddress),
            ("DeleteList_WhenTheVmHasACloudInitLine_ShouldDeleteItWithTheCard", DeleteList_WhenTheVmHasACloudInitLine_ShouldDeleteItWithTheCard),
            ("UpdateNetwork_ShouldRefuseABadMacRateMtuOrModel", UpdateNetwork_ShouldRefuseABadMacRateMtuOrModel),
            ("ParseNetwork_ShouldReadRateAndMtu", ParseNetwork_ShouldReadRateAndMtu),
            ("WithoutFirewall_WhenCardsLackFirewall_ShouldListThemInOrder", WithoutFirewall_WhenCardsLackFirewall_ShouldListThemInOrder),
            ("WithFirewall_ShouldTickItAndKeepTheOtherOptions", WithFirewall_ShouldTickItAndKeepTheOtherOptions),
            ("CardWithMac_WhenAnotherCardOrMachineCarriesTheAddress_ShouldFindItWithoutCase", CardWithMac_WhenAnotherCardOrMachineCarriesTheAddress_ShouldFindItWithoutCase),
            ("ChangesMac_WhenTheAddressIsAlreadyTheCardsOwn_ShouldBeFalse", ChangesMac_WhenTheAddressIsAlreadyTheCardsOwn_ShouldBeFalse));

        // The same MAC on two machines was accepted without a word; refused (the other machine named), unless the card already had it.
        void CardWithMac_WhenAnotherCardOrMachineCarriesTheAddress_ShouldFindItWithoutCase()
        {
            var config = new Dictionary<string, string>
            {
                ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0", ["net1"] = "e1000=BC:24:11:00:00:02,bridge=vmbr1", ["name"] = "BC:24:11:00:00:03"
            };
            Assert.Multiple(() =>
            {
                Assert.That(NicEditRules.CardWithMac(config, "bc:24:11:00:00:02"), Is.EqualTo("net1"));
                Assert.That(NicEditRules.CardWithMac(config, "BC:24:11:00:00:02", "net1"), Is.Null, "la carte elle-même ne compte pas");
                Assert.That(NicEditRules.CardWithMac(config, "BC:24:11:00:00:03"), Is.Null, "seules les cartes netN comptent");
                Assert.That(NicEditRules.CardWithMac(config, ""), Is.Null);
                Assert.That(NicEditRules.CardWithMac(new Dictionary<string, string> { ["net0"] = "name=eth0,hwaddr=BC:24:11:AA:00:01,bridge=vmbr0" }, "BC:24:11:AA:00:01"), Is.EqualTo("net0"), "conteneur : hwaddr");
            });
        }

        void ChangesMac_WhenTheAddressIsAlreadyTheCardsOwn_ShouldBeFalse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicEditRules.ChangesMac("virtio=BC:24:11:00:00:01,bridge=vmbr0", "bc:24:11:00:00:01"), Is.False);
                Assert.That(NicEditRules.ChangesMac("virtio=BC:24:11:00:00:01,bridge=vmbr0", "BC:24:11:00:00:09"), Is.True);
                Assert.That(NicEditRules.ChangesMac("virtio=BC:24:11:00:00:01,bridge=vmbr0", null), Is.False, "sans MAC saisie : gardée");
            });
        }

        // A profile set on a VM whose card does not have "firewall=1" filters nothing; the dialog says so and ticks it.
        void WithoutFirewall_WhenCardsLackFirewall_ShouldListThemInOrder()
        {
            var config = new Dictionary<string, string>
            {
                ["net10"] = "virtio=BC:24:11:00:00:0A,bridge=vmbr0", ["net0"] = "virtio=BC:24:11:00:00:01,bridge=vmbr0,firewall=0",
                ["net1"] = "virtio=BC:24:11:00:00:02,bridge=vmbr0,firewall=1", ["scsi0"] = "ceph:vm-1-disk-0", ["ipconfig0"] = "ip=dhcp"
            };
            Assert.That(NicEditRules.WithoutFirewall(config).Select(p => p.Key), Is.EqualTo(new[] { "net0", "net10" }));
        }

        void WithFirewall_ShouldTickItAndKeepTheOtherOptions()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicEditRules.WithFirewall("virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20"), Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20,firewall=1"));
                Assert.That(NicEditRules.WithFirewall("virtio=BC:24:11:00:00:01,firewall=0,bridge=vmbr0"), Is.EqualTo("virtio=BC:24:11:00:00:01,firewall=1,bridge=vmbr0"));
                Assert.That(NicEditRules.WithFirewall("name=eth0,bridge=vmbr0,ip=dhcp"), Is.EqualTo("name=eth0,bridge=vmbr0,ip=dhcp,firewall=1"));
            });
        }

        void IsKey_ShouldAcceptOnlyNet0ToNet31()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicEditRules.IsKey("net0"), Is.True);
                Assert.That(NicEditRules.IsKey("net31"), Is.True);
                Assert.That(NicEditRules.IsKey("net32"), Is.False);
                Assert.That(NicEditRules.IsKey("net01"), Is.False);
                Assert.That(NicEditRules.IsKey("net"), Is.False);
                Assert.That(NicEditRules.IsKey("scsi0"), Is.False);
                Assert.That(NicEditRules.IsKey("net1;delete"), Is.False);
            });
        }

        void Value_WhenAVmChangesModelAndMac_ShouldReplaceTheFirstOptionAndKeepTheOthers() =>
            Assert.That(NicEditRules.Value(GuestType.Qemu, "virtio=BC:24:11:00:00:01,bridge=vmbr0,tag=20", Req("vnet20", null, "e1000", "02:00:00:aa:bb:cc")),
                Is.EqualTo("e1000=02:00:00:AA:BB:CC,bridge=vnet20"));

        void Value_WhenNothingNewIsGiven_ShouldKeepTheModelAndTheMacAndUnknownOptions() =>
            Assert.That(NicEditRules.Value(GuestType.Qemu, "virtio=BC:24:11:00:00:01,bridge=vmbr0,link_down=1,queues=4", Req("vmbr0", 30, firewall: true)),
                Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0,link_down=1,queues=4,tag=30,firewall=1"));

        void Value_WhenRateAndMtuAreCleared_ShouldDropThem() =>
            Assert.That(NicEditRules.Value(GuestType.Qemu, "virtio=BC:24:11:00:00:01,bridge=vmbr0,rate=50,mtu=9000", Req()), Is.EqualTo("virtio=BC:24:11:00:00:01,bridge=vmbr0"));

        void Value_WhenTheModelIsNotVirtio_ShouldNotWriteTheMtu() =>
            Assert.That(NicEditRules.Value(GuestType.Qemu, "virtio=BC:24:11:00:00:01,bridge=vmbr0", Req(model: "e1000", rate: 20, mtu: 1500)),
                Is.EqualTo("e1000=BC:24:11:00:00:01,bridge=vmbr0,rate=20"));

        void Value_WhenAContainerCardChanges_ShouldKeepItsNameAndAddress() =>
            Assert.That(NicEditRules.Value(GuestType.Lxc, "name=eth0,bridge=vmbr0,hwaddr=BC:24:11:00:00:02,ip=10.0.0.5/24,gw=10.0.0.1,type=veth", Req("vmbr1", 10, rate: 5, mtu: 1400)),
                Is.EqualTo("name=eth0,bridge=vmbr1,hwaddr=BC:24:11:00:00:02,ip=10.0.0.5/24,gw=10.0.0.1,type=veth,tag=10,rate=5,mtu=1400"));

        void DeleteList_WhenTheVmHasACloudInitLine_ShouldDeleteItWithTheCard()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NicEditRules.DeleteList("net1", ["net0", "net1", "ipconfig1", "ipconfig0"]), Is.EqualTo("net1,ipconfig1"));
                Assert.That(NicEditRules.DeleteList("net2", ["net0", "ipconfig0"]), Is.EqualTo("net2"));
            });
        }

        void UpdateNetwork_ShouldRefuseABadMacRateMtuOrModel()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(mac: "01:00:5e:00:00:01"), GuestType.Qemu), Is.EqualTo(Messages.Validation_NetMac), "multicast");
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(mac: "zz:00:00:00:00:01"), GuestType.Qemu), Is.EqualTo(Messages.Validation_NetMac));
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(mac: "02:00:00:00:00:01"), GuestType.Lxc), Is.EqualTo(Messages.Validation_NetMac), "MAC d'un conteneur : non");
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(rate: 0), GuestType.Qemu), Is.Not.Null);
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(mtu: 100), GuestType.Qemu), Is.Not.Null);
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(mtu: 70000), GuestType.Qemu), Is.Not.Null);
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(model: "ne2k"), GuestType.Qemu), Is.EqualTo(Messages.Validation_NetModel));
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(bridge: "vm br"), GuestType.Qemu), Is.EqualTo(Messages.Validation_Bridge));
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(tag: 5000), GuestType.Qemu), Is.EqualTo(Messages.Validation_Vlan));
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(mac: "02:00:00:00:00:01", rate: 100, mtu: 1, model: "e1000e"), GuestType.Qemu), Is.Null);
                Assert.That(ProxmoxValidator.UpdateNetwork(Req(mtu: 9000), GuestType.Lxc), Is.Null);
            });
        }

        void ParseNetwork_ShouldReadRateAndMtu()
        {
            var nic = GuestConfigParser.ParseNetwork(GuestType.Qemu, "net0", "virtio=BC:24:11:00:00:01,bridge=vmbr0,rate=12.5,mtu=9000");
            Assert.Multiple(() =>
            {
                Assert.That(nic.RateMbps, Is.EqualTo(13));
                Assert.That(nic.Mtu, Is.EqualTo(9000));
                Assert.That(GuestConfigParser.ParseNetwork(GuestType.Qemu, "net0", "virtio=BC:24:11:00:00:01,bridge=vmbr0").RateMbps, Is.Null);
            });
        }
    }

    [Test]
    public void RateDecimalNEstPasReecritSiInchange()
    {
        var current = "virtio=BC:24:11:00:00:01,bridge=vmbr0,rate=12.5";
        // The form shows 13 (12.5 rounded): sending it back unchanged does not rewrite the limit.
        Assert.Multiple(() =>
        {
            Assert.That(NicEditRules.Value(GuestType.Qemu, current, Req(rate: 13, mtu: 1500)), Does.Contain("rate=12.5").And.Not.Contain("rate=13"));
            Assert.That(NicEditRules.Value(GuestType.Qemu, current, Req(rate: 20)), Does.Contain("rate=20").And.Not.Contain("12.5"));
            Assert.That(NicEditRules.Value(GuestType.Qemu, current, Req(rate: null)), Does.Not.Contain("rate="));
        });
    }

    [Test]
    public void ModeleHorsListeGardeLaMacALaModification()
    {
        var current = "e1000-82545em=BC:24:11:00:00:01,bridge=vmbr0";
        var line = NicEditRules.Value(GuestType.Qemu, current, Req(tag: 30));
        Assert.That(line, Is.EqualTo("e1000-82545em=BC:24:11:00:00:01,bridge=vmbr0,tag=30"));
    }
}
