using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>DR capacity (PraView): VMs that would stay stopped, known risks ("Ignore" decisions), state and host simulated by default.</summary>
[TestFixture]
public sealed class PraViewTests
{
    private const string Dc = "metz";

    private static NodeCapacityDto Node(string name, int noRoom = 0, int pinned = 0, bool online = true) => new()
    {
        Node = name, Online = online, MemTotal = 100, MemUsed = 50,
        Placements = [.. Enumerable.Range(1, noRoom).Select(i => new CapacityPlacementDto { VmId = i, Name = $"vm{i}", Mem = 16, Target = null })],
        NotRelocatable = [.. Enumerable.Range(1, pinned).Select(i => new CapacityGuestDto { VmId = 100 + i, Name = $"ct{i}", MemMax = 8, Reason = "disque local" })]
    };

    private static CapacityReportDto Report(params NodeCapacityDto[] nodes) => new()
    {
        Datacenter = new DatacenterRef(Dc, "Metz", DatacenterProtection.Production), Nodes = nodes,
        Quorum = new QuorumDto { Nodes = 3, OnlineNodes = 3, HasQuorum = true, NodeLossBreaksQuorum = false }
    };

    private static HealthDecisionDto Decision(int vmId, bool active = true) => new()
    {
        Id = vmId, Check = PraView.Check, Key = PraView.Key(Dc, vmId), Category = "Capacité", Title = "t", CreatedBy = "am@local",
        EndedAt = active ? null : DateTimeOffset.UnixEpoch
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Status_WhenLosingAHostBreaksTheQuorum_ShouldSayAtRiskAndToTreat", Status_WhenLosingAHostBreaksTheQuorum_ShouldSayAtRiskAndToTreat),
            ("Status_WhenAVmWouldStayWithoutDecision_ShouldBePartialAndToTreat", Status_WhenAVmWouldStayWithoutDecision_ShouldBePartialAndToTreat),
            ("Status_WhenEveryStoppedVmIsAKnownRisk_ShouldNotBeToTreat", Status_WhenEveryStoppedVmIsAKnownRisk_ShouldNotBeToTreat),
            ("HostsChanged_WhenAHostWasAddedOrRemoved_ShouldBeTrue", HostsChanged_WhenAHostWasAddedOrRemoved_ShouldBeTrue),
            ("Status_WhenTheClusterHasNoQuorum_ShouldSayQuorumLost", Status_WhenTheClusterHasNoQuorum_ShouldSayQuorumLost),
            ("Stopped_ShouldListNoRoomFirstThenPinnedWithTheirDecision", Stopped_ShouldListNoRoomFirstThenPinnedWithTheirDecision),
            ("Status_WhenEveryVmRestarts_ShouldSayAllRestart", Status_WhenEveryVmRestarts_ShouldSayAllRestart),
            ("HostsChanged_WhenTheInventorySeesTheSameHosts_ShouldBeFalse", HostsChanged_WhenTheInventorySeesTheSameHosts_ShouldBeFalse),
            ("HostsChanged_WhenAHostWentOffline_ShouldBeTrue", HostsChanged_WhenAHostWentOffline_ShouldBeTrue),
            ("Key_ShouldNameTheDatacenterTheCheckAndTheVm", Key_ShouldNameTheDatacenterTheCheckAndTheVm));

        void Status_WhenLosingAHostBreaksTheQuorum_ShouldSayAtRiskAndToTreat()
        {
            // 2 nodes out of 3 online: quorum holds (strict majority), one more host would lose it.
            var report = Report(Node("a"), Node("b"), Node("c", online: false)) with
            {
                Quorum = new QuorumDto { Nodes = 3, OnlineNodes = 2, HasQuorum = true, NodeLossBreaksQuorum = true }
            };
            Assert.Multiple(() =>
            {
                Assert.That(PraView.Status(report, []), Is.EqualTo(PraStatus.QuorumAtRisk));
                Assert.That(PraView.ToTreat(report, []), Is.True);
            });
        }

        void Status_WhenAVmWouldStayWithoutDecision_ShouldBePartialAndToTreat()
        {
            var report = Report(Node("a", pinned: 1), Node("b"));
            Assert.Multiple(() =>
            {
                Assert.That(PraView.Status(report, []), Is.EqualTo(PraStatus.Partial));
                Assert.That(PraView.ToTreat(report, []), Is.True);
            });
        }

        void Status_WhenEveryStoppedVmIsAKnownRisk_ShouldNotBeToTreat()
        {
            var report = Report(Node("a", pinned: 1), Node("b"));
            Assert.Multiple(() =>
            {
                Assert.That(PraView.Status(report, [Decision(101)]), Is.EqualTo(PraStatus.KnownRisks));
                Assert.That(PraView.ToTreat(report, [Decision(101)]), Is.False);
            });
        }

