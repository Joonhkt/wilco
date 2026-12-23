using Wilco.FakePve;

namespace Wilco.Api.Tests.FakePve;

/// <summary>Scan of LVM groups, LVM thin pools and ZFS pools of a node, fake Proxmox side: read-only, in the real format.</summary>
[TestFixture]
public sealed class FakePveStorageScanTests
{
    private const string Node = "pve-node-01";

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ScanLvm_WhenNoVolumeGroupIsGiven_ShouldListTheGroupsWithTheirFreeSpace", ScanLvm_WhenNoVolumeGroupIsGiven_ShouldListTheGroupsWithTheirFreeSpace),
            ("ScanLvm_WhenAVolumeGroupIsGiven_ShouldListItsThinPools", ScanLvm_WhenAVolumeGroupIsGiven_ShouldListItsThinPools),
            ("ScanLvm_WhenTheVolumeGroupIsUnknown_ShouldBeEmpty", ScanLvm_WhenTheVolumeGroupIsUnknown_ShouldBeEmpty),
            ("ScanLvm_WhenTheNodeIsUnknown_ShouldFailLikeProxmox", ScanLvm_WhenTheNodeIsUnknown_ShouldFailLikeProxmox));

        static FakePveState State() => new(new FakePveOptions { ClusterName = "pve-test", Seed = 1, NodeCount = 3, TaskDuration = TimeSpan.Zero });

        void ScanLvm_WhenNoVolumeGroupIsGiven_ShouldListTheGroupsWithTheirFreeSpace()
        {
            var groups = State().ScanLvm(Node, null);
            Assert.Multiple(() =>
            {
                Assert.That(groups.Select(g => g["vg"]), Is.EqualTo(new[] { "vg-data" }));
                Assert.That((long)groups[0]["free"]!, Is.GreaterThan(0));
            });
        }

        void ScanLvm_WhenAVolumeGroupIsGiven_ShouldListItsThinPools()
        {
            var pools = State().ScanLvm(Node, "vg-data");
            Assert.Multiple(() =>
            {
                Assert.That(pools.Select(p => p["lv"]), Is.EqualTo(new[] { "data" }));
                Assert.That((long)pools[0]["used"]!, Is.LessThan((long)pools[0]["lv_size"]!));
            });
        }

        void ScanLvm_WhenTheVolumeGroupIsUnknown_ShouldBeEmpty() => Assert.That(State().ScanLvm(Node, "vg-absent"), Is.Empty);

        void ScanLvm_WhenTheNodeIsUnknown_ShouldFailLikeProxmox() => Assert.Throws<FakePveException>(() => State().ScanLvm("pve-absent", null));
    }
}
