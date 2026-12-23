using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Client network" block: addresses read from the variables of its Semaphore environment, domain, DNS pointing; Ansible log.</summary>
[TestFixture]
public sealed class ClientNetworkRulesTests
{
    private const string Vars = """
        {
          "public_ips": "203.0.113.10, 203.0.113.11",
          "nat_rules": [ { "public": "203.0.113.10:443", "private": "172.17.0.11:443", "comment": "wilco en HTTPS" } ],
          "whitelist": [ "198.51.100.0/28", { "ip": "192.0.2.50", "comment": "Siège" } ],
          "vpn_peers": [ { "peer": "198.51.100.100", "networks": [ "10.40.0.0/24" ], "comment": "Pare-feu" } ],
          "app_url": "https://app.acme.example:8443/app",
          "contacts": [ "Marie Durand", "it@acme.example" ],
          "vlan": 200
        }
        """;

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Entries_ShouldReadTextListsObjectsNatRulesAndVpnPeers", Entries_ShouldReadTextListsObjectsNatRulesAndVpnPeers),
            ("DnsMatches_ShouldCompareAddressesNetworksAndNatRules", DnsMatches_ShouldCompareAddressesNetworksAndNatRules),
            ("AnsibleOutput_ShouldDecodeJsonStringsAndExtractTheLastBlock", AnsibleOutput_ShouldDecodeJsonStringsAndExtractTheLastBlock),
            ("Text_ShouldReadStringsNumbersAndListsOfStrings", Text_ShouldReadStringsNumbersAndListsOfStrings),
            ("""Host_ShouldTakeTheHostOfAnAddressOrABareName ("https://app.acme.example:8443/app", "app.acme.example")""", () => Host_ShouldTakeTheHostOfAnAddressOrABareName("https://app.acme.example:8443/app", "app.acme.example")),
            ("""Host_ShouldTakeTheHostOfAnAddressOrABareName ("app.acme.example", "app.acme.example")""", () => Host_ShouldTakeTheHostOfAnAddressOrABareName("app.acme.example", "app.acme.example")),
            ("""Host_ShouldTakeTheHostOfAnAddressOrABareName ("  ", null)""", () => Host_ShouldTakeTheHostOfAnAddressOrABareName("  ", null)),
            ("Host_ShouldTakeTheHostOfAnAddressOrABareName (null, null)", () => Host_ShouldTakeTheHostOfAnAddressOrABareName(null, null)));

        void Entries_ShouldReadTextListsObjectsNatRulesAndVpnPeers()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientNetworkRules.Entries(Vars, "public_ips").Select(e => e.Value), Is.EqualTo(new[] { "203.0.113.10", "203.0.113.11" }));
                Assert.That(ClientNetworkRules.Entries(Vars, "nat_rules").Single(), Is.EqualTo(new ClientNetworkEntryDto("203.0.113.10:443 → 172.17.0.11:443", "wilco en HTTPS")));
                Assert.That(ClientNetworkRules.Entries(Vars, "whitelist"),
                    Is.EqualTo(new[] { new ClientNetworkEntryDto("198.51.100.0/28"), new ClientNetworkEntryDto("192.0.2.50", "Siège") }));
                Assert.That(ClientNetworkRules.Entries(Vars, "vpn_peers").Select(e => e.Value), Is.EqualTo(new[] { "198.51.100.100", "10.40.0.0/24" }));
                Assert.That(ClientNetworkRules.Entries(Vars, "vlan").Single().Value, Is.EqualTo("200"));
                Assert.That(ClientNetworkRules.Entries(Vars, "absente"), Is.Empty);
                Assert.That(ClientNetworkRules.Entries("pas du json", "public_ips"), Is.Empty);
            });
        }

        void DnsMatches_ShouldCompareAddressesNetworksAndNatRules()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientNetworkRules.DnsMatches(["203.0.113.10"], ["203.0.113.10"]), Is.True);
                Assert.That(ClientNetworkRules.DnsMatches(["203.0.113.5"], ["203.0.113.0/28"]), Is.True, "dans le réseau");
                Assert.That(ClientNetworkRules.DnsMatches(["203.0.113.10"], ["203.0.113.10:443 → 172.17.0.11:443"]), Is.True, "adresse publique d'une règle NAT");
                Assert.That(ClientNetworkRules.DnsMatches(["198.51.100.7"], ["203.0.113.10"]), Is.False);
                Assert.That(ClientNetworkRules.DnsMatches([], ["203.0.113.10"]), Is.Null, "rien de résolu");
                Assert.That(ClientNetworkRules.DnsMatches(["203.0.113.10"], []), Is.Null, "rien à comparer");
            });
        }

        void AnsibleOutput_ShouldDecodeJsonStringsAndExtractTheLastBlock()
        {
            string[] lines = ["ok: [fw] => {", "    \"msg\": [", "        \"BEGIN x\",", "        \"un\",", "        \"END x\",", "        \"BEGIN x\",",
                "        \"deux \\\"cité\\\"\",", "        \"END x\"", "    ]", "}"];

            Assert.Multiple(() =>
            {
                Assert.That(AnsibleOutput.Clean("        \"établi\\tà 10 h\","), Is.EqualTo("établi\tà 10 h"));
                Assert.That(AnsibleOutput.Clean("TASK [Ping] ****"), Is.EqualTo("TASK [Ping] ****"));
                Assert.That(AnsibleOutput.Between(lines, "BEGIN x", "END x"), Is.EqualTo(new[] { "deux \"cité\"" }), "le dernier bloc l'emporte");
                Assert.That(AnsibleOutput.Between(lines, "BEGIN y", "END y"), Is.Null);
            });
        }

        void Text_ShouldReadStringsNumbersAndListsOfStrings()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ClientNetworkRules.Text(Vars, "app_url"), Is.EqualTo("https://app.acme.example:8443/app"));
                Assert.That(ClientNetworkRules.Text(Vars, "contacts"), Is.EqualTo("Marie Durand\nit@acme.example"));
                Assert.That(ClientNetworkRules.Text(Vars, "vlan"), Is.EqualTo("200"));
                Assert.That(ClientNetworkRules.Text(Vars, "absente"), Is.Null);
            });
        }

        void Host_ShouldTakeTheHostOfAnAddressOrABareName(string? value, string? expected) =>
            Assert.That(ClientNetworkRules.Host(value), Is.EqualTo(expected));
    }
}
