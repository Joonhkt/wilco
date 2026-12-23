using Entities.Models;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Capacity in case of failure: when losing a node loses quorum, nothing is restarted, the screen shows no flow.</summary>
[TestFixture]
public sealed class CapacityQuorumLostTests
{
    private const long Gib = 1L << 30;

    [Test]
    public void NodeLoss_WhenQuorumLost_ShouldReturnNoPlacements()
    {
        var quorum = QuorumRules.Describe(2, 2, QDeviceState.Absent, null, null);
        var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 4 * Gib), Node("n2", 4 * Gib)],
            [Vm(1, "n1", max: Gib, ha: "started"), Vm(2, "n1", max: Gib)], 10, new CapacityContext(new Dictionary<int, GuestLocality>(), quorum));

        var lost = nodes.Single(n => n.Node == "n1");

        Assert.Multiple(() =>
        {
            Assert.That(lost.LossVerdict, Is.EqualTo(NodeLossVerdict.QuorumLost));
            Assert.That(lost.Placements, Is.Empty, "aucun flux vers les autres nœuds");
            Assert.That((lost.HaRestart, lost.ManualRestart, lost.HaRestartMem, lost.ManualRestartMem), Is.EqualTo((0, 0, 0L, 0L)), "ni relancée par la HA ni à la main");
            Assert.That(lost.Receivers.All(r => r.Free >= 0), Is.True);
        });
    }

    [Test]
    public void NodeLoss_WhenQuorumKept_ShouldStillPlaceAndRestartGuests()
    {
        var quorum = QuorumRules.Describe(3, 3, QDeviceState.Absent, null, null);
        var (nodes, _, _) = CapacityCalculator.Compute([Node("n1", 4 * Gib), Node("n2", 4 * Gib), Node("n3", 4 * Gib)],
            [Vm(1, "n1", max: Gib, ha: "started")], 10, new CapacityContext(new Dictionary<int, GuestLocality>(), quorum));

        var lost = nodes.Single(n => n.Node == "n1");

        Assert.That((lost.Placements.Count, lost.HaRestart), Is.EqualTo((1, 1)));
    }

    [Test]
    public void NodeLoss_WhenQuorumKeptAndNodeOffline_ShouldKeepCountingRestarts()
    {
        var quorum = QuorumRules.Describe(3, 3, QDeviceState.Absent, null, null);
        var offline = Node("n1", 4 * Gib) with { Status = "offline" };
        var (nodes, _, _) = CapacityCalculator.Compute([offline, Node("n2", 4 * Gib), Node("n3", 4 * Gib)],
            [Vm(1, "n1", max: Gib, ha: "started")], 10, new CapacityContext(new Dictionary<int, GuestLocality>(), quorum));

        Assert.That(nodes.Single(n => n.Node == "n1").HaRestart, Is.EqualTo(1), "le compte HA ne change que sans quorum");
    }

    private static NodeSummary Node(string name, long used, long total = 64 * Gib) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", Name = name, Status = "online", CpuCores = 16, MemUsed = used, MemTotal = total
    };

    private static GuestSummary Vm(int id, string node, long used = 0, long max = 0, string? ha = null) => new()
    {
        DatacenterId = "dc", DatacenterName = "dc", VmId = id, Name = $"vm-{id}", Node = node, Status = "running", CpuCores = 2, MemUsed = used, MemTotal = max, HaState = ha
    };
}
