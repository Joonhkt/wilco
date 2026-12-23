using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Datacenter firewall of the fake Proxmox: a single "digest" for the whole cluster.fw, checked at write like Proxmox.</summary>
[TestFixture]
public sealed class FakePveFirewallTests
{
    [Test]
    public void FirewallDigest_WhenTheFileChangedSinceItWasRead_ShouldRefuseLikeProxmox()
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
        var digest = (string)state.FirewallRules()[0]["digest"]!;
        state.SaveFirewallAlias(null, new Dictionary<string, string> { ["name"] = "nas", ["cidr"] = "10.0.100.50" });
        var current = (string)state.FirewallRules()[0]["digest"]!;

        Assert.Multiple(() =>
        {
            Assert.That(current, Is.Not.EqualTo(digest).And.EqualTo(state.FirewallOptions()["digest"]), "un seul digest pour tout le fichier");
            Assert.That(() => state.DeleteFirewallRule(1, digest), Throws.TypeOf<FakePveException>().With.Message.Contains("detected modified configuration"));
            Assert.That(() => state.UpdateFirewallRule(1, new Dictionary<string, string> { ["action"] = "DROP", ["digest"] = digest }),
                Throws.TypeOf<FakePveException>());
            Assert.That(state.FirewallRules()[1]["action"], Is.EqualTo("ACCEPT"), "rien d'écrit");
            Assert.That(() => state.DeleteFirewallRule(1, current), Throws.Nothing, "version à jour");
        });
    }

    [Test]
    public void UpdateFirewallGroupRule_WhenEditedWithoutMove_ShouldKeepTheGroupRules()
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
        state.SaveFirewallGroup(new Dictionary<string, string> { ["group"] = "grp-test" });
        state.AddFirewallGroupRule("grp-test", new Dictionary<string, string> { ["type"] = "in", ["action"] = "ACCEPT", ["proto"] = "tcp", ["dport"] = "80" });
        state.AddFirewallGroupRule("grp-test", new Dictionary<string, string> { ["type"] = "in", ["action"] = "ACCEPT", ["proto"] = "tcp", ["dport"] = "443" });

        state.UpdateFirewallGroupRule("grp-test", 0, new Dictionary<string, string> { ["comment"] = "edited" });

        var rules = state.FirewallGroup("grp-test");
        Assert.That(rules, Has.Count.EqualTo(2));
        Assert.That(rules[0]["comment"], Is.EqualTo("edited"));
    }

    [Test]
    public void AddHostFirewallRule_WhenPosIsGiven_ShouldInsertFirstLikeProxmox()
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
        var before = state.HostFirewallRules("pve-node-01").Count;

        state.AddHostFirewallRule("pve-node-01", new Dictionary<string, string> { ["type"] = "in", ["action"] = "DROP", ["pos"] = "1", ["comment"] = "new" });

        var rules = state.HostFirewallRules("pve-node-01");
        Assert.That(rules, Has.Count.EqualTo(before + 1));
        Assert.That(rules[0]["comment"], Is.EqualTo("new"));
    }

    [Test]
    public void DefaultSshScriptVersion_ShouldEqualTheScriptShippedByTheApp()
    {
        Assert.That(FakePveOptions.DefaultSshScriptVersion, Is.EqualTo(global::Entities.Services.NodeSshRules.ScriptVersion));
        Assert.That(FakePveOptions.FromEnvironment().SshScriptVersion, Is.EqualTo(global::Entities.Services.NodeSshRules.ScriptVersion));
        // The fake writes and rereads the version like the application (rank of NodeScriptVersion, without referencing Entities).
        foreach (var text in new[] { "2", "73", "0.50.1.1", "0.51.0", "1.0.0-beta.2" })
            Assert.That(FakeScriptVersion.Text(FakeScriptVersion.Parse(text)!.Value), Is.EqualTo(global::Entities.Services.NodeScriptVersion.Text(global::Entities.Services.NodeScriptVersion.Parse(text))), text);
    }

    [Test]
    public void DeleteReplication_WhenTheJobWasCreatedThenDeleted_ShouldAllowCreatingItAgain()
    {
        var state = new FakePveState(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });
        Dictionary<string, string>? form = null;
        foreach (var node in new[] { "pve-node-01", "pve-node-02", "pve-node-03" })
        {
            var attempt = new Dictionary<string, string> { ["id"] = "100-1", ["target"] = node, ["type"] = "local" };
            try
            {
                state.AddReplication(attempt);
                form = attempt;
                break;
            }
            catch (FakePveException)
            {
                // VM 100 is already on this node: we try the next one.
            }
        }

        Assert.That(form, Is.Not.Null);
        state.DeleteReplication("100-1");
        Assert.That(() => state.AddReplication(form!), Throws.Nothing);
    }
}
