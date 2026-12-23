using System.Globalization;
using System.Text.Json;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Defects from the profiles round (pass 1): sorted Ceph log, Ceph messages in French, French-style numbers, optional PBS rights.</summary>
[TestFixture]
public sealed class QualificationPf1Tests
{
    [Test]
    public void ParseLog_WhenFileOrderIsNotChronological_ShouldSortByDateNewestFirst()
    {
        var log = JsonDocument.Parse("""
            [
              { "t": "2026-11-11T12:50:00.000000+0100 mon.a (mon.0) 1 : cluster [INF] a" },
              { "t": "2026-11-11T12:28:45.000000+0100 mon.a (mon.0) 2 : cluster [INF] b" },
              { "t": "2026-11-11T12:40:00.000000+0100 mon.a (mon.0) 3 : cluster [INF] c" },
              { "t": "2026-11-11T12:30:00.000000+0100 mon.a (mon.0) 4 : cluster [INF] d" }
            ]
            """).RootElement;

        var lines = CephManageRules.ParseLog(log, 10);

        Assert.That(lines.Select(l => l.Text), Is.EqualTo(new[] { "a", "c", "d", "b" }));
    }

    [TestCase("BLUESTORE_SLOW_OP_ALERT", "8 OSD(s) experiencing slow operations in BlueStore", "8 OSD avec des opérations lentes dans BlueStore")]
    [TestCase("OSD_DOWN", "1 osds down", "1 OSD arrêté")]
    [TestCase("OSD_DOWN", "3 osds down", "3 OSD arrêtés")]
    [TestCase("PG_NOT_DEEP_SCRUBBED", "4 pgs not deep-scrubbed in time", "4 PG sans vérification complète à temps")]
    [TestCase("RECENT_CRASH", "2 daemons have recently crashed", "2 services Ceph ont planté récemment")]
    public void CheckMessage_WhenKnownCephMessage_ShouldBeFrench(string code, string raw, string expected) =>
        Assert.That(CephWords.CheckMessage(code, raw), Is.EqualTo(expected));

    [TestCase("UNKNOWN_CODE", "3 things happened")]
    [TestCase("OSD_DOWN", "something else entirely")]
    [TestCase("OSD_DOWN", "")]
    public void CheckMessage_WhenUnknown_ShouldBeNullSoTheRawTextIsKept(string code, string raw) =>
        Assert.That(CephWords.CheckMessage(code, raw), Is.Null);

    [Test]
    public void Count_WhenBigNumber_ShouldUseTheCultureThousandsSeparator()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fr-FR");
            Assert.That(DisplayFormat.Count(25549), Is.EqualTo("25 549"));
            Assert.That(DisplayFormat.Count(12), Is.EqualTo("12"));
            CultureInfo.CurrentCulture = new CultureInfo("en-US");
            Assert.That(DisplayFormat.Count(25549), Is.EqualTo("25,549"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public void MissingOptional_WhenOnlyAnOptionalRightIsDenied_ShouldNameItWhileTheStateStaysComplete()
    {
        var access = new PbsAccessDto
        {
            TokenId = "wilco@pbs!wilco", PermissionsRead = true,
            Checks =
            [
                new PbsPrivilegeCheckDto { Function = "Certificats", Path = "/system/certificates", Privilege = "Sys.Audit", Granted = false, Optional = true },
                new PbsPrivilegeCheckDto { Function = "Datastore", Path = "/datastore/a", Privilege = "Datastore.Audit", Granted = true, Optional = false }
            ]
        };

        Assert.Multiple(() =>
        {
            Assert.That(PbsSummary.TokenState(access), Is.EqualTo(PbsTokenState.Complete));
            Assert.That(PbsSummary.MissingOptional(access), Is.EqualTo(new[] { "Sys.Audit" }));
            Assert.That(PbsSummary.MissingOptional(null), Is.Empty);
        });
    }
}
