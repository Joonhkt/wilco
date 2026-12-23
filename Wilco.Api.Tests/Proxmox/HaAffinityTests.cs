using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

[TestFixture]
public sealed class HaAffinityTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Resolve_WhenPve8Group_ShouldTakeNodesRestrictionAndNofailback", Resolve_WhenPve8Group_ShouldTakeNodesRestrictionAndNofailback),
            ("Placements_WhenGroupsAndRules_ShouldListGroupsFirstWithNodesByPriority", Placements_WhenGroupsAndRules_ShouldListGroupsFirstWithNodesByPriority),
            ("Resolve_WhenPve9NodeAffinityRule_ShouldUseStrictAndResourceFailback", Resolve_WhenPve9NodeAffinityRule_ShouldUseStrictAndResourceFailback),
            ("FailbackWrites_WhenTheBoxIsLeftAsShown_ShouldOnlyWriteTheAddedVms", FailbackWrites_WhenTheBoxIsLeftAsShown_ShouldOnlyWriteTheAddedVms),
            ("FailbackResets_WhenVmsLeaveTheRule_ShouldPutBackTheDefaultOnThoseWithFailbackOff", FailbackResets_WhenVmsLeaveTheRule_ShouldPutBackTheDefaultOnThoseWithFailbackOff),
            ("ParseNodes_ShouldReadPrioritiesAndDefaultToZero", ParseNodes_ShouldReadPrioritiesAndDefaultToZero),
            ("SendsAwayFrom_WhenStrictRuleWithoutTheNode_ShouldNameThePreferredNode", () => Assert.That(
                HaAffinityRules.SendsAwayFrom(new HaAffinity("r", new Dictionary<string, int> { ["pve1"] = 1, ["pve2"] = 2 }, true, false), "pve3"), Is.EqualTo("pve2"))),
            ("SendsAwayFrom_WhenLessPreferredWithFailback_ShouldNameThePreferredNode", () => Assert.That(
                HaAffinityRules.SendsAwayFrom(new HaAffinity("r", new Dictionary<string, int> { ["pve1"] = 1, ["pve2"] = 2 }, false, true), "pve1"), Is.EqualTo("pve2"))),
            ("SendsAwayFrom_WhenLessPreferredWithoutFailback_ShouldBeNull", () => Assert.That(
                HaAffinityRules.SendsAwayFrom(new HaAffinity("r", new Dictionary<string, int> { ["pve1"] = 1, ["pve2"] = 2 }, false, false), "pve1"), Is.Null)),
            ("SendsAwayFrom_WhenTheNodeIsAmongTheMostPreferred_ShouldBeNull", () => Assert.That(
                HaAffinityRules.SendsAwayFrom(new HaAffinity("r", new Dictionary<string, int> { ["pve1"] = 2, ["pve2"] = 2 }, true, true), "pve1"), Is.Null)),
            ("""ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback ("pve3", "pve1", true, true)""", () => ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback("pve3", "pve1", true, true)),
            ("""ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback ("pve3", "pve2", true, true)""", () => ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback("pve3", "pve2", true, true)),
            ("""ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback ("pve2", "pve3", true, false)""", () => ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback("pve2", "pve3", true, false)),
            ("""ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback ("pve3", "pve4", true, true)""", () => ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback("pve3", "pve4", true, true)),
            ("""ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback ("pve3", "pve1", false, false)""", () => ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback("pve3", "pve1", false, false)),
            ("""ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback ("pve1", "pve2", true, false)""", () => ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback("pve1", "pve2", true, false)),
            ("Placements_WhenNothingIsDefined_ShouldBeEmpty", Placements_WhenNothingIsDefined_ShouldBeEmpty));

        void Resolve_WhenPve8Group_ShouldTakeNodesRestrictionAndNofailback()
        {
            var affinity = HaAffinityRules.Resolve(
                [new PveHaResourceEntry { Sid = "vm:101", Group = "prod" }, new PveHaResourceEntry { Sid = "vm:102", Group = "batch" }],
                [
                    new PveHaGroup { Group = "prod", Nodes = "pve3:2,pve2:1", Restricted = 0, Nofailback = 0 },
                    new PveHaGroup { Group = "batch", Nodes = "pve1", Restricted = 1, Nofailback = 1 }
                ], []);

            Assert.Multiple(() =>
            {
                Assert.That(affinity["vm:101"].Failback, Is.True);
                Assert.That(affinity["vm:101"].Restricted, Is.False);
                Assert.That(affinity["vm:101"].Label, Is.EqualTo("groupe HA « prod »"));
                Assert.That(affinity["vm:102"].Failback, Is.False);
                Assert.That(HaAffinityRules.AllowedNodes(affinity["vm:102"]), Is.EquivalentTo(new[] { "pve1" }));
                Assert.That(HaAffinityRules.AllowedNodes(affinity["vm:101"]), Is.Null);
            });
        }

        void Placements_WhenGroupsAndRules_ShouldListGroupsFirstWithNodesByPriority()
        {
            var placements = HaAffinityRules.Placements(
                [new PveHaGroup { Group = "prod", Nodes = "pve1:1,pve3:2,pve2:1", Restricted = 1, Nofailback = 1 }],
                [
                    new PveHaRule { Rule = "keep-apart", Type = "resource-affinity", Resources = "vm:101, vm:105", Affinity = "negative" },
                    new PveHaRule { Rule = "db", Type = "node-affinity", Nodes = "pve2", Strict = 1, Disabled = 1 }
                ]);

            Assert.Multiple(() =>
            {
                Assert.That(placements.Select(p => p.Name), Is.EqualTo(new[] { "prod", "db", "keep-apart" }));
                Assert.That(placements[0].Nodes.Select(n => $"{n.Node}:{n.Priority}"), Is.EqualTo(new[] { "pve3:2", "pve1:1", "pve2:1" }));
                Assert.That(placements[0] is { Kind: "group", Restricted: true, NoFailback: true }, Is.True);
                Assert.That(placements[1] is { Kind: "node-affinity", Restricted: true, Disabled: true }, Is.True);
                Assert.That(placements[2].Resources, Is.EqualTo(new[] { "vm:101", "vm:105" }));
                Assert.That(placements[2].Affinity, Is.EqualTo("negative"));
            });
        }

        void Resolve_WhenPve9NodeAffinityRule_ShouldUseStrictAndResourceFailback()
        {
            var affinity = HaAffinityRules.Resolve(
                [new PveHaResourceEntry { Sid = "vm:101", Failback = 0 }, new PveHaResourceEntry { Sid = "vm:105" }],
                [],
                [
                    new PveHaRule { Rule = "ha-group-prod", Type = "node-affinity", Resources = "vm:101,vm:105", Nodes = "pve3:2,pve2", Strict = 1 },
                    new PveHaRule { Rule = "keep-apart", Type = "resource-affinity", Resources = "vm:101,vm:105" },
                    new PveHaRule { Rule = "off", Type = "node-affinity", Resources = "vm:105", Nodes = "pve1", Disabled = 1 }
                ]);

            Assert.Multiple(() =>
            {
                Assert.That(affinity["vm:101"].Failback, Is.False, "failback=0 sur la ressource");
                Assert.That(affinity["vm:105"].Failback, Is.True);
                Assert.That(affinity["vm:105"].Restricted, Is.True);
                Assert.That(affinity["vm:105"].Label, Is.EqualTo("règle HA « ha-group-prod »"));
            });
        }

        void FailbackWrites_WhenTheBoxIsLeftAsShown_ShouldOnlyWriteTheAddedVms()
        {
            // vm:102 has its failback turned off in Proxmox, not the others: the box shows "yes". Editing the nodes alone does not rewrite it.
            var current = new Dictionary<string, bool> { ["vm:101"] = true, ["vm:102"] = false, ["vm:105"] = false };
            var previous = new HaPlacementDto { Name = "prod", Kind = "node-affinity", Resources = ["vm:101", "vm:102"], NoFailback = false };
            var request = new HaRuleRequest { Name = "prod", Failback = true, Resources = ["vm:101", "vm:102", "vm:105"] };

            Assert.Multiple(() =>
            {
                Assert.That(HaAffinityRules.FailbackWrites(current, previous, request), Is.EqualTo(new[] { "vm:105" }), "seule la VM ajoutée suit la case");
                Assert.That(HaAffinityRules.FailbackWrites(current, previous, request with { Failback = false }), Is.EqualTo(new[] { "vm:101" }),
                    "case décochée : toutes celles qui diffèrent");
                Assert.That(HaAffinityRules.FailbackWrites(current, null, request), Is.EqualTo(new[] { "vm:102", "vm:105" }), "création : toutes celles qui diffèrent");
            });
        }

        void FailbackResets_WhenVmsLeaveTheRule_ShouldPutBackTheDefaultOnThoseWithFailbackOff()
        {
            var current = new Dictionary<string, bool> { ["vm:101"] = false, ["vm:102"] = true, ["vm:103"] = false };

            Assert.Multiple(() =>
            {
                Assert.That(HaAffinityRules.FailbackResets(current, ["vm:101", "vm:102", "vm:103"], ["vm:103"]), Is.EqualTo(new[] { "vm:101" }),
                    "retirée et coupée : remise à 1 ; retirée mais déjà à 1 : rien ; gardée : rien");
                Assert.That(HaAffinityRules.FailbackResets(current, ["vm:101", "vm:103", "vm:999"], []), Is.EqualTo(new[] { "vm:101", "vm:103" }),
                    "règle supprimée : toutes ses VM en sortent ; une ressource disparue est ignorée");
            });
        }

        void ParseNodes_ShouldReadPrioritiesAndDefaultToZero()
        {
            var priorities = HaAffinityRules.ParseNodes("pve1:2,pve2:1, pve3");

            Assert.That(priorities, Is.EquivalentTo(new Dictionary<string, int> { ["pve1"] = 2, ["pve2"] = 1, ["pve3"] = 0 }));
        }

        void ReturnsTo_ShouldOnlyWarnWhenTheSourceIsPreferredWithFailback(string source, string target, bool failback, bool expected)
        {
            var affinity = new HaAffinity("groupe HA « prod »", HaAffinityRules.ParseNodes("pve3:2,pve2:1,pve1:1"), false, failback);

            Assert.That(HaAffinityRules.ReturnsTo(affinity, source, target), Is.EqualTo(expected));
        }

        void Placements_WhenNothingIsDefined_ShouldBeEmpty() =>
            Assert.That(HaAffinityRules.Placements([], []), Is.Empty);
    }
}
