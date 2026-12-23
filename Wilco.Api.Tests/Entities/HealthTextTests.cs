using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Health header: "Checked on 03/10 at 14:20 (scheduled, 42 s) · next check on 04/10 at 14:20".</summary>
[TestFixture]
public sealed class HealthTextTests
{
    private static readonly DateTimeOffset _Start = new(new DateTime(2026, 10, 3, 14, 20, 0, DateTimeKind.Local));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Progress_ShouldGiveTheBlocksDoneAndNothingWhenIdle", Progress_ShouldGiveTheBlocksDoneAndNothingWhenIdle),
            ("LinkLabel_ShouldNameThePageOfTheLink", LinkLabel_ShouldNameThePageOfTheLink),
            ("Header_ShouldGiveTheLastCheckAndTheNextOne", Header_ShouldGiveTheLastCheckAndTheNextOne),
            ("Stamp_WhenSameDay_ShouldGiveTheTimeOnly", Stamp_WhenSameDay_ShouldGiveTheTimeOnly),
            ("Header_BeforeTheFirstCheck_ShouldSaySoAndGiveTheNextOne", Header_BeforeTheFirstCheck_ShouldSaySoAndGiveTheNextOne),
            ("""Trigger_ShouldNameWhoAskedForAManualRun (HealthTrigger.Scheduled, null, "planifié")""", () => Trigger_ShouldNameWhoAskedForAManualRun(HealthTrigger.Scheduled, null, "planifié")),
            ("""Trigger_ShouldNameWhoAskedForAManualRun (HealthTrigger.Startup, null, "au démarrage")""", () => Trigger_ShouldNameWhoAskedForAManualRun(HealthTrigger.Startup, null, "au démarrage")),
            ("""Trigger_ShouldNameWhoAskedForAManualRun (HealthTrigger.Manual, "amartin@example.com", "manuel, par amartin@example.com")""", () => Trigger_ShouldNameWhoAskedForAManualRun(HealthTrigger.Manual, "amartin@example.com", "manuel, par amartin@example.com")),
            ("""Trigger_ShouldNameWhoAskedForAManualRun (HealthTrigger.Manual, "amartin@example.com", "manuel, par une autre personne", false)""", () => Trigger_ShouldNameWhoAskedForAManualRun(HealthTrigger.Manual, "amartin@example.com", "manuel, par une autre personne", false)),
            ("""Trigger_ShouldNameWhoAskedForAManualRun (HealthTrigger.Manual, null, "manuel")""", () => Trigger_ShouldNameWhoAskedForAManualRun(HealthTrigger.Manual, null, "manuel")),
            ("""Counts_ShouldNameTheSeveritiesThatHavePoints (1, 4, 2, "1 critique, 4 avertissements, 2 informations")""", () => Counts_ShouldNameTheSeveritiesThatHavePoints(1, 4, 2, "1 critique, 4 avertissements, 2 informations")),
            ("""Counts_ShouldNameTheSeveritiesThatHavePoints (2, 0, 1, "2 critiques, 1 information")""", () => Counts_ShouldNameTheSeveritiesThatHavePoints(2, 0, 1, "2 critiques, 1 information")),
            ("""Counts_ShouldNameTheSeveritiesThatHavePoints (0, 1, 0, "1 avertissement")""", () => Counts_ShouldNameTheSeveritiesThatHavePoints(0, 1, 0, "1 avertissement")),
            ("""Counts_ShouldNameTheSeveritiesThatHavePoints (0, 0, 0, "rien à signaler")""", () => Counts_ShouldNameTheSeveritiesThatHavePoints(0, 0, 0, "rien à signaler")),
            ("""LinkLabel_WhenTheLinkLeadsToTheTokenGuide_ShouldNameIt ("/infrastructure?tab=token&pve=wilco%40pve%21wilco", "Jetons d'API")""", () => LinkLabel_WhenTheLinkLeadsToTheTokenGuide_ShouldNameIt("/infrastructure?tab=token&pve=wilco%40pve%21wilco", "Jetons d'API")),
            ("""LinkLabel_WhenTheLinkLeadsToTheTokenGuide_ShouldNameIt ("/infrastructure?tab=token", "Jetons d'API")""", () => LinkLabel_WhenTheLinkLeadsToTheTokenGuide_ShouldNameIt("/infrastructure?tab=token", "Jetons d'API")),
            ("""LinkLabel_WhenTheLinkLeadsToTheTokenGuide_ShouldNameIt ("/infrastructure", "Voir")""", () => LinkLabel_WhenTheLinkLeadsToTheTokenGuide_ShouldNameIt("/infrastructure", "Voir")),
            ("""Duration_ShouldBeShortAndFrench (0, "0 s")""", () => Duration_ShouldBeShortAndFrench(0, "0 s")),
            ("""Duration_ShouldBeShortAndFrench (42.4, "42 s")""", () => Duration_ShouldBeShortAndFrench(42.4, "42 s")),
            ("""Duration_ShouldBeShortAndFrench (185, "3 min")""", () => Duration_ShouldBeShortAndFrench(185, "3 min")),
            ("""Duration_ShouldBeShortAndFrench (4020, "1h07")""", () => Duration_ShouldBeShortAndFrench(4020, "1h07")),
            ("Short_ShouldGiveDayMonthAndTime", Short_ShouldGiveDayMonthAndTime),
            ("TermAndCommand_ShouldKeepTheRealTermAndFoldTheCommand", TermAndCommand_ShouldKeepTheRealTermAndFoldTheCommand));

        void Progress_ShouldGiveTheBlocksDoneAndNothingWhenIdle()
        {
            var running = new HealthStatusDto
            {
                Current = new HealthRunDto { StartedAt = _Start, Trigger = HealthTrigger.Manual, RequestedBy = "amartin@example.com", Total = 4, Done = 1 }
            };

            Assert.Multiple(() =>
            {
                Assert.That(HealthText.Progress(running), Is.EqualTo("Vérification en cours (manuel, par amartin@example.com) : blocs vérifiés 1 / 4, lancée à 14:20"));
                Assert.That(HealthText.ProgressFraction(running), Is.EqualTo(0.25));
                Assert.That(HealthText.Progress(new HealthStatusDto()), Is.Null);
                Assert.That(HealthText.ProgressFraction(new HealthStatusDto { Current = new HealthRunDto { Total = 0 } }), Is.Zero);
            });
        }

        void LinkLabel_ShouldNameThePageOfTheLink()
        {
            var fautes = new List<string>();
            foreach (var (link, expected) in LinkLabel_ShouldNameThePageOfTheLinkCases)
            {
                try { Check(link, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({link}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? link, string expected)
            {
                Assert.That(HealthText.LinkLabel(link), Is.EqualTo(expected));
            }
        }

        void Header_ShouldGiveTheLastCheckAndTheNextOne()
        {
            var status = new HealthStatusDto
            {
                LastFull = new HealthRunDto { StartedAt = _Start, FinishedAt = _Start.AddSeconds(42), Trigger = HealthTrigger.Scheduled },
                NextRunAt = _Start.AddHours(24)
            };

            Assert.That(HealthText.Header(status), Is.EqualTo("Vérifié le 03/10 à 14:20 (planifié, 42 s) · prochaine vérification le 04/10 à 14:20"));
        }

        void Stamp_WhenSameDay_ShouldGiveTheTimeOnly()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthText.Stamp(_Start, _Start.AddHours(3)), Is.EqualTo("14:20"));
                Assert.That(HealthText.Stamp(_Start, _Start.AddDays(1)), Is.EqualTo("03/10 14:20"), "un autre jour : la date aussi");
            });
        }

        void Header_BeforeTheFirstCheck_ShouldSaySoAndGiveTheNextOne()
        {
            var status = new HealthStatusDto { NextRunAt = _Start };

            Assert.That(HealthText.Header(status), Is.EqualTo("Aucune vérification terminée pour l'instant · prochaine vérification le 03/10 à 14:20"));
        }

        void Trigger_ShouldNameWhoAskedForAManualRun(HealthTrigger trigger, string? by, string expected, bool mayName = true) =>
            Assert.That(HealthText.Trigger(trigger, by, mayName), Is.EqualTo(expected));

        void Counts_ShouldNameTheSeveritiesThatHavePoints(int critical, int warnings, int infos, string expected) =>
            Assert.That(HealthText.Counts(critical, warnings, infos), Is.EqualTo(expected));

        void LinkLabel_WhenTheLinkLeadsToTheTokenGuide_ShouldNameIt(string link, string expected) =>
            Assert.That(HealthText.LinkLabel(link), Is.EqualTo(expected));

        void Duration_ShouldBeShortAndFrench(double seconds, string expected) => Assert.That(HealthText.Duration(seconds), Is.EqualTo(expected));

        void TermAndCommand_ShouldKeepTheRealTermAndFoldTheCommand() => Assert.Multiple(() =>
        {
            Assert.That(HealthText.Term("capacity-n1"), Is.EqualTo("N+1"));
            Assert.That(HealthText.Term("ceph-noout"), Is.EqualTo("noout"));
            Assert.That(HealthText.Term("node-ram"), Is.Null);
            Assert.That(HealthText.Command("ceph-noout"), Is.EqualTo("ceph osd unset noout"));
            Assert.That(HealthText.Command("capacity-n1"), Is.Null);
        });

        void Short_ShouldGiveDayMonthAndTime() => Assert.That(HealthText.Short(_Start), Is.EqualTo("03/10 14:20"));
    }

    private static readonly (string? link, string expected)[] LinkLabel_ShouldNameThePageOfTheLinkCases =
    [
        ("/datacenters/dc-1/ceph", "Page Ceph"),
        ("/datacenters/dc-1?tab=ceph", "Page Ceph"),
        ("/datacenters/dc-1/nodes/pve-01", "Fiche du nœud"),
        ("/datacenters/dc-1/nodes/pve-01?tab=updates", "Fiche du nœud"),
        ("/datacenters/dc-1/vms/101", "Fiche de la VM"),
        ("/datacenters/dc-1", "Fiche du datacenter"),
        ("/pbs/7", "Fiche du PBS"),
        ("/pbs/7?store=archive&filter=owner", "Contenu du datastore"),
        ("/reports?tab=capacity&dc=dc-1", "Capacité en cas de panne"),
        ("/reports/pra?dc=dc-1", "Capacité en cas de panne"),
        ("/reports", "Rapports"),
        ("/inventory?dc=dc-1", "Inventaire"),
        ("/tasks", "Tâches"),
        ("/autre/page", "Voir"),
        (null, "Voir"),
    ];
}
