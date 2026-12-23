using Entities.Models;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     QEMU agent in new VMs (pure core AgentSnippetRules): fixed ASCII snippet, "snippet-agent" command of the script,
///     "cicustom" completed without overwriting anything, storage without snippets reported without blocking, setting neutral and checked.
/// </summary>
[TestFixture]
public sealed class AgentSnippetRulesTests
{
    private static readonly CloudTemplateDto _Linux = new() { VmId = 9010, Name = "tpl-debian13-cloud" };
    private static readonly CloudTemplateDto _Windows = new() { VmId = 9020, Name = "tpl-win", Windows = true };

    private static StorageSummary Storage(string id, string node, string content, bool active = true) =>
        new() { DatacenterId = "dc", Storage = id, Node = node, Content = content, Active = active };

    // pve-demo1 recommended without snippets blocked Debian 13 at the checks.
    private static void Ready_WhenTheRecommendedNodeHasNoSnippets_ShouldRecommendOneThatHasAndOfferTheFix()
    {
        NewVmNodeDto[] nodes = [new() { Name = "pve-demo1", Online = true, Recommended = true }, new() { Name = "pve-demo2", Online = true }];
        var dir = Storage("local", "pve-demo1", "iso,vztmpl,backup") with { Type = "dir" };
        var lvm = Storage("local-lvm", "pve-demo1", "images,rootdir") with { Type = "lvmthin" };
        var ceph = Storage("cephfs", "pve-demo1", "iso,backup") with { Type = "cephfs", Shared = true };
        Assert.Multiple(() =>
        {
            Assert.That(AgentSnippetRules.PreferSnippets(nodes, ["pve-demo2"]).Single(n => n.Recommended).Name, Is.EqualTo("pve-demo2"));
            Assert.That(AgentSnippetRules.PreferSnippets(nodes, ["pve-demo1", "pve-demo2"]).Single(n => n.Recommended).Name, Is.EqualTo("pve-demo1"), "conseillé gardé");
            Assert.That(AgentSnippetRules.PreferSnippets(nodes, []), Is.SameAs(nodes), "aucun nœud : rien ne change");
            Assert.That(AgentSnippetRules.AllowCandidate(null, "pve-demo1", [lvm, dir, ceph]), Is.EqualTo("cephfs"), "sans réglage : le partagé d'abord");
            Assert.That(AgentSnippetRules.AllowCandidate("local-lvm", "pve-demo1", [lvm, dir]), Is.Null, "LVM ne prend pas les snippets");
            Assert.That(AgentSnippetRules.AllowCandidate("local", "pve-demo2", [dir]), Is.Null, "pas sur ce nœud");
            Assert.That(AgentSnippetRules.WithSnippets("iso,vztmpl, backup"), Is.EqualTo("iso,vztmpl,backup,snippets"));
            Assert.That(AgentSnippetRules.WithSnippets("iso,snippets"), Is.Null);
        });
    }

