using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     A backup "to check" (shared storage without a proven owner) is counted apart everywhere: report email (a single failure
///     pill), subtitle of the Reports home (never "all backed up"), MCP read (counted and named).
/// </summary>
[TestFixture]
public sealed class BackupsToCheckSurfacesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Two datacenters see the same archive of no. 100 on a shared NAS, without a note: both VMs are "to check".</summary>
    private static BackupsReportDto SharedArchiveReport()
    {
        var at = _Now.AddHours(-2);
        GuestSummary Vm(string dc, string name) => new()
        {
            DatacenterId = dc, DatacenterName = dc, VmId = 100, Name = name, Node = "pve1", Status = "running", Type = GuestType.Qemu
        };
        const string volume = "nas:backup/vzdump-qemu-100.vma.zst";
        BackupPlannerJobDto Job(string dc) => new()
        {
            DatacenterId = dc, Job = new BackupJobDto { Id = "j", Enabled = true, Schedule = "daily", Storage = "nas", Selection = BackupSelection.All }
        };
        return BackupsReportRules.Build(new BackupsReportInput
        {
            ReadAt = _Now, Datacenters = [new ReportPlaceDto("dcA", "dcA", false), new ReportPlaceDto("dcB", "dcB", false)],
            Guests = [Vm("dcA", "web"), Vm("dcB", "db")],
            Copies = [new BackupCopyDto("dcA", 100, at, 1000, "nas", volume), new BackupCopyDto("dcB", 100, at, 1000, "nas", volume)],
            Jobs = [Job("dcA"), Job("dcB")]
        }, _Now, TimeZoneInfo.Utc, 24, 5, 14);
    }

    [Test]
    public void Mail_WhenProtectionHasFailuresAndNothingToCheck_ShouldShowOneFailedChip()
    {
        var runs = Enumerable.Range(0, 3).Select(i => new ReportRunData("dc1", "Paris", "j" + i, _Now.AddHours(-i - 1), ReportRunResult.Failed, null)).ToList();
        var view = new ReportView
        {
            Now = _Now,
            Data = new ReportDataDto { Datacenters = [new ReportPlaceDto("dc1", "Paris", false)], Runs = runs, Protection = new BackupProtection(5, 3, 2, 24) }
        };
        var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "b", Kind = ReportBlockKind.Backups }] };

        var mail = ReportMailRender.Render(view, layout, false, null, null);

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(mail.Html, "background:#FDE8E7"), Is.EqualTo(1), "une pastille d'échec (les VM), jamais celle des passages en plus : " + mail.Text);
            Assert.That(mail.Text, Does.Not.Contain("à vérifier"));
        });
    }

    [Test]
    public void Mail_WhenSomeAreToCheck_ShouldAddAnOrangeChipBesideTheFailedOne()
    {
        var view = new ReportView
        {
            Now = _Now,
            Data = new ReportDataDto { Datacenters = [new ReportPlaceDto("dc1", "Paris", false)], Runs = [], Protection = new BackupProtection(5, 2, 1, 24, Uncertain: 2) }
        };
        var layout = new ReportLayoutDto { Blocks = [new ReportBlockDto { Id = "b", Kind = ReportBlockKind.Backups }] };

        var mail = ReportMailRender.Render(view, layout, false, null, null);

        Assert.Multiple(() =>
        {
            Assert.That(Regex.Count(mail.Html, "background:#FDE8E7"), Is.EqualTo(1));
            Assert.That(mail.Text, Does.Contain("2 à vérifier"));
        });
    }

    [Test]
    public void Subtitle_WhenEveryVmIsToCheck_ShouldNeverSayAllSaved()
    {
        var report = SharedArchiveReport();

        var subtitle = BackupProtectionRules.Subtitle(report);

        Assert.Multiple(() =>
        {
            Assert.That(report.LateGuests, Is.Empty, "ni en retard…");
            Assert.That(report.Protected, Is.Zero, "…ni protégées");
            Assert.That(subtitle, Is.EqualTo(BackupProtectionRules.ToCheckText(2)));
            Assert.That(subtitle, Is.Not.EqualTo(ReportCountTexts.AllSaved(report.Guests, report.NoBackupHours)));
        });
    }

    [Test]
    public void McpBackups_WhenSomeAreToCheck_ShouldCountAndNameThem()
    {
        var text = InfraMcpRules.Backups(SharedArchiveReport(), "dcA", null, 20);

        Assert.That(text, Does.Contain("web (100)").And.Contain("1 VM à vérifier").And.Not.Contain("db (100)"));
    }
}
