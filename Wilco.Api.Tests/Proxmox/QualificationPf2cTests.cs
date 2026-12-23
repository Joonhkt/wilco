using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Proxmox;

/// <summary>Last leftovers of the profiles round (pass 2): configured static address, help search.</summary>
[TestFixture]
public sealed class QualificationPf2cTests
{
    private static readonly GuestNetwork[] _NoCards = [];

    [Test]
    public void ConfiguredAddresses_WhenAStoppedVmHasStaticCloudInit_ShouldReturnItWithoutMask()
    {
        var raw = new Dictionary<string, string> { ["ipconfig0"] = "ip=192.0.2.55/24,gw=192.0.2.1", ["ipconfig1"] = "ip=dhcp", ["ipconfig2"] = "ip6=auto" };

        var found = GuestIpParser.ConfiguredAddresses(_NoCards, raw);

        Assert.That(found.Select(a => a.Address), Is.EqualTo(new[] { "192.0.2.55" }));
    }

    [Test]
    public void ConfiguredAddresses_WhenAContainerCardHasAFixedIp_ShouldReturnIt()
    {
        var config = GuestConfigParser.Parse(GuestType.Lxc, new Dictionary<string, string> { ["net0"] = "name=eth0,bridge=vmbr0,ip=192.0.2.60/24,gw=192.0.2.1" });

        var found = GuestIpParser.ConfiguredAddresses(config.Networks, new Dictionary<string, string>());

        Assert.That(found.Select(a => a.Address), Is.EqualTo(new[] { "192.0.2.60" }));
    }

    [Test]
    public void ConfiguredAddresses_WhenEverythingIsDhcp_ShouldReturnNothing()
    {
        var raw = new Dictionary<string, string> { ["ipconfig0"] = "ip=dhcp" };

        Assert.That(GuestIpParser.ConfiguredAddresses(_NoCards, raw), Is.Empty);
    }

    [Test]
    public void IpCell_WhenSearchingTheStaticIpOfAStoppedVm_ShouldFindIt()
    {
        var configured = GuestIpParser.ConfiguredAddresses(_NoCards, new Dictionary<string, string> { ["ipconfig0"] = "ip=192.0.2.55/24" }).Select(a => a.Address).ToList();

        var cell = InventoryIpCells.Build("192.0.2.55", 141055, running: false, configured);

        Assert.That(cell.Kind, Is.EqualTo(InventoryIpKind.Ip));
        Assert.That(cell.Text, Is.EqualTo("192.0.2.55"));
    }

    private static TaskDto Task(string type, string? target, DateTimeOffset? ended) => new()
    {
        Upid = $"{type}-{target}-{ended?.Ticks}", Node = "n1", DatacenterName = "dc", Type = type, DatacenterId = "dc", TargetId = target, StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
        EndedAt = ended, State = ended is null ? TaskState.Running : TaskState.Ok
    };

    [Test]
    public void FinishedSince_WhenADeleteTaskOfTheGuestEndedAfterTheRead_ShouldReportIt()
    {
        var read = DateTimeOffset.UtcNow.AddMinutes(-1);
        var tasks = new[]
        {
            Task("vzdestroy", "141055", read.AddSeconds(10)), Task("backup-forget", "ct/141055", read.AddSeconds(14)),
            Task("vzdestroy", "141055", read.AddSeconds(-30)), Task("vzdestroy", "141056", read.AddSeconds(10)),
            Task("vzdestroy", "141055", null), Task("vzrestore", "141055", read.AddSeconds(10))
        };

        var stale = GuestGoneRestoreRules.FinishedSince(tasks, "dc", 141055, read);

        Assert.That(stale.Select(t => t.Type), Is.EqualTo(new[] { "vzdestroy", "backup-forget" }));
    }

