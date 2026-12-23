using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class MaintenanceReturnCheckTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Summary_WhenAllBack_ShouldNotWarn", Summary_WhenAllBack_ShouldNotWarn),
            ("Summary_WhenSomeMissing_ShouldWarnAndNameThem", Summary_WhenSomeMissing_ShouldWarnAndNameThem),
            ("Summary_WhenOnlyHeldByAHaRule_ShouldWarnWithTheRuleAndPreferredNode", Summary_WhenOnlyHeldByAHaRule_ShouldWarnWithTheRuleAndPreferredNode),
            ("Summary_WhenMissingAndHeld_ShouldCountBothAndNameEach", Summary_WhenMissingAndHeld_ShouldCountBothAndNameEach));

        void Summary_WhenAllBack_ShouldNotWarn()
        {
            var (message, warn) = MaintenanceReturnCheck.Summary(12, [], "pve2");
            Assert.Multiple(() =>
            {
                Assert.That(warn, Is.False);
                Assert.That(message, Does.Contain("12 VM sur 12").And.Contain("pve2"));
            });
        }

        void Summary_WhenSomeMissing_ShouldWarnAndNameThem()
        {
            var (message, warn) = MaintenanceReturnCheck.Summary(12, ["web (101)", "db (102)"], "pve2");
            Assert.Multiple(() =>
            {
                Assert.That(warn, Is.True);
                Assert.That(message, Does.Contain("10 VM sur 12").And.Contain("web (101)\ndb (102)"));
            });
        }
    
        void Summary_WhenOnlyHeldByAHaRule_ShouldWarnWithTheRuleAndPreferredNode()
        {
            var (message, warn) = MaintenanceReturnCheck.Summary(66, [], "pve-node-13", [new ReturnHeld("vm-dc-demo (990110)", "règle HA « dc »", "pve-node-11")]);
            Assert.Multiple(() =>
            {
                Assert.That(warn, Is.True);
                Assert.That(message, Does.Contain("65 VM sur 66").And.Contain("vm-dc-demo (990110) (règle HA « dc » préfère pve-node-11)"));
                Assert.That(message, Does.Not.Contain("Manquantes"), "une VM retenue par une règle n'est pas à relancer");
            });
        }

        void Summary_WhenMissingAndHeld_ShouldCountBothAndNameEach()
        {
            var (message, warn) = MaintenanceReturnCheck.Summary(66, ["vm-kuma (990111)"], "pve-node-13",
                [new ReturnHeld("vm-dc-demo (990110)", "règle HA « dc »", "pve-node-11")]);
            Assert.Multiple(() =>
            {
                Assert.That(warn, Is.True);
                Assert.That(message, Does.Contain("64 VM sur 66").And.Contain("Manquantes : vm-kuma (990111)").And.Contain("règle HA « dc » préfère pve-node-11"));
            });
        }
    }
}
