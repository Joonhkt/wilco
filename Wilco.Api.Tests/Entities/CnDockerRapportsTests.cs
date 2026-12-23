using Entities.Models;
using Entities.Services;
using Wilco.Api.Mcp;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Docker stacks, VM numbers against PBS groups, Reports (Load, Updates).</summary>
[TestFixture]
public sealed class CnDockerRapportsTests
{
    private const double Gib = 1024d * 1024 * 1024;
    private static readonly long _Monday = new DateTimeOffset(2026, 10, 5, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static RrdRow Row(long time, params (string Key, double Value)[] values) => new(time, values.ToDictionary(v => v.Key, v => v.Value));

    private static PeakNode Node(string name, double memTotal, double memUsed) =>
        new(name, [Row(_Monday, ("cpu", 0.1), ("maxcpu", 32d), ("memtotal", memTotal), ("memused", memUsed))]);

    private static PeakGuest Guest(double mem) => new(1, "vm", "a", 4, (long)(200 * Gib), [Row(_Monday, ("mem", mem))], "running");

    [Test]
    public void NodeLoss_WhenHostRamAboveGuestRam_ShouldUseHostRam()
    {
        // The guests only use 100 GB, but the hosts (ARC, Ceph, swap) use 350 of 384: 350 GB to move onto 256 GB left.
        PeakNode[] nodes = [Node("a", 128 * Gib, 120 * Gib), Node("b", 128 * Gib, 115 * Gib), Node("c", 128 * Gib, 115 * Gib)];
        var n1 = LoadCapacityRules.N1(nodes, [Guest(100 * Gib)], new LoadTraceDto())!;
        Assert.Multiple(() =>
        {
            Assert.That(n1.RamAllocatedRunning / Gib, Is.EqualTo(350).Within(0.001));
            Assert.That(n1.RamLeft / Gib, Is.EqualTo(256).Within(0.001));
            Assert.That(n1.Fits, Is.False, "ne tient pas : la RAM des hôtes dépasse celle des nœuds restants");
        });
    }

    [Test]
    public void NodeLoss_WhenRemainingRamTooSmall_ShouldReportMissing()
    {
        PeakNode[] nodes = [Node("a", 128 * Gib, 100 * Gib), Node("b", 128 * Gib, 100 * Gib)];
        var n1 = LoadCapacityRules.N1(nodes, [], new LoadTraceDto())!;
        Assert.Multiple(() =>
        {
            Assert.That(n1.RamMissing! / Gib, Is.EqualTo(72).Within(0.001), "200 Go à reloger sur 128 Go");
            Assert.That(n1.RamPercent, Is.GreaterThan(100));
        });
    }

    [Test]
    public void NodeLoss_WhenHostsReadLessThanGuests_ShouldKeepGuestRam()
    {
        PeakNode[] nodes = [Node("a", 128 * Gib, 0), Node("b", 128 * Gib, 0)];
        var n1 = LoadCapacityRules.N1(nodes, [Guest(60 * Gib)], new LoadTraceDto())!;
        Assert.That(n1.RamAllocatedRunning / Gib, Is.EqualTo(60).Within(0.001));
    }

    [Test]
    public void SuggestedVmId_WhenNextIdHasOrphanGroup_ShouldTakeNextFree()
    {
        IReadOnlySet<int> groups = new HashSet<int> { 109, 110 };
        Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.SuggestedVmId("109", [109], 109, groups), Is.EqualTo(111), "n° d'origine pris : le suivant, hors groupes PBS");
            Assert.That(PbsRestoreRules.FirstFreeVmId(109, [100, 101], groups), Is.EqualTo(111));
            Assert.That(PbsRestoreRules.FirstFreeVmId(109, [111], groups), Is.EqualTo(112), "VM du cluster et groupes PBS");
            Assert.That(PbsRestoreRules.FirstFreeVmId(109, [], null), Is.EqualTo(109), "sans PBS : inchangé");
        });
    }

    [Test]
    public void VmIdWarning_WhenPbsGroupExists_ShouldWarn()
    {
        IReadOnlySet<int> groups = new HashSet<int> { 109 };
        Assert.Multiple(() =>
        {
            Assert.That(PbsRestoreRules.VmIdWarning(109, GuestType.Qemu, groups), Does.Contain("vm/109").And.Contain("se mêleraient"));
            Assert.That(PbsRestoreRules.VmIdWarning(109, GuestType.Lxc, groups), Does.Contain("ct/109"));
            Assert.That(PbsRestoreRules.VmIdWarning(110, GuestType.Qemu, groups), Is.Null);
            Assert.That(PbsRestoreRules.VmIdWarning(109, GuestType.Qemu, null), Is.Null);
        });
    }

    [Test]
    public void GuestIds_WhenGroupsOfSeveralTypesAndNamespaces_ShouldKeepVmAndCtOfTheNamespace()
    {
        PbsGroupDto[] groups =
        [
            new() { BackupType = "vm", BackupId = "109" }, new() { BackupType = "ct", BackupId = "200" },
            new() { BackupType = "host", BackupId = "300" }, new() { BackupType = "vm", BackupId = "400", Namespace = "autre" },
            new() { BackupType = "vm", BackupId = "abc" }
        ];
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentRules.GuestIds(groups, null), Is.EquivalentTo(new[] { 109, 200 }));
            Assert.That(PbsContentRules.GuestIds(groups, "/autre/"), Is.EquivalentTo(new[] { 400 }));
        });
    }

    [Test]
    public void SuggestVmId_WhenPbsGroupExists_ShouldSkipIt()
    {
        // 172.21.3.2 → 213002: its PBS group is kept, the next free IP (172.21.3.3) is suggested.
        var taken = new HashSet<int> { 213002 };
        Assert.That(NewVmRules.FirstFreeOctet("172.21.3", 1, VmIpRange.Default, 151, 199, new HashSet<string>(), taken), Is.EqualTo(3));
    }

    [Test]
    public void Updates_WhenAPbsServerIsCounted_ShouldAddItToTheBoxes()
    {
        var pbs = UpdateTriage.PbsAsNode("pbs1", new PbsUpdatesDto
        {
            Server = new DatacenterRef("p", "pbs1", DatacenterProtection.Production),
            Packages = [new PackageUpdateDto { Package = "proxmox-backup-server" }], KernelUpdatePending = true
        });
        IReadOnlyList<NodeUpdatesDto> pve = [new() { Node = "pve1", Online = true }];
        var tile = ReportTiles.Updates([pve, [pbs]], 10)!;
        Assert.Multiple(() =>
        {
            Assert.That(pbs.Online, Is.True);
            Assert.That(tile.HostsTotal, Is.EqualTo(2));
            Assert.That(tile.UpToDate, Is.EqualTo(1));
            Assert.That(tile.ToUpdate, Is.EqualTo(1));
        });
    }

    [Test]
    public void StackState_WhenSingleContainerRuns_ShouldShowTheCount()
    {
        Assert.That(DockerViewRules.StackState(1, 1), Is.EqualTo(("1 / 1 en marche", "ok")));
        Assert.That(DockerViewRules.StackState(2, 2), Is.EqualTo(("2 / 2 en marche", "ok")));
    }

    [Test]
    public void IsStaleRead_WhenANewerReadOfTheHostStarted_ShouldDropTheOlderAnswer()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DockerViewRules.IsStaleRead(1, 2), Is.True, "lecture du lancement, finie après celle de la fin du job");
            Assert.That(DockerViewRules.IsStaleRead(2, 2), Is.False);
        });
    }
}
