using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports in database: vulnerabilities taken from a scan, gap between two runs, backup coverage, fingerprint, purge.</summary>
[TestFixture]
public sealed class ReportHistoryRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 12, 12, 0, 0, TimeSpan.Zero);

    private static VulnerabilityDto Vuln(string id, VulnerabilitySeverity severity, string osvId = "") => new() { Id = id, OsvId = osvId, Severity = severity };

    private static ReportHistoryRules.Finding Finding(int vmId, string id, string package = "openssl", string dc = "paris") =>
        new(dc, vmId, "vm" + vmId, id, id, package, "1.0", VulnerabilitySeverity.High, 7.5);

    [Test]
    public void Findings_WhenSoftwareAndPackagesShareAFlaw_ShouldKeepOneRowPerFlawAndSourcePackage()
    {
        var guest = new GuestSoftwareDto
        {
            DatacenterId = "paris", VmId = 101, Name = "web",
            Software = [new SoftwareDto { Name = "nginx", Version = "1.22", Package = "nginx", PackageVersion = "1.22.1-9", Vulnerabilities = [Vuln("CVE-2026-1", VulnerabilitySeverity.High)] }],
            Packages =
            [
                new PackageDto { Name = "libssl3", Source = "openssl", Version = "3.0.1", Vulnerabilities = [Vuln("DEBIAN-X", VulnerabilitySeverity.Critical, "CVE-2026-2")] },
                new PackageDto { Name = "openssl", Source = "openssl", Version = "3.0.1", Vulnerabilities = [Vuln("DEBIAN-X", VulnerabilitySeverity.Critical, "CVE-2026-2")] },
                new PackageDto { Name = "nginx", Version = "1.22.1-9", Vulnerabilities = [Vuln("CVE-2026-1", VulnerabilitySeverity.High)] },
                new PackageDto { Name = "zlib", Version = "1", Aside = [Vuln("CVE-2026-3", VulnerabilitySeverity.Low)] }
            ]
        };

        var findings = ReportHistoryRules.Findings(guest);

        Assert.That(findings.Select(f => (f.VulnerabilityId, f.Package)), Is.EquivalentTo(new[] { ("CVE-2026-1", "nginx"), ("DEBIAN-X", "openssl") }));
        Assert.That(findings.Single(f => f.Package == "openssl").Cve, Is.EqualTo("CVE-2026-2"));
        Assert.That(findings.Single(f => f.Package == "nginx").Version, Is.EqualTo("1.22.1-9"));
    }

    /// <summary>The database keeps 128 characters of the vulnerability and 200 of the package: same names in the comparison.</summary>
    [Test]
    public void Diff_WhenTheNamesAreLongerThanTheirColumns_ShouldSeeTheRowAgain()
    {
        var guest = new GuestSoftwareDto
        {
            DatacenterId = "paris", VmId = 101, Name = "web",
            Packages = [new PackageDto { Name = new string('p', 250), Version = "1", Vulnerabilities = [Vuln("X-" + new string('1', 200), VulnerabilitySeverity.High)] }]
        };
        var current = ReportHistoryRules.Findings(guest);
        var stored = new ReportHistoryRules.OpenFinding(1, "paris", 101, ("X-" + new string('1', 200))[..128], new string('p', 200));

        var diff = ReportHistoryRules.Diff([stored], current, new HashSet<(string, int)> { ("paris", 101) });

        Assert.That((diff.New.Count, diff.Seen.Count, diff.Fixed.Count), Is.EqualTo((0, 1, 0)));
    }

    [Test]
    public void Diff_WhenAFlawDisappearsFromARereadVm_ShouldFixItButKeepThoseOfUnreadVms()
    {
        var open = new[]
        {
            new ReportHistoryRules.OpenFinding(1, "paris", 101, "CVE-1", "openssl"), new ReportHistoryRules.OpenFinding(2, "paris", 101, "CVE-2", "openssl"),
            new ReportHistoryRules.OpenFinding(3, "paris", 102, "CVE-1", "openssl")
        };
        var current = new[] { Finding(101, "CVE-1"), Finding(101, "CVE-9") };

        var diff = ReportHistoryRules.Diff(open, current, new HashSet<(string, int)> { ("paris", 101) });

        Assert.That(diff.New.Select(f => f.VulnerabilityId), Is.EqualTo(new[] { "CVE-9" }));
        Assert.That(diff.Seen, Is.EqualTo(new long[] { 1 }));
        Assert.That(diff.Fixed, Is.EqualTo(new long[] { 2 }), "VM 102 non relue : sa faille reste ouverte");
    }

    [Test]
    public void Diff_WhenTheSameFlawSitsInTwoDatacentersWithTheSameVmId_ShouldKeepThemApart()
    {
        var open = new[] { new ReportHistoryRules.OpenFinding(1, "cobalt", 101, "CVE-1", "openssl") };

        var diff = ReportHistoryRules.Diff(open, [Finding(101, "CVE-1")], new HashSet<(string, int)> { ("paris", 101) });

        Assert.That(diff.New, Has.Count.EqualTo(1));
        Assert.That(diff.Seen, Is.Empty);
        Assert.That(diff.Fixed, Is.Empty);
    }

    [Test]
    public void VulnerabilityCounters_ShouldCountEachSeverity()
    {
        var counters = ReportHistoryRules.VulnerabilityCounters(2,
            [Finding(1, "a") with { Severity = VulnerabilitySeverity.Critical }, Finding(1, "b"), Finding(2, "c") with { Severity = VulnerabilitySeverity.Unknown }]);

        Assert.That(counters["guests"], Is.EqualTo(2));
        Assert.That(counters["findings"], Is.EqualTo(3));
        Assert.That((counters["critical"], counters["high"], counters["medium"], counters["low"]), Is.EqualTo((1, 1, 0, 1)));
        Assert.That(ReportHistoryRules.WorstState([Finding(1, "a") with { Severity = VulnerabilitySeverity.Critical }, Finding(1, "b")]), Is.EqualTo("critical"));
        Assert.That(ReportHistoryRules.WorstState([]), Is.EqualTo("none"));
    }

    [Test]
    public void BackupCoverage_WhenGuestsAreBackedUpOrNot_ShouldMatchTheCountsOfTheReport()
    {
        var input = new BackupsReportInput
        {
            ReadAt = _Now, Datacenters = [new ReportPlaceDto("paris", "Paris", false)],
            Guests =
            [
                Guest(101, "sql"), Guest(102, "gitlab"), Guest(103, "nouvelle"), Guest(900, "modele", template: true)
            ],
            Copies = [new BackupCopyDto("paris", 101, _Now.AddHours(-3), 10, "pbs"), new BackupCopyDto("paris", 102, _Now.AddDays(-4), 10, "pbs")],
            Jobs = [new BackupPlannerJobDto { DatacenterId = "paris", Job = new BackupJobDto { Id = "n", Selection = BackupSelection.VmIds, VmIds = [101, 102], Storage = "pbs", Schedule = "21:00" } }]
        };

        var coverage = ReportHistoryRules.BackupCoverage(input, _Now, 24);
        var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 7);
        var counters = ReportHistoryRules.BackupCounters(coverage);

        Assert.That(coverage.Select(c => (c.VmId, c.State)), Is.EquivalentTo(new[]
        {
            (101, BackupCoverageState.Protected), (102, BackupCoverageState.Late), (103, BackupCoverageState.Uncovered)
        }));
        Assert.That((counters["guests"], counters["protected"], counters["late"], counters["uncovered"]),
            Is.EqualTo((report.Guests, report.Protected, report.Late, report.Uncovered)));
        Assert.That(coverage.Single(c => c.VmId == 102).LastBackup, Is.EqualTo(_Now.AddDays(-4)));
    }

    private static GuestSummary Guest(int vmId, string name, bool template = false) => new()
    {
        DatacenterId = "paris", DatacenterName = "Paris", VmId = vmId, Name = name, Node = "pve1", IsTemplate = template, Status = "running"
    };

    [Test]
    public void Extends_WhenHashAndStatusAreTheSame_ShouldProlongTheRun()
    {
        var hash = ReportHistoryRules.Hash("a");

        Assert.That(hash, Has.Length.EqualTo(32));
        Assert.That(ReportHistoryRules.Hash("a"), Is.EqualTo(hash));
        Assert.That(ReportHistoryRules.Extends(hash, ReportRunStatus.Ok, hash, ReportRunStatus.Ok), Is.True);
        Assert.That(ReportHistoryRules.Extends(hash, ReportRunStatus.Failed, hash, ReportRunStatus.Ok), Is.False);
        Assert.That(ReportHistoryRules.Extends(hash, ReportRunStatus.Ok, ReportHistoryRules.Hash("b"), ReportRunStatus.Ok), Is.False);
        Assert.That(ReportHistoryRules.Extends(null, null, hash, ReportRunStatus.Ok), Is.False);
    }

    [Test]
    public void Cutoff_ShouldKeepAtLeastOneDayAndPurgeOncePerDay()
    {
        Assert.That(ReportHistoryRules.Cutoff(_Now, 180), Is.EqualTo(_Now.AddDays(-180)));
        Assert.That(ReportHistoryRules.Cutoff(_Now, 0), Is.EqualTo(_Now.AddDays(-1)));
        Assert.That(ReportHistoryRules.PurgeDue(null, _Now), Is.True);
        Assert.That(ReportHistoryRules.PurgeDue(_Now.AddHours(-1), _Now), Is.False);
        Assert.That(ReportHistoryRules.PurgeDue(_Now.AddDays(-1), _Now), Is.True);
    }

    [Test]
    public void UpdateItems_ShouldSayErrorUpdatesOrUpToDatePerNode()
    {
        var nodes = new[]
        {
            new NodeUpdatesDto { Node = "pve1", Packages = [new PackageUpdateDto { Package = "pve-manager" }], RebootRequired = true }, new NodeUpdatesDto { Node = "pve2" },
            new NodeUpdatesDto { Node = "pve3", Error = "401" }
        };

        var items = ReportHistoryRules.UpdateItems(nodes);
        var counters = ReportHistoryRules.UpdateCounters(nodes);

        Assert.That(items.Select(i => i.State), Is.EqualTo(new[] { "updates", "uptodate", "error" }));
        Assert.That((counters["nodes"], counters["packages"], counters["reboot"], counters["unread"]), Is.EqualTo((3, 1, 1, 1)));
    }
}
