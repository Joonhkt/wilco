using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class NodeReceiveRulesTests
{
    private static readonly Dictionary<string, string> _Active = new(StringComparer.Ordinal) { ["pve2"] = "Mise à jour de pve2" };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Mark_WhenNodesAreListed_ShouldGiveEachItsReason", Mark_WhenNodesAreListed_ShouldGiveEachItsReason),
            ("Evacuation_WhenSeveralAuthorsAndDates_ShouldKeepTheOldestDateAndNoAuthor", Evacuation_WhenSeveralAuthorsAndDates_ShouldKeepTheOldestDateAndNoAuthor),
            ("EvacuatedBanner_WhenGuestsAreKnown_ShouldNameThemOnOneLine", EvacuatedBanner_WhenGuestsAreKnown_ShouldNameThemOnOneLine),
            ("Unavailable_WhenSourceIsInMaintenance_ShouldListTheOthersOnly", Unavailable_WhenSourceIsInMaintenance_ShouldListTheOthersOnly),
            ("Maintenance_WhenTheLrmIsInMaintenance_ShouldSayHaMaintenance", Maintenance_WhenTheLrmIsInMaintenance_ShouldSayHaMaintenance),
            ("Maintenance_WhenTheApplicationMaintainsTheNode_ShouldNameTheJobEvenUnderHaMaintenance", Maintenance_WhenTheApplicationMaintainsTheNode_ShouldNameTheJobEvenUnderHaMaintenance),
            ("""CanReceive_WhenTheNodeIsNotInMaintenance_ShouldBeTrue ("active")""", () => CanReceive_WhenTheNodeIsNotInMaintenance_ShouldBeTrue("active")),
            ("""CanReceive_WhenTheNodeIsNotInMaintenance_ShouldBeTrue ("idle")""", () => CanReceive_WhenTheNodeIsNotInMaintenance_ShouldBeTrue("idle")),
            ("CanReceive_WhenTheNodeIsNotInMaintenance_ShouldBeTrue (null)", () => CanReceive_WhenTheNodeIsNotInMaintenance_ShouldBeTrue(null)));

        void Mark_WhenNodesAreListed_ShouldGiveEachItsReason()
        {
            NodeSummary[] nodes = [Node("pve1"), Node("pve2"), Node("pve3")];

            var marked = NodeReceiveRules.Mark(nodes, new Dictionary<string, string> { ["pve1"] = "maintenance", ["pve3"] = "active" }, _Active);

            Assert.Multiple(() =>
            {
                Assert.That(marked[0].Maintenance, Is.EqualTo(Messages.Placement_NodeHaMaintenance));
                Assert.That(marked[1].Maintenance, Does.Contain("Mise à jour de pve2"));
                Assert.That(marked[2].Maintenance, Is.Null);
            });
        }

        void Evacuation_WhenSeveralAuthorsAndDates_ShouldKeepTheOldestDateAndNoAuthor()
        {
            var first = new DateTimeOffset(2026, 10, 30, 9, 0, 0, TimeSpan.Zero);
            var later = first.AddDays(2);

            Assert.Multiple(() =>
            {
                Assert.That(NodeReceiveRules.Evacuation([(later, "claude"), (first, "admin")]), Is.EqualTo((first, (string?)null)));
                Assert.That(NodeReceiveRules.Evacuation([(later, "admin"), (first, "admin")]), Is.EqualTo((first, "admin")));
                Assert.That(NodeReceiveRules.Evacuation([]), Is.EqualTo(((DateTimeOffset?)null, (string?)null)));
            });
        }

        void EvacuatedBanner_WhenGuestsAreKnown_ShouldNameThemOnOneLine()
        {
            PendingReturnGuestDto G(int id, string name) => new(id, name, "pve-demo3");
            var four = new[] { G(104, "vm-win1"), G(105, "lab-b"), G(106, "lab-c"), G(107, "lab-d") };

            Assert.Multiple(() =>
            {
                Assert.That(NodeReceiveRules.EvacuatedBanner(1, [four[0]]), Is.EqualTo("vm-win1 évacuée vers pve-demo3"));
                Assert.That(NodeReceiveRules.EvacuatedBanner(2, four[..2]), Is.EqualTo("vm-win1 et lab-b évacuées"));
                Assert.That(NodeReceiveRules.EvacuatedBanner(4, four), Is.EqualTo("vm-win1, lab-b et 2 autres évacuées"));
                Assert.That(NodeReceiveRules.EvacuatedBanner(3, four[..3]), Is.EqualTo("vm-win1, lab-b et 1 autre évacuées"));
                Assert.That(NodeReceiveRules.EvacuatedBanner(2, []), Is.EqualTo("2 VM évacuées"), "sans nom connu : le nombre");
                Assert.That(NodeReceiveRules.EvacuatedTooltip(four[..2]), Is.EqualTo("vm-win1 (104) → pve-demo3\nlab-b (105) → pve-demo3"));
                Assert.That(NodeReceiveRules.EvacuatedTooltip([]), Is.Null);
            });
        }

        void Unavailable_WhenSourceIsInMaintenance_ShouldListTheOthersOnly()
        {
            var unavailable = NodeReceiveRules.Unavailable("pve2", _Active, ["pve1", "pve2"]);

            Assert.That(unavailable.Keys, Is.EquivalentTo(new[] { "pve1" }));
        }

        void Maintenance_WhenTheLrmIsInMaintenance_ShouldSayHaMaintenance() =>
            Assert.That(NodeReceiveRules.Maintenance("pve1", "maintenance", null), Is.EqualTo(Messages.Placement_NodeHaMaintenance));

        void Maintenance_WhenTheApplicationMaintainsTheNode_ShouldNameTheJobEvenUnderHaMaintenance() =>
            Assert.That(NodeReceiveRules.Maintenance("pve2", "maintenance", _Active), Does.Contain("Mise à jour de pve2"));

        void CanReceive_WhenTheNodeIsNotInMaintenance_ShouldBeTrue(string? lrm) =>
            Assert.That(NodeReceiveRules.CanReceive("pve3", lrm, _Active), Is.True);
    }

    private static NodeSummary Node(string name) => new() { DatacenterId = "dc", DatacenterName = "Paris", Name = name, Status = "online" };
}
