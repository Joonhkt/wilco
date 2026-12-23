using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Automatic update of the scripts at startup: decision per server and summary line of the log.</summary>
[TestFixture]
public sealed class ScriptsAutoRulesTests
{
    private static readonly int _App = NodeScriptVersion.Of(0, 50, 1, 2);

    private static ScriptsAutoNode Node(int? version, bool joined = true, bool online = true, bool maintenance = false, bool job = false) =>
        new("DC", "pve1", joined, version, online, maintenance, job);

    [Test]
    public void Decide_WhenEachCaseIsMet_ShouldUpdateOnlyAnOutdatedFreeOnlineNodeAndNameTheSkipReason()
    {
        var old = NodeScriptVersion.Of(0, 50, 1, 1);
        Assert.Multiple(() =>
        {
            Assert.That(ScriptsAutoRules.Decide(Node(old), _App), Is.EqualTo((ScriptsAutoVerdict.Update, ScriptsAutoSkip.None)));
            Assert.That(ScriptsAutoRules.Decide(Node(73), _App), Is.EqualTo((ScriptsAutoVerdict.Update, ScriptsAutoSkip.None)), "ancien entier");
            Assert.That(ScriptsAutoRules.Decide(Node(_App), _App).Verdict, Is.EqualTo(ScriptsAutoVerdict.Nothing), "à jour");
            Assert.That(ScriptsAutoRules.Decide(Node(_App + 1), _App).Verdict, Is.EqualTo(ScriptsAutoVerdict.Nothing), "plus récent : jamais ramené");
            Assert.That(ScriptsAutoRules.Decide(Node(null), _App).Verdict, Is.EqualTo(ScriptsAutoVerdict.Nothing), "version jamais lue");
            Assert.That(ScriptsAutoRules.Decide(Node(old, joined: false), _App), Is.EqualTo((ScriptsAutoVerdict.Skip, ScriptsAutoSkip.NoKey)));
            Assert.That(ScriptsAutoRules.Decide(Node(1), _App), Is.EqualTo((ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Reinstall)));
            Assert.That(ScriptsAutoRules.Decide(Node(old, online: false), _App), Is.EqualTo((ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Offline)));
            Assert.That(ScriptsAutoRules.Decide(Node(old, maintenance: true), _App), Is.EqualTo((ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Maintenance)));
            Assert.That(ScriptsAutoRules.Decide(Node(old, job: true), _App), Is.EqualTo((ScriptsAutoVerdict.Skip, ScriptsAutoSkip.Job)));
        });
    }

    [Test]
    public void LogLine_WhenSomeFailOrAreSkipped_ShouldStartWithThePrefixAndCountAndNameThem()
    {
        var outcomes = new[] { new ScriptsAutoOutcome("DC", "pve1", true, null), new ScriptsAutoOutcome("DC", "pve2", false, "hors d'atteinte") };
        var skipped = new[] { (Node(73, online: false) with { Node = "pve3" }, ScriptsAutoSkip.Offline) };

        Assert.Multiple(() =>
        {
            Assert.That(ScriptsAutoRules.LogLine(outcomes, skipped),
                Is.EqualTo("SCRIPTS-AUTO: updated=1 skipped=1 failed=1 | failed: DC/pve2 (hors d'atteinte) | skipped: DC/pve3 (offline)"));
            Assert.That(ScriptsAutoRules.LogLine([], []), Is.EqualTo("SCRIPTS-AUTO: updated=0 skipped=0 failed=0"));
        });
    }
}
