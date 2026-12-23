using System.Text.Json;
using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Reads of the Network report, in the real format of Proxmox VE and PBS.</summary>
[TestFixture]
public sealed class NetworkParsersTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PendingVnets_ShouldFlagTheNewVnetsDropTheDeletedOnesAndKeepTheValuesToApply", PendingVnets_ShouldFlagTheNewVnetsDropTheDeletedOnesAndKeepTheValuesToApply),
            ("Rules_ShouldReadEachRuleInPositionOrder", Rules_ShouldReadEachRuleInPositionOrder),
            ("VnetsAndRemotes_ShouldReadTagsAliasesAndHosts", VnetsAndRemotes_ShouldReadTagsAliasesAndHosts),
            ("SubnetsAndZones_ShouldReadNetworksGatewaysAndBridges", SubnetsAndZones_ShouldReadNetworksGatewaysAndBridges),
            ("Network_WhenReadFromAPbs_ShouldUseTheNameFieldAndSkipLoopback", Network_WhenReadFromAPbs_ShouldUseTheNameFieldAndSkipLoopback),
            ("DeclaredGateways_ShouldReadCloudInitAndContainerCards", DeclaredGateways_ShouldReadCloudInitAndContainerCards),
            ("CloudInitIps_ShouldKeepFixedAddressesOnly", CloudInitIps_ShouldKeepFixedAddressesOnly),
            ("Options_ShouldReadEnableAndInputPolicy (\"\"\"{ \"enable\": 1, \"policy_in\": \"DROP\" }\"\"\", true, \"DROP\")", () => Options_ShouldReadEnableAndInputPolicy("""{ "enable": 1, "policy_in": "DROP" }""", true, "DROP")),
            ("Options_ShouldReadEnableAndInputPolicy (\"\"\"{ \"policy_in\": \"ACCEPT\" }\"\"\", false, \"ACCEPT\")", () => Options_ShouldReadEnableAndInputPolicy("""{ "policy_in": "ACCEPT" }""", false, "ACCEPT")),
            ("""Options_ShouldReadEnableAndInputPolicy ("[]", false, null)""", () => Options_ShouldReadEnableAndInputPolicy("[]", false, null)),
            ("MigrationNetwork_ShouldReadTheStringOrObjectForm (\"\"\"{ \"migration\": \"type=secure,network=10.0.199.0/24\" }\"\"\", \"10.0.199.0/24\")", () => MigrationNetwork_ShouldReadTheStringOrObjectForm("""{ "migration": "type=secure,network=10.0.199.0/24" }""", "10.0.199.0/24")),
            ("MigrationNetwork_ShouldReadTheStringOrObjectForm (\"\"\"{ \"migration\": { \"type\": \"insecure\", \"network\": \"10.0.198.0/24\" } }\"\"\", \"10.0.198.0/24\")", () => MigrationNetwork_ShouldReadTheStringOrObjectForm("""{ "migration": { "type": "insecure", "network": "10.0.198.0/24" } }""", "10.0.198.0/24")),
            ("MigrationNetwork_ShouldReadTheStringOrObjectForm (\"\"\"{ \"migration\": \"type=secure\" }\"\"\", null)", () => MigrationNetwork_ShouldReadTheStringOrObjectForm("""{ "migration": "type=secure" }""", null)),
            ("MigrationNetwork_ShouldReadTheStringOrObjectForm (\"\"\"{ \"keyboard\": \"fr\" }\"\"\", null)", () => MigrationNetwork_ShouldReadTheStringOrObjectForm("""{ "keyboard": "fr" }""", null)));

        void PendingVnets_ShouldFlagTheNewVnetsDropTheDeletedOnesAndKeepTheValuesToApply()
        {
            // Real format of GET /cluster/sdn/vnets?pending=1 (PVE::Network::SDN::pending_config).
            var vnets = NetworkParsers.PendingVnets(Json("""
                [
                  { "vnet": "vnet20", "type": "vnet", "zone": "vlans", "tag": 20, "alias": "dmz", "digest": "f00d" },
                  { "vnet": "vnet41", "type": "vnet", "state": "new", "pending": { "zone": "vlans", "tag": 41, "alias": "neuf" } },
                  { "vnet": "vnet30", "type": "vnet", "zone": "vlans", "tag": 30, "alias": "back", "state": "changed", "pending": { "alias": "arriere" } },
                  { "vnet": "vnet50", "type": "vnet", "zone": "vlans", "tag": 50, "state": "deleted", "pending": {} }
                ]
                """));

            Assert.Multiple(() =>
            {
                Assert.That(vnets.Select(v => v.Name), Is.EqualTo(new[] { "vnet20", "vnet41", "vnet30" }), "ordre de Proxmox ; supprimé en attente : retiré");
                Assert.That(vnets[0] is { Tag: 20, Alias: "dmz", Zone: "vlans", NotApplied: false }, Is.True);
                Assert.That(vnets[1] is { Tag: 41, Alias: "neuf", Zone: "vlans", NotApplied: true }, Is.True, "créé, pas encore appliqué");
                Assert.That(vnets[2] is { Tag: 30, Alias: "arriere", NotApplied: false }, Is.True, "modifié : son pont existe, valeurs à appliquer");
            });
        }

        void Rules_ShouldReadEachRuleInPositionOrder()
        {
            var rules = NetworkParsers.Rules(Json("""
                [ { "pos": 1, "type": "in", "action": "ACCEPT", "enable": 1, "macro": "SSH", "digest": "x" },
                  { "pos": 0, "type": "in", "action": "ACCEPT", "enable": 1, "source": "172.22.0.0/24", "dport": "8006", "proto": "tcp", "comment": "admin" },
                  { "pos": 2, "type": "group", "action": "web", "digest": "x" } ]
                """));

            Assert.Multiple(() =>
            {
                Assert.That(rules.Select(r => r.Pos), Is.EqualTo(new[] { 0, 1, 2 }));
                Assert.That(rules[0] is { Type: "in", Action: "ACCEPT", Enabled: true, Source: "172.22.0.0/24", Dport: "8006", Proto: "tcp", Comment: "admin" }, Is.True);
                Assert.That(rules[1].Macro, Is.EqualTo("SSH"));
                Assert.That(rules[2] is { Type: "group", Action: "web", Enabled: false }, Is.True, "« enable » absent : désactivée");
            });
        }

        void VnetsAndRemotes_ShouldReadTagsAliasesAndHosts()
        {
            var vnets = NetworkParsers.Vnets(Json("""[ { "vnet": "vnet20", "zone": "vlans", "tag": 20, "alias": "dmz" }, { "vnet": "vx", "zone": "evpn" } ]"""));
            var remotes = NetworkParsers.Remotes(Json("""[ { "name": "offsite", "host": "172.23.0.20", "port": 8017 }, { "name": "sans-hôte" } ]"""));

            Assert.Multiple(() =>
            {
                Assert.That(vnets[0] is { Name: "vnet20", Alias: "dmz", Tag: 20, Zone: "vlans" }, Is.True);
                Assert.That(vnets[1] is { Tag: null, Alias: null }, Is.True);
                Assert.That(remotes, Has.Count.EqualTo(1));
                Assert.That(remotes[0] is { Name: "offsite", Host: "172.23.0.20", Port: 8017 }, Is.True);
            });
        }

        void SubnetsAndZones_ShouldReadNetworksGatewaysAndBridges()
        {
            var subnets = NetworkParsers.Subnets("vnet20", Json("""[ { "subnet": "vlans-10.0.120.0-24", "cidr": "10.0.120.0/24", "gateway": "10.0.120.1", "type": "subnet" } ]"""));
            var zones = NetworkParsers.Zones(Json("""[ { "zone": "vlans", "type": "vlan", "bridge": "vmbr0" }, { "zone": "lab", "type": "simple" } ]"""));

            Assert.Multiple(() =>
            {
                Assert.That(subnets, Is.EqualTo(new[] { new NetworkVnetSubnet("vnet20", "10.0.120.0/24", "10.0.120.1") }));
                Assert.That(zones, Is.EqualTo(new[] { new NetworkSdnZone("vlans", "vlan", "vmbr0"), new NetworkSdnZone("lab", "simple", null) }));
            });
        }

        void Network_WhenReadFromAPbs_ShouldUseTheNameFieldAndSkipLoopback()
        {
            var interfaces = NodeParsers.Network(Json("""
                [ { "name": "lo", "type": "loopback", "active": true },
                  { "name": "eno1", "type": "eth", "method": "static", "cidr": "10.0.100.20/24", "gateway": "10.0.100.1", "active": true, "autostart": true } ]
                """));

            Assert.That(interfaces.Single() is { Name: "eno1", Cidr: "10.0.100.20/24", Gateway: "10.0.100.1", Active: true }, Is.True);
        }

        void DeclaredGateways_ShouldReadCloudInitAndContainerCards() =>
            Assert.That(NetworkParsers.DeclaredGateways(new Dictionary<string, string>
            {
                ["ipconfig0"] = "ip=10.30.0.5/24,gw=10.30.0.1", ["net0"] = "name=eth0,bridge=vmbr0,ip=10.0.120.50/24,gw=10.0.120.1",
                ["net1"] = "virtio=BC:24:11:00:00:01,bridge=vmbr1", ["netmask"] = "gw=1.2.3.4"
            }), Is.EqualTo(new[] { "10.30.0.1", "10.0.120.1" }));

        void CloudInitIps_ShouldKeepFixedAddressesOnly() =>
            Assert.That(NetworkParsers.CloudInitIps(new Dictionary<string, string>
            {
                ["ipconfig1"] = "ip=dhcp", ["ipconfig0"] = "ip=10.30.0.1/24,gw=10.30.0.254", ["ipconfig2"] = "ip6=auto", ["name"] = "pfsense"
            }), Is.EqualTo(new[] { "10.30.0.1" }));

        void Options_ShouldReadEnableAndInputPolicy(string json, bool enabled, string? policy) =>
            Assert.That(NetworkParsers.Options(Json(json)), Is.EqualTo((enabled, policy)));

        void MigrationNetwork_ShouldReadTheStringOrObjectForm(string json, string? expected) =>
            Assert.That(NetworkParsers.MigrationNetwork(Json(json)), Is.EqualTo(expected));
    }
}
