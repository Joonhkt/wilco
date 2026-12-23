using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>SSH key script, "ceph-upgrade" (aligning Ceph versions).</summary>
[TestFixture]
public sealed class NodeSshCephUpgradeTests
{
    private static string Case()
    {
        var lines = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Join('\n', lines.SkipWhile(l => !l.TrimStart().StartsWith("ceph-upgrade)", StringComparison.Ordinal)).TakeWhile((l, i) => i == 0 || !l.TrimStart().StartsWith("*)", StringComparison.Ordinal))).TrimStart();
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Case_ShouldBeAsciiOnlyTakeNoArgumentAndOnlyUpgradeInstalledCephPackages", Case_ShouldBeAsciiOnlyTakeNoArgumentAndOnlyUpgradeInstalledCephPackages),
            ("Command_ShouldArriveInVersion28AndCountAsAWrite", Command_ShouldArriveInVersion28AndCountAsAWrite));

        void Case_ShouldBeAsciiOnlyTakeNoArgumentAndOnlyUpgradeInstalledCephPackages()
        {
            var text = Case();
            var script = NodeSshRules.NodeScript();

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.StartWith("ceph-upgrade) no_arg"), "aucun argument");
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur, commentaires compris");
                Assert.That(NodeSshRules.CephUpgradeCommands.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1));
                Assert.That(text, Does.Contain("install --only-upgrade $ceph_pkgs"), "jamais un paquet nouveau");
                Assert.That(text, Does.Contain("awk '$1 == \"ii\" { print $2 }'"), "seulement les paquets installés");
                Assert.That(text, Does.Contain("'ceph-*'").And.Contain("'librados*'").And.Contain("'librbd*'"));
                Assert.That(text, Does.Contain("systemd-run --unit=\"$ceph_unit\" --wait"), "unité détachée comme « upgrade »");
                Assert.That(text, Does.Contain("ceph_unit=wilco-ceph-upgrade.service"));
                Assert.That(text, Does.Not.Contain("dist-upgrade").And.Not.Contain("full-upgrade"), "pas les paquets de Proxmox");
                Assert.That(text, Does.Not.Contain("restart").And.Not.Contain("reboot"), "les services sont redémarrés un par un par l'application");
                Assert.That(text, Does.Contain("force-confold"), "fichiers de configuration modifiés gardés");
                Assert.That(script, Does.Not.Contain("@CEPH"));
                Assert.That(script.IndexOf("ceph-upgrade)", StringComparison.Ordinal), Is.LessThan(script.IndexOf("*) echo \"commande refus", StringComparison.Ordinal)), "avant le refus par défaut");
            });
        }

        void Command_ShouldArriveInVersion28AndCountAsAWrite()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(28), "commande dans le script");
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CephUpgrade), Is.EqualTo(28));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CephUpgrade), Is.LessThanOrEqualTo(NodeSshRules.ScriptVersion));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephUpgrade), Is.EqualTo("ceph-upgrade"));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephUpgrade), Is.True, "armement et audit");
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.CephUpgrade, null), Is.Null, "le nœud lui-même");
                Assert.That(NodeSshRules.ManualEquivalent(NodeSshCommand.CephUpgrade, "pve-01"), Does.Contain("--only-upgrade"));
            });
        }
    }
}
