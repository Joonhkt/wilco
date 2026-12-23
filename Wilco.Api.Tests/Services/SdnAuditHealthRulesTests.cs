using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"SDN.Audit right missing" item of the Health page (pure core HealthService.SdnAuditFinding, SdnRules.AuditMissing), rule of
/// docs/sante.md.</summary>
[TestFixture]
public sealed class SdnAuditHealthRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SdnAuditFinding_WhenTheTokenLacksSdnAuditAndTheNodesShowSdn_ShouldWarnAndLeadToTheSdnTab", SdnAuditFinding_WhenTheTokenLacksSdnAuditAndTheNodesShowSdn_ShouldWarnAndLeadToTheSdnTab),
            ("AuditMissing_WhenPrivilegesAreReadOrNot_ShouldOnlyAffirmWhatItKnows", AuditMissing_WhenPrivilegesAreReadOrNot_ShouldOnlyAffirmWhatItKnows),
            ("SdnAuditFinding_WhenNoSdnIsSeenOnTheNodes_ShouldOnlyInform", SdnAuditFinding_WhenNoSdnIsSeenOnTheNodes_ShouldOnlyInform),
            ("NodeVnets_WhenTheNodeNetworkListsVnets_ShouldReturnThem", NodeVnets_WhenTheNodeNetworkListsVnets_ShouldReturnThem));

        void SdnAuditFinding_WhenTheTokenLacksSdnAuditAndTheNodesShowSdn_ShouldWarnAndLeadToTheSdnTab()
        {
            var finding = HealthService.SdnAuditFinding(_Dc, new HashSet<string> { "Sys.Audit" }, sdnSeen: true);

            Assert.Multiple(() =>
            {
                Assert.That(finding!.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Check, Is.EqualTo(HealthCheckIds.SdnAudit));
                Assert.That(finding.Title, Does.Contain("SDN.Audit").And.Contain("Paris"));
                Assert.That(finding.Link, Is.EqualTo(AppLinks.Sdn("dc")));
                Assert.That(HealthService.SdnAuditFinding(_Dc, new HashSet<string> { "SDN.Audit" }, sdnSeen: true), Is.Null);
            });
        }

        void AuditMissing_WhenPrivilegesAreReadOrNot_ShouldOnlyAffirmWhatItKnows()
        {
            Assert.Multiple(() =>
            {
                Assert.That(SdnRules.AuditMissing(new HashSet<string> { "SDN.Use", "Sys.Audit" }), Is.True);
                Assert.That(SdnRules.AuditMissing(new HashSet<string>()), Is.True, "aucun privilège sur /sdn/zones");
                Assert.That(SdnRules.AuditMissing(new HashSet<string> { "SDN.Audit" }), Is.False);
                Assert.That(SdnRules.AuditMissing(null), Is.False, "droits illisibles : rien n'est affirmé");
            });
        }

        void SdnAuditFinding_WhenNoSdnIsSeenOnTheNodes_ShouldOnlyInform()
        {
            // A datacenter without SDN must not raise a warning.
            var finding = HealthService.SdnAuditFinding(_Dc, new HashSet<string>(), sdnSeen: false);

            Assert.Multiple(() =>
            {
                Assert.That(finding!.Severity, Is.EqualTo(HealthSeverity.Info));
                Assert.That(finding.Detail, Does.Contain("Aucun SDN vu"));
            });
        }

        void NodeVnets_WhenTheNodeNetworkListsVnets_ShouldReturnThem()
        {
            var network = System.Text.Json.JsonDocument.Parse("""
                [ { "iface": "vmbr0", "type": "bridge" }, { "iface": "vlan40", "type": "vnet" }, { "iface": "eno1", "type": "eth" } ]
                """).RootElement;

            Assert.That(Wilco.Api.Proxmox.SdnParsers.NodeVnets(network), Is.EqualTo(new[] { "vlan40" }));
        }
    }
}
