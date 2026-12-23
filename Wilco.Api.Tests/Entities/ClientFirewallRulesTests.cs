using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Rules of a client's firewall read through Semaphore: reading of the rules file and comparison with the template.</summary>
[TestFixture]
public sealed class ClientFirewallRulesTests
{
    private static readonly string[] _Model =
    [
        "#ACTION         SOURCE          DEST            PROTO   DPORT", "?SECTION NEW", "ACCEPT  net:$WHITELIST  dmz:172.17.0.11  tcp  443",
        "ACCEPT  vpn  dmz:172.17.0.11  tcp  443", "ACCEPT  vpn  dmz:172.17.0.12  tcp  3306", "Ping(ACCEPT)  vpn  dmz", "", "DROP  net  all"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Compare_WhenClientChangesPortsAndDropsARule_ShouldMarkChangedWithTheModelLineAndMissing", Compare_WhenClientChangesPortsAndDropsARule_ShouldMarkChangedWithTheModelLineAndMissing),
            ("Parse_ShouldSkipCommentsSectionsAndBlankLinesAndReadColumns", Parse_ShouldSkipCommentsSectionsAndBlankLinesAndReadColumns),
            ("Compare_WhenClientAddsARule_ShouldMarkItAddedAndKeepTheModelOnes", Compare_WhenClientAddsARule_ShouldMarkItAddedAndKeepTheModelOnes),
            ("FromOutput_ShouldReadBothBlocksBetweenTheirMarkersInAnsibleOutput", FromOutput_ShouldReadBothBlocksBetweenTheirMarkersInAnsibleOutput),
            ("Compare_WhenSameRuleAppearsLaterAsExactMatch_ShouldNotTakeItForAChange", Compare_WhenSameRuleAppearsLaterAsExactMatch_ShouldNotTakeItForAChange),
            ("Compare_WhenARuleIsDuplicated_ShouldUseEachModelRuleOnce", Compare_WhenARuleIsDuplicated_ShouldUseEachModelRuleOnce),
            ("FromOutput_WhenAMarkerIsMissing_ShouldBeNull", FromOutput_WhenAMarkerIsMissing_ShouldBeNull));

        void Compare_WhenClientChangesPortsAndDropsARule_ShouldMarkChangedWithTheModelLineAndMissing()
        {
            string[] client = [.. _Model.Select(l => l == "ACCEPT  vpn  dmz:172.17.0.11  tcp  443" ? "ACCEPT vpn dmz:172.17.0.11 tcp 80,443" : l).Where(l => !l.StartsWith("Ping", StringComparison.Ordinal))];

            var result = ClientFirewallRules.Compare(ClientFirewallRules.Parse(_Model), ClientFirewallRules.Parse(client));

            Assert.Multiple(() =>
            {
                var changed = result.Single(r => r.Status == ClientFirewallRuleStatus.Changed);
                Assert.That(changed.Ports, Is.EqualTo("80,443"));
                Assert.That(changed.Expected, Is.EqualTo("ACCEPT vpn dmz:172.17.0.11 tcp 443"));
                Assert.That(result.Single(r => r.Status == ClientFirewallRuleStatus.Missing).Action, Is.EqualTo("Ping(ACCEPT)"));
                Assert.That(result[^1].Status, Is.EqualTo(ClientFirewallRuleStatus.Missing), "les règles absentes viennent à la fin");
                Assert.That(ClientFirewallRules.Level(result), Is.EqualTo(ClientCheckLevel.Warning));
            });
        }

        void Parse_ShouldSkipCommentsSectionsAndBlankLinesAndReadColumns()
        {
            var rules = ClientFirewallRules.Parse([.. _Model, "INCLUDE rules.local", "ACCEPT\tnet:192.0.2.77\tdmz:172.17.0.11\ttcp\t3389 # RDP du prestataire"]);

            Assert.Multiple(() =>
            {
                Assert.That(rules, Has.Count.EqualTo(6));
                Assert.That(rules[0] is { Action: "ACCEPT", Source: "net:$WHITELIST", Destination: "dmz:172.17.0.11", Protocol: "tcp", Ports: "443" }, Is.True);
                Assert.That(rules[3] is { Action: "Ping(ACCEPT)", Protocol: "", Ports: "" }, Is.True, "colonnes absentes");
                Assert.That(rules[^1].Line, Is.EqualTo("ACCEPT net:192.0.2.77 dmz:172.17.0.11 tcp 3389"), "commentaire retiré, espaces réduits");
            });
        }

        void Compare_WhenClientAddsARule_ShouldMarkItAddedAndKeepTheModelOnes()
        {
            var result = ClientFirewallRules.Compare(ClientFirewallRules.Parse(_Model),
                ClientFirewallRules.Parse([.. _Model[..^1], "ACCEPT net:192.0.2.77 dmz:172.17.0.11 tcp 3389", _Model[^1]]));

            Assert.Multiple(() =>
            {
                Assert.That(result.Count(r => r.Status == ClientFirewallRuleStatus.Model), Is.EqualTo(5));
                Assert.That(result.Single(r => r.Status == ClientFirewallRuleStatus.Added).Ports, Is.EqualTo("3389"));
                Assert.That(ClientFirewallRules.Level(result), Is.EqualTo(ClientCheckLevel.Ok), "un ajout seul est attendu (règle propre au client)");
            });
        }

        void FromOutput_ShouldReadBothBlocksBetweenTheirMarkersInAnsibleOutput()
        {
            var lines = new List<string> { "TASK [Afficher les règles] ****", "ok: [fw-metz-01] => {", "    \"msg\": [", "        \"BEGIN firewall-model\"," };
            lines.AddRange(_Model.Select(l => $"        \"{l}\","));
            lines.AddRange(["        \"END firewall-model\",", "        \"BEGIN firewall-rules\","]);
            lines.AddRange(_Model.Select(l => $"        \"{l}\","));
            lines.AddRange(["        \"END firewall-rules\"", "    ]", "}"]);

            var result = ClientFirewallRules.FromOutput(lines);

            Assert.That(result?.Select(r => r.Status).Distinct(), Is.EqualTo(new[] { ClientFirewallRuleStatus.Model }));
        }

        void Compare_WhenSameRuleAppearsLaterAsExactMatch_ShouldNotTakeItForAChange()
        {
            // The exact rule further down wins: the first one (other ports) is an addition, not a modification.
            var result = ClientFirewallRules.Compare(ClientFirewallRules.Parse(["ACCEPT vpn dmz tcp 443"]),
                ClientFirewallRules.Parse(["ACCEPT vpn dmz tcp 8443", "ACCEPT vpn dmz tcp 443"]));

            Assert.That(result.Select(r => r.Status), Is.EqualTo(new[] { ClientFirewallRuleStatus.Added, ClientFirewallRuleStatus.Model }));
        }

        void Compare_WhenARuleIsDuplicated_ShouldUseEachModelRuleOnce()
        {
            var result = ClientFirewallRules.Compare(ClientFirewallRules.Parse(["DROP net all"]), ClientFirewallRules.Parse(["DROP net all", "DROP net all"]));

            Assert.That(result.Select(r => r.Status), Is.EqualTo(new[] { ClientFirewallRuleStatus.Model, ClientFirewallRuleStatus.Added }));
        }

        void FromOutput_WhenAMarkerIsMissing_ShouldBeNull() =>
            Assert.That(ClientFirewallRules.FromOutput(["BEGIN firewall-rules", "DROP net all", "END firewall-rules"]), Is.Null);
    }
}
