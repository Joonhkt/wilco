using System.Diagnostics;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Automatic firewall rollback: keep/undo decision, refusal when the guard cannot be set, timer delay,
///     read-only groups; script verbs (order of actions, restore run in a temporary folder).
/// </summary>
[TestFixture]
public sealed class FirewallGuardRulesTests
{
    private static readonly Dictionary<string, int?> _Joined = new(StringComparer.Ordinal) { ["pve1"] = NodeSshRules.ScriptVersion, ["pve2"] = NodeSshRules.ScriptVersion };

    [Test]
    public void Decide_WhenEveryNodeAnswersByApiAndKey_ShouldKeep() =>
        Assert.That(FirewallGuardRules.Decide([new("pve1", true, true), new("pve2", true, true)]), Is.EqualTo(new FirewallGuardVerdict(true, null)));

    [Test]
    public void Decide_WhenOneNodeLosesTheApiOrTheKey_ShouldRevertAndNameWhatIsLost()
    {
        var api = FirewallGuardRules.Decide([new("pve1", true, true), new("pve2", false, true)]);
        var key = FirewallGuardRules.Decide([new("pve1", true, false)]);
        var none = FirewallGuardRules.Decide([]);

        Assert.Multiple(() =>
        {
            Assert.That(api.Keep, Is.False);
            Assert.That(api.Lost, Does.Contain("pve2").And.Contain("8006").And.Not.Contain("pve1"));
            Assert.That(key.Keep, Is.False);
            Assert.That(key.Lost, Does.Contain("pve1").And.Contain("22"));
            Assert.That(none.Keep, Is.False, "rien vérifié : jamais gardé");
        });
    }

    [TestCase("held=1790000000 waiting", FirewallHeld.Waiting)]
    [TestCase("version=1\nheld=1790000000 retry\n", FirewallHeld.Retry)]
    [TestCase("held=1790000000 newer\r\n", FirewallHeld.Newer)]
    [TestCase("held=1790000000 other", null)]
    [TestCase("held=99999999999999 newer", null)]
    [TestCase("held=newer", null)]
    [TestCase("", null)]
    public void Held_WhenTheNodeAnswers_ShouldReadSinceWhenAndWhy(string output, FirewallHeld? why) =>
        Assert.That(FirewallGuardRules.Held(output), Is.EqualTo(why is { } known ? (DateTimeOffset.FromUnixTimeSeconds(1790000000), known) : null));

