using Entities.Models;
using Entities.Resources;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Evacuation and maintenance: the destination storage of local disks is chosen, never by default.</summary>
[TestFixture]
public sealed class EvacuationArrivalTests
{
    private static readonly IReadOnlyList<StorageSummary> _Storages =
    [
        new() { DatacenterId = "dc", Storage = "local-zfs", Node = "src", Type = "zfspool", Active = true, Content = "images", Total = 1000, Used = 100 },
        new() { DatacenterId = "dc", Storage = "ceph-vm", Node = "dst", Type = "rbd", Shared = true, Active = true, Content = "images", Total = 1000, Used = 100 },
        new() { DatacenterId = "dc", Storage = "ceph-small", Node = "dst", Type = "rbd", Shared = true, Active = true, Content = "images", Total = 1000, Used = 990 }
    ];

    private static readonly ToolItemDto _Item = new() { VmId = 101, Name = "web01", Node = "src", Status = "running", Argument = "dst", LocalStorages = ["local-zfs"] };

    private static readonly IReadOnlyDictionary<int, EvacuationCandidate> _ByVm = new Dictionary<int, EvacuationCandidate>
    {
        [101] = new(101, true, 0, 0, null, new Dictionary<string, IReadOnlyList<string>>(), [], ["local-zfs"], LocalDiskTotal: 50)
    };

    [Test]
    public void ArrivalChoices_WhenLocalStorageMissingOnTarget_ShouldOfferOnlyStoragesWithRoom()
    {
        var choices = ToolsService.ArrivalChoices([_Item], _ByVm, _Storages);

        Assert.That(choices, Has.Count.EqualTo(1));
        Assert.That(choices[0].Node, Is.EqualTo("dst"));
        Assert.That(choices[0].VmIds, Is.EqualTo(new[] { 101 }));
        Assert.That(choices[0].Storages.Select(s => s.Storage), Is.EqualTo(new[] { "ceph-vm" }), "ceph-small n'a pas la place");
    }

    [Test]
    public void ArrivalChoices_WhenTargetHasTheSameStorage_ShouldAskNothing()
    {
        IReadOnlyList<StorageSummary> storages = [.. _Storages, _Storages[0] with { Node = "dst" }];

        Assert.That(ToolsService.ArrivalChoices([_Item], _ByVm, storages), Is.Empty);
    }

    [Test]
    public void WithoutArrival_WhenToolPreviewHasAVmWaitingForItsStorage_ShouldRemoveItWithTheReason()
    {
        var preview = new ToolPreviewDto
        {
            Tool = ToolIds.Evacuate, Datacenter = new DatacenterRef("dc", "DC", default), Items = [_Item],
            ArrivalChoices = ToolsService.ArrivalChoices([_Item], _ByVm, _Storages)
        };

        var item = ToolsService.WithoutArrival(preview).Items.Single();

        Assert.That(item.Applicable, Is.False);
        Assert.That(item.Reason, Is.EqualTo(Messages.Tool_Evacuate_ChooseArrival));
    }

    [Test]
    public void Arrival_WhenEvacuatingWithoutChoice_ShouldBeUnchosen()
    {
        var (value, unchosen) = MigrationStorageRules.Arrival(["local-zfs"], ["local-zfs"], null, null, null);

        Assert.That(value, Is.Null);
        Assert.That(unchosen, Is.True, "plus de Ceph pris d'office : refus audité de MigrateAsync");
    }

    [Test]
    public void WithoutArrival_WhenRebalanceTargetLacksTheLocalStorage_ShouldRefuseThatNode()
    {
        NodeSummary[] nodes = [new() { DatacenterId = "dc", DatacenterName = "DC", Name = "dst" }];

        var refused = ToolsService.WithoutArrival(_ByVm[101], nodes, _Storages);

        Assert.That(refused.Refusals["dst"], Has.Count.EqualTo(1));
    }
}
