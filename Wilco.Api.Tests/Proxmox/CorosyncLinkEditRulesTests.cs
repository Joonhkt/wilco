using System.Diagnostics;
using System.Text.Json;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Corosync link modified or removed: one line at a time, link 0 never touched, removal of the last reachable link refused.</summary>
[TestFixture]
public sealed class CorosyncLinkEditRulesTests
{
    // Unix line ending like the real corosync.conf, even when Git checks this file out in CRLF (eol=crlf).
    private static readonly string Conf = """
        nodelist {
          node {
            name: pve-demo1
            nodeid: 1
            quorum_votes: 1
            ring0_addr: 10.9.0.11
            ring1_addr: 10.30.0.11
          }
          node {
            name: pve-demo2
            nodeid: 2
            quorum_votes: 1
            ring0_addr: 10.9.0.12
            ring1_addr: 10.30.0.12
          }
        }

        totem {
          cluster_name: lyon
          config_version: 7
          interface {
            linknumber: 0
          }
          interface {
            linknumber: 1
          }
          ip_version: ipv4-6
          version: 2
        }

        """.ReplaceLineEndings("\n");

    private static string[] Lines(string text) => text.Split('\n');

    [Test]
    public void SetAddress_WhenLink1OfOneNode_ShouldChangeOnlyThatLineAndBumpVersion()
    {
        var edit = CorosyncLinkRules.SetAddress(Conf, 1, "pve-demo2", "10.31.0.12")!;
        var changed = Lines(Conf).Zip(Lines(edit.Text)).Where(p => p.First != p.Second).ToList();

        Assert.Multiple(() =>
        {
            Assert.That((edit.OldVersion, edit.NewVersion), Is.EqualTo((7, 8)));
            Assert.That(changed.Select(c => c.Second.Trim()), Is.EqualTo(new[] { "ring1_addr: 10.31.0.12", "config_version: 8" }));
            Assert.That(Lines(edit.Text), Has.Length.EqualTo(Lines(Conf).Length), "aucune ligne ajoutée ni retirée");
            Assert.That(edit.Text, Does.Contain("ring1_addr: 10.30.0.11"), "l'autre nœud garde son adresse");
            Assert.That(edit.Text, Does.EndWith("}\n"), "fin du fichier gardée");
        });
    }

    [TestCase(0, "pve-demo1", "10.9.0.99")]
    [TestCase(2, "pve-demo1", "10.40.0.11")]
    [TestCase(1, "pve-absent", "10.31.0.13")]
    [TestCase(1, "pve-demo1", "10.30.0.11")]
    [TestCase(1, "pve-demo1", "10.31.0.11 x")]
    public void SetAddress_WhenLink0UnknownNodeSameOrBadAddress_ShouldRefuse(int link, string node, string address) =>
        Assert.That(CorosyncLinkRules.SetAddress(Conf, link, node, address), Is.Null);

    [Test]
    public void SetPriority_WhenAbsentThenRemoved_ShouldInsertUnderLinknumberThenDropIt()
    {
        var set = CorosyncLinkRules.SetPriority(Conf, 1, 20)!;
        var cleared = CorosyncLinkRules.SetPriority(set.Text, 1, null)!;

        Assert.Multiple(() =>
        {
            Assert.That(set.Text, Does.Contain("    linknumber: 1\n    knet_link_priority: 20\n  }"));
            Assert.That(CorosyncLinkRules.Priority(set.Text, 1), Is.EqualTo(20));
            Assert.That(CorosyncLinkRules.Priority(set.Text, 0), Is.Null);
            Assert.That(cleared.Text.Replace("config_version: 9", "config_version: 7", StringComparison.Ordinal), Is.EqualTo(Conf));
            Assert.That(CorosyncLinkRules.SetPriority(set.Text, 1, 20), Is.Null, "rien ne change");
            Assert.That(CorosyncLinkRules.SetPriority(Conf, 1, 256), Is.Null, "hors bornes");
            Assert.That(CorosyncLinkRules.SetPriority(Conf, 0, 5), Is.Null, "lien 0 jamais touché");
        });
    }

    [Test]
    public void SetPriority_WhenInterfaceBlockMissing_ShouldAddOneAfterTheLast()
    {
        var conf = Conf.Replace("  interface {\n    linknumber: 1\n  }\n", "", StringComparison.Ordinal);

        var edit = CorosyncLinkRules.SetPriority(conf, 1, 5)!;

        Assert.That(edit.Text, Does.Contain("    linknumber: 0\n  }\n  interface {\n    linknumber: 1\n    knet_link_priority: 5\n  }\n  ip_version"));
    }