    [Test]
    public void Blocked_WhenTheGuardCannotBeSetOnANode_ShouldRefuseWithTheReason()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FirewallGuardRules.Blocked(true, _Joined, ["pve1", "pve2"]), Is.Null);
            Assert.That(FirewallGuardRules.Blocked(false, _Joined, ["pve1"]), Is.Not.Null, "pas de clé");
            Assert.That(FirewallGuardRules.Blocked(true, _Joined, []), Is.Not.Null, "aucun nœud");
            Assert.That(FirewallGuardRules.Blocked(true, _Joined, ["pve3"]), Does.Contain("pve3"), "nœud sans clé posée");
            Assert.That(FirewallGuardRules.Blocked(true, new Dictionary<string, int?> { ["pve1"] = null }, ["pve1"]), Does.Contain("pve1"));
            Assert.That(FirewallGuardRules.Blocked(true, new Dictionary<string, int?> { ["pve1"] = 1 }, ["pve1"]), Does.Contain("pve1"), "script à recoller");
            Assert.That(FirewallGuardRules.Blocked(true, new Dictionary<string, int?> { ["pve1"] = NodeSshRules.FwGuardSince - 1 }, ["pve1"]), Is.Null,
                "script qui se met à jour seul : remplacé avant fw-guard");
        });
    }

    [Test]
    public void GuardSeconds_WhenTheWaitIsLong_ShouldLeaveTheCheckTimeBeforeTheTimer()
    {
        Assert.Multiple(() =>
        {
            Assert.That(FirewallGuardRules.GuardSeconds(60, 15), Is.EqualTo(60));
            Assert.That(FirewallGuardRules.GuardSeconds(30, 100), Is.EqualTo(100 + FirewallGuardRules.CheckMarginSeconds));
            Assert.That(FirewallGuardRules.GuardSeconds(5, 0), Is.EqualTo(NodeSshRules.NetRevertMinSeconds));
            Assert.That(FirewallGuardRules.GuardSeconds(5000, 0), Is.EqualTo(NodeSshRules.NetRevertMaxSeconds));
        });
    }

    [Test]
    public void GroupReadOnly_WhenANodeFirewallIsUnreadable_ShouldNameIt()
    {
        Assert.That(FirewallGuardRules.GroupReadOnly([]), Is.Null);
        Assert.That(FirewallGuardRules.GroupReadOnly(["pve2", "pve1"]), Does.Contain("pve1\npve2"));
    }

    [Test]
    public void Script_WhenFirewallVerbsAreRead_ShouldSaveBeforeTheTimerAndUseOneLock()
    {
        var script = NodeSshRules.NodeScript();
        var guard = script[script.IndexOf("  fw-guard)", StringComparison.Ordinal)..script.IndexOf("  fw-keep)", StringComparison.Ordinal)];
        var keep = script[script.IndexOf("  fw-keep)", StringComparison.Ordinal)..script.IndexOf("  fw-revert)", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(NodeSshRules.ScriptVersion, Is.GreaterThanOrEqualTo(67));
            Assert.That(NodeSshRules.Wire(NodeSshCommand.FwGuard, "60"), Is.EqualTo("fw-guard 60"));
            Assert.That(NodeSshRules.MinVersion(NodeSshCommand.FwRevert), Is.EqualTo(NodeSshRules.FwGuardSince));
            Assert.That(NodeSshRules.Modifies(NodeSshCommand.FwGuard) && NodeSshRules.Modifies(NodeSshCommand.FwKeep) && NodeSshRules.Modifies(NodeSshCommand.FwRevert), Is.True,
                "armés et audités");
            Assert.That(guard.IndexOf("fw_keep_copy cluster.fw", StringComparison.Ordinal), Is.LessThan(guard.IndexOf("systemd-run", StringComparison.Ordinal)), "copies avant la minuterie");
            Assert.That(guard, Does.Contain("--unit=wilco-fw-revert --on-active=\"${arg}s\"").And.Contain("exec systemctl start --no-block $fw_unit"), "la minuterie lance l'unité du retour");
            Assert.That(guard, Does.Contain("$pve/nodes/$node/host.fw"));
            Assert.That(guard, Does.Contain($"-ge {NodeSshRules.NetRevertMinSeconds} ]"));
            Assert.That(keep, Does.Contain("one_change fw"), "garder et revenir sous le même verrou");
        });
    }

    [Test]
    public void Script_WhenFwPutRestores_ShouldRewriteOnlyChangedFilesAndRemoveNewOnes()
    {
        if (!File.Exists("/bin/sh"))
            Assert.Ignore("pas de /bin/sh ici");
        var script = NodeSshRules.NodeScript().Split('\n');
        var start = Array.FindIndex(script, l => l.StartsWith("fw_put() {", StringComparison.Ordinal));
        var end = Array.FindIndex(script, start, l => l == "}");
        var function = string.Join('\n', script[start..(end + 1)]);
        var dir = Path.Combine(Path.GetTempPath(), $"wilco-fw-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "saved"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "saved", "cluster.fw"), "[OPTIONS]\nenable: 1\n");
            File.WriteAllText(Path.Combine(dir, "cluster.fw"), "[OPTIONS]\nenable: 1\n[RULES]\nIN DROP -p tcp -dport 8006\n");
            File.WriteAllText(Path.Combine(dir, "saved", "host.fw.absent"), "");
            File.WriteAllText(Path.Combine(dir, "host.fw"), "[RULES]\nIN DROP -p tcp -dport 22\n");
            File.WriteAllText(Path.Combine(dir, "saved", "same.fw"), "même\n");
            File.WriteAllText(Path.Combine(dir, "same.fw"), "même\n");
            var body = $"{function}\nfw_saved='{dir}/saved'\nls -i '{dir}/same.fw'\nfw_put cluster.fw '{dir}/cluster.fw' && fw_put host.fw '{dir}/host.fw' && fw_put same.fw '{dir}/same.fw'\nls -i '{dir}/same.fw'\n";
            using var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", body]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            Assert.Multiple(() =>
            {
                Assert.That(process.ExitCode, Is.Zero, error);
                Assert.That(File.ReadAllText(Path.Combine(dir, "cluster.fw")), Is.EqualTo("[OPTIONS]\nenable: 1\n"), "fichier changé : remis");
                Assert.That(File.Exists(Path.Combine(dir, "host.fw")), Is.False, "absent avant : retiré");
                Assert.That(output, Has.Length.EqualTo(2));
                Assert.That(output[0], Is.EqualTo(output[1]), "fichier identique (déjà remis par un autre nœud) : pas réécrit");
                Assert.That(Directory.GetFiles(dir, "*.tmp.*"), Is.Empty, "aucun fichier temporaire laissé");
            });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
