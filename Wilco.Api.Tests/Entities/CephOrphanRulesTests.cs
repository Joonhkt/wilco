using System.Text.Json;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>Orphan OSD: cluster OSDs known or not, ceph-… LVM group to delete, refusals (all the reasons), disk typed again, reading of disks/lvm.</summary>
[TestFixture]
public sealed class CephOrphanRulesTests
{
    private const string Group = "ceph-3f1e0c2a-7d4b-4c1e-9a55-0123456789ab";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LvmParser_ShouldReadEachGroupWithItsPhysicalVolumes", LvmParser_ShouldReadEachGroupWithItsPhysicalVolumes),
            ("Check_WhenTheGroupIsNotASafeCephGroup_ShouldRefuseAndSayWhy", Check_WhenTheGroupIsNotASafeCephGroup_ShouldRefuseAndSayWhy),
            ("IsCephGroup_ShouldKeepOnlyCephVolumeGroups", IsCephGroup_ShouldKeepOnlyCephVolumeGroups),
            ("DevPathOf_ShouldAcceptOnlyAWholeDisk", DevPathOf_ShouldAcceptOnlyAWholeDisk),
            ("ClusterOsds_ShouldBeEmptyWithoutCephAndUnknownWhenTheTreeIsIncomplete", ClusterOsds_ShouldBeEmptyWithoutCephAndUnknownWhenTheTreeIsIncomplete),
            ("Check_WhenTheOsdIsStillInTheClusterOrCephIsUnreadable_ShouldRefuse", Check_WhenTheOsdIsStillInTheClusterOrCephIsUnreadable_ShouldRefuse),
            ("Check_WhenTheDiskAloneCarriesTheCephGroupOfAGoneOsd_ShouldAllowRemovingThatGroup", Check_WhenTheDiskAloneCarriesTheCephGroupOfAGoneOsd_ShouldAllowRemovingThatGroup),
            ("IsConfirmed_ShouldNeedTheDiskNameTypedBack", IsConfirmed_ShouldNeedTheDiskNameTypedBack));

        void LvmParser_ShouldReadEachGroupWithItsPhysicalVolumes()
        {
            using var json = JsonDocument.Parse($$"""
                { "leaf": 0, "children": [
                  { "leaf": 0, "name": "pve", "size": 999, "free": 1, "lvcount": 3, "children": [ { "leaf": 1, "name": "/dev/sda3", "size": 999, "free": 1 } ] },
                  { "leaf": 0, "name": "{{Group}}", "size": 5, "free": 0, "lvcount": 1, "children": [ { "leaf": 1, "name": "/dev/sdd", "size": 5, "free": 0 } ] },
                  { "leaf": 0, "size": 1 } ] }
                """);
            using var empty = JsonDocument.Parse("[]");

            var groups = LvmParser.Parse(json.RootElement);

            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g.Name), Is.EqualTo(new[] { "pve", Group }), "un groupe sans nom est ignoré");
                Assert.That(groups[1].Devices, Is.EqualTo(new[] { "/dev/sdd" }));
                Assert.That(LvmParser.Parse(empty.RootElement), Is.Empty);
            });
        }

        void Check_WhenTheGroupIsNotASafeCephGroup_ShouldRefuseAndSayWhy()
        {
            IReadOnlySet<int> cluster = new HashSet<int>();

            Assert.Multiple(() =>
            {
                Assert.That(CephOrphanRules.Check("/dev/sdd", [8], cluster, [new LvmGroup("data", ["/dev/sdd"])]).Reasons.Single(), Does.Contain("pas un groupe Ceph"));
                Assert.That(CephOrphanRules.Check("/dev/sdd", [8], cluster, [new LvmGroup(Group, ["/dev/sdd", "/dev/sde"])]).Reasons.Single(), Does.Contain("sde"),
                    "groupe sur deux disques : jamais supprimé");
                Assert.That(CephOrphanRules.Check("/dev/sdd", [8], cluster, [new LvmGroup(Group, ["/dev/sdd1"])]).Reasons.Single(), Does.Contain("Aucun groupe"),
                    "partition : pas le disque entier");
                Assert.That(CephOrphanRules.Check("/dev/sdd", [8], cluster, [new LvmGroup(Group, ["/dev/sdd"]), new LvmGroup("ceph-other", ["/dev/sdd"])]).Allowed,
                    Is.False);
                Assert.That(CephOrphanRules.Check("/dev/sdd", [8], cluster, null).Reasons.Single(), Does.Contain("illisibles"));
            });
        }

        void IsCephGroup_ShouldKeepOnlyCephVolumeGroups()
        {
            var fautes = new List<string>();
            foreach (var (name, expected) in IsCephGroup_ShouldKeepOnlyCephVolumeGroupsCases)
            {
                try { Check(name, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({name}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? name, bool expected)
            {
                Assert.That(CephOrphanRules.IsCephGroup(name), Is.EqualTo(expected));
            }
        }

        void DevPathOf_ShouldAcceptOnlyAWholeDisk()
        {
            var fautes = new List<string>();
            foreach (var (disk, expected) in DevPathOf_ShouldAcceptOnlyAWholeDiskCases)
            {
                try { Check(disk, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({disk}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string disk, string? expected)
            {
                Assert.That(CephOrphanRules.DevPathOf(disk), Is.EqualTo(expected));
            }
        }

        void ClusterOsds_ShouldBeEmptyWithoutCephAndUnknownWhenTheTreeIsIncomplete()
        {
            Assert.Multiple(() =>
            {
                Assert.That(CephOrphanRules.ClusterOsds(false, null, 0, []), Is.Empty, "Ceph absent : tout disque marqué osd.N est orphelin");
                Assert.That(CephOrphanRules.ClusterOsds(true, null, 3, [0, 1, 2]), Is.EquivalentTo(new[] { 0, 1, 2 }));
                Assert.That(CephOrphanRules.ClusterOsds(true, null, 3, []), Is.Null, "arbre des OSD illisible");
                Assert.That(CephOrphanRules.ClusterOsds(true, "timeout", 3, [0, 1, 2]), Is.Null);
                Assert.That(CephOrphanRules.ClusterOsds(false, "droits", 0, []), Is.Null);
            });
        }

        void Check_WhenTheOsdIsStillInTheClusterOrCephIsUnreadable_ShouldRefuse()
        {
            LvmGroup[] groups = [new(Group, ["/dev/sdd"])];

            Assert.Multiple(() =>
            {
                Assert.That(CephOrphanRules.Check("/dev/sdd", [2], new HashSet<int> { 2 }, groups).Reasons, Is.EqualTo(new[] { "osd.2 est encore dans le cluster" }));
                Assert.That(CephOrphanRules.Check("/dev/sdd", [8], null, groups).Allowed, Is.False, "on ne sait pas : rien n'est effacé");
                Assert.That(CephOrphanRules.Check("/dev/sdd", [], new HashSet<int>(), groups).Reasons.Single(), Does.Contain("aucun OSD"));
            });
        }

        void Check_WhenTheDiskAloneCarriesTheCephGroupOfAGoneOsd_ShouldAllowRemovingThatGroup()
        {
            var check = CephOrphanRules.Check("/dev/sdd", [8], new HashSet<int> { 0, 1, 2 }, [new LvmGroup("pve", ["/dev/sda3"]), new LvmGroup(Group, ["/dev/sdd"])]);

            Assert.Multiple(() =>
            {
                Assert.That(check.Allowed, Is.True, string.Join(" ; ", check.Reasons));
                Assert.That(check.Group, Is.EqualTo(Group));
            });
        }

        void IsConfirmed_ShouldNeedTheDiskNameTypedBack() =>
            Assert.Multiple(() =>
            {
                Assert.That(CephOrphanRules.IsConfirmed(" sdd ", "/dev/sdd"), Is.True);
                Assert.That(CephOrphanRules.IsConfirmed("sdc", "/dev/sdd"), Is.False);
                Assert.That(CephOrphanRules.IsConfirmed(null, "/dev/sdd"), Is.False);
            });
    }

    private static readonly (string? name, bool expected)[] IsCephGroup_ShouldKeepOnlyCephVolumeGroupsCases =
    [
        ("ceph-3f1e0c2a-7d4b-4c1e-9a55-0123456789ab", true),
        ("ceph-block-0a1b", true),
        ("ceph-", false),
        ("pve", false),
        ("ceph-x/../pve", false),
        (null, false),
    ];

    private static readonly (string disk, string? expected)[] DevPathOf_ShouldAcceptOnlyAWholeDiskCases =
    [
        ("sdd", "/dev/sdd"),
        ("nvme0n1", "/dev/nvme0n1"),
        ("vdb", "/dev/vdb"),
        ("sdd1", null),
        ("../sdd", null),
        ("nvme0n1p1", null),
        ("", null),
    ];
}
