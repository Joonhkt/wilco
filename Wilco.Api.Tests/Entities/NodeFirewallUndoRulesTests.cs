using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Cancel" of the copied host firewall: only the copied rules, still at the top and in the same order, are removed.</summary>
[TestFixture]
public sealed class NodeFirewallUndoRulesTests
{
    [Test]
    public void Untouched_WhenTheTopRulesChangedOrAreNotKnown_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NodeFirewallUndoRules.Untouched(2, ["a", "b"], ["a", "b"]), Is.True);
            Assert.That(NodeFirewallUndoRules.Untouched(2, ["a", "b"], ["x", "a"]), Is.False, "règle ajoutée au-dessus");
            Assert.That(NodeFirewallUndoRules.Untouched(2, ["a", "b"], ["b", "a"]), Is.False, "ordre changé");
            Assert.That(NodeFirewallUndoRules.Untouched(2, ["a", "b"], ["a"]), Is.False, "une déjà retirée");
            Assert.That(NodeFirewallUndoRules.Untouched(2, ["a"], ["a"]), Is.False, "compte et règles différents");
            Assert.That(NodeFirewallUndoRules.Untouched(2, null, ["a", "b"]), Is.False);
            Assert.That(NodeFirewallUndoRules.Untouched(2, ["a", "b"], null), Is.False, "illisible");
            Assert.That(NodeFirewallUndoRules.Untouched(0, null, null), Is.True, "aucune règle copiée");
        });
    }
}
