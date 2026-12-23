using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;
using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Entities;

/// <summary>Storage area: empty Ceph window, backup history, unknown SED, ISO, restore, namespaces.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed partial class StorageAndBackupHistoryTests
{
    private static readonly DateTimeOffset _Day = new(2026, 11, 10, 21, 0, 0, TimeSpan.Zero);

    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([DemoCompose.Root, .. parts]));

    [TestCaseSource(nameof(CephDialogs))]
    public void ShowAsync_WhenTheDialogHoldsItsContentInAField_ShouldRepaintBeforeOpening(string file)
    {
        // "Encrypt the Ceph network" opened empty (field set, never rendered before opening).
        var source = Source("Wilco.Web", "Pages", "Ceph", file);
        var show = ShowBody().Match(source).Value;

        Assert.That(show.IndexOf("StateHasChanged();", StringComparison.Ordinal), Is.InRange(0, show.IndexOf("_Dialog.ShowAsync()", StringComparison.Ordinal)),
            $"{file} : StateHasChanged() avant _Dialog.ShowAsync()");
    }

    private static IEnumerable<string> CephDialogs() =>
        Directory.GetFiles(Path.Combine(DemoCompose.Root, "Wilco.Web", "Pages", "Ceph"), "*Dialog.razor")
            .Where(f => ShowBody().IsMatch(File.ReadAllText(f))).Select(Path.GetFileName)!;

    [GeneratedRegex(@"public async Task ShowAsync\(.*?\n    \}", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ShowBody();

    [Test]
    public void Runs_WhenATaskEndsWithWarnings_ShouldNotCountAsAFailure()
    {
        // "WARNINGS: 1" is a successful run with a reservation.
        var jobs = new[] { new BackupJobDto { Id = "soir", Schedule = "21:00", Enabled = true, Storage = "pbs", Selection = BackupSelection.All } };
        var plan = new Dictionary<string, IReadOnlyList<DateTimeOffset>> { ["soir"] = [_Day, _Day.AddDays(1)] };
        var tasks = new[]
        {
            new VzdumpTask("pve1", "U1", _Day.AddSeconds(3), _Day.AddMinutes(5), "WARNINGS: 1"),
            new VzdumpTask("pve1", "U2", _Day.AddDays(1).AddSeconds(3), _Day.AddDays(1).AddMinutes(5), "job errors")
        };

        var runs = BackupPlannerRules.Runs("dc", jobs, plan, tasks, TimeSpan.FromMinutes(2));

        var warned = runs.Single(r => r.Upid == "U1");
        var failed = runs.Single(r => r.Upid == "U2");
        Assert.Multiple(() =>
        {
            Assert.That((warned.Warning, BackupPlannerRules.IsFailure(warned), warned.Status), Is.EqualTo((true, false, "WARNINGS: 1")));
            Assert.That((failed.Warning, BackupPlannerRules.IsFailure(failed)), Is.EqualTo((false, true)));
            Assert.That(BackupPlannerRules.IsWarningStatus("warnings: 2"), Is.True);
            Assert.That(BackupPlannerRules.IsWarningStatus("OK"), Is.False);
        });
    }

    [Test]
    public void Runs_WhenOneTaskWarnsAndAnotherFails_ShouldStayAFailure()
    {
        var jobs = new[] { new BackupJobDto { Id = "soir", Schedule = "21:00", Enabled = true, Storage = "pbs", Selection = BackupSelection.All } };
        var plan = new Dictionary<string, IReadOnlyList<DateTimeOffset>> { ["soir"] = [_Day] };
        var tasks = new[]
        {
            new VzdumpTask("pve1", "W", _Day.AddSeconds(3), _Day.AddMinutes(5), "WARNINGS: 1"),
            new VzdumpTask("pve2", "E", _Day.AddSeconds(4), _Day.AddMinutes(6), "job errors")
        };

        var run = BackupPlannerRules.Runs("dc", jobs, plan, tasks, TimeSpan.FromMinutes(2)).Single();

        Assert.That((run.Warning, run.Ok, run.Status, run.Upid), Is.EqualTo((false, false, "job errors", "E")));
    }

    [Test]
    public void OfJob_WhenAJobIsChosen_ShouldCountItsOwnFailuresOnly()
    {
        // "13 failed" was the total of all jobs, next to "1 run".
        BackupRunDto Run(string job, bool ok, bool warning = false) => new() { DatacenterId = "dc", JobId = job, Ok = ok, Warning = warning, Start = _Day, End = _Day.AddMinutes(1) };
        BackupRunDto[] runs = [Run("a", false), Run("a", false), Run("b", true), Run("b", false, warning: true), Run("c", false)];

        var jobB = BackupPlannerRules.OfJob(runs, ("dc", "b"));

        Assert.Multiple(() =>
        {
            Assert.That(jobB, Has.Count.EqualTo(2));
            Assert.That(jobB.Count(BackupPlannerRules.IsFailure), Is.Zero, "un avertissement n'est pas un échec");
            Assert.That(BackupPlannerRules.OfJob(runs, null).Count(BackupPlannerRules.IsFailure), Is.EqualTo(3));
            Assert.That(BackupPlannerRules.OfJob(runs, ("dc", "a")).Count(BackupPlannerRules.IsFailure), Is.EqualTo(2));
        });
    }

    [Test]
    public void Unencrypted_WhenTheSedWasNotRead_ShouldKeepTheOsdUnknownNotUnencrypted()
    {
        // "9 OSDs without encryption" whereas the Ceph page says "unknown".
        CephOsdEncryptionDto Osd(int id, bool? dmCrypt, DiskSedDto? sed) =>
            new() { OsdId = id, Host = "pve1", DevPath = "/dev/sdb", DmCrypt = dmCrypt, Sed = sed, Kind = DiskSedRules.Kind(sed, dmCrypt) };
        var none = new DiskSedDto { DevPath = "/dev/sdb", Support = DiskSedSupport.None };
        var osds = new[] { Osd(1, false, null), Osd(2, false, none), Osd(3, true, null), Osd(4, null, null) };

        Assert.Multiple(() =>
        {
            Assert.That(DiskSedRules.Unencrypted(osds).Select(o => o.OsdId), Is.EqualTo(new[] { 2 }));
            Assert.That(DiskSedRules.Unread(osds).Select(o => o.OsdId), Is.EqualTo(new[] { 1, 4 }));
        });
    }

    [Test]
    public void DiskEncryptionFinding_WhenEverySedIsUnread_ShouldSayItWasNotReadAndWhy()
    {
        var dc = new Wilco.Api.Data.DatacenterRecord { Id = "dc", Name = "Labo", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var osds = Enumerable.Range(0, 9).Select(i => new CephOsdEncryptionDto { OsdId = i, Host = "pve1", DmCrypt = false, Kind = DiskEncryptionKind.Unknown }).ToList();

        var finding = HealthService.DiskEncryptionFinding(dc, osds)!;

        Assert.Multiple(() =>
        {
            Assert.That(finding.Title, Does.Contain("9 OSD").And.Contain("non lu").And.Not.Contain("sans chiffrement"));
            Assert.That(finding.Detail, Does.Contain("sedutil-cli").And.Contain("pas lu").Or.Contain("lu"));
            Assert.That(finding.Items, Has.Count.EqualTo(9));
        });
    }

    [Test]
    public void SpansStorages_WhenFilesComeFromTwoStorages_ShouldAskForTheStorageOnEachRow()
    {
        // An ISO copied to "nas" looked like its original on "cephfs".
        IsoFileDto File(string storage) => new() { Name = "a.iso", Storage = storage };

        Assert.Multiple(() =>
        {
            Assert.That(IsoRules.SpansStorages([File("cephfs"), File("nas")]), Is.True);
            Assert.That(IsoRules.SpansStorages([File("cephfs"), File("cephfs")]), Is.False);
            Assert.That(IsoRules.SpansStorages([]), Is.False);
        });
    }

    [Test]
    public void NamespaceCount_ShouldCountTheRootLikeTheContentTab()
    {
        // "0 namespace" (Datastores) against "1 namespace" (Content).
        Assert.Multiple(() =>
        {
            Assert.That(PbsContentRules.NamespaceCount([]), Is.EqualTo(1));
            Assert.That(PbsContentRules.NamespaceCount([""]), Is.EqualTo(1));
            Assert.That(PbsContentRules.NamespaceCount(["", "client-a", "/client-a/"]), Is.EqualTo(2));
        });
    }

    [Test]
    public void IsoMoveDialog_WhenCounting_ShouldAgreeInNumberAndNotPromiseADeleteOnACopy()
    {
        // "Move 1 ISOs"; in Copy mode the sentence talked about deleting the original.
        var razor = Source("Wilco.Web", "Pages", "Isos", "IsoMoveDialog.razor");
        var code = Source("Wilco.Web", "Pages", "Isos", "IsoMoveDialog.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(razor + code, Does.Not.Match(@"T\(""[^""]*\{\d\} ISO[ ""]"), "le mot ISO s'accorde (Words.N)");
            Assert.That(razor, Does.Contain("les originaux sont gardés"));
        });
    }

    [Test]
    public void HealthPage_WhenTheVmGestureIsGreyed_ShouldSayWhyInTheTooltip()
    {
        // Common area: "Reduce RAM" greyed out in "view as" kept its normal tooltip.
        var page = Source("Wilco.Web", "Pages", "Health", "HealthPage.razor");

        Assert.That(page, Does.Contain(@"title=""@(reason ?? (isRam ?"));
    }
}
