using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>SSH key script, "ceph-diag", "ceph-reset" and "ceph-unblock" (first-level Ceph troubleshooting).</summary>
[TestFixture]
public sealed class NodeSshCephRescueTests
{
    private static string Case()
    {
        var lines = NodeSshRules.NodeScript().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Join('\n', lines.SkipWhile(l => !l.TrimStart().StartsWith("ceph-diag)", StringComparison.Ordinal))
            .TakeWhile((l, i) => i == 0 || !l.TrimStart().StartsWith("ceph-upgrade)", StringComparison.Ordinal))).TrimStart();
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Case_ShouldBeAsciiOnlyAndControlTheServiceNameBeforeAnything", Case_ShouldBeAsciiOnlyAndControlTheServiceNameBeforeAnything),
            ("ConsistencyCases_ShouldReadWithoutWritingAndNeverDeleteNorRunAnythingFromTheInput", ConsistencyCases_ShouldReadWithoutWritingAndNeverDeleteNorRunAnythingFromTheInput),
            ("Commands_ShouldArriveInVersion30AndOnlyDiagReads", Commands_ShouldArriveInVersion30AndOnlyDiagReads),
            ("ConsistencyCommands_ShouldBeInVersion30LayoutReadsAndTheOthersWrite", ConsistencyCommands_ShouldBeInVersion30LayoutReadsAndTheOthersWrite),
            ("Diag_ShouldOnlyReadAndAnswerWhatTheParserExpects", Diag_ShouldOnlyReadAndAnswerWhatTheParserExpects));

