using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Inventory checked in the background: the page is only notified if the list changes, or at the figures interval.</summary>
[TestFixture]
public sealed class InventoryChangeRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 9, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Guest(int vmId = 100, string status = "running", double cpu = 0.1, string node = "pve1") =>
        new() { DatacenterId = "dc1", DatacenterName = "Paris", VmId = vmId, Name = $"vm{vmId}", Node = node, Status = status, CpuUsage = cpu, Tags = ["b", "a"] };

    private static NodeSummary Node(string status = "online") => new() { DatacenterId = "dc1", DatacenterName = "Paris", Name = "pve1", Status = status };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ListSignature_WhenStatusNodeOrMembershipChanges_ShouldDiffer", ListSignature_WhenStatusNodeOrMembershipChanges_ShouldDiffer),
            ("ListSignature_WhenOnlyFiguresChange_ShouldStayTheSame", ListSignature_WhenOnlyFiguresChange_ShouldStayTheSame),
            ("ShouldNotify_WhenFirstCheck_ShouldNotPush", ShouldNotify_WhenFirstCheck_ShouldNotPush),
            ("ShouldNotify_WhenListChanged_ShouldPush", ShouldNotify_WhenListChanged_ShouldPush),
            ("ShouldNotify_WhenSameListAndFiguresRecent_ShouldWait", ShouldNotify_WhenSameListAndFiguresRecent_ShouldWait),
            ("ShouldNotify_WhenSameListAndFiguresOld_ShouldPushTheFigures", ShouldNotify_WhenSameListAndFiguresOld_ShouldPushTheFigures));

        void ListSignature_WhenStatusNodeOrMembershipChanges_ShouldDiffer()
        {
            var reference = InventoryChangeRules.ListSignature([Guest()], [Node()]);
            Assert.Multiple(() =>
            {
                Assert.That(InventoryChangeRules.ListSignature([Guest(status: "stopped")], [Node()]), Is.Not.EqualTo(reference));
                Assert.That(InventoryChangeRules.ListSignature([Guest(node: "pve2")], [Node()]), Is.Not.EqualTo(reference));
                Assert.That(InventoryChangeRules.ListSignature([Guest(), Guest(101)], [Node()]), Is.Not.EqualTo(reference));
                Assert.That(InventoryChangeRules.ListSignature([Guest()], [Node("offline")]), Is.Not.EqualTo(reference));
            });
        }

        void ListSignature_WhenOnlyFiguresChange_ShouldStayTheSame() =>
            Assert.That(InventoryChangeRules.ListSignature([Guest(cpu: 0.9)], [Node()]),
                Is.EqualTo(InventoryChangeRules.ListSignature([Guest(cpu: 0.1)], [Node()])));

        void ShouldNotify_WhenFirstCheck_ShouldNotPush() =>
            Assert.That(InventoryChangeRules.ShouldNotify(null, "a", null, _Now, TimeSpan.FromMinutes(10)), Is.False);

        void ShouldNotify_WhenListChanged_ShouldPush() =>
            Assert.That(InventoryChangeRules.ShouldNotify("a", "b", _Now, _Now, TimeSpan.FromMinutes(10)), Is.True);

        void ShouldNotify_WhenSameListAndFiguresRecent_ShouldWait() =>
            Assert.That(InventoryChangeRules.ShouldNotify("a", "a", _Now.AddMinutes(-3), _Now, TimeSpan.FromMinutes(10)), Is.False);

        void ShouldNotify_WhenSameListAndFiguresOld_ShouldPushTheFigures() =>
            Assert.That(InventoryChangeRules.ShouldNotify("a", "a", _Now.AddMinutes(-10), _Now, TimeSpan.FromMinutes(10)), Is.True);
    }
}
