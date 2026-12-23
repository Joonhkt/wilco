using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"vhost" Health item: the node with VMs below the need is listed with its command, the one that is fine is absent, no item without a
/// node.</summary>
[TestFixture]
public sealed class VhostHealthTests
{
    private const long Gio = 1024L * 1024 * 1024;

    [Test]
    public void Finding_WhenNodesAreLowOrFine_ShouldListOnlyTheLowOnes()
    {
        var dc = new DatacenterRecord { Id = "dc1", Name = "Labo", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var rows = VhostHealthContribution.Rows(
        [
            ("pve1", 512 * Gio, 40, 2, 64, false), ("pve2", 512 * Gio, 40, 2, 1024, true), ("pve3", 128 * Gio, 20, 0, 64, true), ("pve4", 64 * Gio, 0, 3, 64, false)
        ]);

        var finding = VhostHealthContribution.Finding(dc, rows)!;

        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(r => r.Node), Is.EqualTo(new[] { "pve1", "pve3" }), "pve2 est à 1024, la valeur conseillée ; pve4 n'a aucune VM en marche");
            Assert.That(rows[0].Recommended, Is.EqualTo(1024));
            Assert.That(finding.Check, Is.EqualTo("host-vhost-regions"));
            Assert.That(finding.Severity, Is.EqualTo(HealthSeverity.Info));
            Assert.That(finding.Items!.Select(i => i.Label), Is.EqualTo(new[] { "pve1", "pve3" }));
            Assert.That(finding.Items![0].Note, Does.Contain("64 → 1024").And.Contain("40 VM").And.Not.Contain("redémarrage"));
            Assert.That(finding.Items![1].Note, Does.Contain("redémarrage à faire"), "réglage déjà écrit : le nœud doit redémarrer");
            Assert.That(VhostHealthContribution.Finding(dc, VhostHealthContribution.Rows([("pve2", 512 * Gio, 40, 2, 1024, false)])), Is.Null, "aucun nœud bas : pas de point");
            Assert.That(HealthSolutionRules.IsInformationOnly(finding.Check), Is.True, "conseil seulement : pas de fenêtre « Régler »");
        });
    }
}
