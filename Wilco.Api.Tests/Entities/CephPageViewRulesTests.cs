using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ceph page (computations moved out of CephPage.razor.cs): OSD ring, grouping by site, texts and icons of the cards.</summary>
[TestFixture]
public sealed class CephPageViewRulesTests
{
    private static CephOverviewDto Overview(CephOsdCountsDto osds, IReadOnlyList<CephOsdHostDto>? hosts = null, IReadOnlyList<CephPoolDto>? pools = null) =>
        new() { Datacenter = new DatacenterRef("dc", "DC", default), Osds = osds, Hosts = hosts ?? [], Pools = pools ?? [] };

    private static CephOsdDto Osd(int id, string status, bool inCluster) => new() { Id = id, Name = $"osd.{id}", Status = status, In = inCluster };

    private static CephOsdHostDto Host(string name, string? site = null, string? zone = null, params CephOsdDto[] osds) =>
        new() { Name = name, Site = site, Zone = zone, Osds = osds };

    [Test]
    public void UpAndIn_WhenTheTreeIsRead_ShouldCountOsdsBothUpAndIn()
    {
        var o = Overview(new CephOsdCountsDto { Total = 3, Up = 3, In = 3 }, [Host("a", osds: [Osd(0, "up", true), Osd(1, "up", false), Osd(2, "down", true)])]);

        Assert.That(CephPageRules.UpAndIn(o), Is.EqualTo(1));
    }

    [Test]
    public void UpAndIn_WhenNoTree_ShouldTakeTheSmallerCounter()
    {
        Assert.That(CephPageRules.UpAndIn(Overview(new CephOsdCountsDto { Total = 5, Up = 4, In = 3 })), Is.EqualTo(3));
    }

    [Test]
    public void OsdArcs_WhenFewOsds_ShouldDrawOneArcEachInIdOrderColoredByState()
    {
        var o = Overview(new CephOsdCountsDto { Total = 2, Up = 1, In = 2 }, [Host("a", osds: [Osd(1, "down", true), Osd(0, "up", true)])]);

        var arcs = CephPageRules.OsdArcs(o).ToList();

        Assert.That(arcs.Select(a => a.Tone), Is.EqualTo(new[] { "ok", "bad" }));
    }

    [Test]
    public void OsdArcs_WhenTooManyOsdsOrNoTree_ShouldDrawTwoArcsUpAndInThenTheOthers()
    {
        var o = Overview(new CephOsdCountsDto { Total = 4, Up = 3, In = 3 });

        Assert.That(CephPageRules.OsdArcs(o).Select(a => a.Tone), Is.EqualTo(new[] { "ok", "bad" }));
        var many = Overview(new CephOsdCountsDto { Total = 30, Up = 30, In = 30 },
            [Host("a", osds: [.. Enumerable.Range(0, CephPageRules.MaxOsdSegments + 1).Select(i => Osd(i, "up", true))])]);
        var manyArcs = CephPageRules.OsdArcs(many).ToList();
        Assert.That(manyArcs, Has.Count.LessThanOrEqualTo(2), "au-delà du maximum : deux arcs, pas un par OSD");
        Assert.That(manyArcs[0].Tone, Is.EqualTo("ok"));
    }

    [Test]
    public void OsdArcs_WhenNoOsd_ShouldDrawNothing()
    {
        Assert.That(CephPageRules.OsdArcs(Overview(new CephOsdCountsDto())), Is.Empty);
    }

    [Test]
    public void Groups_ShouldSortByNameThenThoseWithoutKey()
    {
        var hosts = new[] { Host("n1"), Host("n2", "B"), Host("n3", "A"), Host("n4", "B") };

        var groups = CephPageRules.Groups(hosts, h => h.Site).ToList();

        Assert.That(groups.Select(g => g.Key), Is.EqualTo(new string?[] { "A", "B", null }));
        Assert.That(groups[1].Hosts.Select(h => h.Name), Is.EqualTo(new[] { "n2", "n4" }));
    }

    [Test]
    public void Tone_ShouldMapSeverityToCardTone()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.Tone(HealthSeverity.Critical), Is.EqualTo("bad"));
            Assert.That(CephPageRules.Tone(HealthSeverity.Warning), Is.EqualTo("warn"));
            Assert.That(CephPageRules.Tone(null), Is.EqualTo("ok"));
        });
    }

    [Test]
    public void AlertIcon_ShouldPreferMutedThenFlagsThenError()
    {
        var check = new CephCheckDto { Code = "X", Message = "m", Severity = "HEALTH_ERR" };

        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.AlertIcon(check with { Muted = true }, CephAlertKind.Flags), Is.EqualTo("bi-volume-mute-fill"));
            Assert.That(CephPageRules.AlertIcon(check, CephAlertKind.Flags), Is.EqualTo("bi-flag-fill"));
            Assert.That(CephPageRules.AlertIcon(check, CephAlertKind.Other), Is.EqualTo("bi-x-octagon-fill"));
            Assert.That(CephPageRules.AlertIcon(check with { Severity = "HEALTH_WARN" }, CephAlertKind.Other), Is.EqualTo("bi-exclamation-triangle-fill"));
        });
    }

    [Test]
    public void PoolPgsText_ShouldListIncreasesForTooFewAndDecreasesForTooMany()
    {
        var pools = new[]
        {
            new CephPoolDto { Name = "up", PgNum = 32, PgNumFinal = 256 },
            new CephPoolDto { Name = "down", PgNum = 128, PgNumFinal = 64 },
            new CephPoolDto { Name = ".mgr", PgNum = 1, PgNumFinal = 4, System = true }
        };
        var o = Overview(new CephOsdCountsDto(), pools: pools);

        Assert.Multiple(() =>
        {
            Assert.That(CephPageRules.PoolPgsText(o, new CephCheckDto { Code = "POOL_TOO_FEW_PGS", Message = "m" }), Is.EqualTo("up · 32 → 256"));
            Assert.That(CephPageRules.PoolPgsText(o, new CephCheckDto { Code = "POOL_TOO_MANY_PGS", Message = "m" }), Is.EqualTo("down · 128 → 64"));
            Assert.That(CephPageRules.PoolPgsText(Overview(new CephOsdCountsDto()), new CephCheckDto { Code = "POOL_TOO_FEW_PGS", Message = "msg" }), Is.EqualTo("msg"));
        });
    }

    [Test]
    public void RatioText_WhenTotalIsZero_ShouldShowADash()
    {
        Assert.That(CephPageRules.RatioText(3, 0), Is.EqualTo("—"));
        Assert.That(CephPageRules.RatioText(1, 4), Does.StartWith("25"));
    }

    [Test]
    public void Weight_WhenNoCrushWeight_ShouldShowADashElseWeightAndReweight()
    {
        Assert.That(CephPageRules.Weight(Osd(0, "up", true)), Is.EqualTo("—"));
        var text = CephPageRules.Weight(Osd(0, "up", true) with { CrushWeight = 1.5, Reweight = null });
        Assert.That(text, Does.Contain("1").And.Contain(" / "));
    }
}
