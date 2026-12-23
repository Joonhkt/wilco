using Entities.Models;
using Entities.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Entities;

/// <summary>Safe stop of Ceph: output of "ceph-ok-to-stop" read, overall agreement, first refusal; an Unknown is never an agreement.</summary>
[TestFixture]
public sealed class CephStopRulesTests
{
    private static readonly CephStopVerdict _Yes = new(CephStopAnswer.Yes, null);

    [Test]
    public void AllRules() =>
        Scenarios.Run(
            ("Parse_WhenOkZeroGarbageOrEmpty_ShouldReadYesNoOrUnknown", Parse_WhenOkZeroGarbageOrEmpty_ShouldReadYesNoOrUnknown),
            ("CanStop_WhenAFamilyIsUnknown_ShouldNeverBeYes", CanStop_WhenAFamilyIsUnknown_ShouldNeverBeYes),
            ("ReadAsync_WhenCephOrItsOsdTreeIsUnreadable_ShouldBeUnknownNeverYes", ReadAsync_WhenCephOrItsOsdTreeIsUnreadable_ShouldBeUnknownNeverYes),
            ("MdsStates_WhenStandbyReplayOrRankInReplay_ShouldCountAsStandbyOrHoldingARank", MdsStates_WhenStandbyReplayOrRankInReplay_ShouldCountAsStandbyOrHoldingARank));

    /// <summary>
    ///     Ceph unreadable (view in error, Installed false) or OSD tree not read (OSDs counted, no host): each family Unknown, never Yes
    ///     (a view in error must not pass for "no Ceph" and grant the stop).
    /// </summary>
    private static void ReadAsync_WhenCephOrItsOsdTreeIsUnreadable_ShouldBeUnknownNeverYes()
    {
        var record = TestData.Datacenter();
        foreach (var overview in new[]
                 {
                     new CephOverviewDto { Datacenter = record.ToRef(), Error = "Proxmox injoignable" },
                     new CephOverviewDto { Datacenter = record.ToRef(), Installed = true, Osds = new CephOsdCountsDto { Total = 6, Up = 6, In = 6 } }
                 })
        {
            var ceph = Substitute.For<ICephService>();
            ceph.GetOverviewAsync(record.Id, true, Arg.Any<CancellationToken>()).Returns(overview);
            var reader = new CephStopReader(null!, ceph, Substitute.For<IInventoryService>(), Substitute.For<IProxmoxClientFactory>(), NullLogger<CephStopReader>.Instance);
            var reading = reader.ReadAsync(record, ["pve1"], CancellationToken.None).GetAwaiter().GetResult();
            Assert.Multiple(() =>
            {
                Assert.That(new[] { reading.Osds, reading.Monitors, reading.Mds }.Select(v => v.Answer), Is.All.EqualTo(CephStopAnswer.Unknown), overview.Error ?? "arbre des OSD");
                Assert.That(CephStopRules.CanStop(reading), Is.False);
            });
        }
    }

    private static void MdsStates_WhenStandbyReplayOrRankInReplay_ShouldCountAsStandbyOrHoldingARank() =>
        Assert.Multiple(() =>
        {
            Assert.That(new[] { "up:standby", "up:standby-replay" }.Select(CephStopRules.IsStandby), Is.All.True);
            Assert.That(new[] { "up:active", "up:replay", "up:rejoin", "up:reconnect", "up:clientreplay", "up:resolve", "up:stopping" }.Select(CephStopRules.HoldsRank), Is.All.True);
            Assert.That(new string?[] { "up:standby", "up:standby-replay", "unknown", "down:failed", null }.Select(CephStopRules.HoldsRank), Is.All.False);
        });

    private static void Parse_WhenOkZeroGarbageOrEmpty_ShouldReadYesNoOrUnknown() =>
        Assert.Multiple(() =>
        {
            Assert.That(CephStopRules.Parse("kind=osd\nok-to-stop=1\ndetail=OSD(s) 1 are ok to stop\n"), Is.EqualTo(new CephStopVerdict(CephStopAnswer.Yes, "OSD(s) 1 are ok to stop")));
            Assert.That(CephStopRules.Parse("kind=osd\nok-to-stop=0\ndetail=first\ndetail=Error EBUSY: unsafe\n"),
                Is.EqualTo(new CephStopVerdict(CephStopAnswer.No, "Error EBUSY: unsafe")));
            Assert.That(CephStopRules.Parse("ok-to-stop=yes").Answer, Is.EqualTo(CephStopAnswer.Unknown));
            Assert.That(CephStopRules.Parse("commande refusée : ceph-ok-to-stop").Answer, Is.EqualTo(CephStopAnswer.Unknown));
            Assert.That(CephStopRules.Parse("").Answer, Is.EqualTo(CephStopAnswer.Unknown));
            Assert.That(CephStopRules.Parse(null).Answer, Is.EqualTo(CephStopAnswer.Unknown));
        });

    private static void CanStop_WhenAFamilyIsUnknown_ShouldNeverBeYes()
    {
        var unknown = new CephStopVerdict(CephStopAnswer.Unknown, "no key");
        var no = new CephStopVerdict(CephStopAnswer.No, "Error EBUSY: unsafe to stop osd(s)");
        Assert.Multiple(() =>
        {
            Assert.That(CephStopRules.CanStop(new CephStopReading(_Yes, _Yes, _Yes, [1, 2], ["pve1"], [], false)), Is.True, "tout accordé, MDS vide");
            Assert.That(CephStopRules.CanStop(new CephStopReading(unknown, _Yes, _Yes, [1], [], [], false)), Is.False, "OSD pas lus");
            Assert.That(CephStopRules.CanStop(new CephStopReading(unknown, unknown, unknown, [], [], [], false)), Is.False, "Ceph illisible : listes vides mais Unknown");
            Assert.That(CephStopRules.CanStop(new CephStopReading(_Yes, _Yes, no, [], [], ["pve1"], false)), Is.False);
            Assert.That(CephStopRules.FirstRefusal(new CephStopReading(no, _Yes, _Yes, [3], [], [], false)), Does.Contain("Error EBUSY"));
            Assert.That(CephStopRules.FirstRefusal(new CephStopReading(_Yes, _Yes, no, [], [], ["pve1"], false)), Does.Contain("pve1"));
            Assert.That(CephStopRules.FirstRefusal(new CephStopReading(unknown, _Yes, _Yes, [1], [], [], false)), Is.Null, "pas lu : pas un refus");
            Assert.That(CephStopRules.FirstUnknown(new CephStopReading(unknown, _Yes, _Yes, [1], [], [], false)), Does.Contain("no key"));
        });
    }
}
