using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Dead node: a replication only counts as a copy if its volumes already exist on the target node.</summary>
[TestFixture]
public sealed class NodeRemovalReplicaTests
{
    private static Dictionary<string, IReadOnlyList<string>> On(params (string Storage, string[] Volumes)[] storages) =>
        storages.ToDictionary(s => s.Storage, s => (IReadOnlyList<string>)s.Volumes, StringComparer.Ordinal);

    [Test]
    public void HasReplica_WhenReplicationNeverSynced_ShouldBeFalse() =>
        Assert.That(NodeRemovalRules.HasReplica(["local-zfs:vm-120-disk-0"], On(("local-zfs", []))), Is.False);

    [Test]
    public void HasReplica_WhenOneLocalStorageIsUnreadable_ShouldBeFalse() =>
        Assert.That(NodeRemovalRules.HasReplica(["local-zfs:vm-120-disk-0", "tank:vm-120-disk-1"], On(("local-zfs", ["local-zfs:vm-120-disk-0"]))), Is.False);

    [Test]
    public void HasReplica_WhenEveryLocalStorageHoldsAVolumeOfTheGuest_ShouldBeTrue() =>
        Assert.That(NodeRemovalRules.HasReplica(["local-zfs:vm-120-disk-0", "tank:vm-120-disk-1"],
            On(("local-zfs", ["local-zfs:vm-120-disk-0"]), ("tank", ["tank:vm-120-disk-1"]))), Is.True);

    /// <summary>VM with two disks on the same storage, only one replicated (replicate=0 on the other): no complete copy.</summary>
    [Test]
    public void HasReplica_WhenOnlyOneOfTwoDisksOnTarget_ShouldBeFalse() =>
        Assert.That(NodeRemovalRules.HasReplica(["local-zfs:vm-100-disk-0", "local-zfs:vm-100-disk-1"], On(("local-zfs", ["local-zfs:vm-100-disk-0"]))), Is.False);

    [Test]
    public void HasReplica_WhenNoLocalDisk_ShouldBeFalse() =>
        Assert.That(NodeRemovalRules.HasReplica([], On(("local-zfs", ["local-zfs:vm-100-disk-0"]))), Is.False);
}
