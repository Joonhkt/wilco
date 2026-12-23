using System.Text.Json;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Second corosync link: proposed network, refused addresses, corosync.conf rewritten without touching link 0.</summary>
[TestFixture]
public sealed class CorosyncLinkRulesTests
{
    private const string Conf = """
        logging {
          debug: off
          to_syslog: yes
        }

        nodelist {
          node {
            name: pve-lyon-1
            nodeid: 1
            quorum_votes: 1
            ring0_addr: 172.21.0.11
          }
          node {
            name: pve-lyon-2
            nodeid: 2
            quorum_votes: 1
            ring0_addr: 172.21.0.12
          }
        }

        quorum {
          provider: corosync_votequorum
        }

        totem {
          cluster_name: lyon
          config_version: 7
          interface {
            linknumber: 0
          }
          ip_version: ipv4-6
          link_mode: passive
          secauth: on
          version: 2
        }
        """;

    private static readonly Dictionary<string, string> Link0 = new() { ["pve-lyon-1"] = "172.21.0.11", ["pve-lyon-2"] = "172.21.0.12" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""AddLink_WhenFileEndsWithProxmoxBlankLine_ShouldKeepEveryLineAndTheEnding ("\n")""", () => AddLink_WhenFileEndsWithProxmoxBlankLine_ShouldKeepEveryLineAndTheEnding("\n")),
            ("""AddLink_WhenFileEndsWithProxmoxBlankLine_ShouldKeepEveryLineAndTheEnding ("\r\n")""", () => AddLink_WhenFileEndsWithProxmoxBlankLine_ShouldKeepEveryLineAndTheEnding("\r\n")),
            ("AddLink_WhenTwoNodes_ShouldOnlyAddRing1InterfaceAndBumpVersion", AddLink_WhenTwoNodes_ShouldOnlyAddRing1InterfaceAndBumpVersion),
            ("Propose_WhenSharedNetworkOutsideLink0_ShouldPickEachNodeAddress", Propose_WhenSharedNetworkOutsideLink0_ShouldPickEachNodeAddress),
            ("Preview_WhenLinkAdded_ShouldShowOnlyRingLinesInterfaceAndVersion", Preview_WhenLinkAdded_ShouldShowOnlyRingLinesInterfaceAndVersion),
            ("Candidates_WhenTwoSharedNetworks_ShouldListBothOnceWithComment", Candidates_WhenTwoSharedNetworks_ShouldListBothOnceWithComment),
            ("NodeScript_ShouldCarryTheCorosyncCommandsWithTheirGuards", NodeScript_ShouldCarryTheCorosyncCommandsWithTheirGuards),
            ("AddLink_WhenNodeHasLinkAlreadyOrIsUnknown_ShouldRefuse", AddLink_WhenNodeHasLinkAlreadyOrIsUnknown_ShouldRefuse),
            ("Refusal_WhenAddressIsLink0OrDuplicate_ShouldNameTheNode", Refusal_WhenAddressIsLink0OrDuplicate_ShouldNameTheNode),
            ("Addresses_WhenRingOrLinkKeys_ShouldReadThem", Addresses_WhenRingOrLinkKeys_ShouldReadThem),
            ("AddLink_WhenOtherNodeMissesLink_ShouldNotAddSecondInterface", AddLink_WhenOtherNodeMissesLink_ShouldNotAddSecondInterface),
            ("Propose_WhenOnlyLink0NetworkIsShared_ShouldReturnNull", Propose_WhenOnlyLink0NetworkIsShared_ShouldReturnNull),
            ("Propose_WhenNearAddressesGiven_ShouldKeepTheirNetwork", Propose_WhenNearAddressesGiven_ShouldKeepTheirNetwork),
            ("Preview_WhenSameText_ShouldBeEmpty", Preview_WhenSameText_ShouldBeEmpty));

        // <summary>
        // File written by Proxmox: empty line after each top-level section, the last one included. The node script refuses
        // any removed line (diff "&lt;") other than config_version: the old file must remain, line by line and in order, in the
        // new one, and the ending "}\n\n" must remain.
        // </summary>
        void AddLink_WhenFileEndsWithProxmoxBlankLine_ShouldKeepEveryLineAndTheEnding(string newline)
        {
            var real = Conf.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", newline, StringComparison.Ordinal) + newline + newline;

            var edit = CorosyncLinkRules.AddLink(real, 1, new Dictionary<string, string> { ["pve-lyon-1"] = "10.20.0.11", ["pve-lyon-2"] = "10.20.0.12" });

            Assert.That(edit, Is.Not.Null);
            Assert.That(edit!.Text, Does.EndWith("}" + newline + newline), "ligne vide finale gardée");
            var before = real.Split(newline).Select(l => l.Replace("config_version: 7", "config_version: 8", StringComparison.Ordinal)).ToList();
            var after = edit.Text.Split(newline).ToList();
            var kept = 0;
            foreach (var line in after)
            {
                if (kept < before.Count && line == before[kept])
                    kept++;
            }
            Assert.Multiple(() =>
            {
                Assert.That(kept, Is.EqualTo(before.Count), "aucune ligne retirée ni déplacée (seulement config_version changée)");
                Assert.That(after.Count - before.Count, Is.EqualTo(5), "2 adresses + 3 lignes d'interface, rien d'autre");
                Assert.That(after.Where(l => !before.Contains(l)), Is.EquivalentTo(new[]
                {
                    "    ring1_addr: 10.20.0.11", "    ring1_addr: 10.20.0.12", "  interface {", "    linknumber: 1", "  }"
                }.Where(l => !before.Contains(l))));
            });
        }

        void AddLink_WhenTwoNodes_ShouldOnlyAddRing1InterfaceAndBumpVersion()
        {
            // Proxmox writes in LF; this .cs file is checked out in CRLF (.gitattributes): the text is brought back to LF before the action.
            var conf = Conf.Replace("\r\n", "\n", StringComparison.Ordinal);
            var edit = CorosyncLinkRules.AddLink(conf, 1, new Dictionary<string, string> { ["pve-lyon-1"] = "10.20.0.11", ["pve-lyon-2"] = "10.20.0.12" });

            Assert.That(edit, Is.Not.Null);
            var before = conf.TrimEnd('\n').Split('\n').ToList();
            var after = edit!.Text.TrimEnd('\n').Split('\n').ToList();
            Assert.Multiple(() =>
            {
                Assert.That((edit.OldVersion, edit.NewVersion), Is.EqualTo((7, 8)));
                Assert.That(after, Does.Contain("    ring1_addr: 10.20.0.11").And.Contain("    ring1_addr: 10.20.0.12"));
                Assert.That(after.IndexOf("    ring1_addr: 10.20.0.11"), Is.EqualTo(after.IndexOf("    ring0_addr: 172.21.0.11") + 1), "sous l'adresse du lien 0");
                Assert.That(after, Does.Contain("  config_version: 8").And.Not.Contain("  config_version: 7"));
                Assert.That(string.Join('\n', after), Does.Contain("    linknumber: 0\n  }\n  interface {\n    linknumber: 1\n  }"));
                Assert.That(before.Where(l => !l.Contains("config_version", StringComparison.Ordinal)), Is.SubsetOf(after), "aucune ligne retirée");
                Assert.That(after.Count - before.Count, Is.EqualTo(5), "2 adresses + 3 lignes d'interface");
            });
        }

        void Propose_WhenSharedNetworkOutsideLink0_ShouldPickEachNodeAddress()
        {
            var interfaces = new Dictionary<string, IReadOnlyList<(string Interface, string Cidr)>>
            {
                ["pve-lyon-1"] = [("vmbr0", "172.21.0.11/24"), ("vmbr1", "10.20.0.11/24"), ("vmbr9", "192.168.9.1/24")],
                ["pve-lyon-2"] = [("vmbr0", "172.21.0.12/24"), ("vmbr1", "10.20.0.12/24")]
            };

            var proposal = CorosyncLinkRules.Propose(Link0.Keys, interfaces, Link0.Values);

            Assert.That(proposal, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(proposal!.Interface, Is.EqualTo("vmbr1"));
                Assert.That(proposal.Network, Is.EqualTo("10.20.0.0/24"));
                Assert.That(proposal.Addresses, Is.EqualTo(new Dictionary<string, string> { ["pve-lyon-1"] = "10.20.0.11", ["pve-lyon-2"] = "10.20.0.12" }));
            });
        }

        void Preview_WhenLinkAdded_ShouldShowOnlyRingLinesInterfaceAndVersion()
        {
            var edit = CorosyncLinkRules.AddLink(Conf, 1, new Dictionary<string, string> { ["pve-lyon-1"] = "10.20.0.11", ["pve-lyon-2"] = "10.20.0.12" })!;

            var preview = CorosyncLinkRules.Preview(Conf, edit.Text);

            var changed = preview.Where(l => l.Kind is "+" or "-").Select(l => $"{l.Kind}{l.Text.Trim()}").ToList();
            Assert.Multiple(() =>
            {
                Assert.That(changed, Is.EqualTo(new[]
                {
                    "+ring1_addr: 10.20.0.11", "+ring1_addr: 10.20.0.12", "-config_version: 7", "+config_version: 8", "+interface {", "+linknumber: 1", "+}"
                }));
                Assert.That(preview.Any(l => l is { Kind: " ", Text: "    ring0_addr: 172.21.0.11" }), Is.True, "contexte : l'adresse du lien 0");
                Assert.That(preview.Any(l => l.Text.Contains("debug", StringComparison.Ordinal)), Is.False, "rien d'éloigné d'un changement");
                Assert.That(preview.Count(l => l.Kind == "~"), Is.GreaterThan(0));
            });
        }

        void Candidates_WhenTwoSharedNetworks_ShouldListBothOnceWithComment()
        {
            var interfaces = new Dictionary<string, IReadOnlyList<(string Interface, string Cidr)>>
            {
                ["pve-lyon-1"] = [("vmbr0", "172.21.0.11/24"), ("vmbr1", "10.20.0.11/24"), ("vmbr2", "10.30.0.11/24"), ("vmbr3", "10.30.0.21/24")],
                ["pve-lyon-2"] = [("vmbr0", "172.21.0.12/24"), ("vmbr1", "10.20.0.12/24"), ("eno2", "10.30.0.12/24")]
            };

            var candidates = CorosyncLinkRules.Candidates(Link0.Keys, interfaces, Link0.Values, comments: new Dictionary<string, string> { ["vmbr1"] = "stockage" });

            Assert.Multiple(() =>
            {
                Assert.That(candidates.Select(c => c.Network), Is.EqualTo(new[] { "10.20.0.0/24", "10.30.0.0/24" }));
                Assert.That(candidates[0].Comment, Is.EqualTo("stockage"));
                Assert.That(candidates[1].Addresses["pve-lyon-2"], Is.EqualTo("10.30.0.12"));
            });
        }

        void NodeScript_ShouldCarryTheCorosyncCommandsWithTheirGuards()
        {
            var script = NodeSshRules.NodeScript();
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.CorosyncSince));
                Assert.That(script, Does.Contain("\n  corosync-ping)").And.Contain("\n  corosync-conf-read)").And.Contain("\n  corosync-link-write)"));
                Assert.That(script, Does.Not.Contain("@COROSYNCCOMMANDS@").And.Not.Contain("@COROMAX").And.Not.Contain("@COROWAIT@"));
                Assert.That(script, Does.Contain("cluster not quorate").And.Contain("rolledback=").And.Contain("saved="));
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CorosyncLinkWrite), Is.True);
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.CorosyncPing), Is.False);
                Assert.That(NodeSshRules.Wire(NodeSshCommand.CorosyncLinkWrite), Is.EqualTo("corosync-link-write"));
            });
        }

        void AddLink_WhenNodeHasLinkAlreadyOrIsUnknown_ShouldRefuse()
        {
            var twice = CorosyncLinkRules.AddLink(Conf, 1, new Dictionary<string, string> { ["pve-lyon-1"] = "10.20.0.11" })!;
            Assert.Multiple(() =>
            {
                Assert.That(CorosyncLinkRules.AddLink(twice.Text, 1, new Dictionary<string, string> { ["pve-lyon-1"] = "10.20.0.21" }), Is.Null, "lien déjà là");
                Assert.That(CorosyncLinkRules.AddLink(Conf, 1, new Dictionary<string, string> { ["pve-paris-1"] = "10.20.0.31" }), Is.Null, "nœud absent");
                Assert.That(CorosyncLinkRules.AddLink(Conf.Replace("config_version: 7", "", StringComparison.Ordinal), 1, Link0), Is.Null, "sans version");
                Assert.That(CorosyncLinkRules.AddLink(Conf + "\n}", 1, Link0), Is.Null, "accolades déséquilibrées");
                Assert.That(CorosyncLinkRules.AddLink(Conf, 0, Link0), Is.Null, "le lien 0 n'est jamais écrit");
            });
        }

        void Refusal_WhenAddressIsLink0OrDuplicate_ShouldNameTheNode()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CorosyncLinkRules.Refusal(new Dictionary<string, string> { ["pve-lyon-2"] = "172.21.0.11" }, Link0)?.Reason, Is.EqualTo(CorosyncRefusal.SameAsLink0));
                Assert.That(CorosyncLinkRules.Refusal(new Dictionary<string, string> { ["a"] = "10.20.0.1", ["b"] = "10.20.0.1" }, Link0),
                    Is.EqualTo(("b", CorosyncRefusal.Duplicate, "a")));
                Assert.That(CorosyncLinkRules.Refusal(new Dictionary<string, string> { ["a"] = "pas-une-ip" }, Link0)?.Reason, Is.EqualTo(CorosyncRefusal.Invalid));
                Assert.That(CorosyncLinkRules.Refusal(new Dictionary<string, string> { ["a"] = "10.20.0.1" }, Link0), Is.Null);
            });
        }

        void Addresses_WhenRingOrLinkKeys_ShouldReadThem()
        {
            using var doc = JsonDocument.Parse("""[{"name":"a","ring0_addr":"10.0.0.1","link1_addr":"10.0.100.1"},{"name":"b","ring0_addr":"10.0.0.2"}]""");
            Assert.Multiple(() =>
            {
                Assert.That(CorosyncLinkRules.Addresses(doc.RootElement, 0), Has.Count.EqualTo(2));
                Assert.That(CorosyncLinkRules.Addresses(doc.RootElement, 1), Is.EqualTo(new Dictionary<string, string> { ["a"] = "10.0.100.1" }));
                Assert.That(CorosyncLinkRules.Reached("reach=1\n"), Is.True);
                Assert.That(CorosyncLinkRules.Reached("reach=0"), Is.False);
            });
        }

        void AddLink_WhenOtherNodeMissesLink_ShouldNotAddSecondInterface()
        {
            var first = CorosyncLinkRules.AddLink(Conf, 1, new Dictionary<string, string> { ["pve-lyon-1"] = "10.20.0.11" })!;
            var second = CorosyncLinkRules.AddLink(first.Text, 1, new Dictionary<string, string> { ["pve-lyon-2"] = "10.20.0.12" })!;

            Assert.Multiple(() =>
            {
                Assert.That(second.NewVersion, Is.EqualTo(9));
                Assert.That(second.Text.Split("linknumber: 1").Length - 1, Is.EqualTo(1));
            });
        }

        void Propose_WhenOnlyLink0NetworkIsShared_ShouldReturnNull()
        {
            var interfaces = new Dictionary<string, IReadOnlyList<(string Interface, string Cidr)>>
            {
                ["pve-lyon-1"] = [("vmbr0", "172.21.0.11/24"), ("vmbr1", "10.20.0.11/24")],
                ["pve-lyon-2"] = [("vmbr0", "172.21.0.12/24")]
            };

            Assert.That(CorosyncLinkRules.Propose(Link0.Keys, interfaces, Link0.Values), Is.Null);
        }

        void Propose_WhenNearAddressesGiven_ShouldKeepTheirNetwork()
        {
            var interfaces = new Dictionary<string, IReadOnlyList<(string Interface, string Cidr)>>
            {
                ["pve-lyon-2"] = [("vmbr0", "172.21.0.12/24"), ("vmbr1", "10.20.0.12/24"), ("vmbr2", "10.30.0.12/24")]
            };

            var proposal = CorosyncLinkRules.Propose(["pve-lyon-2"], interfaces, Link0.Values, ["10.30.0.11"]);

            Assert.That(proposal?.Addresses["pve-lyon-2"], Is.EqualTo("10.30.0.12"));
        }

        void Preview_WhenSameText_ShouldBeEmpty() =>
            Assert.That(CorosyncLinkRules.Preview(Conf, Conf), Is.Empty);
    }
}
