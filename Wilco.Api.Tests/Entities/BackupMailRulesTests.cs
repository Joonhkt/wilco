using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Email of the runs: runs to process, recipients, template of a run; template suggested by the AI cleaned up.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class BackupMailRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 6, 0, 0, TimeSpan.Zero);

    private static BackupRunDto Run(string job, DateTimeOffset scheduled, DateTimeOffset? end, bool missed = false, bool manual = false, bool ok = true) =>
        new() { DatacenterId = "dc1", JobId = job, ScheduledAt = scheduled, Start = scheduled, End = end, Missed = missed, Manual = manual, Ok = ok };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Model_WhenGuestsRead_ShouldPutIssuesFirstAndCountEachState", Model_WhenGuestsRead_ShouldPutIssuesFirstAndCountEachState),
            ("AlertTitle_WhenAGuestFailed_ShouldNameItWithItsCauseAndSpareTheSecondMail", AlertTitle_WhenAGuestFailed_ShouldNameItWithItsCauseAndSpareTheSecondMail),
            ("Due_WhenRunsMixed_ShouldKeepFinishedOrMissedRecentUnhandledScheduledRuns", Due_WhenRunsMixed_ShouldKeepFinishedOrMissedRecentUnhandledScheduledRuns),
            ("Model_WhenFailedWithoutGuests_ShouldCountOneFailure", Model_WhenFailedWithoutGuests_ShouldCountOneFailure),
            ("Key_WhenScheduleMovesAfterTheRun_ShouldStayTheSame", Key_WhenScheduleMovesAfterTheRun_ShouldStayTheSame),
            ("Html_WhenMissedWithoutPublicAddress_ShouldShowNeitherFiguresNorButton", Html_WhenMissedWithoutPublicAddress_ShouldShowNeitherFiguresNorButton),
            ("Clean_WhenNoFieldOrNoHtml_ShouldRefuse", Clean_WhenNoFieldOrNoHtml_ShouldRefuse),
            ("Validate_WhenWishEmptyOrTooLong_ShouldRefuse", Validate_WhenWishEmptyOrTooLong_ShouldRefuse),
            ("AlertCovers_WhenMoreGuestsFailedThanTheAlertNames_ShouldNotSpareTheBilan", AlertCovers_WhenMoreGuestsFailedThanTheAlertNames_ShouldNotSpareTheBilan),
            ("BilanRecipients_WhenTheAlertCoversTheRun_ShouldSpareTheAddressesItAlreadyTold", BilanRecipients_WhenTheAlertCoversTheRun_ShouldSpareTheAddressesItAlreadyTold),
            ("BackupRun_WhenScheduledOrManual_ShouldBuildItsAddress", BackupRun_WhenScheduledOrManual_ShouldBuildItsAddress),
            ("Recipients_WhenSeparatorsMixed_ShouldSplitAndDeduplicate", Recipients_WhenSeparatorsMixed_ShouldSplitAndDeduplicate),
            ("Clean_WhenAnswerFencedWithScriptAndHandlers_ShouldKeepSafeHtml", Clean_WhenAnswerFencedWithScriptAndHandlers_ShouldKeepSafeHtml),
            ("""Event_WhenRunOutcome_ShouldPickMostSevere (true, 0, 0, "backup-missed")""", () => Event_WhenRunOutcome_ShouldPickMostSevere(true, 0, 0, "backup-missed")),
            ("""Event_WhenRunOutcome_ShouldPickMostSevere (false, 1, 2, "backup-failed")""", () => Event_WhenRunOutcome_ShouldPickMostSevere(false, 1, 2, "backup-failed")),
            ("""Event_WhenRunOutcome_ShouldPickMostSevere (false, 0, 2, "backup-warnings")""", () => Event_WhenRunOutcome_ShouldPickMostSevere(false, 0, 2, "backup-warnings")),
            ("Event_WhenRunOutcome_ShouldPickMostSevere (false, 0, 0, null)", () => Event_WhenRunOutcome_ShouldPickMostSevere(false, 0, 0, null)),
            ("""Clean_WhenBypassAttempted_ShouldNeutralizeIt ("<div><svg/onload=alert(1)>{{bilan}}</div>", "<div>{{bilan}}</div>")""", () => Clean_WhenBypassAttempted_ShouldNeutralizeIt("<div><svg/onload=alert(1)>{{bilan}}</div>", "<div>{{bilan}}</div>")),
            ("""Clean_WhenBypassAttempted_ShouldNeutralizeIt ("<a href=\"jav&#x61;script:alert(1)\">{{bilan}}</a>", "<a href=\"#\">{{bilan}}</a>")""", () => Clean_WhenBypassAttempted_ShouldNeutralizeIt("<a href=\"jav&#x61;script:alert(1)\">{{bilan}}</a>", "<a href=\"#\">{{bilan}}</a>")),
            ("""Clean_WhenBypassAttempted_ShouldNeutralizeIt ("<p><img src=\"https://tracker.example/x.png\">{{bilan}}</p>", "<p>{{bilan}}</p>")""", () => Clean_WhenBypassAttempted_ShouldNeutralizeIt("<p><img src=\"https://tracker.example/x.png\">{{bilan}}</p>", "<p>{{bilan}}</p>")),
            ("""Clean_WhenBypassAttempted_ShouldNeutralizeIt ("<a href=\"{{lien}}\">{{bilan}}</a>", "<a href=\"{{lien}}\">{{bilan}}</a>")""", () => Clean_WhenBypassAttempted_ShouldNeutralizeIt("<a href=\"{{lien}}\">{{bilan}}</a>", "<a href=\"{{lien}}\">{{bilan}}</a>")),
            ("Clean_WhenAHandlerFollowsAQuoteOrIsSplit_ShouldRemoveIt", Clean_WhenAHandlerFollowsAQuoteOrIsSplit_ShouldRemoveIt),
            ("Run_WhenWarningsAndNoGuestRead_ShouldNotBeFailure", Run_WhenWarningsAndNoGuestRead_ShouldNotBeFailure),
            ("Retention_WhenTheWindowIsLong_ShouldKeepAtLeastTwiceTheWindow", Retention_WhenTheWindowIsLong_ShouldKeepAtLeastTwiceTheWindow));

        void Model_WhenGuestsRead_ShouldPutIssuesFirstAndCountEachState()
        {
            var report = new BackupRunReportDto
            {
                DatacenterId = "dc1", DatacenterName = "Cobalt", JobName = "Nocturne", Target = "PBS Paris",
                Run = Run("a", _Now.AddHours(-5), _Now.AddHours(-4), ok: false),
                Guests =
                [
                    new BackupRunGuestDto(101, "ad1", BackupGuestState.Ok, null, 60, 1000), new BackupRunGuestDto(102, "crm", BackupGuestState.Warning, "agent absent", 30, 500),
                    new BackupRunGuestDto(103, "compta2", BackupGuestState.Failed, "disque plein", null, null)
                ]
            };

            var model = BackupMailRules.Model(report, "https://wilco/x");

            Assert.Multiple(() =>
            {
                Assert.That(model.Summary, Is.EqualTo(new BackupReportSummary(1, 1, 1)));
                Assert.That(model.Issues.Select(i => i.Name), Is.EqualTo(new[] { "crm", "compta2" }));
                Assert.That(model.Succeeded, Is.EqualTo(new[] { "ad1" }));
                Assert.That(model.Bytes, Is.EqualTo(1500));
                Assert.That(model.Link, Is.EqualTo("https://wilco/x"));
            });
        }

        void AlertTitle_WhenAGuestFailed_ShouldNameItWithItsCauseAndSpareTheSecondMail()
        {
            var report = new BackupRunReportDto
            {
                DatacenterId = "dc1", DatacenterName = "Labo", JobName = "Nocturne",
                Run = Run("a", _Now.AddHours(-5), _Now.AddHours(-4), ok: false),
                Guests = [new BackupRunGuestDto(103, "compta2", BackupGuestState.Failed, "disque plein", null, null)]
            };

            var model = BackupMailRules.Model(report, null);
            var locked = BackupMailRules.Model(report with { Guests = [new BackupRunGuestDto(103, "compta2", BackupGuestState.Failed, "can't lock file '/run/lock/qemu-server/lock-103.conf' - got timeout", null, null)] }, null);

            Assert.Multiple(() =>
            {
                Assert.That(BackupMailRules.AlertTitle(locked), Does.Contain("compta2 (VM 103) : disque ou VM verrouillé"), "cause de Proxmox dite en français");
                Assert.That(BackupMailRules.AlertTitle(model), Does.Contain("compta2 (VM 103) : disque plein"));
                Assert.That(BackupMailRules.AlertCovers(model), Is.True, "une VM en échec, nommée avec sa cause : l'alerte dit tout");
            });
        }

        void Due_WhenRunsMixed_ShouldKeepFinishedOrMissedRecentUnhandledScheduledRuns()
        {
            var night = _Now.AddHours(-5);
            var runs = new[]
            {
                Run("a", night, night.AddHours(1)),
                Run("b", night, null),
                Run("c", night, null, missed: true),
                Run("d", night, night.AddHours(1), manual: true),
                Run("e", _Now.AddDays(-2), _Now.AddDays(-2).AddHours(1)),
                Run("f", night, night.AddHours(2))
            };
            var handled = new HashSet<string> { BackupMailRules.Key(runs[5]) };

            var due = BackupMailRules.Due(runs, handled, _Now, TimeSpan.FromHours(12));

            Assert.That(due.Select(r => r.JobId), Is.EqualTo(new[] { "c", "a" }));
        }

        void Model_WhenFailedWithoutGuests_ShouldCountOneFailure()
        {
            var report = new BackupRunReportDto
            {
                DatacenterId = "dc1", DatacenterName = "Cobalt", Run = Run("a", _Now.AddHours(-5), _Now.AddHours(-4), ok: false) with { Error = "could not activate storage 'pbs-demo'" }
            };

            var model = BackupMailRules.Model(report, null);

            Assert.Multiple(() =>
            {
                Assert.That(model.Summary.Failed, Is.EqualTo(1));
                Assert.That(model.Issues.Single().Result.Message, Is.EqualTo("could not activate storage 'pbs-demo'"), "la raison du job, comme dans l'historique");
            });
        }

        void Key_WhenScheduleMovesAfterTheRun_ShouldStayTheSame()
        {
            var night = _Now.AddHours(-5);
            var run = Run("a", night, night.AddHours(1)) with { Tasks = [new BackupRunTaskDto("pve2", "UPID:pve2:2", night.AddSeconds(9)), new BackupRunTaskDto("pve1", "UPID:pve1:1", night.AddSeconds(5))] };

            Assert.Multiple(() =>
            {
                Assert.That(BackupMailRules.Key(run with { ScheduledAt = night.AddMinutes(30) }), Is.EqualTo(BackupMailRules.Key(run)));
                Assert.That(BackupMailRules.FirstUpid(run), Is.EqualTo("UPID:pve1:1"));
                Assert.That(BackupMailRules.Key(Run("a", night, null, missed: true)), Is.EqualTo($"dc1/a/{night.ToUnixTimeSeconds()}"));
            });
        }

        void Html_WhenMissedWithoutPublicAddress_ShouldShowNeitherFiguresNorButton()
        {
            var report = new BackupRunReportDto { DatacenterId = "dc1", DatacenterName = "Cobalt", JobName = "Nocturne", Run = Run("a", _Now.AddHours(-5), null, missed: true) };

            var html = BackupReportRules.Html(null, BackupMailRules.Model(report, null), TimeZoneInfo.Utc);

            Assert.Multiple(() =>
            {
                Assert.That(html, Does.Not.Contain("écrits").And.Not.Contain("href=\"\""));
                Assert.That(html, Does.Contain("non lancée"));
            });
        }

        void Clean_WhenNoFieldOrNoHtml_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AiMailTemplateRules.Clean("<p>Bonjour</p>"), Is.Null);
                Assert.That(AiMailTemplateRules.Clean("Je ne peux pas {{bilan}}"), Is.Null);
                Assert.That(AiMailTemplateRules.Clean(null), Is.Null);
            });
        }

        void Validate_WhenWishEmptyOrTooLong_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(AiMailTemplateRules.Validate(new AiMailTemplateRequest { Wish = " " }), Is.Not.Null);
                Assert.That(AiMailTemplateRules.Validate(new AiMailTemplateRequest { Wish = new string('a', AiMailTemplateRules.MaxWish + 1) }), Is.Not.Null);
                Assert.That(AiMailTemplateRules.Validate(new AiMailTemplateRequest { Wish = "Plus sobre" }), Is.Null);
            });
        }

        void AlertCovers_WhenMoreGuestsFailedThanTheAlertNames_ShouldNotSpareTheBilan()
        {
            var report = new BackupRunReportDto
            {
                DatacenterId = "dc1", DatacenterName = "Labo", JobName = "Nocturne", Run = Run("a", _Now.AddHours(-5), _Now.AddHours(-4), ok: false),
                Guests = [.. Enumerable.Range(101, 5).Select(id => new BackupRunGuestDto(id, "vm" + id, BackupGuestState.Failed, "disque plein", null, null))]
            };

            Assert.That(BackupMailRules.AlertCovers(BackupMailRules.Model(report, null)), Is.False);
        }

        void BilanRecipients_WhenTheAlertCoversTheRun_ShouldSpareTheAddressesItAlreadyTold()
        {
            string[] it = ["it@example.com", "Infra@example.com"];

            Assert.Multiple(() =>
            {
                Assert.That(BackupMailRules.BilanRecipients([], it, alertCoversTheRun: true), Is.Empty, "mêmes destinataires (réglage vide) : un seul mail, celui de l'alerte");
                Assert.That(BackupMailRules.BilanRecipients(["IT@example.com", "chef@example.com"], it, alertCoversTheRun: true), Is.EqualTo(new[] { "chef@example.com" }),
                    "la même adresse (casse différente) dans les deux listes ne reçoit pas deux mails");
                Assert.That(BackupMailRules.BilanRecipients(["chef@example.com"], it, alertCoversTheRun: true), Is.EqualTo(new[] { "chef@example.com" }), "listes distinctes : chacun son mail");
                Assert.That(BackupMailRules.BilanRecipients(["it@example.com"], it, alertCoversTheRun: false), Is.EqualTo(new[] { "it@example.com" }),
                    "l'alerte ne dit pas tout (plus de trois échecs, avertissements) : le bilan part");
                Assert.That(BackupMailRules.BilanRecipients([], it, alertCoversTheRun: false), Is.EqualTo(it), "réglage vide : les destinataires de la messagerie, comme l'envoi");
            });
        }

        void BackupRun_WhenScheduledOrManual_ShouldBuildItsAddress()
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(1_790_000_000);

            Assert.That(AppLinks.BackupRun("dc 1", "backup-x", at), Is.EqualTo("/tools/backup-planner/run?dc=dc%201&job=backup-x&at=1790000000"));
            Assert.That(AppLinks.BackupRun("dc1", "", at, "UPID:pve1:1"), Is.EqualTo("/tools/backup-planner/run?dc=dc1&upid=UPID%3Apve1%3A1"));
        }

        void Recipients_WhenSeparatorsMixed_ShouldSplitAndDeduplicate()
        {
            Assert.That(BackupMailRules.Recipients("it@example.com; IT@example.com, ops@example.com\n"), Is.EqualTo(new[] { "it@example.com", "ops@example.com" }));
            Assert.That(BackupMailRules.Recipients(null), Is.Empty);
        }

        void Clean_WhenAnswerFencedWithScriptAndHandlers_ShouldKeepSafeHtml()
        {
            const string answer = "Voici :\n```html\n<div onclick=\"x()\"><script>alert(1)</script><b>{{bilan}}</b><a href=\"javascript:alert(1)\">x</a></div>\n```";

            Assert.That(AiMailTemplateRules.Clean(answer), Is.EqualTo("<div><b>{{bilan}}</b><a href=\"#\">x</a></div>"));
        }

        void Event_WhenRunOutcome_ShouldPickMostSevere(bool missed, int failed, int warnings, string? expected)
        {
            var model = new BackupReportModel { Job = "Nocturne", Datacenter = "Paris", Missed = missed, Summary = new BackupReportSummary(3, warnings, failed) };

            Assert.That(BackupMailRules.Event(model), Is.EqualTo(expected));
        }

        void Clean_WhenBypassAttempted_ShouldNeutralizeIt(string answer, string expected) =>
            Assert.That(AiMailTemplateRules.Clean(answer), Is.EqualTo(expected));

        void Clean_WhenAHandlerFollowsAQuoteOrIsSplit_ShouldRemoveIt()
        {
            string[] answers =
            [
                "<img src=\"x\"onerror=alert(1)>{{bilan}}",
                "<img src='x'onerror='alert(1)'>{{bilan}}",
                "<p o/onerror=\"x\"nclick=alert(1)>{{bilan}}</p>",
                "<p on/onerror=\"x\"load=alert(1)>{{bilan}}</p>"
            ];
            foreach (var answer in answers)
            {
                var clean = AiMailTemplateRules.Clean(answer) ?? "";
                Assert.That(clean, Does.Contain("{{bilan}}").And.Not.Contain("onerror").And.Not.Contain("onclick").And.Not.Contain("onload").And.Not.Contain("alert"), answer);
            }
        }

        void Run_WhenWarningsAndNoGuestRead_ShouldNotBeFailure()
        {
            var report = new BackupRunReportDto
            {
                DatacenterId = "dc1", DatacenterName = "Cobalt",
                Run = Run("a", _Now.AddHours(-5), _Now.AddHours(-4), ok: false) with { Warning = true, Status = "WARNINGS: 2" }
            };

            var model = BackupMailRules.Model(report, null);

            Assert.Multiple(() =>
            {
                Assert.That(model.Summary.Failed, Is.Zero, "un passage fini avec avertissements n'est pas un échec");
                Assert.That(model.Issues, Is.Empty);
                Assert.That(BackupsReportRules.Result(report.Run with { Status = null }, new Dictionary<string, ReportRunResult>()), Is.EqualTo(ReportRunResult.Warning));
            });
        }

        void Retention_WhenTheWindowIsLong_ShouldKeepAtLeastTwiceTheWindow()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupMailRules.Retention(1, TimeSpan.FromHours(168)), Is.GreaterThanOrEqualTo(TimeSpan.FromHours(336)), "le passage traité reste connu pendant deux fenêtres");
                Assert.That(BackupMailRules.Retention(30, TimeSpan.FromHours(12)), Is.EqualTo(TimeSpan.FromDays(31)), "l'historique long garde sa durée");
            });
        }
    }
}
