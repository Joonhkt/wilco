using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>"Ceph healthy" step: Ceph clean but a new alert remains (MON_DISK_LOW): the question is asked right away.</summary>
[TestFixture]
public sealed class CephNewAlertRulesTests
{
    private static readonly CephCheckDto MonDiskLow = new()
    {
        Code = "MON_DISK_LOW",
        Message = "mon pve2 is low on available space",
        Count = 1,
        Details = ["mon.pve2 has 28% avail"]
    };

    private static readonly CephCheckDto Flags = new() { Code = "OSDMAP_FLAGS", Message = "noout flag(s) set" };

    private static CephPgSummaryDto Pgs(int clean, int other) =>
        new() { Total = clean + other, States = [new() { State = "active+clean", Count = clean }, .. other > 0 ? new CephPgStateDto[] { new() { State = "active+undersized+degraded", Count = other } } : []] };

    private static CephOsdCountsDto Osds(int total, int up) => new() { Total = total, Up = up, In = up };

    [Test]
    public void OnlyNewAlertsRemain_WhenCephIsCleanAndMonDiskLowAppeared_ShouldReturnIt()
    {
        var alerts = CephNewAlertRules.OnlyNewAlertsRemain([Flags, MonDiskLow], Pgs(505, 0), Osds(13, 13), new HashSet<string>());

        Assert.That(alerts.Select(a => a.Code), Is.EqualTo(new[] { "MON_DISK_LOW" }), "le flag noout posé par la maintenance ne compte pas");
    }

    [Test]
    public void OnlyNewAlertsRemain_WhenAnOsdOrAPgIsNotBackYet_ShouldKeepWaiting()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephNewAlertRules.OnlyNewAlertsRemain([MonDiskLow], Pgs(505, 0), Osds(13, 11), new HashSet<string>()), Is.Empty);
            Assert.That(CephNewAlertRules.OnlyNewAlertsRemain([MonDiskLow], Pgs(441, 64), Osds(13, 13), new HashSet<string>()), Is.Empty);
        });
    }

    [Test]
    public void OnlyNewAlertsRemain_WhenTheAlertWasThereBeforeOrIsMuted_ShouldReturnNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(CephNewAlertRules.OnlyNewAlertsRemain([MonDiskLow], Pgs(505, 0), Osds(13, 13), new HashSet<string> { "MON_DISK_LOW" }), Is.Empty);
            Assert.That(CephNewAlertRules.OnlyNewAlertsRemain([MonDiskLow with { Muted = true }], Pgs(505, 0), Osds(13, 13), new HashSet<string>()), Is.Empty);
        });
    }

    [Test]
    public void Explain_WhenMonDiskLow_ShouldNameTheNodeAndWhatIsFree()
    {
        Assert.That(CephNewAlertRules.Explain(MonDiskLow), Is.EqualTo("disque du moniteur presque plein sur pve2 (28 % libre)"));
        Assert.That(CephNewAlertRules.Explain(MonDiskLow with { Details = [] }), Is.EqualTo("disque du moniteur presque plein sur pve2"), "nœud lu dans le résumé");
        Assert.That(CephNewAlertRules.Explain(MonDiskLow with { Details = [], Message = "x" }), Is.EqualTo("disque d'un moniteur presque plein"));
    }

    [Test]
    public void MonDiskLowMonitors_WhenDetailsOrSummary_ShouldListEachMonitorOnce()
    {
        var several = MonDiskLow with { Details = ["mon.pve2 has 28% avail", "mon.pve3 has 12% avail", "mon.pve2 has 28% avail"] };
        Assert.Multiple(() =>
        {
            Assert.That(CephNewAlertRules.MonDiskLowMonitors(several), Is.EqualTo(new (string, int?)[] { ("pve2", 28), ("pve3", 12) }), "détail, sans doublon");
            Assert.That(CephNewAlertRules.MonDiskLowMonitors(MonDiskLow with { Details = [] }), Is.EqualTo(new (string, int?)[] { ("pve2", null) }), "résumé");
            Assert.That(CephNewAlertRules.MonDiskLowMonitors(MonDiskLow with { Details = [], Message = "mons pve2,pve3 are low on available space" }),
                Is.EqualTo(new (string, int?)[] { ("pve2", null), ("pve3", null) }), "résumé de Ceph à plusieurs moniteurs");
            Assert.That(CephNewAlertRules.MonDiskLowMonitors(MonDiskLow with { Details = [], Message = "x" }), Is.Empty);
            Assert.That(CephNewAlertRules.MonDiskLowMonitors(Flags), Is.Empty, "autre alerte");
        });
    }

    [Test]
    public void Instruction_WhenMonDiskLow_ShouldNameTheAlertCodeAndItsExplanation()
    {
        var text = CephNewAlertRules.Instruction([MonDiskLow]);

        Assert.That(text, Does.Contain("MON_DISK_LOW : disque du moniteur presque plein sur pve2 (28 % libre)"));
    }

    [Test]
    public void Choices_ShouldOfferContinueAnywayWaitAndStopInThatOrder()
    {
        var choices = CephNewAlertRules.Choices();

        Assert.Multiple(() =>
        {
            Assert.That(choices.Select(c => c.Id), Is.EqualTo(new[] { CephNewAlertRules.Continue, CephNewAlertRules.Wait, CephNewAlertRules.Stop }));
            Assert.That(choices[0].Label, Is.EqualTo("Continuer quand même"));
            Assert.That(choices[1].Label, Is.EqualTo("Attendre"));
            Assert.That(choices[2].Label, Is.EqualTo("Arrêter la maintenance"));
        });
    }

    [Test]
    [SetUICulture("en-US")]
    public void Explain_WhenEnglish_ShouldTranslateTheCheckName()
    {
        var nearFull = new CephCheckDto { Code = "OSD_NEARFULL", Message = "1 nearfull osd(s)" };

        Assert.Multiple(() =>
        {
            Assert.That(CephNewAlertRules.Explain(nearFull), Is.EqualTo("Ceph disk nearly full"));
            Assert.That(CephNewAlertRules.Describe([nearFull]), Is.EqualTo("OSD_NEARFULL : Ceph disk nearly full"));
        });
    }
}
