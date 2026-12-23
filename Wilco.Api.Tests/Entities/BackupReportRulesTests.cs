using Entities.Localization;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Email of a backup run: VMs from the log, outcome, subject, template with fields.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class BackupReportRulesTests
{
    private static readonly TimeZoneInfo _Zone = TimeZoneInfo.CreateCustomTimeZone("test+2", TimeSpan.FromHours(2), "test+2", "test+2");

    private static readonly string[] _Log =
    [
        "INFO: starting new backup job: vzdump 101 104 106 --storage pbs",
        "INFO: Starting Backup of VM 101 (qemu)",
        "INFO: transferred 2.00 GiB in 10 seconds (204.8 MiB/s)",
        "INFO: Finished Backup of VM 101 (00:00:12)",
        "INFO: Starting Backup of VM 104 (qemu)",
        "WARN: no qemu guest agent configured - skipping fs-freeze",
        "INFO: transferred 1.00 GiB in 5 seconds",
        "INFO: Finished Backup of VM 104 (00:01:05)",
        "INFO: Starting Backup of VM 106 (qemu)",
        "ERROR: Backup of VM 106 failed - backup owner check failed (root@pam != wilco@pve)",
        "INFO: Backup job finished with errors"
    ];

    [Test]
    public void RunVerdict_WhenTheJobEndedWithWarningsButNoVmCarriesTheLine_ShouldSayWarnings()
    {
        var at = new DateTimeOffset(2026, 11, 12, 21, 0, 0, TimeSpan.Zero);
        var run = new BackupRunDto { DatacenterId = "dc", JobId = "nuit", Start = at, End = at.AddMinutes(3), Ok = false, Warning = true };

        Assert.Multiple(() =>
        {
            Assert.That(BackupReportRules.RunVerdict(run, warnings: 0, failed: 0), Is.EqualTo(BackupRunVerdict.Warning));
            Assert.That(BackupReportRules.JobFailed(run, guests: 0), Is.False, "une réserve n'est pas un échec du job");
        });
    }

    [Test]
    public void RunVerdict_WhenTheJobFailedBeforeTheFirstVm_ShouldSayFailed()
    {
        var at = new DateTimeOffset(2026, 11, 12, 21, 0, 0, TimeSpan.Zero);
        var run = new BackupRunDto { DatacenterId = "dc", JobId = "nuit", Start = at, End = at.AddMinutes(1), Ok = false };

        Assert.Multiple(() =>
        {
            Assert.That(BackupReportRules.JobFailed(run, guests: 0), Is.True);
            Assert.That(BackupReportRules.RunVerdict(run, warnings: 0, failed: 0), Is.EqualTo(BackupRunVerdict.Failed));
            Assert.That(BackupReportRules.RunVerdict(run with { Ok = true }, warnings: 0, failed: 0), Is.EqualTo(BackupRunVerdict.Ok));
            Assert.That(BackupReportRules.RunVerdict(run with { Ok = true }, warnings: 1, failed: 1), Is.EqualTo(BackupRunVerdict.Failed));
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Html_ShouldFillTheTemplateAndEscapeValues", Html_ShouldFillTheTemplateAndEscapeValues),
            ("Subject_ShouldSayTheJobTheDatacenterAndTheSummary", Subject_ShouldSayTheJobTheDatacenterAndTheSummary),
            ("Guests_WhenALogIsRead_ShouldTellEachVmItsStateReasonDurationAndVolume", Guests_WhenALogIsRead_ShouldTellEachVmItsStateReasonDurationAndVolume),
            ("Guests_WhenAVmTookMoreThanADay_ShouldReadItsDuration", Guests_WhenAVmTookMoreThanADay_ShouldReadItsDuration),
            ("Names_WhenMany_ShouldShortenToTheFirstOnes", Names_WhenMany_ShouldShortenToTheFirstOnes));

        void Html_ShouldFillTheTemplateAndEscapeValues()
        {
            var guests = BackupReportRules.Guests(_Log);
            var model = new BackupReportModel
            {
                Job = "Nuit <prod>", Datacenter = "Cobalt", Summary = BackupReportRules.Summary(guests), Start = new DateTimeOffset(2026, 10, 18, 23, 0, 0, TimeSpan.Zero),
                End = new DateTimeOffset(2026, 10, 19, 1, 11, 0, TimeSpan.Zero), Issues = [("sql-paris", guests[1])], Succeeded = ["ad1"], Link = "https://wilco/x"
            };

            var html = BackupReportRules.Html("<h1>{{sauvegarde}}</h1><p>{{bilan}} {{inconnu}}</p>{{a_regarder}}<a href=\"{{lien}}\">x</a>", model, _Zone);
            var standard = BackupReportRules.Html(null, model, _Zone);

            Assert.Multiple(() =>
            {
                Assert.That(html, Does.StartWith("<h1>Nuit &lt;prod&gt;</h1><p>1 réussie, 1 avertissement, 1 échec {{inconnu}}</p>"));
                Assert.That(html, Does.Contain("sql-paris").And.Contain("href=\"https://wilco/x\""));
                Assert.That(standard, Does.Contain($"Voir le passage dans {AppIdentity.Name}").And.Contain("le 19/10, de 01:00 à 03:11"));
            });
        }

        void Subject_ShouldSayTheJobTheDatacenterAndTheSummary()
        {
            var model = new BackupReportModel
            {
                Job = "Nocturne", Datacenter = "Cobalt", Summary = new BackupReportSummary(24, 3, 1), Start = DateTimeOffset.UtcNow
            };

            Assert.Multiple(() =>
            {
                Assert.That(BackupReportRules.Subject(model), Is.EqualTo("Nocturne · Cobalt : 24 réussies, 3 avertissements, 1 échec"));
                Assert.That(BackupReportRules.Subject(model with { Missed = true }), Is.EqualTo("Nocturne · Cobalt : non lancée"));
                Assert.That(BackupReportRules.ShouldSend(model with { Summary = new BackupReportSummary(5, 0, 0) }, onlyProblems: true), Is.False);
                Assert.That(BackupReportRules.ShouldSend(model, onlyProblems: true), Is.True);
            });
        }

        void Guests_WhenALogIsRead_ShouldTellEachVmItsStateReasonDurationAndVolume()
        {
            var guests = BackupReportRules.Guests(_Log);

            Assert.Multiple(() =>
            {
                Assert.That(guests.Select(g => (g.VmId, g.State)), Is.EqualTo(new[] { (101, BackupGuestState.Ok), (104, BackupGuestState.Warning), (106, BackupGuestState.Failed) }));
                Assert.That(guests[0].Seconds, Is.EqualTo(12));
                Assert.That(guests[0].Bytes, Is.EqualTo(2L << 30));
                Assert.That(guests[1].Message, Does.StartWith("no qemu guest agent"));
                Assert.That(guests[2].Message, Does.StartWith("backup owner check failed"));
            });
        }

        void Guests_WhenAVmTookMoreThanADay_ShouldReadItsDuration()
        {
            var guests = BackupReportRules.Guests(["INFO: Starting Backup of VM 300 (qemu)", "INFO: Finished Backup of VM 300 (25:10:07)"]);

            Assert.That(guests.Single().Seconds, Is.EqualTo(25 * 3600 + 10 * 60 + 7));
        }

        void Names_WhenMany_ShouldShortenToTheFirstOnes() =>
            Assert.That(BackupReportRules.Names(["a", "b", "c", "d", "e", "f"]), Is.EqualTo("a\nb\nc\nd\net 2 autres"));
    }
}
