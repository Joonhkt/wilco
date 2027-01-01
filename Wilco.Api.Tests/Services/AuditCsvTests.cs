using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class AuditCsvTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_ShouldHaveHeaderAndOneLinePerEntry", Build_ShouldHaveHeaderAndOneLinePerEntry),
            ("Build_WhenEntryHasAnOperationNumber_ShouldWriteItBeforeTheUpid", Build_WhenEntryHasAnOperationNumber_ShouldWriteItBeforeTheUpid),
            ("Build_ShouldEndEachLineWithTheCorrelationId", Build_ShouldEndEachLineWithTheCorrelationId),
            ("FilterSummary_ShouldListTheFiltersOfTheExport", FilterSummary_ShouldListTheFiltersOfTheExport),
            ("""Cell_ShouldEscapeAndNeutralizeFormulas ("simple", "simple")""", () => Cell_ShouldEscapeAndNeutralizeFormulas("simple", "simple")),
            ("""Cell_ShouldEscapeAndNeutralizeFormulas ("a;b", "\"a;b\"")""", () => Cell_ShouldEscapeAndNeutralizeFormulas("a;b", "\"a;b\"")),
            ("""Cell_ShouldEscapeAndNeutralizeFormulas ("dit \"oui\"", "\"dit \"\"oui\"\"\"")""", () => Cell_ShouldEscapeAndNeutralizeFormulas("dit \"oui\"", "\"dit \"\"oui\"\"\"")),
            ("""Cell_ShouldEscapeAndNeutralizeFormulas ("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")""", () => Cell_ShouldEscapeAndNeutralizeFormulas("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")),
            ("""Cell_ShouldEscapeAndNeutralizeFormulas ("-2+3", "'-2+3")""", () => Cell_ShouldEscapeAndNeutralizeFormulas("-2+3", "'-2+3")),
            ("""Cell_ShouldEscapeAndNeutralizeFormulas ("@cmd", "'@cmd")""", () => Cell_ShouldEscapeAndNeutralizeFormulas("@cmd", "'@cmd")),
            ("""Cell_ShouldEscapeAndNeutralizeFormulas (null, "")""", () => Cell_ShouldEscapeAndNeutralizeFormulas(null, "")));

        void Build_ShouldHaveHeaderAndOneLinePerEntry()
        {
            var csv = AuditCsv.Build(
            [
                new AuditEntryDto { Timestamp = DateTimeOffset.UnixEpoch, UserEmail = "a@b.example", Action = "Start", EntityType = "VirtualMachine", EntityId = "100" },
                new AuditEntryDto { Timestamp = DateTimeOffset.UnixEpoch, UserEmail = "c@d.example", Action = "Stop", EntityType = "VirtualMachine", EntityId = "101", Success = false }
            ]);

            var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Multiple(() =>
            {
                Assert.That(lines, Has.Length.EqualTo(3));
                Assert.That(lines[0], Does.StartWith("Date;Utilisateur;Action;Libellé"));
                Assert.That(lines[1], Does.Contain(";Start;" + AuditDisplay.ActionLabel("Start") + ";"), "le libellé après le code");
                Assert.That(lines[2], Does.Contain(";Erreur;"));
            });
        }

        void Build_WhenEntryHasAnOperationNumber_ShouldWriteItBeforeTheUpid()
        {
            var csv = AuditCsv.Build([new AuditEntryDto { Timestamp = DateTimeOffset.UnixEpoch, Action = "Reboot", OperationNumber = "11131.26A-42", Upid = "UPID:pve2:x" }]);

            var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Does.EndWith(";N°;UPID;Corrélation"));
                Assert.That(lines[1], Does.EndWith(";11131.26A-42;UPID:pve2:x;"));
            });
        }

        void Build_ShouldEndEachLineWithTheCorrelationId()
        {
            var csv = AuditCsv.Build([new AuditEntryDto { Timestamp = DateTimeOffset.UnixEpoch, Action = "RunTool", CorrelationId = "semaphore-42" }]);

            var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Multiple(() =>
            {
                Assert.That(lines[0], Does.EndWith(";UPID;Corrélation"));
                Assert.That(lines[1], Does.EndWith(";semaphore-42"));
            });
        }

        void FilterSummary_ShouldListTheFiltersOfTheExport()
        {
            var query = new AuditQuery { User = "karim", Action = "Start", Actions = ["Stop"], From = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero) };

            Assert.Multiple(() =>
            {
                Assert.That(AuditCsv.FilterSummary(query), Is.EqualTo("utilisateur karim ; période 2026-10-01 → … ; actions Start, Stop"));
                Assert.That(AuditCsv.FilterSummary(new AuditQuery()), Is.EqualTo("aucun filtre"));
            });
        }

        void Cell_ShouldEscapeAndNeutralizeFormulas(string? value, string expected) => Assert.That(AuditCsv.Cell(value), Is.EqualTo(expected));
    }

    /// <summary>The file, the AI agents and the Audit page say the same: a job stopped on request or a task with warnings is not "OK".</summary>
    [TestCase("Migrer : fin du job, interrompu à la demande (1/2 étape(s), 0 en échec)", null, "Interrompue")]
    [TestCase("Migrer : fin du job, interrompu par le redémarrage de l'API (1/2 étape(s), 1 en échec)", null, "Interrompue")]
    [TestCase("Migrer", "WARNINGS: 2", "Avertissements")]
    [TestCase("Migrer", "Running", "En cours")]
    public void Build_WhenTheActionDidNotSucceed_ShouldGiveTheStatusOfThePage(string details, string? task, string expected)
    {
        var entry = new AuditEntryDto { Timestamp = DateTimeOffset.UnixEpoch, Action = AuditActions.RunTool, EntityType = AuditEntityTypes.Job, Success = true, Details = details, TaskStatus = task };

        Assert.Multiple(() =>
        {
            Assert.That(AuditCsv.Build([entry]), Does.Contain($";{expected};"));
            Assert.That(InfraMcpRules.AuditLine(entry), Does.Contain(expected).And.Not.Contain("réussi"));
            Assert.That(InfraMcpRules.GuestAudit([entry], 10), Does.Contain(expected).And.Not.Contain("réussi"));
        });
    }

    /// <summary>The "to" bound of a query is the midnight that follows the last chosen day: the header states that last day, not the next one.</summary>
    [Test]
    public void FilterSummary_WhenToIsExclusiveMidnight_ShouldShowThePreviousDay()
    {
        var query = new AuditQuery { From = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(1)), To = new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.FromHours(1)) };

        Assert.That(AuditCsv.FilterSummary(query), Is.EqualTo("période 2026-11-01 → 2026-11-07"));
    }

    /// <summary>A file truncated at the cap passed for the whole log.</summary>
    [Test]
    [SetCulture("fr-FR")]
    [SetUICulture("fr-FR")]
    public void Build_WhenTruncated_ShouldSayItOnTheFirstLine()
    {
        var entry = new AuditEntryDto { Timestamp = DateTimeOffset.UnixEpoch, UserEmail = "a@b.example", Action = "Start", EntityType = "VirtualMachine", EntityId = "100" };

        var lines = AuditCsv.Build([entry], 10000).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var whole = AuditCsv.Build([entry]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Multiple(() =>
        {
            Assert.That(lines[0], Does.StartWith("Export limité aux 10").And.Contain("000 entrées les plus récentes"));
            Assert.That(lines[1], Does.StartWith("Date;"));
            Assert.That(whole[0], Does.StartWith("Date;"), "sous le plafond : pas de note");
        });
    }
}