        void HostsChanged_WhenAHostWasAddedOrRemoved_ShouldBeTrue() =>
            Assert.Multiple(() =>
            {
                Assert.That(PraView.HostsChanged(Report(Node("a")), [Host("a"), Host("b")]), Is.True);
                Assert.That(PraView.HostsChanged(Report(Node("a"), Node("b")), [Host("a"), Host("c")]), Is.True);
            });

        void Status_WhenTheClusterHasNoQuorum_ShouldSayQuorumLost() =>
            Assert.That(PraView.Status(Report(Node("a"), Node("b", online: false), Node("c", online: false)) with
            {
                Quorum = new QuorumDto { Nodes = 3, OnlineNodes = 1, HasQuorum = false, NodeLossBreaksQuorum = true }
            }, []), Is.EqualTo(PraStatus.QuorumLost));

        void Stopped_ShouldListNoRoomFirstThenPinnedWithTheirDecision()
        {
            var stopped = PraView.Stopped(Dc, Node("pve-node-13", noRoom: 1, pinned: 1), [Decision(101), Decision(1, active: false)]);
            Assert.That(stopped.Select(g => $"{g.Name}:{g.NoRoom}:{g.Mem}:{g.Known is not null}"), Is.EqualTo(new[] { "vm1:True:16:False", "ct1:False:8:True" }));
        }

        void Status_WhenEveryVmRestarts_ShouldSayAllRestart() =>
            Assert.That(PraView.Status(Report(Node("a"), Node("b")), []), Is.EqualTo(PraStatus.AllRestart));

        void HostsChanged_WhenTheInventorySeesTheSameHosts_ShouldBeFalse() =>
            Assert.That(PraView.HostsChanged(Report(Node("a"), Node("b", online: false)), [Host("a"), Host("b", online: false)]), Is.False);

        void HostsChanged_WhenAHostWentOffline_ShouldBeTrue() =>
            Assert.That(PraView.HostsChanged(Report(Node("a"), Node("b")), [Host("a"), Host("b", online: false)]), Is.True);

        void Key_ShouldNameTheDatacenterTheCheckAndTheVm() => Assert.That(PraView.Key(Dc, 101), Is.EqualTo("metz/pra-stopped/101"));
    }

    [Test]
    public void ReceivedSegment_WhenTheHostWouldPassOneHundredPercent_ShouldStopAtTheTopOfTheBar()
    {
        Assert.Multiple(() =>
        {
            Assert.That(PraView.ReceivedSegment(0.6, 2.25), Is.EqualTo((0.6, 0.4)), "225 % : la barre s'arrête en haut");
            Assert.That(PraView.ReceivedSegment(1.2, 2.25), Is.EqualTo((1d, 0d)), "déjà pleine : rien au-dessus");
            Assert.That(PraView.ReceivedSegment(0.5, 0.75), Is.EqualTo((0.5, 0.25)), "sous 100 % : inchangé");
            Assert.That(PraView.ReceivedSegment(0.5, 0.4), Is.EqualTo((0.5, 0d)), "jamais de hauteur négative");
        });
    }

    // Unreadable QDevice: the effect of the simulated loss is not known, the tile says "uncertain", never "kept".
    [Test]
    public void QuorumLabel_WhenQdeviceUnreadable_ShouldSayUncertain()
    {
        var unknown = new QuorumDto { Nodes = 3, OnlineNodes = 3, HasQuorum = true, NodeLossBreaksQuorum = null };
        var safe = unknown with { NodeLossBreaksQuorum = false };
        Assert.Multiple(() =>
        {
            Assert.That(PraView.QuorumLabel(unknown, lossSimulated: true), Is.EqualTo("Quorum incertain"));
            Assert.That(PraView.QuorumTip(unknown), Is.EqualTo("QDevice illisible : effet de la perte inconnu"));
            Assert.That(PraView.QuorumLabel(safe, lossSimulated: true), Is.EqualTo("Quorum gardé"));
            Assert.That(PraView.QuorumLabel(unknown, lossSimulated: false), Is.EqualTo("Quorum"));
            Assert.That(PraView.QuorumLabel(safe with { HasQuorum = false }, lossSimulated: true), Is.EqualTo("Quorum perdu"));
        });
    }

    private static NodeSummary Host(string name, bool online = true) =>
        new() { DatacenterId = Dc, DatacenterName = "Metz", Name = name, Status = online ? "online" : "offline" };

}