    private static readonly (string? existing, string? expected)[] Cicustom_ShouldAddTheVendorAndNeverReplaceOneCases =
    [
        (null, "vendor=local:snippets/wilco-agent.yaml"),
        ("", "vendor=local:snippets/wilco-agent.yaml"),
        ("user=local:snippets/u.yaml", "user=local:snippets/u.yaml,vendor=local:snippets/wilco-agent.yaml"),
        ("user=local:snippets/u.yaml, network=local:snippets/n.yaml", "user=local:snippets/u.yaml,network=local:snippets/n.yaml,vendor=local:snippets/wilco-agent.yaml"),
        ("vendor=nfs:snippets/mine.yaml", null),
        ("user=a:snippets/u.yaml,vendor=nfs:snippets/mine.yaml", null),
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Snippet_ShouldBeFixedAsciiAndPlacedByTheNodeScript", Snippet_ShouldBeFixedAsciiAndPlacedByTheNodeScript),
            ("Ready_WhenTheRecommendedNodeHasNoSnippets_ShouldRecommendOneThatHasAndOfferTheFix", Ready_WhenTheRecommendedNodeHasNoSnippets_ShouldRecommendOneThatHasAndOfferTheFix),
            ("NodesWithout_ShouldListNodesWhereTheStorageTakesNoSnippets", NodesWithout_ShouldListNodesWhereTheStorageTakesNoSnippets),
            ("Cicustom_ShouldAddTheVendorAndNeverReplaceOne", Cicustom_ShouldAddTheVendorAndNeverReplaceOne),
            ("Warns_ShouldSayItOnlyForALinuxTemplateOnANodeWithoutSnippets", Warns_ShouldSayItOnlyForALinuxTemplateOnANodeWithoutSnippets),
            ("Snippet_WhenTheNodeScriptPrintsIt_ShouldBeWrittenVerbatim", Snippet_WhenTheNodeScriptPrintsIt_ShouldBeWrittenVerbatim),
            ("Command_ShouldNeedVersion28AndCountAsAWrite", Command_ShouldNeedVersion28AndCountAsAWrite),
            ("Applies_WhenSetAndLinux_ShouldAskForTheSnippet", Applies_WhenSetAndLinux_ShouldAskForTheSnippet),
            ("""Setting_ShouldBeEmptyOrAStorageId ("", true)""", () => Setting_ShouldBeEmptyOrAStorageId("", true)),
            ("""Setting_ShouldBeEmptyOrAStorageId ("local", true)""", () => Setting_ShouldBeEmptyOrAStorageId("local", true)),
            ("""Setting_ShouldBeEmptyOrAStorageId ("nfs-snippets.1", true)""", () => Setting_ShouldBeEmptyOrAStorageId("nfs-snippets.1", true)),
            ("""Setting_ShouldBeEmptyOrAStorageId ("local; rm -rf /", false)""", () => Setting_ShouldBeEmptyOrAStorageId("local; rm -rf /", false)),
            ("""Setting_ShouldBeEmptyOrAStorageId ("1local", false)""", () => Setting_ShouldBeEmptyOrAStorageId("1local", false)));

