using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Page of a datacenter: cluster map (entry nodes, node cards, HA, storages) and task feed.</summary>
[TestFixture]
public sealed class DatacenterPlanRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ShortDuration_ShouldKeepOneUnitWithASpaceBeforeIt", ShortDuration_ShouldKeepOneUnitWithASpaceBeforeIt),
            ("HaChip_ShouldPreferTheCrmStateOverTheRequestedOne", HaChip_ShouldPreferTheCrmStateOverTheRequestedOne),
            ("TaskTarget_ShouldNameTheVmThenTheKeptNameThenTheTargetThenTheNode", TaskTarget_ShouldNameTheVmThenTheKeptNameThenTheTargetThenTheNode),
            ("TaskIcon_ShouldFollowTheProxmoxTaskType", TaskIcon_ShouldFollowTheProxmoxTaskType),
            ("LocalStorages_ShouldKeepTheNodeOwnStoragesOnly", LocalStorages_ShouldKeepTheNodeOwnStoragesOnly),
            ("EntryLabel_WhenUrlIsReadable_ShouldGiveHostAndExplicitPort", EntryLabel_WhenUrlIsReadable_ShouldGiveHostAndExplicitPort),
            ("UsedOfTotal_WhenUnitsMatch_ShouldSayTheUnitOnce", UsedOfTotal_WhenUnitsMatch_ShouldSayTheUnitOnce));

        void ShortDuration_ShouldKeepOneUnitWithASpaceBeforeIt()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterPlanRules.ShortDuration(0), Is.EqualTo("0 s"));
                Assert.That(DatacenterPlanRules.ShortDuration(59), Is.EqualTo("59 s"));
                Assert.That(DatacenterPlanRules.ShortDuration(252), Is.EqualTo("4 min"));
                Assert.That(DatacenterPlanRules.ShortDuration(5 * 3600 + 59), Is.EqualTo("5h"));
                Assert.That(DatacenterPlanRules.ShortDuration(23 * 86400 + 7200), Is.EqualTo("23j 2h"));
                Assert.That(DatacenterPlanRules.ShortDuration(-5), Is.EqualTo("0 s"));
            });
        }

        void HaChip_ShouldPreferTheCrmStateOverTheRequestedOne()
        {
            HaResourceDto Ha(string state, string? crm) => new() { Sid = "vm:101", VmId = 101, State = state, CrmState = crm };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterPlanRules.HaChip(Ha("started", "migrate")), Is.EqualTo(HaChipState.Moving));
                Assert.That(DatacenterPlanRules.HaChip(Ha("started", "relocate")), Is.EqualTo(HaChipState.Moving));
                Assert.That(DatacenterPlanRules.HaChip(Ha("started", "fence")), Is.EqualTo(HaChipState.Error));
                Assert.That(DatacenterPlanRules.HaChip(Ha("stopped", null)), Is.EqualTo(HaChipState.Stopped));
                Assert.That(DatacenterPlanRules.HaChip(Ha("started", "started")), Is.EqualTo(HaChipState.Started));
            });
        }

        void TaskTarget_ShouldNameTheVmThenTheKeptNameThenTheTargetThenTheNode()
        {
            var names = new Dictionary<int, string> { [101] = "web-front-01" };
            TaskDto Task(string? target) => new() { Upid = "UPID:x", DatacenterId = "dc", DatacenterName = "DC", Node = "pve-02", TargetId = target };

            Assert.Multiple(() =>
            {
                Assert.That(DatacenterPlanRules.TaskTarget(Task("101"), names), Is.EqualTo("web-front-01"));
                Assert.That(DatacenterPlanRules.TaskTarget(Task("130"), names), Is.EqualTo("130"));
                Assert.That(DatacenterPlanRules.TaskTarget(Task("130") with { TargetName = "gone-vm" }, names), Is.EqualTo("gone-vm"), "VM supprimée : le nom gardé par la tâche");
                Assert.That(DatacenterPlanRules.TaskTarget(Task(""), names), Is.EqualTo("pve-02"));
                Assert.That(DatacenterPlanRules.TaskTarget(Task(null), names), Is.EqualTo("pve-02"));
            });
        }

        void TaskIcon_ShouldFollowTheProxmoxTaskType()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterPlanRules.TaskIcon("qmigrate"), Is.EqualTo("bi-arrow-left-right"));
                Assert.That(DatacenterPlanRules.TaskIcon("qmstart"), Is.EqualTo("bi-play-fill"));
                Assert.That(DatacenterPlanRules.TaskIcon("vzdump"), Is.EqualTo("bi-archive-fill"));
                Assert.That(DatacenterPlanRules.TaskIcon("aptupdate"), Is.EqualTo("bi-arrow-down-circle-fill"));
                Assert.That(DatacenterPlanRules.TaskIcon("inconnu"), Is.EqualTo("bi-gear-fill"));
            });
        }

        void LocalStorages_ShouldKeepTheNodeOwnStoragesOnly()
        {
            StorageSummary Storage(string name, string node, string type, bool shared) =>
                new() { DatacenterId = "dc", Storage = name, Node = node, Type = type, Shared = shared, Active = true, Total = 100 };
            StorageSummary[] storages =
            [
                Storage("ceph-vm", "pve-01", "rbd", true), Storage("pbs", "pve-01", "pbs", true), Storage("local", "pve-01", "dir", false),
                Storage("local-lvm", "pve-01", "lvmthin", false), Storage("local", "pve-02", "dir", false)
            ];

            Assert.That(DatacenterPlanRules.LocalStorages(storages, "pve-01").Select(s => s.Storage), Is.EqualTo(new[] { "local", "local-lvm" }));
        }

        void EntryLabel_WhenUrlIsReadable_ShouldGiveHostAndExplicitPort()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterPlanRules.EntryLabel("https://pve-paris-01:8006/"), Is.EqualTo("pve-paris-01:8006"));
                Assert.That(DatacenterPlanRules.EntryLabel("https://172.21.1.11:8006/api2/json"), Is.EqualTo("172.21.1.11:8006"));
                Assert.That(DatacenterPlanRules.EntryLabel("https://pve.example.org/"), Is.EqualTo("pve.example.org"), "port par défaut omis");
                Assert.That(DatacenterPlanRules.EntryLabel("pas une adresse"), Is.EqualTo("pas une adresse"));
            });
        }

        void UsedOfTotal_WhenUnitsMatch_ShouldSayTheUnitOnce()
        {
            const long gib = 1L << 30;
            Assert.Multiple(() =>
            {
                Assert.That(DatacenterPlanRules.UsedOfTotal(4 * gib, 8 * gib), Is.EqualTo("4,0 / 8,0 Go"));
                Assert.That(DatacenterPlanRules.UsedOfTotal(512L << 20, 8 * gib), Is.EqualTo("512,0 Mo / 8,0 Go"));
                Assert.That(DatacenterPlanRules.UsedOfTotal(0, 8 * gib), Is.EqualTo("0 o / 8,0 Go"));
            });
        }
    }
}