    [Test]
    public void RemoveLink_WhenLink1_ShouldDropItsAddressesAndInterfaceAndKeepLink0()
    {
        var edit = CorosyncLinkRules.RemoveLink(Conf, 1)!;

        Assert.Multiple(() =>
        {
            Assert.That(edit.Text, Does.Not.Contain("ring1_addr").And.Not.Contain("linknumber: 1"));
            Assert.That(edit.Text, Does.Contain("ring0_addr: 10.9.0.11").And.Contain("ring0_addr: 10.9.0.12").And.Contain("linknumber: 0"));
            Assert.That(edit.Text, Does.Contain("config_version: 8"));
            Assert.That(Lines(Conf).Length - Lines(edit.Text).Length, Is.EqualTo(5), "2 adresses + 3 lignes du bloc interface");
            Assert.That(CorosyncLinkRules.Links(edit.Text), Is.EqualTo(new[] { 0 }));
        });
    }

    [Test]
    public void RemoveLink_WhenLink0OrAbsentOrNodeWouldBeLeftWithout_ShouldRefuse()
    {
        var only1 = Conf.Replace("    ring0_addr: 10.9.0.12\n", "", StringComparison.Ordinal);
        Assert.Multiple(() =>
        {
            Assert.That(CorosyncLinkRules.RemoveLink(Conf, 0), Is.Null);
            Assert.That(CorosyncLinkRules.RemoveLink(Conf, 2), Is.Null);
            Assert.That(CorosyncLinkRules.RemoveLink(only1, 1), Is.Null, "pve-demo2 n'aurait plus d'adresse");
            Assert.That(CorosyncLinkRules.RemoveLink("totem {\n  config_version: 1\n", 1), Is.Null, "accolades déséquilibrées");
        });
    }

    [Test]
    public void RemovalRefusal_WhenLink0UnknownLastReachableOrUnread_ShouldSayWhy()
    {
        var both = new Dictionary<int, int?> { [0] = 3, [1] = 3 };
        Assert.Multiple(() =>
        {
            Assert.That(CorosyncLinkRules.RemovalRefusal(0, [0, 1], both, 3), Is.EqualTo(CorosyncRemoval.Link0));
            Assert.That(CorosyncLinkRules.RemovalRefusal(2, [0, 1], both, 3), Is.EqualTo(CorosyncRemoval.Unknown));
            Assert.That(CorosyncLinkRules.RemovalRefusal(1, [0, 1], both, 3), Is.Null);
            Assert.That(CorosyncLinkRules.RemovalRefusal(1, [0, 1], new Dictionary<int, int?> { [0] = 2, [1] = 3 }, 3), Is.EqualTo(CorosyncRemoval.LastReachable),
                "le lien 0 ne joint que 2 nœuds sur 3");
            Assert.That(CorosyncLinkRules.RemovalRefusal(1, [0, 1], new Dictionary<int, int?> { [0] = null, [1] = 3 }, 3), Is.EqualTo(CorosyncRemoval.LastReachable),
                "état illisible : prudence");
        });
    }

    [Test]
    public void Changes_WhenSomeAddressesDiffer_ShouldListOnlyThemByNode()
    {
        var current = new Dictionary<string, string> { ["pve-demo2"] = "10.30.0.12", ["pve-demo1"] = "10.30.0.11", ["pve-demo3"] = "10.30.0.13" };
        var wanted = new Dictionary<string, string> { ["pve-demo2"] = " 10.31.0.12 ", ["pve-demo1"] = "10.31.0.11", ["pve-demo3"] = "10.30.0.13" };

        Assert.That(CorosyncLinkRules.Changes(current, wanted),
            Is.EqualTo(new[] { ("pve-demo1", "10.30.0.11", "10.31.0.11"), ("pve-demo2", "10.30.0.12", "10.31.0.12") }));
    }

    [TestCase(true, 3, 3, true)]
    [TestCase(true, 2, 3, false)]
    [TestCase(false, 3, 3, false)]
    [TestCase(null, 3, 3, false)]
    public void QuorumHeld_WhenVotesOrQuorumDrop_ShouldBeFalse(bool? quorate, int after, int before, bool held) =>
        Assert.That(CorosyncLinkRules.QuorumHeld(quorate, after, before), Is.EqualTo(held));