        void Case_ShouldBeAsciiOnlyAndControlTheServiceNameBeforeAnything()
        {
            var text = Case();
            var script = NodeSshRules.NodeScript();
            var helper = script[script.IndexOf("ceph_service_arg() {", StringComparison.Ordinal)..];
            helper = helper[..helper.IndexOf("\n}", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(helper, Does.Contain("grep -Eq '^(osd\\.(0|[1-9][0-9]{0,4})|(mon|mgr|mds)\\.[A-Za-z0-9][A-Za-z0-9.-]{0,62})$' || refuse"));
                Assert.That(helper, Does.Contain("ceph_unit=\"ceph-${arg%%.*}@${arg#*.}.service\""));
                Assert.That(helper.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur");
                Assert.That(text, Does.StartWith("ceph-diag) ceph_service_arg"));
                foreach (var command in new[] { "ceph-diag)", "ceph-reset)", "ceph-unblock)" })
                    Assert.That(text, Does.Contain($"{command} ceph_service_arg"), $"{command} contrôle le nom avant tout");
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur, commentaires compris");
                Assert.That(text, Does.Contain("systemctl show \"$ceph_unit\" -p ActiveState -p SubState -p Result"));
                Assert.That(text, Does.Contain("journalctl -u \"$ceph_unit\" -n 20 --no-pager"), "20 dernières lignes");
                Assert.That(text, Does.Contain("systemctl reset-failed \"$ceph_unit\"").And.Contain("systemctl restart \"$ceph_unit\""));
                Assert.That(text, Does.Not.Contain("eval").And.Not.Contain("sh -c"), "rien n'est interprété");
                Assert.That(script, Does.Not.Contain("@RESCUECOMMANDS@").And.Not.Contain("@CEPHDIAGLINES@"));
                Assert.That(script.IndexOf("ceph-diag)", StringComparison.Ordinal), Is.LessThan(script.IndexOf("*) echo \"commande refus", StringComparison.Ordinal)), "avant le refus par défaut");
            });
        }

        void ConsistencyCases_ShouldReadWithoutWritingAndNeverDeleteNorRunAnythingFromTheInput()
        {
            var text = Case();
            var layout = text[text.IndexOf("ceph-layout)", StringComparison.Ordinal)..text.IndexOf("ceph-dir-clean)", StringComparison.Ordinal)];
            var clean = text[text.IndexOf("ceph-dir-clean)", StringComparison.Ordinal)..text.IndexOf("ceph-conf-write)", StringComparison.Ordinal)];
            var write = text[text.IndexOf("ceph-conf-write)", StringComparison.Ordinal)..];

            Assert.Multiple(() =>
            {
                Assert.That(layout, Does.StartWith("ceph-layout) no_arg").And.Contain("layout-end").And.Contain("systemctl is-active --quiet"));
                Assert.That(layout, Does.Not.Contain(" mv ").And.Not.Contain("rm ").And.Not.Contain("> /"), "lecture seule");
                Assert.That(clean, Does.StartWith("ceph-dir-clean) ceph_service_arg"), "nom contrôlé avant tout");
                Assert.That(clean, Does.Contain("mon.*|mgr.*) ;; *) refuse").And.Contain("systemctl is-active --quiet \"$ceph_unit\"").And.Contain("mv -- "));
                Assert.That(clean, Does.Not.Contain("rm "), "mis de côté, jamais supprimé");
                Assert.That(clean.IndexOf("is-active", StringComparison.Ordinal), Is.LessThan(clean.IndexOf("mv -- ", StringComparison.Ordinal)), "un service qui tourne n'est jamais déplacé");
                Assert.That(write, Does.StartWith("ceph-conf-write) no_arg").And.Contain("cat > \"$ceph_new\"").And.Contain("grep -q '^\\[global\\]'").And.Contain("-gt 65536"));
                Assert.That(write.IndexOf("cp -p", StringComparison.Ordinal), Is.LessThan(write.IndexOf("cat \"$ceph_new\" > \"$ceph_conf\"", StringComparison.Ordinal)), "l'ancien est gardé avant d'écrire");
                Assert.That(write, Does.Not.Contain("eval").And.Not.Contain("sh -c").And.Not.Contain("source "), "le texte reçu n'est jamais interprété");
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur");
            });
        }

        void Commands_ShouldArriveInVersion30AndOnlyDiagReads()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(30), "ceph-layout, ceph-dir-clean et ceph-conf-write dans le script");
                foreach (var command in new[] { NodeSshCommand.CephDiag, NodeSshCommand.CephReset, NodeSshCommand.CephUnblock })
                    Assert.That(NodeSshRules.MinVersion(command), Is.EqualTo(30), command.ToString());
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephDiag, "osd.4"), Is.EqualTo("ceph-diag osd.4"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephReset, "osd.4"), Is.EqualTo("ceph-reset osd.4"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephUnblock, "mon.pve-demo3"), Is.EqualTo("ceph-unblock mon.pve-demo3"));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephDiag), Is.False, "lecture : ni armement ni audit");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephReset), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephUnblock), Is.True, "armement et audit");
                Assert.That(NodeSshRules.RemoteNode(NodeSshCommand.CephUnblock, "osd.4"), Is.Null, "le nœud lui-même");
            });
        }

        void ConsistencyCommands_ShouldBeInVersion30LayoutReadsAndTheOthersWrite()
        {
            Assert.Multiple(() =>
            {
                foreach (var command in new[] { NodeSshCommand.CephLayout, NodeSshCommand.CephDirClean, NodeSshCommand.CephConfWrite })
                    Assert.That(NodeSshRules.MinVersion(command), Is.EqualTo(30), command.ToString());
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephLayout), Is.EqualTo("ceph-layout"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephDirClean, "mon.pve-demo3"), Is.EqualTo("ceph-dir-clean mon.pve-demo3"));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CephConfWrite), Is.EqualTo("ceph-conf-write"));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephLayout), Is.False, "lecture : ni armement ni audit");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephDirClean), Is.True);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CephConfWrite), Is.True, "armement et audit");
            });
        }

        void Diag_ShouldOnlyReadAndAnswerWhatTheParserExpects()
        {
            var text = Case();
            var diag = text[text.IndexOf("ceph-diag)", StringComparison.Ordinal)..text.IndexOf("ceph-reset)", StringComparison.Ordinal)];

            Assert.Multiple(() =>
            {
                Assert.That(diag, Does.Not.Contain("reset-failed").And.Not.Contain("restart").And.Not.Contain("start "), "lecture seule");
                Assert.That(diag, Does.Contain("journal-begin").And.Contain("journal-end"));
            });
        }
    }
}
