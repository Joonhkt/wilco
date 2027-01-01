using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Ignored Health alerts: stable key, and effective state of the items against decisions (ignored, expired, worsened, scope).</summary>
[TestFixture]
public sealed class HealthAlertRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 7, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("CephIgnored_WhenARuleHidesCephAlerts_ShouldKeepTheActiveOnesOfThisDatacenterAndEverywhere", CephIgnored_WhenARuleHidesCephAlerts_ShouldKeepTheActiveOnesOfThisDatacenterAndEverywhere),
            ("Apply_WhenTheRamPromiseListsOtherVms_ShouldKeepTheDecisionUntilTheCauseIsGone", Apply_WhenTheRamPromiseListsOtherVms_ShouldKeepTheDecisionUntilTheCauseIsGone),
            ("Apply_WhenACheckIsIgnoredEverywhere_ShouldCoverEveryObjectOfEveryBlockUntilOneWorsens", Apply_WhenACheckIsIgnoredEverywhere_ShouldCoverEveryObjectOfEveryBlockUntilOneWorsens),
            ("Apply_WhenAnAlertIsIgnored_ShouldTakeItOutOfItsBlockAndListItWithItsDecision", Apply_WhenAnAlertIsIgnored_ShouldTakeItOutOfItsBlockAndListItWithItsDecision),
            ("IgnoredNote_WhenAPraRiskIsAccepted_ShouldNotCallItMissingFromTheLastResult", IgnoredNote_WhenAPraRiskIsAccepted_ShouldNotCallItMissingFromTheLastResult),
            ("Apply_WhenANewItemIsConcerned_ShouldLiftAnAlertDecisionAndNameTheNewItem", Apply_WhenANewItemIsConcerned_ShouldLiftAnAlertDecisionAndNameTheNewItem),
            ("Until_ShouldSayTheDateOrUntilFurtherNotice", Until_ShouldSayTheDateOrUntilFurtherNotice),
            ("Apply_WhenTheDecisionIsDue_ShouldEndItAsExpiredAndCountTheAlertAgain", Apply_WhenTheDecisionIsDue_ShouldEndItAsExpiredAndCountTheAlertAgain),
            ("Apply_WhenTheAlertBecomesMoreSevere_ShouldLiftTheDecisionWithTheReason", Apply_WhenTheAlertBecomesMoreSevere_ShouldLiftTheDecisionWithTheReason),
            ("Apply_WhenTheDecisionIsNotDueYetOrUntilFurtherNotice_ShouldKeepIt", Apply_WhenTheDecisionIsNotDueYetOrUntilFurtherNotice_ShouldKeepIt),
            ("Apply_WhenAnAlertDecisionAndAnEverywhereDecisionMatch_ShouldGiveThePointToTheAlertDecision", Apply_WhenAnAlertDecisionAndAnEverywhereDecisionMatch_ShouldGiveThePointToTheAlertDecision),
            ("Key_WhenTheAlertHasAnObject_ShouldJoinBlockCheckAndObject", Key_WhenTheAlertHasAnObject_ShouldJoinBlockCheckAndObject),
            ("Apply_WhenTheAlertHasDisappeared_ShouldKeepTheDecisionListedWithoutPoint", Apply_WhenTheAlertHasDisappeared_ShouldKeepTheDecisionListedWithoutPoint),
            ("Apply_WhenItemsDisappear_ShouldKeepTheDecision", Apply_WhenItemsDisappear_ShouldKeepTheDecision),
            ("Apply_WhenTheTitleFiguresChange_ShouldStillMatchByKey", Apply_WhenTheTitleFiguresChange_ShouldStillMatchByKey),
            ("Apply_WhenAPointHasNoKey_ShouldNeverIgnoreIt", Apply_WhenAPointHasNoKey_ShouldNeverIgnoreIt),
            ("Apply_WhenTheAlertBecomesLessSevere_ShouldKeepItIgnored", Apply_WhenTheAlertBecomesLessSevere_ShouldKeepItIgnored),
            ("Apply_WhenAnAlertIsMarkedFixed_ShouldHideItUntilTheNextCheckOfItsBlock", Apply_WhenAnAlertIsMarkedFixed_ShouldHideItUntilTheNextCheckOfItsBlock));

        void Apply_WhenAnAlertIsMarkedFixed_ShouldHideItUntilTheNextCheckOfItsBlock()
        {
            // "Resolved" with an optional comment; the alert comes back if the problem is still there at the next check.
            var ram = Ram("pve1");
            var fixedOne = Decision(ram.Key) with { Reason = HealthIgnoreReason.Resolved, CreatedAt = _Now };
            var before = Section(ram) with { StartedAt = _Now.AddMinutes(-5) };

            var waiting = HealthAlertRules.Apply([before], [fixedOne], _Now);
            var gone = HealthAlertRules.Apply([Section() with { StartedAt = _Now.AddMinutes(1) }], [fixedOne], _Now);
            var back = HealthAlertRules.Apply([Section(ram) with { StartedAt = _Now.AddMinutes(1) }], [fixedOne], _Now);
            var unread = HealthAlertRules.Apply([Section(ram) with { StartedAt = _Now.AddMinutes(1), Error = "injoignable" }], [fixedOne], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(waiting.Closures, Is.Empty, "pas encore revérifié : la décision tient");
                Assert.That(waiting.Sections.Single().Findings, Is.Empty, "l'alerte sort des compteurs");
                Assert.That(gone.Closures.Single().End, Is.EqualTo(HealthDecisionEnd.Resolved), "alerte disparue : réglée");
                Assert.That(back.Closures.Single().End, Is.EqualTo(HealthDecisionEnd.Expired), "encore là : elle revient");
                Assert.That(back.Closures.Single().Note, Is.EqualTo("toujours là à la vérification suivante"));
                Assert.That(back.Sections.Single().Findings, Has.Count.EqualTo(1), "elle compte de nouveau");
                Assert.That(unread.Closures, Is.Empty, "bloc illisible : rien n'est conclu");
                Assert.That(HealthAlertRules.DecisionUntil(fixedOne), Is.EqualTo("jusqu'à la vérification suivante"));
                Assert.That(HealthAlertRules.ReasonLabel(HealthIgnoreReason.Resolved), Is.EqualTo("Réglé"));
            });
        }

        void CephIgnored_WhenARuleHidesCephAlerts_ShouldKeepTheActiveOnesOfThisDatacenterAndEverywhere()
        {
            // The Ceph page says "To watch" when Health is silent; it must say why, and where the rule is.
            HealthDecisionDto Rule(long id, string check, HealthIgnoreScope scope, string? section, DateTimeOffset? ended = null) => new()
            {
                Id = id, Check = check, Scope = scope, SectionId = section, Category = "Ceph", Title = "t", CreatedBy = "admin", CreatedAt = _Now, EndedAt = ended
            };

            var rules = HealthAlertRules.CephIgnored([
                Rule(1, "ceph.bluestore_slow_op_alert", HealthIgnoreScope.Check, null),
                Rule(2, "ceph-slow-osd", HealthIgnoreScope.Alert, "dc-1"),
                Rule(3, "ceph-slow-osd", HealthIgnoreScope.Alert, "dc-2"),
                Rule(4, "node-ram", HealthIgnoreScope.Check, null),
                Rule(5, "ceph.osd_down", HealthIgnoreScope.Check, null, _Now)
            ], "dc-1");

            Assert.Multiple(() =>
            {
                Assert.That(rules.Select(r => r.Id), Is.EquivalentTo(new long[] { 1, 2 }), "ni l'autre datacenter, ni une autre famille, ni une règle finie");
                Assert.That(HealthAlertRules.IgnoredSince(rules[0]), Does.StartWith("Alerte ignorée depuis le 07/10/2026").And.EndWith(", par admin"));
                Assert.That(HealthAlertRules.IgnoredOnCeph(rules[0]), Does.StartWith("Ignorée dans la Santé de ").And.Contain(" depuis le 07/10/2026").And.EndWith("Ceph la signale toujours"));
                Assert.That(HealthAlertRules.IgnoredOnCeph(rules[0], false), Does.EndWith("Ceph ne la signale pas en ce moment"), "Ceph sain, la règle ne dit pas qu'il signale encore");
                Assert.That(HealthAlertRules.CephReports("ceph-status", [], 0), Is.False);
                Assert.That(HealthAlertRules.CephReports("ceph.osd_down", ["OSD_DOWN"], 0), Is.True);
                Assert.That(HealthAlertRules.CephReports("ceph.osd_down", ["PG_DEGRADED"], 0), Is.False);
                Assert.That(HealthAlertRules.CephReports("ceph-noout", [], 1), Is.True);
                Assert.That(HealthAlertRules.CephReports("ceph-noout", ["OSD_DOWN"], 0), Is.False);
                Assert.That(HealthAlertRules.RuleLink(7), Is.EqualTo("/health?rule=7"));
                Assert.That(HealthAlertRules.IsCephCheckIgnored(rules, "BLUESTORE_SLOW_OP_ALERT"), Is.True, "l'alerte ignorée n'est pas comptée comme active");
                Assert.That(HealthAlertRules.IsCephCheckIgnored(rules, "OSD_DOWN"), Is.False);
            });
        }

        void Apply_WhenTheRamPromiseListsOtherVms_ShouldKeepTheDecisionUntilTheCauseIsGone()
        {
            // "Promised RAM": its pills are the largest VMs of the moment, not the cause; another VM joining them raises nothing.
            var promise = Finding(RamAssignedRules.HealthCheck, "pve1", ["sql-01", "web-01"]);
            var decision = Decision(promise.Key) with { Check = RamAssignedRules.HealthCheck, Items = ["sql-01", "app-02"] };

            var kept = HealthAlertRules.Apply([Section(promise)], [decision], _Now);
            var gone = HealthAlertRules.Apply([Section()], [decision], _Now);
            var unread = HealthAlertRules.Apply([Section() with { Error = "injoignable" }], [decision], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(kept.Closures, Is.Empty, "une VM de plus dans la liste : la décision tient");
                Assert.That(kept.Sections.Single().Findings, Is.Empty);
                Assert.That(gone.Closures.Single().End, Is.EqualTo(HealthDecisionEnd.Resolved), "RAM promise revenue sous le seuil : la décision prend fin");
                Assert.That(unread.Closures, Is.Empty, "bloc illisible : rien n'est conclu");
            });
        }

        void Apply_WhenACheckIsIgnoredEverywhere_ShouldCoverEveryObjectOfEveryBlockUntilOneWorsens()
        {
            var everywhere = Decision(null) with { Scope = HealthIgnoreScope.Check, SectionId = null, Items = [] };
            var other = new HealthSectionDto { Id = "dc-2", Name = "Lyon", Findings = [Ram("pve9", "dc-2")] };

            var quiet = HealthAlertRules.Apply([Section(Ram("pve1"), Ram("pve2")), other], [everywhere], _Now);
            var worse = HealthAlertRules.Apply([Section(Ram("pve1"), Ram("pve2") with { Severity = HealthSeverity.Critical }), other], [everywhere], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(quiet.Sections.SelectMany(s => s.Findings), Is.Empty, "nouvel objet, autre bloc : couverts aussi");
                Assert.That(quiet.Ignored.Single().Findings, Has.Count.EqualTo(3));
                Assert.That(worse.Closures.Single().End, Is.EqualTo(HealthDecisionEnd.Aggravated));
                Assert.That(worse.Sections.SelectMany(s => s.Findings).ToList(), Has.Count.EqualTo(3), "levée : toutes les alertes du type reviennent");
            });
        }

        void Apply_WhenAnAlertIsIgnored_ShouldTakeItOutOfItsBlockAndListItWithItsDecision()
        {
            var outcome = HealthAlertRules.Apply([Section(Ram("pve1"), Ram("pve2"))], [Decision(Key("pve1"))], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Sections.Single().Findings.Select(f => f.Subject), Is.EqualTo(new[] { "pve2" }));
                Assert.That(outcome.Sections.Single().Warnings, Is.EqualTo(1), "les compteurs du bloc suivent");
                Assert.That(outcome.Ignored.Single().Findings.Single().Subject, Is.EqualTo("pve1"));
                Assert.That(outcome.Closures, Is.Empty);
            });
        }

        void IgnoredNote_WhenAPraRiskIsAccepted_ShouldNotCallItMissingFromTheLastResult()
        {
            // An accepted DR risk is never a Health alert, it was reported as "missing from the last result".
            HealthDecisionDto Decision(string check) => new() { Check = check, Category = "PRA", Title = "VM 101", CreatedBy = "a@x.example" };

            Assert.Multiple(() =>
            {
                Assert.That(HealthAlertRules.IgnoredNote(Decision(PraView.Check), 0), Is.EqualTo("vaut pour la Capacité en cas de panne"));
                Assert.That(HealthAlertRules.IgnoredNote(Decision("node-ram"), 0), Is.EqualTo("absente du dernier résultat"));
                Assert.That(HealthAlertRules.IgnoredNote(Decision("node-ram"), 1), Is.Null);
            });
        }

        void Apply_WhenANewItemIsConcerned_ShouldLiftAnAlertDecisionAndNameTheNewItem()
        {
            var backups = Finding("backups-missing", null, ["vm-a (101)", "vm-b (102)", "vm-c (103)"]);
            var decision = Decision(HealthAlertRules.Key("dc-1", "backups-missing", null)) with { Check = "backups-missing", Items = ["vm-a (101)", "vm-b (102)"] };

            var outcome = HealthAlertRules.Apply([Section(backups)], [decision], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Closures.Single().End, Is.EqualTo(HealthDecisionEnd.Aggravated));
                Assert.That(outcome.Closures.Single().Note, Does.Contain("vm-c (103)"));
            });
        }

        void Until_ShouldSayTheDateOrUntilFurtherNotice()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthAlertRules.Until(null), Is.EqualTo("jusqu'à nouvel ordre"));
                Assert.That(HealthAlertRules.Until(_Now), Does.StartWith("jusqu'au "));
                Assert.That(HealthAlertRules.ExpiresAt(_Now, 7), Is.EqualTo(_Now.AddDays(7)));
                Assert.That(HealthAlertRules.ExpiresAt(_Now, null), Is.Null);
                // The age of a rule, and "Review" for an endless rule at least 14 days old.
                var old = new HealthDecisionDto { Check = "c", Category = "Ceph", Title = "t", CreatedBy = "a", CreatedAt = _Now.AddDays(-18) };
                Assert.That(HealthAlertRules.Age(old, _Now), Is.EqualTo("18 jours"));
                Assert.That(HealthAlertRules.NeedsReview(old, _Now), Is.True);
                Assert.That(HealthAlertRules.NeedsReview(old with { ExpiresAt = _Now.AddDays(1) }, _Now), Is.False, "date de fin donnée");
                Assert.That(HealthAlertRules.NeedsReview(old with { CreatedAt = _Now.AddDays(-3) }, _Now), Is.False, "règle récente");
            });
        }

        void Apply_WhenTheDecisionIsDue_ShouldEndItAsExpiredAndCountTheAlertAgain()
        {
            var outcome = HealthAlertRules.Apply([Section(Ram("pve1"))], [Decision(Key("pve1")) with { ExpiresAt = _Now }], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Sections.Single().Findings, Has.Count.EqualTo(1));
                Assert.That(outcome.Closures.Single().End, Is.EqualTo(HealthDecisionEnd.Expired));
                Assert.That(outcome.Ignored, Is.Empty);
            });
        }

        void Apply_WhenTheAlertBecomesMoreSevere_ShouldLiftTheDecisionWithTheReason()
        {
            var outcome = HealthAlertRules.Apply([Section(Ram("pve1") with { Severity = HealthSeverity.Critical })], [Decision(Key("pve1"))], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Sections.Single().Critical, Is.EqualTo(1));
                Assert.That(outcome.Closures.Single().End, Is.EqualTo(HealthDecisionEnd.Aggravated));
                Assert.That(outcome.Closures.Single().Note, Does.Contain("avertissement → critique"));
            });
        }

        void Apply_WhenTheDecisionIsNotDueYetOrUntilFurtherNotice_ShouldKeepIt()
        {
            var outcome = HealthAlertRules.Apply([Section(Ram("pve1"), Ram("pve2"))],
                [Decision(Key("pve1")) with { ExpiresAt = _Now.AddSeconds(1) }, Decision(Key("pve2"), id: 2) with { ExpiresAt = null }], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Sections.Single().Findings, Is.Empty);
                Assert.That(outcome.Closures, Is.Empty);
            });
        }

        void Apply_WhenAnAlertDecisionAndAnEverywhereDecisionMatch_ShouldGiveThePointToTheAlertDecision()
        {
            var everywhere = Decision(null, id: 2) with { Scope = HealthIgnoreScope.Check, SectionId = null, Items = [] };

            var outcome = HealthAlertRules.Apply([Section(Ram("pve1"))], [everywhere, Decision(Key("pve1"))], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Ignored.Single(i => i.Decision.Id == 1).Findings, Has.Count.EqualTo(1));
                Assert.That(outcome.Ignored.Single(i => i.Decision.Id == 2).Findings, Is.Empty);
            });
        }

        void Key_WhenTheAlertHasAnObject_ShouldJoinBlockCheckAndObject()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthAlertRules.Key("dc-1", "node-ram", "pve1"), Is.EqualTo("dc-1/node-ram/pve1"));
                Assert.That(HealthAlertRules.Key("dc-1", "dc-quorum", null), Is.EqualTo("dc-1/dc-quorum"), "sans objet : tout le bloc");
                Assert.That(HealthAlertRules.Key("dc-1", "x", new string('a', 600)), Has.Length.EqualTo(HealthAlertRules.MaxKeyLength));
            });
        }

        void Apply_WhenTheAlertHasDisappeared_ShouldKeepTheDecisionListedWithoutPoint()
        {
            var outcome = HealthAlertRules.Apply([Section()], [Decision(Key("pve1"))], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(outcome.Ignored.Single().Findings, Is.Empty);
                Assert.That(outcome.Closures, Is.Empty);
            });
        }

        void Apply_WhenItemsDisappear_ShouldKeepTheDecision()
        {
            var backups = Finding("backups-missing", null, ["vm-a (101)"]);
            var decision = Decision(HealthAlertRules.Key("dc-1", "backups-missing", null)) with { Check = "backups-missing", Items = ["vm-a (101)", "vm-b (102)"] };

            var outcome = HealthAlertRules.Apply([Section(backups)], [decision], _Now);

            Assert.That(outcome.Closures, Is.Empty);
        }

        void Apply_WhenTheTitleFiguresChange_ShouldStillMatchByKey()
        {
            var finding = Ram("pve1") with { Title = "pve1 : RAM à 97,2 %" };

            var outcome = HealthAlertRules.Apply([Section(finding)], [Decision(Key("pve1")) with { Title = "pve1 : RAM à 85,0 %" }], _Now);

            Assert.That(outcome.Sections.Single().Findings, Is.Empty);
        }

        void Apply_WhenAPointHasNoKey_ShouldNeverIgnoreIt()
        {
            var legacy = new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Nœud", Title = "pve1 : RAM à 85 %" };

            var outcome = HealthAlertRules.Apply([Section(legacy)], [Decision(null) with { Scope = HealthIgnoreScope.Check }], _Now);

            Assert.That(outcome.Sections.Single().Findings, Has.Count.EqualTo(1));
        }

        void Apply_WhenTheAlertBecomesLessSevere_ShouldKeepItIgnored()
        {
            var outcome = HealthAlertRules.Apply([Section(Ram("pve1") with { Severity = HealthSeverity.Info })], [Decision(Key("pve1"))], _Now);

            Assert.That(outcome.Sections.Single().Findings, Is.Empty);
        }
    }

    private static string Key(string node, string section = "dc-1") => HealthAlertRules.Key(section, "node-ram", node);

    private static HealthFindingDto Ram(string node, string section = "dc-1") => Finding("node-ram", node, ["VM de " + node], section);

    private static HealthFindingDto Finding(string check, string? subject, string[] items, string section = "dc-1") => new()
    {
        Severity = HealthSeverity.Warning, Category = "Nœud", Title = $"{subject} : {check}", Check = check, Subject = subject,
        Key = HealthAlertRules.Key(section, check, subject), Items = items.Select(i => new HealthItemDto { Label = i }).ToList()
    };

    private static HealthSectionDto Section(params HealthFindingDto[] findings) => new() { Id = "dc-1", Name = "Paris", Findings = findings };

    private static HealthDecisionDto Decision(string? key, long id = 1) => new()
    {
        Id = id, Scope = HealthIgnoreScope.Alert, Check = "node-ram", Key = key, SectionId = "dc-1", Category = "Nœud", Title = "RAM",
        Severity = HealthSeverity.Warning, Items = key is null ? [] : ["VM de " + key.Split('/')[^1]], Reason = HealthIgnoreReason.Planned,
        CreatedBy = "amartin", CreatedAt = _Now.AddDays(-id)
    };

    [Test]
    public void SeenBy_WhenARestrictedAccountReadsAnEverywhereDecision_ShouldReadTheFamilyNotTheAlertTitle()
    {
        var everywhere = new HealthDecisionDto { Check = "disk", Category = "Disques", Title = "Disque plein sur pve9", CreatedBy = "a@x.example", Scope = HealthIgnoreScope.Check };
        var here = everywhere with { Scope = HealthIgnoreScope.Alert };

        Assert.Multiple(() =>
        {
            Assert.That(HealthAlertRules.SeenBy(everywhere, everything: false).Title, Is.EqualTo("Disques"));
            Assert.That(HealthAlertRules.SeenBy(everywhere, everything: true).Title, Is.EqualTo("Disque plein sur pve9"));
            Assert.That(HealthAlertRules.SeenBy(here, everything: false).Title, Is.EqualTo("Disque plein sur pve9"), "décision d'un datacenter qu'il voit");
        });
    }
}
