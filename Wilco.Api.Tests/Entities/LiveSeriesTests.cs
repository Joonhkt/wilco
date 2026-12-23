using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class LiveSeriesTests
{
    private static readonly DateTimeOffset _T0 = new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

    private static LiveSampleDto Sample(double seconds, string datacenter = "dc1") => new()
    {
        DatacenterId = datacenter,
        At = _T0.AddSeconds(seconds),
        Nodes = [new LiveNodePoint("n1", new LiveMeasures { Cpu = 0.1 }), new LiveNodePoint("n2", new LiveMeasures { Cpu = 0.2 })],
        Guests = [new LiveGuestPoint(100, "n1", new LiveMeasures { Cpu = 0.3 }), new LiveGuestPoint(101, "n2", new LiveMeasures { Cpu = 0.4 })],
        Ceph = new LiveCephMeasures { ReadOps = 12 }
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Tops_WhenVmsAreRanked_ShouldGiveFiveWithTheShareOfTheirAllocationAndNothingWhenTheDatacenterIsDown", Tops_WhenVmsAreRanked_ShouldGiveFiveWithTheShareOfTheirAllocationAndNothingWhenTheDatacenterIsDown),
            ("GuestKeys_WhenInterfacesAndDisksAreRead_ShouldListThemInNaturalOrderAndPlotEachOne", GuestKeys_WhenInterfacesAndDisksAreRead_ShouldListThemInNaturalOrderAndPlotEachOne),
            ("Cut_WhenSamplesSpanAnHour_ShouldKeepTheChosenWindowInOrder", Cut_WhenSamplesSpanAnHour_ShouldKeepTheChosenWindowInOrder),
            ("History_WhenMoreThanAnHourIsAdded_ShouldForgetTheOldestAndFilterByTarget", History_WhenMoreThanAnHourIsAdded_ShouldForgetTheOldestAndFilterByTarget),
            ("For_WhenNodeAndGuestAreFollowedWithoutDetail_ShouldKeepTopVmsOfTheNodeOnlyAndDropPerNicAndDiskSeries", For_WhenNodeAndGuestAreFollowedWithoutDetail_ShouldKeepTopVmsOfTheNodeOnlyAndDropPerNicAndDiskSeries),
            ("For_WhenTheDatacenterIsFollowed_ShouldGiveItsNodesAndCephButNoGuest", For_WhenTheDatacenterIsFollowed_ShouldGiveItsNodesAndCephButNoGuest),
            ("NodeDisk_WhenGuestsRunOnSeveralNodes_ShouldSumOnlyThoseOfTheNode", NodeDisk_WhenGuestsRunOnSeveralNodes_ShouldSumOnlyThoseOfTheNode),
            ("For_WhenANodeAndAGuestAreFollowed_ShouldGiveOnlyThemWithoutCeph", For_WhenANodeAndAGuestAreFollowed_ShouldGiveOnlyThemWithoutCeph),
            ("For_WhenTheDatacenterIsUnreachable_ShouldSayItToEveryFollower", For_WhenTheDatacenterIsUnreachable_ShouldSayItToEveryFollower),
            ("Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows (5, 5)", () => Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows(5, 5)),
            ("Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows (15, 15)", () => Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows(15, 15)),
            ("Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows (60, 60)", () => Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows(60, 60)),
            ("Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows (10, null)", () => Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows(10, null)),
            ("Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows (null, null)", () => Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows(null, null)),
            ("""Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes (15, "60", 15)""", () => Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes(15, "60", 15)),
            ("""Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes (null, "60", 60)""", () => Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes(null, "60", 60)),
            ("""Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes (7, "15", 15)""", () => Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes(7, "15", 15)),
            ("""Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes (null, "abc", 5)""", () => Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes(null, "abc", 5)),
            ("PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing (1000L, 4000L, 3.0, 1000.0)", () => PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing(1000L, 4000L, 3.0, 1000.0)),
            ("PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing (null, 4000L, 3.0, null)", () => PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing(null, 4000L, 3.0, null)),
            ("PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing (5000L, 100L, 3.0, null)", () => PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing(5000L, 100L, 3.0, null)),
            ("PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing (1000L, 4000L, 0.0, null)", () => PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing(1000L, 4000L, 0.0, null)));

        void Tops_WhenVmsAreRanked_ShouldGiveFiveWithTheShareOfTheirAllocationAndNothingWhenTheDatacenterIsDown()
        {
            var top = Enumerable.Range(1, 8).Select(i => new LiveTopGuest(i, "vm" + i, i * 0.25, 4, i * (1L << 30), 16L << 30)).ToList();

            var cpu = LiveTops.Cpu(top);
            var ram = LiveTops.Ram([.. top, new LiveTopGuest(99, "idle", 0, 1, 0, 1L << 30)], 3);

            Assert.Multiple(() =>
            {
                Assert.That(cpu.Select(t => t.Guest.VmId), Is.EqualTo(new[] { 8, 7, 6, 5, 4 }));
                Assert.That(cpu[0].Value, Is.EqualTo(2));
                Assert.That(cpu[0].Ratio, Is.EqualTo(0.5).Within(1e-9));
                Assert.That(ram.Select(t => t.Guest.VmId), Is.EqualTo(new[] { 8, 7, 6 }), "VM sans RAM utilisée écartée");
                Assert.That(LiveTops.Cpu(null), Is.Empty);
                Assert.That(LiveTops.Latest([Detailed(0, 1), Detailed(3, 1)], "n1")!.Single().Name, Is.EqualTo("web"));
                Assert.That(LiveTops.Latest([Detailed(0, 1), Detailed(3, 1, reachable: false)], "n1"), Is.Null, "datacenter injoignable : rien d'actuel");
                Assert.That(LiveTops.Latest([], "n1"), Is.Null);
                Assert.That(LiveTops.Latest([Detailed(0, 1)], "n9"), Is.Null);
            });
        }

        void GuestKeys_WhenInterfacesAndDisksAreRead_ShouldListThemInNaturalOrderAndPlotEachOne()
        {
            var late = Detailed(3, 50) with
            {
                Guests = [new LiveGuestPoint(100, "n1", new LiveMeasures(), [new NicRate("net10", 1, 1), new NicRate("net2", 9, 9), new NicRate("net0", 50, 1)], [])]
            };
            var samples = new[] { Detailed(0, 10), late, Detailed(6, 99, reachable: false) };

            Assert.Multiple(() =>
            {
                Assert.That(LivePlot.GuestKeys(samples, 100, disks: false), Is.EqualTo(new[] { "net0", "net1", "net2", "net10" }));
                Assert.That(LivePlot.GuestKeys(samples, 100, disks: true), Is.EqualTo(new[] { "scsi0" }));
                Assert.That(LivePlot.GuestKeys(samples, 7, disks: false), Is.Empty);
                Assert.That(LivePlot.GuestNic(samples, 100, "net0", n => n.InPerSecond).Select(p => p.Value), Is.EqualTo(new double?[] { 10, 50, null }));
                Assert.That(LivePlot.GuestNic(samples, 100, "net1", n => n.InPerSecond).Select(p => p.Value), Is.EqualTo(new double?[] { 5, null, null }), "plus d'interface : trou");
                Assert.That(LivePlot.GuestDisk(samples, 100, "scsi0", d => d.WriteIops).Select(p => p.Value), Is.EqualTo(new double?[] { 20, null, null }));
            });
        }

        void Cut_WhenSamplesSpanAnHour_ShouldKeepTheChosenWindowInOrder()
        {
            var samples = Enumerable.Range(0, 1200).Select(i => Sample(i * 3)).Reverse().ToList();
            var now = _T0.AddSeconds(1199 * 3);

            var five = LiveWindows.Cut(samples, now, 5);
            var hour = LiveWindows.Cut(samples, now, 60);

            Assert.Multiple(() =>
            {
                Assert.That(five, Has.Count.EqualTo(100), "5 min à 3 s");
                Assert.That(five[0].At, Is.LessThan(five[^1].At));
                Assert.That(five[^1].At, Is.EqualTo(now));
                Assert.That(hour, Has.Count.EqualTo(1200));
            });
        }

        void History_WhenMoreThanAnHourIsAdded_ShouldForgetTheOldestAndFilterByTarget()
        {
            var history = new LiveHistory();
            for (var i = 0; i <= 1300; i++)
                history.Add(Sample(i * 3));

            var guest = history.For([LiveTarget.ForGuest("dc1", 101)]);

            Assert.Multiple(() =>
            {
                Assert.That(history.Count, Is.EqualTo(1200), "60 min à 3 s");
                Assert.That(guest, Has.Count.EqualTo(1200));
                Assert.That(guest.All(s => s.Guests.Single().VmId == 101 && s.Nodes.Count == 0), Is.True);
                Assert.That(history.For([LiveTarget.ForGuest("dc1", 999)]), Is.Empty, "VM absente des relevés");
            });
        }

        void For_WhenNodeAndGuestAreFollowedWithoutDetail_ShouldKeepTopVmsOfTheNodeOnlyAndDropPerNicAndDiskSeries()
        {
            var sample = LiveFilter.For(Detailed(0, 1), [LiveTarget.ForDatacenter("dc1"), LiveTarget.ForNode("dc1", "n1"), LiveTarget.ForGuest("dc1", 100), LiveTarget.ForGuestDetail("dc1", 101)])!;

            Assert.Multiple(() =>
            {
                Assert.That(sample.Nodes.Single(n => n.Node == "n1").Top, Is.Not.Null, "nœud suivi par son nom");
                Assert.That(sample.Nodes.Single(n => n.Node == "n2").Top, Is.Null, "nœud vu par le datacenter seulement");
                Assert.That(sample.Guests.Single(g => g.VmId == 100).Nics, Is.Null, "VM sans détail demandé");
                Assert.That(sample.Guests.Single(g => g.VmId == 100).Disks, Is.Null);
                Assert.That(sample.Guests.Single(g => g.VmId == 101).Nics, Has.Count.EqualTo(1), "détail demandé");
                Assert.That(sample.Guests.Single(g => g.VmId == 101).Disks, Has.Count.EqualTo(1));
            });
        }

        void For_WhenTheDatacenterIsFollowed_ShouldGiveItsNodesAndCephButNoGuest()
        {
            var sample = LiveFilter.For(Sample(0), [LiveTarget.ForDatacenter("dc1")])!;

            Assert.Multiple(() =>
            {
                Assert.That(sample.Nodes, Has.Count.EqualTo(2));
                Assert.That(sample.Guests, Is.Empty, "une VM se suit à part");
                Assert.That(sample.Ceph, Is.Not.Null);
                Assert.That(LiveFilter.For(Sample(0), [LiveTarget.ForDatacenter("dc2")]), Is.Null, "autre datacenter : rien");
            });
        }

        void NodeDisk_WhenGuestsRunOnSeveralNodes_ShouldSumOnlyThoseOfTheNode()
        {
            LiveGuestPoint Guest(int vmId, string node, double? read, double? write) => new(vmId, node, new LiveMeasures { DiskRead = read, DiskWrite = write });
            var guests = new[] { Guest(100, "n1", 1000, 10), Guest(101, "n1", 500, null), Guest(102, "n2", 7, 7), Guest(103, "n3", null, null) };

            Assert.Multiple(() =>
            {
                Assert.That(LiveRates.NodeDisk(guests, "n1"), Is.EqualTo(((double?)1500, (double?)10)));
                Assert.That(LiveRates.NodeDisk(guests, "n3"), Is.EqualTo(((double?)null, (double?)null)), "premier relevé : rien encore");
                Assert.That(LiveRates.NodeDisk(guests, "n4"), Is.EqualTo(((double?)0, (double?)0)), "nœud sans VM");
            });
        }

        void For_WhenANodeAndAGuestAreFollowed_ShouldGiveOnlyThemWithoutCeph()
        {
            var sample = LiveFilter.For(Sample(0), [LiveTarget.ForNode("dc1", "n2"), LiveTarget.ForGuest("dc1", 100)])!;

            Assert.Multiple(() =>
            {
                Assert.That(sample.Nodes.Select(n => n.Node), Is.EqualTo(new[] { "n2" }));
                Assert.That(sample.Guests.Select(g => g.VmId), Is.EqualTo(new[] { 100 }));
                Assert.That(sample.Ceph, Is.Null);
            });
        }

        void For_WhenTheDatacenterIsUnreachable_ShouldSayItToEveryFollower()
        {
            var down = new LiveSampleDto { DatacenterId = "dc1", At = _T0, Reachable = false };

            Assert.That(LiveFilter.For(down, [LiveTarget.ForGuest("dc1", 100)])?.Reachable, Is.False);
        }

        void Normalize_WhenGivenMinutes_ShouldKeepOnlyTheThreeWindows(int? minutes, int? expected) =>
            Assert.That(LiveWindows.Normalize(minutes), Is.EqualTo(expected));

        void Effective_WhenChosenOrNot_ShouldPreferThePersonThenTheSettingThenFiveMinutes(int? chosen, string setting, int expected) =>
            Assert.That(LiveWindows.Effective(chosen, LiveWindows.Parse(setting)), Is.EqualTo(expected));

        void PerSecond_WhenTwoCountersAreRead_ShouldGiveTheRateOrNothing(long? previous, long? current, double seconds, double? expected) =>
            Assert.That(LiveRates.PerSecond(previous, current, seconds), Is.EqualTo(expected));
    }

    private static LiveSampleDto Detailed(double seconds, double nic0, bool reachable = true) => new()
    {
        DatacenterId = "dc1",
        At = _T0.AddSeconds(seconds),
        Reachable = reachable,
        Nodes =
        [
            new LiveNodePoint("n1", new LiveMeasures(), [new LiveTopGuest(100, "web", 1.5, 4, 2L << 30, 8L << 30)]),
            new LiveNodePoint("n2", new LiveMeasures(), [new LiveTopGuest(101, "db", 0.5, 2, 1L << 30, 4L << 30)])
        ],
        Guests =
        [
            new LiveGuestPoint(100, "n1", new LiveMeasures(), [new NicRate("net0", nic0, 1), new NicRate("net1", 5, 5)], [new DiskRate("scsi0", 10, 20, 30, 40)]),
            new LiveGuestPoint(101, "n2", new LiveMeasures(), [new NicRate("net0", 7, 7)], [new DiskRate("scsi0", 1, 1, 1, 1)])
        ]
    };
}
