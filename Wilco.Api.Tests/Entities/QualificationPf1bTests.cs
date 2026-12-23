using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>PF1B qualification: one rule for backups (mail, Reports › Backups, home), IP search "starts with".</summary>
[TestFixture]
public sealed class QualificationPf1bTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Guest(int vmId, string name, bool template = false, string status = "running", params string[] tags) =>
        new() { DatacenterId = "paris", DatacenterName = "Paris", VmId = vmId, Name = name, Node = "pve1", IsTemplate = template, Status = status, Tags = tags };

    [Test]
    public void Count_WhenGuestsMixTemplatesOldAndFailedBackups_ShouldApplyOneRule()
    {
        var p = BackupProtectionRules.Count(
        [
            new BackupProtectionGuest(false, _Now.AddDays(-2), null), // protected
            new BackupProtectionGuest(false, _Now.AddDays(-6), _Now.AddDays(-1)), // protected, last run failed
            new BackupProtectionGuest(false, _Now.AddDays(-9), null), // outside the period
            new BackupProtectionGuest(false, null, _Now.AddDays(-3)), // never backed up, failed
            new BackupProtectionGuest(false, _Now.AddDays(-1), _Now.AddDays(-2)), // failure older than the success: not failed
            new BackupProtectionGuest(true, _Now.AddDays(-1), _Now.AddHours(-1)) // template: never counted
        ], _Now, 7 * 24);
        Assert.That(p, Is.EqualTo(new BackupProtection(5, 3, 2, 168)));
    }

    [Test]
    public void Build_WhenStoppedUncoveredAndLaboGuestsExist_ShouldCountThemLikeTheMailAndHome()
    {
        // Before: the tile counted the VMs, the mail the runs (successful / all) and their failures; same batch, three figures. A single rule.
        var input = new BackupsReportInput
        {
            ReadAt = _Now, Datacenters = [new ReportPlaceDto("paris", "Paris", false)],
            Guests = [Guest(101, "app"), Guest(102, "db"), Guest(103, "arretee", status: "stopped"), Guest(104, "essai", tags: "labo"), Guest(900, "modele", template: true)],
            Copies = [new BackupCopyDto("paris", 101, _Now.AddDays(-1), 10, "pbs"), new BackupCopyDto("paris", 103, _Now.AddDays(-5), 10, "pbs"),
                new BackupCopyDto("paris", 104, _Now.AddDays(-20), 10, "pbs")],
            Jobs = [new BackupPlannerJobDto { DatacenterId = "paris", Job = new BackupJobDto { Id = "nuit", Selection = BackupSelection.VmIds, VmIds = [101, 102], Storage = "pbs", Schedule = "21:00" } }]
        };
        var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 7 * 24, 5, 30);
        var mail = ReportKeywordRules.Evaluate(new ReportView { Data = new ReportDataDto { ReadAt = _Now, Protection = BackupProtectionRules.Of(report) }, Now = _Now }, [], 80)
            .Single(v => v.Name == ReportKeywordRules.TauxSauvegardes);
        Assert.Multiple(() =>
        {
            Assert.That(BackupProtectionRules.Of(report), Is.EqualTo(new BackupProtection(report.Guests, report.Protected, 0, 168)));
            Assert.That((report.Guests, report.Protected), Is.EqualTo((2, 1)), "app and db counted (stopped VM in no job, Labo, template apart); app protected");
            Assert.That(mail.Fraction, Is.EqualTo(BackupsReportRules.ProtectedShare(report)), "mail ring = report ring = home ring");
            Assert.That(mail.Detail, Is.EqualTo(BackupProtectionRules.Text(BackupProtectionRules.Of(report))), "same words");
        });
    }

    [Test]
    public void Evaluate_WhenProtectionIsKnown_ShouldShowTheSameFigureAsTheReport()
    {
        var protection = new BackupProtection(10, 2, 1, 24);
        var data = new ReportDataDto { ReadAt = _Now, Protection = protection };
        var values = ReportKeywordRules.Evaluate(new ReportView { Data = data, Now = _Now }, [], 80);
        var rate = values.Single(v => v.Name == ReportKeywordRules.TauxSauvegardes);
        Assert.That((rate.Fraction, rate.Detail), Is.EqualTo(((double?)0.2, BackupProtectionRules.Text(protection))));
    }

    private static readonly string[] _Ips = ["172.21.3.12/24", "192.0.2.21"];

    [Test]
    public void Match_WhenCompleteAddressHasNoExactHit_ShouldFallBackToStartsWith()
    {
        IEnumerable<string> Of(string[] ips) => ips;
        Assert.Multiple(() =>
        {
            Assert.That(InventoryIpSearch.StartsWithFallback("172.21.3.1", [_Ips], Of), Is.True, "nobody has .1: starts-with");
            Assert.That(InventoryIpSearch.Match("172.21.3.1", _Ips, startsWith: true), Is.EqualTo("172.21.3.12"));
            Assert.That(InventoryIpSearch.Match("192.0.2.2", _Ips, startsWith: true), Is.EqualTo("192.0.2.21"));
            Assert.That(InventoryIpSearch.Match("172.21.3.1", _Ips), Is.Null, "exact pass stays exact");
        });
    }

    [Test]
    public void StartsWithFallback_WhenAnotherGuestHasTheExactAddress_ShouldStayExact()
    {
        string[][] guests = [_Ips, ["172.21.3.1"]];
        Assert.Multiple(() =>
        {
            Assert.That(InventoryIpSearch.StartsWithFallback("172.21.3.1", guests, g => g), Is.False);
            Assert.That(InventoryIpSearch.StartsWithFallback("172.21.3.", guests, g => g), Is.False, "partial text already starts-with");
            Assert.That(InventoryIpSearch.Match("172.21.3.1", _Ips, startsWith: true), Is.EqualTo("172.21.3.12"));
            Assert.That(InventoryIpSearch.Match("172.21.4.1", _Ips, startsWith: true), Is.Null, "no address starts with it");
        });
    }
}
