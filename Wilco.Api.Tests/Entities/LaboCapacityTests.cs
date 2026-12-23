using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LaboCapacityTests
{
    private const long Gb = 1024;

    private static LaboCapacityNodeDto Node(string name, long usedGb, long totalGb = 64, bool online = true, long stoppedGb = 0) =>
        new() { Name = name, Online = online, MemUsedMb = usedGb * Gb, MemTotalMb = totalGb * Gb, LaboStoppedMb = stoppedGb * Gb };

    private static LaboCapacityTemplateDto Template(int vmId, long memoryGb, string node = "pve-01", bool shared = true) =>
        new() { VmId = vmId, Name = $"tpl-{vmId}", Node = node, MemoryMb = memoryGb * Gb, SharedStorage = shared };

    private static LaboCapacityDto Capacity(IReadOnlyList<LaboCapacityNodeDto> nodes, int clusterMax = 85, int nodeMax = 90, long laboMaxGb = 0,
        long reservedGb = 0, long pendingGb = 0) => new()
    {
        ClusterRamMaxPercent = clusterMax, NodeRamMaxPercent = nodeMax, LaboRamMaxMb = laboMaxGb * Gb, LaboReservedMb = reservedGb * Gb,
        PendingMb = pendingGb * Gb, Nodes = nodes, Templates = [Template(9001, 6), Template(9002, 4), Template(9003, 8, shared: false)]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Check_WhenRoomEverywhere_ShouldPlaceEachVmOnTheNodeWithTheMostMargin", Check_WhenRoomEverywhere_ShouldPlaceEachVmOnTheNodeWithTheMostMargin),
            ("Check_WhenLaboCapIsSet_ShouldRefuseBeyondIt", Check_WhenLaboCapIsSet_ShouldRefuseBeyondIt),
            ("Check_WhenClusterWouldPassItsCap_ShouldRefuseWithBothPercentages", Check_WhenClusterWouldPassItsCap_ShouldRefuseWithBothPercentages),
            ("Check_WhenTheFreestNodeIsInMaintenance_ShouldPlaceElsewhereOrRefuseWithTheReason", Check_WhenTheFreestNodeIsInMaintenance_ShouldPlaceElsewhereOrRefuseWithTheReason),
            ("Check_WhenStoppedLaboVmsAndPendingCreationsAreCounted_ShouldRefuseEarlier", Check_WhenStoppedLaboVmsAndPendingCreationsAreCounted_ShouldRefuseEarlier),
            ("Check_WhenTemplateOnLocalStorageAndItsNodeIsFull_ShouldRefuseAndSayWhy", Check_WhenTemplateOnLocalStorageAndItsNodeIsFull_ShouldRefuseAndSayWhy),
            ("Templates_WhenOneIsUnknown_ShouldReturnNull", Templates_WhenOneIsUnknown_ShouldReturnNull),
            ("Check_WhenTheTemplateNodeIsFullButStorageIsShared_ShouldPlaceElsewhere", Check_WhenTheTemplateNodeIsFullButStorageIsShared_ShouldPlaceElsewhere),
            ("Check_WhenTemplateNodeIsOfflineAndStorageLocal_ShouldRefuse", Check_WhenTemplateNodeIsOfflineAndStorageLocal_ShouldRefuse),
            ("Check_WhenEveryNodeIsAboveItsCap_ShouldRefuseWithTheVmName", Check_WhenEveryNodeIsAboveItsCap_ShouldRefuseWithTheVmName),
            ("Check_WhenNoCapOnTheLabo_ShouldNotLimitItsReservedMemory", Check_WhenNoCapOnTheLabo_ShouldNotLimitItsReservedMemory),
            ("Check_WhenTemplateOnLocalStorage_ShouldStayOnItsNode", Check_WhenTemplateOnLocalStorage_ShouldStayOnItsNode),
            ("Check_WhenOfflineNodes_ShouldLeaveThemOutOfTheClusterTotal", Check_WhenOfflineNodes_ShouldLeaveThemOutOfTheClusterTotal),
            ("Check_WhenNoNodeIsOnline_ShouldRefuse", Check_WhenNoNodeIsOnline_ShouldRefuse),
            ("Restrict_WhenNodesAreFull_ShouldRefuseWithAGenericReasonNamingNoNode", Restrict_WhenNodesAreFull_ShouldRefuseWithAGenericReasonNamingNoNode),
            ("Restrict_WhenThereIsRoom_ShouldAcceptAndHideTheNodes", Restrict_WhenThereIsRoom_ShouldAcceptAndHideTheNodes),
            ("Check_WhenTheRefusalComesFromNodes_ShouldFlagIt", Check_WhenTheRefusalComesFromNodes_ShouldFlagIt));

        void Restrict_WhenNodesAreFull_ShouldRefuseWithAGenericReasonNamingNoNode()
        {
            // Cap per node: 57.6 GB; each node has 55 of it: 6 GB fit nowhere, although the cluster has headroom.
            var full = Capacity([Node("pve-01", 55), Node("pve-02", 55)], clusterMax: 99);
            var restricted = LaboCapacity.Restrict(full);

            var check = LaboCapacity.Check(restricted, [restricted.Templates.Single(t => t.VmId == 9001)]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Accepted, Is.False);
                Assert.That(check.Reason, Is.EqualTo(global::Entities.Resources.Messages.Labo_Capacity_Full));
                Assert.That(check.Reason, Does.Not.Contain("pve"));
                Assert.That(LaboCapacity.Check(full, [Template(9001, 6)]).Accepted, Is.False, "même verdict que le détail");
            });
        }

        void Restrict_WhenThereIsRoom_ShouldAcceptAndHideTheNodes()
        {
            var restricted = LaboCapacity.Restrict(Capacity([Node("pve-01", 10), Node("pve-02", 55)]));

            Assert.Multiple(() =>
            {
                Assert.That(restricted.Nodes, Is.Empty);
                Assert.That(restricted.Templates.Select(t => (t.Name, t.Node)), Has.All.EqualTo(("", (string?)null)));
                Assert.That(LaboCapacity.Check(restricted, [restricted.Templates.Single(t => t.VmId == 9001)]).Accepted, Is.True);
                Assert.That(LaboCapacity.Check(restricted, [restricted.Templates.Single(t => t.VmId == 9003)]).Accepted, Is.True, "stockage local : place sur le nœud du template");
            });
        }

        void Check_WhenTheRefusalComesFromNodes_ShouldFlagIt()
        {
            var nodeRefusal = LaboCapacity.Check(Capacity([Node("pve-01", 55), Node("pve-02", 55)], clusterMax: 99), [Template(9001, 6)]);
            var clusterRefusal = LaboCapacity.Check(Capacity([Node("pve-01", 55)], clusterMax: 10), [Template(9001, 6)]);

            Assert.Multiple(() =>
            {
                Assert.That(nodeRefusal.NodeReason, Is.True);
                Assert.That(clusterRefusal.NodeReason, Is.False, "un refus de cumul peut être dit à tous");
            });
        }

        void Check_WhenRoomEverywhere_ShouldPlaceEachVmOnTheNodeWithTheMostMargin()
        {
            var capacity = Capacity([Node("pve-01", 50), Node("pve-02", 20), Node("pve-03", 25)]);

            var check = LaboCapacity.Check(capacity, [Template(9001, 6), Template(9002, 4), Template(9002, 4)]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Accepted, Is.True, check.Reason);
                // Cap per node: 57.6 GB. 6 GB on pve-02 (26), 4 GB on pve-03 (29, margin 28.6 against 27.6), 4 GB on pve-02 (30).
                Assert.That(check.Placement, Is.EqualTo(new[] { "pve-02", "pve-03", "pve-02" }));
                Assert.That(check.ClusterPercentBefore, Is.EqualTo(49.5));
                Assert.That(check.ClusterPercentAfter, Is.EqualTo(56.8));
            });
        }

        void Check_WhenLaboCapIsSet_ShouldRefuseBeyondIt()
        {
            var capacity = Capacity([Node("pve-01", 10), Node("pve-02", 10)], laboMaxGb: 40, reservedGb: 36);

            var refused = LaboCapacity.Check(capacity, [Template(9001, 6)]);
            var accepted = LaboCapacity.Check(capacity, [Template(9002, 4)]);

            Assert.Multiple(() =>
            {
                Assert.That(refused.Accepted, Is.False);
                Assert.That(refused.Reason, Does.Contain("42").And.Contain("40"));
                Assert.That(refused.LaboAfterMb, Is.EqualTo(42 * Gb));
                Assert.That(accepted.Accepted, Is.True);
            });
        }

        void Check_WhenClusterWouldPassItsCap_ShouldRefuseWithBothPercentages()
        {
            var capacity = Capacity([Node("pve-01", 55), Node("pve-02", 55)], clusterMax: 85);

            var check = LaboCapacity.Check(capacity, [Template(9001, 6)]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Accepted, Is.False);
                Assert.That(check.Reason, Does.Contain("90,6").Or.Contain("90.6"));
                Assert.That(check.Reason, Does.Contain("85 %"));
                Assert.That(check.Placement, Is.Empty);
            });
        }

        void Check_WhenTheFreestNodeIsInMaintenance_ShouldPlaceElsewhereOrRefuseWithTheReason()
        {
            var capacity = Capacity([Node("pve-01", 50), Node("pve-02", 20) with { Maintenance = "en maintenance HA" }, Node("pve-03", 25)]);

            var check = LaboCapacity.Check(capacity, [Template(9001, 6)]);
            var local = LaboCapacity.Check(Capacity([Node("pve-01", 10) with { Maintenance = "en maintenance HA" }, Node("pve-02", 10)]), [Template(9003, 8, shared: false)]);
            // A node without KVM is not "in maintenance"; the real reason is stated.
            var full = LaboCapacity.Check(Capacity([Node("pve-01", 55), Node("pve-02", 55),
                Node("pve-03", 10) with { Maintenance = "KVM indisponible : aucune VM ne peut y démarrer" }]), [Template(9001, 6)]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Placement, Is.EqualTo(new[] { "pve-03" }), "jamais sur le nœud en maintenance");
                Assert.That(local.Accepted, Is.False);
                Assert.That(local.Reason, Does.Contain("pve-01 en maintenance HA"));
                Assert.That(full.Reason, Does.Contain("pve-03 KVM indisponible").And.Not.Contain("pve-03 en maintenance"));
            });
        }

        void Check_WhenStoppedLaboVmsAndPendingCreationsAreCounted_ShouldRefuseEarlier()
        {
            // 50 GB used out of 128: 39%. With 40 GB of stopped lab VMs and 15 GB of ongoing creations: 82%, + 6 GB = 87%.
            var free = Capacity([Node("pve-01", 25), Node("pve-02", 25)]);
            var loaded = Capacity([Node("pve-01", 25, stoppedGb: 20), Node("pve-02", 25, stoppedGb: 20)], pendingGb: 15);

            Assert.Multiple(() =>
            {
                Assert.That(LaboCapacity.Check(free, [Template(9001, 6)]).Accepted, Is.True);
                Assert.That(LaboCapacity.Check(loaded, [Template(9001, 6)]).Accepted, Is.False);
                Assert.That(LaboCapacity.ClusterPercent(loaded), Is.EqualTo(82.0));
            });
        }

        void Check_WhenTemplateOnLocalStorageAndItsNodeIsFull_ShouldRefuseAndSayWhy()
        {
            var capacity = Capacity([Node("pve-01", 56), Node("pve-02", 10)], clusterMax: 95);

            var check = LaboCapacity.Check(capacity, [Template(9003, 8, node: "pve-01", shared: false)]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Accepted, Is.False);
                Assert.That(check.Reason, Does.Contain("pve-01").And.Contain("stockage local").And.Contain("90 %"));
            });
        }

        void Templates_WhenOneIsUnknown_ShouldReturnNull()
        {
            var capacity = Capacity([Node("pve-01", 10)]);

            Assert.Multiple(() =>
            {
                Assert.That(LaboCapacity.Templates(capacity, [9001, 9002, 9001])!.Select(t => t.VmId), Is.EqualTo(new[] { 9001, 9002, 9001 }));
                Assert.That(LaboCapacity.Templates(capacity, [9001, 9999]), Is.Null);
            });
        }

        void Check_WhenTheTemplateNodeIsFullButStorageIsShared_ShouldPlaceElsewhere()
        {
            var capacity = Capacity([Node("pve-01", 56), Node("pve-02", 30)], clusterMax: 95);

            var check = LaboCapacity.Check(capacity, [Template(9001, 6, node: "pve-01")]);

            Assert.That(check.Placement, Is.EqualTo(new[] { "pve-02" }));
        }

        void Check_WhenTemplateNodeIsOfflineAndStorageLocal_ShouldRefuse()
        {
            var capacity = Capacity([Node("pve-01", 20, online: false), Node("pve-02", 5)]);

            var check = LaboCapacity.Check(capacity, [Template(9003, 8, node: "pve-01", shared: false)]);

            Assert.That(check.Reason, Does.Contain("hors ligne"));
        }

        void Check_WhenEveryNodeIsAboveItsCap_ShouldRefuseWithTheVmName()
        {
            var capacity = Capacity([Node("pve-01", 55), Node("pve-02", 55), Node("pve-03", 5, online: false)], clusterMax: 100, nodeMax: 90);

            var check = LaboCapacity.Check(capacity, [Template(9001, 6)]);

            // Each node says why it does not receive the VM (its RAM after adding, or offline).
            Assert.That(check.Reason, Does.Contain("tpl-9001").And.Contain("90 %").And.Contain("pve-01 95").And.Contain("pve-03 hors ligne"));
        }

        void Check_WhenNoCapOnTheLabo_ShouldNotLimitItsReservedMemory()
        {
            var capacity = Capacity([Node("pve-01", 10), Node("pve-02", 10)], laboMaxGb: 0, reservedGb: 500);

            Assert.That(LaboCapacity.Check(capacity, [Template(9001, 6)]).Accepted, Is.True);
        }

        void Check_WhenTemplateOnLocalStorage_ShouldStayOnItsNode()
        {
            var capacity = Capacity([Node("pve-01", 20), Node("pve-02", 5)]);

            Assert.That(LaboCapacity.Check(capacity, [Template(9003, 8, node: "pve-01", shared: false)]).Placement, Is.EqualTo(new[] { "pve-01" }));
        }

        void Check_WhenOfflineNodes_ShouldLeaveThemOutOfTheClusterTotal()
        {
            var capacity = Capacity([Node("pve-01", 32), Node("pve-02", 0, online: false)]);

            Assert.That(LaboCapacity.ClusterPercent(capacity), Is.EqualTo(50.0));
        }

        void Check_WhenNoNodeIsOnline_ShouldRefuse() =>
            Assert.That(LaboCapacity.Check(Capacity([Node("pve-01", 10, online: false)]), [Template(9001, 6)]).Accepted, Is.False);
    }
}
