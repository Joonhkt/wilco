using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Alignment of node network names: majority, exclusions (management, corosync, VLAN, SDN, bond, name taken), affected VMs, revalidation.</summary>
[TestFixture]
public sealed class NetworkAlignmentRulesTests
{
    private static readonly IReadOnlySet<string> _None = new HashSet<string>();

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    /// <summary>Typical node: vmbr0 (management, bond0 on eno1 eno2, gateway) and a bridge on eno3 with the given name.</summary>
    private static AlignmentNode Node(string node, string storageBridge, string extra = "", string? address = null) => new(node, Json($$"""
        [
          { "iface": "eno1", "type": "eth" }, { "iface": "eno2", "type": "eth" }, { "iface": "eno3", "type": "eth" },
          { "iface": "bond0", "type": "bond", "slaves": "eno1 eno2" },
          { "iface": "vmbr0", "type": "bridge", "bridge_ports": "bond0", "cidr": "10.0.0.{{node[^1]}}/24", "gateway": "10.0.0.1" },
          { "iface": "{{storageBridge}}", "type": "bridge", "bridge_ports": "eno3", "cidr": "{{address ?? $"10.0.99.{node[^1]}/24"}}", "mtu": 9000, "comments": "Ceph\n" }
          {{extra}}
        ]
        """), new HashSet<string>([$"10.0.0.{node[^1]}"]));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Validate_WhenAPickIsExcludedUnknownOrTaken_ShouldRefuseEverything", Validate_WhenAPickIsExcludedUnknownOrTaken_ShouldRefuseEverything),
            ("WithGuests_WhenGuestsUseTheOldBridge_ShouldListThemWithTheirCards", WithGuests_WhenGuestsUseTheOldBridge_ShouldListThemWithTheirCards),
            ("Propose_WhenTheTargetIsAVnetName_ShouldExcludeItAsTaken", Propose_WhenTheTargetIsAVnetName_ShouldExcludeItAsTaken),
            ("Propose_WhenTheManagementBridgeDiffers_ShouldNeverTouchIt", Propose_WhenTheManagementBridgeDiffers_ShouldNeverTouchIt),
            ("Propose_WhenTheCorosyncAddressIsIpv6_ShouldExcludeTheBridgeAsManagement", Propose_WhenTheCorosyncAddressIsIpv6_ShouldExcludeTheBridgeAsManagement),
            ("CreateForm_WhenTheOldBridgeHasSettings_ShouldCopyThemUnderTheNewName", CreateForm_WhenTheOldBridgeHasSettings_ShouldCopyThemUnderTheNewName),
            ("Propose_WhenSdnOrAVlanDependsOnTheBridge_ShouldExcludeIt", Propose_WhenSdnOrAVlanDependsOnTheBridge_ShouldExcludeIt),
            ("Propose_WhenABridgeHasNoPort_ShouldCompareItsNetwork", Propose_WhenABridgeHasNoPort_ShouldCompareItsNetwork),
            ("Propose_WhenTheBridgeCarriesTheCorosyncAddress_ShouldExcludeItAsManagement", Propose_WhenTheBridgeCarriesTheCorosyncAddress_ShouldExcludeItAsManagement),
            ("Propose_WhenTheNodeHasPendingChanges_ShouldExcludeItsBridges", Propose_WhenTheNodeHasPendingChanges_ShouldExcludeItsBridges),
            ("Propose_WhenTheTargetNameIsTakenOnTheNode_ShouldExcludeIt", Propose_WhenTheTargetNameIsTakenOnTheNode_ShouldExcludeIt),
            ("AccessAddresses_WhenClusterAndCorosyncAreRead_ShouldKeepTheNodeAddresses", AccessAddresses_WhenClusterAndCorosyncAreRead_ShouldKeepTheNodeAddresses),
            ("AccessAddresses_WhenCorosyncUsesLinkKeysOrHostNames_ShouldStillProtectTheBridges", AccessAddresses_WhenCorosyncUsesLinkKeysOrHostNames_ShouldStillProtectTheBridges),
            ("Propose_WhenOneNodeNamesTheSameRoleDifferently_ShouldTargetTheMajorityName", Propose_WhenOneNodeNamesTheSameRoleDifferently_ShouldTargetTheMajorityName),
            ("Propose_WhenTheBridgeCarriesAnAddress_ShouldReportItForTheWarning", Propose_WhenTheBridgeCarriesAnAddress_ShouldReportItForTheWarning),
            ("Rewrite_WhenTheCardUsesTheOldBridge_ShouldOnlyChangeTheBridge", Rewrite_WhenTheCardUsesTheOldBridge_ShouldOnlyChangeTheBridge));

        void Validate_WhenAPickIsExcludedUnknownOrTaken_ShouldRefuseEverything()
        {
            var proposal = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), Node("pve3", "vmbr7")], _None);

            var ok = NetworkAlignmentRules.Validate(proposal, [new NetworkAlignmentPick("pve3", "vmbr7", " vmbr2 ")]);
            var taken = NetworkAlignmentRules.Validate(proposal, [new NetworkAlignmentPick("pve3", "vmbr7", "vmbr0")]);
            var unknown = NetworkAlignmentRules.Validate(proposal, [new NetworkAlignmentPick("pve2", "vmbr1", "vmbr2")]);
            var invalid = NetworkAlignmentRules.Validate(proposal, [new NetworkAlignmentPick("pve3", "vmbr7", "9 bad")]);

            Assert.Multiple(() =>
            {
                Assert.That(ok.Accepted.Single().To, Is.EqualTo("vmbr2"), "nom édité, revalidé");
                Assert.That((taken.Accepted.Count, taken.Refusals.Count), Is.EqualTo((0, 1)));
                Assert.That((unknown.Accepted.Count, unknown.Refusals.Count), Is.EqualTo((0, 1)));
                Assert.That((invalid.Accepted.Count, invalid.Refusals.Count), Is.EqualTo((0, 1)));
                Assert.That(NetworkAlignmentRules.Validate(proposal, []).Refusals, Has.Count.EqualTo(1));
            });
        }

        void WithGuests_WhenGuestsUseTheOldBridge_ShouldListThemWithTheirCards()
        {
            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), Node("pve3", "vmbr7")], _None);
            AlignmentGuest[] guests =
            [
                new("pve3", 101, "web", GuestType.Qemu, true, new Dictionary<string, string> { ["net0"] = "virtio=AA,bridge=vmbr0", ["net1"] = "virtio=BB,bridge=vmbr7,tag=20" }),
                new("pve3", 102, "db", GuestType.Lxc, false, new Dictionary<string, string> { ["net0"] = "name=eth0,bridge=vmbr0" }),
                new("pve1", 103, "other", GuestType.Qemu, false, new Dictionary<string, string> { ["net0"] = "virtio=CC,bridge=vmbr7" })
            ];

            var guest = NetworkAlignmentRules.WithGuests(changes, guests).Single().Guests.Single();

            Assert.That((guest.VmId, guest.Running, string.Join(',', guest.Keys)), Is.EqualTo((101, true, "net1")));
        }

        void Propose_WhenTheTargetIsAVnetName_ShouldExcludeItAsTaken()
        {
            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), Node("pve3", "vmbr7")], _None,
                new HashSet<string>(["vmbr1"]));

            Assert.Multiple(() =>
            {
                Assert.That(changes.Single().Excluded, Is.EqualTo(AlignmentExclusion.NameTaken));
                Assert.That(changes.Single().Taken, Does.Contain("vmbr1"), "refusé aussi pour un nom édité");
            });
        }

        void Propose_WhenTheManagementBridgeDiffers_ShouldNeverTouchIt()
        {
            var odd = new AlignmentNode("pve3", Json("""
                [ { "iface": "bond0", "type": "bond", "slaves": "eno1 eno2" },
                  { "iface": "vmbr9", "type": "bridge", "bridge_ports": "bond0", "cidr": "10.0.0.3/24", "gateway": "10.0.0.1" } ]
                """), new HashSet<string>(["10.0.0.3"]));

            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), odd], _None);

            Assert.That(changes.Select(c => (c.From, c.To, c.Excluded)), Is.EqualTo(new[] { ("vmbr9", "vmbr0", (AlignmentExclusion?)AlignmentExclusion.Management) }));
        }

        void Propose_WhenTheCorosyncAddressIsIpv6_ShouldExcludeTheBridgeAsManagement()
        {
            const string Extra = """, { "iface": "vmbr6", "type": "bridge", "bridge_ports": "eno4" }""";
            var v6 = Node("pve3", "vmbr7", """, { "iface": "vmbr8", "type": "bridge", "bridge_ports": "eno4", "address6": "fd00:0:0::3", "cidr6": "fd00::3/64" }""")
                with { AccessAddresses = new HashSet<string>(["10.0.0.3", "FD00::3"]) };

            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1", Extra), Node("pve2", "vmbr1", Extra), v6], _None);

            Assert.That(changes.Single(c => c.From == "vmbr8").Excluded, Is.EqualTo(AlignmentExclusion.Management), "corosync en IPv6, sans gateway6");
        }

        void CreateForm_WhenTheOldBridgeHasSettings_ShouldCopyThemUnderTheNewName()
        {
            var form = NetworkAlignmentRules.CreateForm(Node("pve3", "vmbr7").Network, "vmbr7", "vmbr1").ToDictionary(kv => kv.Key, kv => kv.Value);

            Assert.That(form, Is.EquivalentTo(new Dictionary<string, string?>
            {
                ["iface"] = "vmbr1", ["type"] = "bridge", ["bridge_ports"] = "eno3", ["cidr"] = "10.0.99.3/24", ["mtu"] = "9000", ["comments"] = "Ceph"
            }));
        }

        void Propose_WhenSdnOrAVlanDependsOnTheBridge_ShouldExcludeIt()
        {
            var nodes = new[] { Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), Node("pve3", "vmbr7", """, { "iface": "vmbr7.30", "type": "vlan" }""") };

            var vlan = NetworkAlignmentRules.Propose(nodes, _None).Single();
            var sdn = NetworkAlignmentRules.Propose([nodes[0], nodes[1], Node("pve3", "vmbr7")], new HashSet<string>(["vmbr7"])).Single();

            Assert.That((vlan.Excluded, sdn.Excluded), Is.EqualTo(((AlignmentExclusion?)AlignmentExclusion.Dependents, (AlignmentExclusion?)AlignmentExclusion.Sdn)));
        }

        void Propose_WhenABridgeHasNoPort_ShouldCompareItsNetwork()
        {
            static AlignmentNode Internal(string node, string name) =>
                new(node, Json($$"""[ { "iface": "{{name}}", "type": "bridge", "cidr": "172.16.0.{{node[^1]}}/24" } ]"""), new HashSet<string>());

            var changes = NetworkAlignmentRules.Propose([Internal("pve1", "vmbr5"), Internal("pve2", "vmbr5"), Internal("pve3", "nat0")], _None);

            Assert.That(changes.Select(c => (c.Node, c.From, c.To)), Is.EqualTo(new[] { ("pve3", "nat0", "vmbr5") }));
        }

        void Propose_WhenTheBridgeCarriesTheCorosyncAddress_ShouldExcludeItAsManagement()
        {
            var corosync = Node("pve3", "vmbr7") with { AccessAddresses = new HashSet<string>(["10.0.0.3", "10.0.99.3"]) };

            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), corosync], _None);

            Assert.That(changes.Single().Excluded, Is.EqualTo(AlignmentExclusion.Management));
        }

        void Propose_WhenTheNodeHasPendingChanges_ShouldExcludeItsBridges()
        {
            var pending = Node("pve3", "vmbr7") with { Pending = true };

            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), pending], _None);

            Assert.That(changes.Single().Excluded, Is.EqualTo(AlignmentExclusion.Pending));
        }

        void Propose_WhenTheTargetNameIsTakenOnTheNode_ShouldExcludeIt()
        {
            var taken = Node("pve3", "vmbr7", """, { "iface": "vmbr1", "type": "bridge", "cidr": "192.168.5.1/24" }""");

            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), taken], _None);

            Assert.That(changes.Single(c => c.From == "vmbr7").Excluded, Is.EqualTo(AlignmentExclusion.NameTaken));
        }

        void AccessAddresses_WhenClusterAndCorosyncAreRead_ShouldKeepTheNodeAddresses()
        {
            var status = Json("""[ { "type": "node", "name": "pve1", "ip": "10.0.0.1" }, { "type": "node", "name": "pve2", "ip": "10.0.0.2" } ]""");
            var corosync = Json("""[ { "name": "pve1", "ring0_addr": "10.0.0.1", "ring1_addr": "10.9.0.1" } ]""");

            Assert.That(NetworkAlignmentRules.AccessAddresses("pve1", status, corosync), Is.EquivalentTo(new[] { "10.0.0.1", "10.9.0.1" }));
        }

        void AccessAddresses_WhenCorosyncUsesLinkKeysOrHostNames_ShouldStillProtectTheBridges()
        {
            var status = Json("""[ { "type": "node", "name": "pve1", "ip": "10.0.0.1" } ]""");
            var corosync = Json("""[ { "name": "pve1", "link0_addr": "10.0.0.1", "link1_addr": "10.9.0.1", "ring2_addr": "pve1-coro" } ]""");

            Assert.That(NetworkAlignmentRules.AccessAddresses("pve1", status, corosync),
                Is.EquivalentTo(new[] { "10.0.0.1", "10.9.0.1", NetworkAlignmentRules.UnknownAccess }));
        }

        void Propose_WhenOneNodeNamesTheSameRoleDifferently_ShouldTargetTheMajorityName()
        {
            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), Node("pve3", "vmbr7")], _None);

            Assert.That(changes.Select(c => (c.Node, c.From, c.To, c.Excluded)), Is.EqualTo(new[] { ("pve3", "vmbr7", "vmbr1", (AlignmentExclusion?)null) }));
        }

        void Propose_WhenTheBridgeCarriesAnAddress_ShouldReportItForTheWarning()
        {
            var changes = NetworkAlignmentRules.Propose([Node("pve1", "vmbr1"), Node("pve2", "vmbr1"), Node("pve3", "vmbr7")], _None);

            Assert.That(changes.Single().Addresses, Is.EqualTo(new[] { "10.0.99.3" }), "réseau Ceph coupé un instant");
        }

        void Rewrite_WhenTheCardUsesTheOldBridge_ShouldOnlyChangeTheBridge() =>
            Assert.That(NetworkAlignmentRules.Rewrite("virtio=BB:24,bridge=vmbr7,tag=20,firewall=1", "vmbr7", "vmbr1"),
                Is.EqualTo("virtio=BB:24,bridge=vmbr1,tag=20,firewall=1"));
    }
}