    [Test]
    public void Markup_WhenFormattingDates_ShouldNeverPinAFrenchCulture()
    {
        var root = RepositoryFiles.RepositoryRoot();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "Wilco.Web"), "*.razor*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), "(FrenchCulture|GetCultureInfo\\(\"fr|new CultureInfo\\(\"fr)"))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();

        Assert.That(offenders, Is.Empty, "dates : la culture de la personne (en-GB en anglais), jamais le français en dur");
    }

    [Test]
    public void AlertTitle_WhenTheJobIssueNameWasStoredInFrench_ShouldReadItInEnglish()
    {
        var model = LanguageScope.Render(Languages.French, () => BackupMailRules.Model(new BackupRunReportDto
        {
            DatacenterId = "dc", DatacenterName = "Labo", JobName = "Nocturne",
            Run = new BackupRunDto { DatacenterId = "dc", JobId = "a", ScheduledAt = DateTimeOffset.UtcNow.AddHours(-5), Start = DateTimeOffset.UtcNow.AddHours(-5), End = DateTimeOffset.UtcNow.AddHours(-4), Ok = false, Error = "not found" },
            Guests = []
        }, null));
        var french = LanguageScope.Render(Languages.French, () => Messages.BackupMail_JobIssue);

        var title = LanguageScope.Render(Languages.English, () => BackupMailRules.AlertTitle(model));

        Assert.That(model.Issues.Select(i => i.Name), Is.EqualTo(new[] { french }), "le nom est bien enregistré en français");
        Assert.That(title, Does.Not.Contain(french).And.Contain("not found"));
    }

    [Test]
    public void BellItem_WhenTheTitleWasStoredInFrench_ShouldShowItInEnglish()
    {
        var stored = LanguageScope.Render(Languages.French, () => new BellItemDto { Key = "k", Title = Messages.BackupMail_JobIssue, Detail = Messages.BackupMail_JobIssue, Link = "/" });

        var shown = LanguageScope.Render(Languages.English, () => new[] { stored.Title, stored.Detail! });

        Assert.That(shown, Is.EqualTo(new[] { "Backup", "Backup" }));
    }

    [Test]
    public void WithGcSchedules_WhenTheGcJobHasNoSchedule_ShouldTakeTheDatastoreOne()
    {
        var jobs = new[]
        {
            new PbsJobDto { Id = "main", Type = "gc", Store = "main" }, new PbsJobDto { Id = "own", Type = "gc", Store = "own", Schedule = "sat 05:00" },
            new PbsJobDto { Id = "v1", Type = "verify", Store = "main" }
        };
        var stores = new[] { new PbsDatastoreConfigItem { Name = "main", GcSchedule = "daily" }, new PbsDatastoreConfigItem { Name = "own", GcSchedule = "weekly" } };

        var result = Wilco.Api.Services.PbsService.WithGcSchedules(jobs, stores);

        Assert.That(result.Select(j => j.Schedule), Is.EqualTo(new[] { "daily", "sat 05:00", null }));
    }

    [Test]
    public void PassageRank_WhenTheWordIsInTheHeading_ShouldRankAboveTheBody()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DocsSections.PassageRank("snapshot", "Snapshots de la VM"), Is.EqualTo(0));
            Assert.That(DocsSections.PassageRank("vm snapshot", "Prendre un snapshot de la VM"), Is.EqualTo(1));
            Assert.That(DocsSections.PassageRank("snapshot", "Créer le jeton API"), Is.EqualTo(2));
        });
    }

    [TestCase("corbeille")]
    [TestCase("bin")]
    public void Summary_WhenSearchingTheTrash_ShouldFindThePageThatDescribesIt(string word)
    {
        var root = RepositoryFiles.RepositoryRoot();
        var readme = File.ReadAllText(Path.Combine(root, "docs", word == "bin" ? "en" : "", "README.md"));
        var entry = readme.Split('\n').First(l => l.Contains("(navigation.md)", StringComparison.Ordinal));

        Assert.That(DocsSections.Matches(word, entry), Is.True);
    }
}
