using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"Old SSH key script" item of Health (pure core HealthService.SshScriptFinding), rule of docs/sante.md.</summary>
[TestFixture]
public sealed class SshScriptHealthRulesTests
{
    private static readonly DatacenterRecord _Dc = new() { Id = "dc", Name = "Paris", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SshScriptFinding_WhenNodesAreLate_ShouldBeOneWarningInHostsWithEachNodeAndItsVersion", SshScriptFinding_WhenNodesAreLate_ShouldBeOneWarningInHostsWithEachNodeAndItsVersion),
            ("PbsSshScriptFinding_WhenTheServerScriptIsLate_ShouldBeOnePointInItsSectionWithItsOwnLink", PbsSshScriptFinding_WhenTheServerScriptIsLate_ShouldBeOnePointInItsSectionWithItsOwnLink),
            ("SshScriptFinding_WhenNoNodeIsLate_ShouldBeNull", SshScriptFinding_WhenNoNodeIsLate_ShouldBeNull));

        void SshScriptFinding_WhenNodesAreLate_ShouldBeOneWarningInHostsWithEachNodeAndItsVersion()
        {
            var late = NodeSshRules.ScriptVersion - 1;

            var finding = HealthService.SshScriptFinding(_Dc, [("pve1", late), ("pve2", 1)]);

            Assert.Multiple(() =>
            {
                Assert.That(finding!.Severity, Is.EqualTo(HealthSeverity.Warning));
                Assert.That(finding.Check, Is.EqualTo(NodeSshScriptRules.HealthCheck));
                Assert.That(finding.Category, Is.EqualTo(Messages.Sante_Category_Hosts));
                Assert.That(finding.Title, Is.EqualTo(NodeSshScriptRules.HealthTitle([late, 1])));
                Assert.That(finding.Subject, Is.Null, "un point par datacenter");
                Assert.That(finding.Link, Is.EqualTo("/datacenters/dc?tab=nodes"));
                Assert.That(finding.Items.Select(i => (i.Label, i.Note)), Is.EqualTo(new[]
                {
                    ("pve1", NodeSshScriptRules.Transition(late)), ("pve2", NodeSshScriptRules.HealthNote(1))
                }));
            });
        }

        void PbsSshScriptFinding_WhenTheServerScriptIsLate_ShouldBeOnePointInItsSectionWithItsOwnLink()
        {
            var pbs = new DatacenterRecord { Id = "pbs1", Name = "pbs1", Kind = EndpointKind.Pbs, ApiUrl = "https://pbs:8007", TokenId = "t@pbs!x", TokenSecret = "s" };

            var late = HealthService.PbsSshScriptFinding(pbs, NodeSshRules.ScriptVersion - 1);

            Assert.Multiple(() =>
            {
                Assert.That(late!.Check, Is.EqualTo(NodeSshScriptRules.HealthCheck));
                Assert.That(late.Title, Is.EqualTo(NodeSshScriptRules.HealthTitle([NodeSshRules.ScriptVersion - 1])));
                Assert.That(late.Items.Single().Label, Is.EqualTo("pbs1"));
                Assert.That(late.Link, Is.EqualTo(global::Entities.Services.AppLinks.Pbs("pbs1")).And.EqualTo(late.Items.Single().Link));
                Assert.That(HealthService.PbsSshScriptFinding(pbs, NodeSshRules.ScriptVersion), Is.Null);
            });
        }

        void SshScriptFinding_WhenNoNodeIsLate_ShouldBeNull() =>
            Assert.That(HealthService.SshScriptFinding(_Dc, []), Is.Null);
    }
}