        // <summary>ASCII ratchet: the snippet goes into the VM (cloud-init), the script's case also stays ASCII, with no apostrophe in the content.</summary>
        void Snippet_ShouldBeFixedAsciiAndPlacedByTheNodeScript()
        {
            var script = NodeSshRules.NodeScript();
            var command = script.Split('\n').SkipWhile(l => !l.TrimStart().StartsWith("snippet-agent)", StringComparison.Ordinal)).TakeWhile(l => !l.Contains(";;", StringComparison.Ordinal))
                .Append(script.Split('\n').First(l => l.Contains("echo \"snippet=", StringComparison.Ordinal)));
            var text = string.Join('\n', command) + NodeSshRules.AgentSnippet;

            Assert.Multiple(() =>
            {
                Assert.That(text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127), Is.EqualTo(-1), "ASCII pur");
                Assert.That(NodeSshRules.AgentSnippet, Does.Not.Contain("'"));
                Assert.That(NodeSshRules.AgentSnippet, Does.StartWith("#cloud-config\n").And.Contain("  - qemu-guest-agent\n").And.Contain("enable, --now, qemu-guest-agent"));
                Assert.That(script, Does.Contain("printf '%s\\n' '#cloud-config' 'packages:' '  - qemu-guest-agent' 'write_files:'"), "contenu fixe, rien de l'utilisateur");
                Assert.That(script, Does.Contain("pvesm status --content snippets").And.Contain("pvesm path \"$arg:snippets/wilco-agent.yaml\""));
                Assert.That(script, Does.Contain("snippet-agent) printf '%s' \"$arg\" | LC_ALL=C grep -Eq '^[A-Za-z][A-Za-z0-9._-]{0,63}$' || refuse"), "stockage contrôlé");
                Assert.That(script, Does.Not.Contain("@SNIPPET"));
            });
        }

        void NodesWithout_ShouldListNodesWhereTheStorageTakesNoSnippets()
        {
            StorageSummary[] storages =
            [
                Storage("local", "pve1", "iso,vztmpl,backup,snippets"), Storage("local", "pve2", "iso,vztmpl,backup"),
                Storage("local", "pve3", "iso, snippets", active: false)
            ];

            Assert.Multiple(() =>
            {
                Assert.That(AgentSnippetRules.NodesWithout("local", ["pve4", "pve1", "pve2", "pve3"], storages), Is.EqualTo(new[] { "pve2", "pve3", "pve4" }),
                    "sans le contenu, inactif, absent");
                Assert.That(AgentSnippetRules.NodesWithout("", ["pve2"], storages), Is.Empty, "sans réglage : rien à dire");
                Assert.That(AgentSnippetRules.Accepts("local", "pve1", storages), Is.True);
            });
        }

        void Cicustom_ShouldAddTheVendorAndNeverReplaceOne()
        {
            var fautes = new List<string>();
            foreach (var (existing, expected) in Cicustom_ShouldAddTheVendorAndNeverReplaceOneCases)
            {
                try { Check(existing, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({existing}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? existing, string? expected)
            {
                Assert.That(AgentSnippetRules.Cicustom(existing, "local"), Is.EqualTo(expected));
            }
        }

        void Warns_ShouldSayItOnlyForALinuxTemplateOnANodeWithoutSnippets()
        {
            string[] missing = ["pve2"];

            Assert.Multiple(() =>
            {
                Assert.That(AgentSnippetRules.Warns("local", missing, _Linux, "pve2"), Is.True);
                Assert.That(AgentSnippetRules.Warns("local", missing, _Linux, "pve1"), Is.False);
                Assert.That(AgentSnippetRules.Warns("local", missing, _Windows, "pve2"), Is.False);
                Assert.That(AgentSnippetRules.Warns("local", missing, null, "pve2"), Is.False, "ISO : pas de cloud-init");
                Assert.That(AgentSnippetRules.Warns(null, missing, _Linux, "pve2"), Is.False);
            });
        }

        // <summary>The printf of the node script, actually run, writes exactly the snippet (apostrophes, backslash, dollars and quotes of the VM script included).</summary>
        void Snippet_WhenTheNodeScriptPrintsIt_ShouldBeWrittenVerbatim()
        {
            var printf = NodeSshRules.NodeScript().Split('\n').First(l => l.Contains("printf '%s\\n' '#cloud-config'", StringComparison.Ordinal)).Trim();
            printf = printf[..printf.IndexOf(" > \"$snippet.new\"", StringComparison.Ordinal)];
            var info = new System.Diagnostics.ProcessStartInfo("sh") { RedirectStandardOutput = true };
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(printf);
            using var process = System.Diagnostics.Process.Start(info)!;
            var written = process.StandardOutput.ReadToEnd();
            process.WaitForExit();

            Assert.That(written, Is.EqualTo(NodeSshRules.AgentSnippet));
        }

        void Command_ShouldNeedVersion28AndCountAsAWrite()
        {
            Assert.Multiple(() =>
            {
                Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(NodeSshRules.AgentSnippetQgaSince));
                Assert.That(NodeSshRules.MinVersion(NodeSshCommand.SnippetAgent), Is.EqualTo(NodeSshRules.AgentSnippetQgaSince), "reçue par self-update : le snippet débloque aussi guest-exec");
                Assert.That(NodeSshRules.Modifies(NodeSshCommand.SnippetAgent), Is.True, "armement et audit");
                Assert.That(NodeSshRules.Wire(NodeSshCommand.SnippetAgent, "local"), Is.EqualTo("snippet-agent local"));
                Assert.That(AgentSnippetRules.Volume("local"), Is.EqualTo("local:snippets/wilco-agent.yaml"));
            });
        }

        void Applies_WhenSetAndLinux_ShouldAskForTheSnippet()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AgentSnippetRules.Applies("local", _Linux), Is.True);
                Assert.That(AgentSnippetRules.Applies("", _Linux), Is.False, "base neutre : rien n'est posé");
                Assert.That(AgentSnippetRules.Applies(" ", _Linux), Is.False);
                Assert.That(AgentSnippetRules.Applies("local", _Windows), Is.False, "cloudbase-init, pas de paquets");
            });
        }

        void Setting_ShouldBeEmptyOrAStorageId(string value, bool accepted)
        {
            Assert.Multiple(() =>
            {
                Assert.That(SettingRules.Validate(ModelesSettings.SnippetsStorage, value) is null, Is.EqualTo(accepted));
                Assert.That(ModelesSettings.SnippetsStorage.Default, Is.Empty, "valeur neutre de la base");
            });
        }
    }
}