    [Test]
    public void Restore_WhenRemovalMustBeUndone_ShouldGiveTheOldTextWithTheNextVersion()
    {
        var removed = CorosyncLinkRules.RemoveLink(Conf, 1)!;

        var back = CorosyncLinkRules.Restore(Conf, removed.Text)!;

        Assert.Multiple(() =>
        {
            Assert.That((back.OldVersion, back.NewVersion), Is.EqualTo((8, 9)));
            Assert.That(back.Text, Is.EqualTo(Conf.Replace("config_version: 7", "config_version: 9", StringComparison.Ordinal)));
        });
    }

    [Test]
    public void SavedAndPriorities_WhenReadFromScriptAndTotem_ShouldParse()
    {
        using var asObject = JsonDocument.Parse("""{"interface":{"0":{"linknumber":"0"},"1":{"linknumber":"1","knet_link_priority":"20"}}}""");
        using var asArray = JsonDocument.Parse("""{"interface":[{"linknumber":1,"knet_link_priority":300}]}""");

        Assert.Multiple(() =>
        {
            Assert.That(CorosyncLinkRules.Saved("votes-before=3\nsaved=/root/wilco-corosync.conf.12\nwritten=8"), Is.EqualTo("/root/wilco-corosync.conf.12"));
            Assert.That(CorosyncLinkRules.Saved("refused: version"), Is.Null);
            Assert.That(CorosyncLinkRules.Priorities(asObject.RootElement), Is.EqualTo(new Dictionary<int, int?> { [0] = null, [1] = 20 }));
            Assert.That(CorosyncLinkRules.Priorities(asArray.RootElement), Is.EqualTo(new Dictionary<int, int?> { [1] = null }), "hors bornes : ignorée");
        });
    }

    [Test]
    public void Reachable_WhenANodeOfTheLinkWasNotRead_ShouldBeUnknown()
    {
        var names = new Dictionary<int, string> { [1] = "pve-demo1", [2] = "pve-demo2" };
        var online = new HashSet<string> { "pve-demo1", "pve-demo2" };
        var outputs = new Dictionary<string, string> { ["pve-demo1"] = "LINK ID 1 udp\n", ["pve-demo2"] = "LINK ID 1 udp\n" };

        Assert.Multiple(() =>
        {
            Assert.That(CorosyncLinkRules.Reachable(1, ["pve-demo1", "pve-demo2"], outputs, names, online), Is.EqualTo(2));
            Assert.That(CorosyncLinkRules.Reachable(1, ["pve-demo1", "pve-demo2"], new Dictionary<string, string> { ["pve-demo1"] = "" }, names, online), Is.Null);
            Assert.That(CorosyncLinkRules.Reachable(1, ["pve-demo1", "pve-demo2"], outputs, names, new HashSet<string> { "pve-demo1" }), Is.EqualTo(1));
        });
    }

    [Test]
    public void NodeScript_WhenBuilt_ShouldCarryTheEditVerbWithItsGuardsAndParseWithSh()
    {
        var script = NodeSshRules.NodeScript();
        var file = Path.Combine(Path.GetTempPath(), $"wilco-script-{Guid.NewGuid():N}.sh");
        File.WriteAllText(file, script);
        try
        {
            using var sh = Process.Start(new ProcessStartInfo("sh", ["-n", file]) { RedirectStandardError = true })!;
            var error = sh.StandardError.ReadToEnd();
            sh.WaitForExit();

            Assert.Multiple(() =>
            {
                Assert.That(sh.ExitCode, Is.Zero, error);
                Assert.That(script, Does.Contain("\n  corosync-link-edit) no_arg"));
                Assert.That(script, Does.Contain("ring0_addr|link0_addr|cluster_name"), "lien 0 et identité des nœuds identiques");
                Assert.That(script, Does.Contain("[ \"$ce_now\" -ge \"$ce_before\" ]"), "autant de voix qu'avant, sinon retour arrière");
                Assert.That(script, Does.Contain("ce_quorate || { echo \"cluster not quorate on $node: nothing written\" >&2; exit 3; }"));
                Assert.That(script, Does.Contain("echo \"rolledback=$ce_back_ver\""));
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CorosyncLinkEdit), Is.EqualTo("corosync-link-edit"));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.CorosyncLinkEdit), Is.EqualTo(65));
            });
        }
        finally
        {
            File.Delete(file);
        }
    }
}
