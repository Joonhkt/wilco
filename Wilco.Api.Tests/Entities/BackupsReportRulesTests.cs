using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Reports › Backups: coverage, grid, written volume, late VMs, largest backups, rights filter.</summary>
[TestFixture]
public sealed class BackupsReportRulesTests
{
    private static readonly DateTimeOffset _Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static GuestSummary Guest(int vmId, string name, string dc = "paris", bool template = false, string status = "running", params string[] tags) =>
        new()
        {
            DatacenterId = dc, DatacenterName = dc == "paris" ? "Paris" : "Cobalt", VmId = vmId, Name = name, Node = "pve1", IsTemplate = template, Status = status,
            Tags = tags
        };

    private static BackupPlannerJobDto Job(string id, string? comment, params int[] vmIds) => new()
    {
        DatacenterId = "paris",
        Job = new BackupJobDto { Id = id, Comment = comment, Selection = BackupSelection.VmIds, VmIds = vmIds, Storage = "pbs", Schedule = "21:00" }
    };

    private static BackupRunDto Run(string jobId, DateTimeOffset at, bool ok = true, bool missed = false, string? status = null, long? bytes = null) => new()
    {
        DatacenterId = "paris", JobId = jobId, ScheduledAt = at, Start = at, End = missed ? null : at.AddMinutes(30), Ok = ok && !missed, Missed = missed,
        Status = status, Bytes = bytes, Tasks = missed ? [] : [new BackupRunTaskDto("pve1", $"UPID:pve1:{at.ToUnixTimeSeconds():X8}:vzdump", at)]
    };

    private static BackupCopyDto Copy(int vmId, DateTimeOffset at, long? size = 100, string dc = "paris") => new(dc, vmId, at, size, "pbs");

    private static BackupsReportInput Input() => new()
    {
        ReadAt = _Now,
        Datacenters = [new ReportPlaceDto("paris", "Paris", false), new ReportPlaceDto("cob", "Cobalt", false)],
        Guests =
        [
            Guest(101, "sql-paris"), Guest(102, "gitlab"), Guest(103, "vm-windows"), Guest(900, "modele", template: true), Guest(950, "pbs-paris"),
            Guest(201, "cl-devssh-1", "cob")
        ],
        Copies =
        [
            Copy(101, _Now.AddDays(-3), 400), Copy(101, _Now.AddDays(-31), 340), Copy(102, _Now.AddHours(-5), 286), Copy(102, _Now.AddDays(-30), 280),
            Copy(201, _Now.AddHours(-30), 50, "cob")
        ],
        Jobs = [Job("backup-438fe994-36a5", "Nocturne", 101, 102)],
        Runs =
        [
            Run("backup-438fe994-36a5", _Now.AddDays(-1).AddHours(9), ok: false, bytes: 5_000), Run("backup-438fe994-36a5", _Now.AddDays(-2).AddHours(9), bytes: 7_000),
            Run("backup-438fe994-36a5", _Now.AddDays(-3).AddHours(9), missed: true)
        ],
        PbsNames = ["PBS-Paris"]
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Build_WhenGuestsAreTaggedLabo_ShouldKeepThemOutOfTheRatesAndListThemApart", Build_WhenGuestsAreTaggedLabo_ShouldKeepThemOutOfTheRatesAndListThemApart),
            ("Build_WhenAPbsSyncFailedThisWeek_ShouldCountItAndAddAPbsRow", Build_WhenAPbsSyncFailedThisWeek_ShouldCountItAndAddAPbsRow),
            ("Build_WhenAStoppedTaggedOrTestGuestIsInNoJob_ShouldNotCountItLikeItsSheet", Build_WhenAStoppedTaggedOrTestGuestIsInNoJob_ShouldNotCountItLikeItsSheet),
            ("WithEnvironments_WhenTwoDatacentersShareAVmId_ShouldAttachTheOwnerOfTheRightOne", WithEnvironments_WhenTwoDatacentersShareAVmId_ShouldAttachTheOwnerOfTheRightOne),
            ("Build_WhenRunsHappenedThisWeek_ShouldFillTheCheckerboardWithWorstStatePerDay", Build_WhenRunsHappenedThisWeek_ShouldFillTheCheckerboardWithWorstStatePerDay),
            ("Since_ShouldSayTonightTodayYesterdayOrDays", Since_ShouldSayTonightTodayYesterdayOrDays),
            ("Filter_WhenCallerReadsOneDatacenterAndNoPbs_ShouldKeepItsDataOnly", Filter_WhenCallerReadsOneDatacenterAndNoPbs_ShouldKeepItsDataOnly),
            ("ShareLevel_ShouldFollowTheTwoSettings", ShareLevel_ShouldFollowTheTwoSettings),
            ("Build_WhenAPbsJobRanWithWarnings_ShouldNotCountItAsSuccessful", Build_WhenAPbsJobRanWithWarnings_ShouldNotCountItAsSuccessful),
            ("Build_WhenGuestsAreBackedUpOrNot_ShouldCountProtectedLateAndUncoveredWithoutTemplatesNorPbs", Build_WhenGuestsAreBackedUpOrNot_ShouldCountProtectedLateAndUncoveredWithoutTemplatesNorPbs),
            ("Filter_WhenSomeReadsFailed_ShouldNameOnlyVisibleDatacentersAndPbsToWhoSeesThem", Filter_WhenSomeReadsFailed_ShouldNameOnlyVisibleDatacentersAndPbsToWhoSeesThem),
            ("Result_WhenMailRecordedAWarning_ShouldPreferItOverThePlannerOutcome", Result_WhenMailRecordedAWarning_ShouldPreferItOverThePlannerOutcome),
            ("Since_WhenZoneDiffersFromTheMachine_ShouldReadTheHourInThatZone", Since_WhenZoneDiffersFromTheMachine_ShouldReadTheHourInThatZone),
            ("Build_WhenRunsWroteBytes_ShouldSumThemPerDayOverTheHistory", Build_WhenRunsWroteBytes_ShouldSumThemPerDayOverTheHistory),
            ("DaysToFull_WhenPbsEstimatesAFullDate_ShouldGiveWholeDays", DaysToFull_WhenPbsEstimatesAFullDate_ShouldGiveWholeDays),
            ("Build_WhenTheJobsOfADatacenterAreUnreadable_ShouldNotCallItsGuestsUncovered", Build_WhenTheJobsOfADatacenterAreUnreadable_ShouldNotCallItsGuestsUncovered),
            ("Build_WhenTodaysRunIsStillAhead_ShouldMarkTheCellPlannedAtItsTime", Build_WhenTodaysRunIsStillAhead_ShouldMarkTheCellPlannedAtItsTime),
            ("Shares_WhenNothingIsCountedOrRun_ShouldBeUnknownRatherThanAGreenHundredPercent", Shares_WhenNothingIsCountedOrRun_ShouldBeUnknownRatherThanAGreenHundredPercent),
            ("Build_WhenTheGuestIsInAWeeklyAllJobAndAFailingNightlyOne_ShouldNameTheFailingOne", Build_WhenTheGuestIsInAWeeklyAllJobAndAFailingNightlyOne_ShouldNameTheFailingOne),
            ("Build_WhenCopiesHaveSizes_ShouldListBiggestWithGrowthOverThirtyDays", Build_WhenCopiesHaveSizes_ShouldListBiggestWithGrowthOverThirtyDays),
            ("Growth_WhenNoCopyIsAWeekOld_ShouldCompareWithTheOldestOneAndGiveItsDate", Growth_WhenNoCopyIsAWeekOld_ShouldCompareWithTheOldestOneAndGiveItsDate),
            ("Late_WhenAGuestIsTaggedLabo_ShouldLeaveItOutOfTheDatacenterBlockToo", Late_WhenAGuestIsTaggedLabo_ShouldLeaveItOutOfTheDatacenterBlockToo),
            ("Late_WhenAStoppedGuestIsInNoJob_ShouldLeaveItOutOfTheDatacenterBlockToo", Late_WhenAStoppedGuestIsInNoJob_ShouldLeaveItOutOfTheDatacenterBlockToo),
            ("Build_WhenHistoryIsShorterThanTwoWeeks_ShouldNotCompareWithThePreviousWeek", Build_WhenHistoryIsShorterThanTwoWeeks_ShouldNotCompareWithThePreviousWeek),
            ("Filter_WhenTheCallerDoesNotSeeThePbs_ShouldDropItsJobs", Filter_WhenTheCallerDoesNotSeeThePbs_ShouldDropItsJobs),
            ("Build_WhenNoGuestIsTaggedLabo_ShouldHaveNoLaboGroup", Build_WhenNoGuestIsTaggedLabo_ShouldHaveNoLaboGroup),
            ("LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes (3, 3)", () => LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes(3, 3)),
            ("LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes (0.2, 1)", () => LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes(0.2, 1)),
            ("LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes (-0.4, 0)", () => LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes(-0.4, 0)),
            ("LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes (-3.5, -3)", () => LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes(-3.5, -3)),
            ("GrowthFlagged_ShouldFollowTheSetting (0.1, 10, true)", () => GrowthFlagged_ShouldFollowTheSetting(0.1, 10, true)),
            ("GrowthFlagged_ShouldFollowTheSetting (0.09, 10, false)", () => GrowthFlagged_ShouldFollowTheSetting(0.09, 10, false)),
            ("GrowthFlagged_ShouldFollowTheSetting (0.15, 20, false)", () => GrowthFlagged_ShouldFollowTheSetting(0.15, 20, false)),
            ("GrowthFlagged_ShouldFollowTheSetting (0.25, 20, true)", () => GrowthFlagged_ShouldFollowTheSetting(0.25, 20, true)),
            ("GrowthFlagged_ShouldFollowTheSetting (null, 10, false)", () => GrowthFlagged_ShouldFollowTheSetting(null, 10, false)),
            ("LaboDaysLeft_WhenTheEnvironmentIsUnknown_ShouldBeNull", LaboDaysLeft_WhenTheEnvironmentIsUnknown_ShouldBeNull));

        void Build_WhenGuestsAreTaggedLabo_ShouldKeepThemOutOfTheRatesAndListThemApart()
        {
            // The rate without the Lab, "and N from the Lab, apart", grey group of the VMs tagged "labo" (like Health).
            var input = Input() with
            {
                Guests = [.. Input().Guests, Guest(301, "ab-debug-2", tags: "labo"), Guest(300, "de-recette-1", tags: "Labo"), Guest(302, "labo-modele", template: true, tags: "labo"),
                    Guest(303, "labo-arretee", status: "stopped", tags: "labo")],
                Jobs = [Job("backup-438fe994-36a5", "Nocturne", 101, 102, 300, 301)],
                Copies = [.. Input().Copies, Copy(300, _Now.AddHours(-2))]
            };

            var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 30);

            Assert.Multiple(() =>
            {
                Assert.That(report.Guests, Is.EqualTo(4), "les VM du Labo ne comptent pas, même prises par une sauvegarde");
                Assert.That((report.Protected, report.Late, report.Uncovered), Is.EqualTo((1, 1, 2)));
                Assert.That(report.LateGuests.Select(l => l.Name), Does.Not.Contain("ab-debug-2").And.Not.Contain("de-recette-1"));
                Assert.That(report.Labo.Select(l => l.Name), Is.EqualTo(new[] { "ab-debug-2", "de-recette-1", "labo-arretee" }), "par nom, sans le modèle, arrêtée comprise");
                Assert.That(report.Labo[1].LastBackup, Is.EqualTo(_Now.AddHours(-2)));
                Assert.That(report.Labo[0].LastBackup, Is.Null, "jamais sauvegardée");
                Assert.That(BackupsReportRules.ProtectedShare(report), Is.EqualTo(0.25), "1 sur 4, le Labo à part");
            });
        }

        void Build_WhenAPbsSyncFailedThisWeek_ShouldCountItAndAddAPbsRow()
        {
            var input = Input() with
            {
                PbsJobs =
                [
                    new BackupPbsJobRunDto("pbs1", "PBS Paris", "sync", "s-offsite", _Now.AddDays(-1), true),
                    new BackupPbsJobRunDto("pbs1", "PBS Paris", "verify", "v-daily", _Now.AddDays(-1).AddHours(2), false),
                    new BackupPbsJobRunDto("pbs1", "PBS Paris", "verify", "v-old", _Now.AddDays(-20), false)
                ]
            };

            var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 30);
            var row = report.Jobs.Single(j => j.Pbs);

            Assert.Multiple(() =>
            {
                Assert.That((report.RunsOk, report.RunsTotal), Is.EqualTo((2, 5)), "le sync en échec compte, la vérification d'il y a 20 jours non");
                Assert.That((row.DatacenterId, row.Name), Is.EqualTo(("pbs1", Messages.BackupsReport_PbsJobsRow)));
                Assert.That(row.Cells[^2].State, Is.EqualTo(BackupDayState.Failed), "un échec l'emporte sur la vérification réussie du même jour");
                Assert.That(row.Cells[^2].Link, Does.StartWith("/pbs/"));
                Assert.That(row.Cells[^1].State, Is.EqualTo(BackupDayState.None));
            });
        }

        void Build_WhenAStoppedTaggedOrTestGuestIsInNoJob_ShouldNotCountItLikeItsSheet()
        {
            // VM page and datacenter block: stopped, tagged "nobackup" or test, in none → grey, without alarm; here neither.
            var input = Input() with
            {
                Guests =
                [
                    .. Input().Guests, Guest(104, "old-crm", status: "stopped"), Guest(105, "jetable", tags: "nobackup"), Guest(106, "eval-essai"),
                    Guest(107, "archive", status: "stopped")
                ],
                Jobs = [Job("backup-438fe994-36a5", "Nocturne", 101, 102, 107)],
                SkippedPrefixes = ["eval-"]
            };

            var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 30);

            Assert.Multiple(() =>
            {
                Assert.That(report.Guests, Is.EqualTo(5), "les 4 d'avant et archive, arrêtée mais prise par Nocturne");
                Assert.That((report.Protected, report.Late, report.Uncovered), Is.EqualTo((1, 2, 2)), "archive en retard, rien de plus « dans aucune »");
                Assert.That(report.LateGuests.Select(l => l.Name), Does.Not.Contain("old-crm").And.Not.Contain("jetable").And.Not.Contain("eval-essai"));
            });
        }

        void WithEnvironments_WhenTwoDatacentersShareAVmId_ShouldAttachTheOwnerOfTheRightOne()
        {
            var guests = new[]
            {
                new BackupLaboGuestDto { DatacenterId = "a", DatacenterName = "A", VmId = 100, Name = "vm-a" },
                new BackupLaboGuestDto { DatacenterId = "b", DatacenterName = "B", VmId = 100, Name = "vm-b" }
            };
            var environments = new[]
            {
                new LaboEnvironmentDto { Id = "e1", Name = "e1", DatacenterId = "b", OwnerName = "Alice", Vms = [new LaboVmDto { VmId = 100 }] }
            };

            var result = BackupsReportRules.WithEnvironments(guests, environments);

            Assert.Multiple(() =>
            {
                Assert.That(result[0].Owner, Is.Null, "la VM 100 du datacenter A n'est pas celle de l'environnement");
                Assert.That(result[1].Owner, Is.EqualTo("Alice"));
            });
        }

        void Build_WhenRunsHappenedThisWeek_ShouldFillTheCheckerboardWithWorstStatePerDay()
        {
            var report = BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 5, 30);
            var row = report.Jobs.Single();

            Assert.Multiple(() =>
            {
                Assert.That(report.Days, Has.Count.EqualTo(7));
                Assert.That(report.Days[^1], Is.EqualTo(DateOnly.FromDateTime(_Now.UtcDateTime)), "aujourd'hui en dernier");
                Assert.That((row.Name, row.Guests), Is.EqualTo(("Nocturne", 2)));
                Assert.That(row.Cells.Select(c => c.State).TakeLast(4), Is.EqualTo(new[]
                {
                    BackupDayState.Failed, BackupDayState.Ok, BackupDayState.Failed, BackupDayState.Planned
                }), "non lancé et échec en rouge, réussi en vert, aujourd'hui prévu à 21:00");
                Assert.That(row.Cells[^2].Link, Does.StartWith("/tools/backup-planner/run?dc=paris&job=backup-438fe994-36a5"), "un clic ouvre la page du passage");
                Assert.That((report.RunsOk, report.RunsTotal), Is.EqualTo((1, 3)));
            });
        }

        void Since_ShouldSayTonightTodayYesterdayOrDays()
        {
            DateTimeOffset Local(int day, int hour)
            {
                var local = new DateTime(2026, 10, day, hour, 0, 0, DateTimeKind.Unspecified);
                return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
            }

            var now = Local(23, 10);
            Assert.Multiple(() =>
            {
                Assert.That(BackupsReportRules.Since(Local(23, 2), now, TimeZoneInfo.Local), Is.EqualTo("cette nuit"));
                Assert.That(BackupsReportRules.Since(Local(23, 9), now, TimeZoneInfo.Local), Is.EqualTo("aujourd'hui"));
                Assert.That(BackupsReportRules.Since(Local(22, 6), now, TimeZoneInfo.Local), Is.EqualTo("hier"));
                Assert.That(BackupsReportRules.Since(Local(19, 10), now, TimeZoneInfo.Local), Is.EqualTo("il y a 4 j"));
            });
        }

        void Filter_WhenCallerReadsOneDatacenterAndNoPbs_ShouldKeepItsDataOnly()
        {
            var input = Input() with
            {
                Datastores = [new BackupDatastoreDto { ServerId = "pbs1", ServerName = "pbs1", Store = "prod", Used = 86, Total = 100 }]
            };

            var visible = BackupsReportRules.Filter(input, id => id == "cob", readsPbs: false);
            var limited = BackupsReportRules.Filter(input, _ => false, readsPbs: false, g => g.VmId == 102);

            Assert.Multiple(() =>
            {
                Assert.That(visible.Guests.Select(g => g.Name), Is.EqualTo(new[] { "cl-devssh-1" }));
                Assert.That(limited.Guests.Select(g => g.Name), Is.EqualTo(new[] { "gitlab" }), "compte limité : ses VM");
                Assert.That(limited.Datacenters.Select(d => d.Id), Is.EqualTo(new[] { "paris" }));
                Assert.That(limited.Copies.All(c => c.VmId == 102) && limited.Jobs.Count == 0, Is.True, "ses copies, aucun job du datacenter");
                Assert.That(visible.Jobs, Is.Empty);
                Assert.That(visible.Runs, Is.Empty);
                var report = BackupsReportRules.Build(limited with { Guests = [limited.Guests[0] with { Status = "stopped" }] }, _Now, TimeZoneInfo.Utc, 24, 5, 30);
                Assert.That(report.Guests, Is.EqualTo(1), "sa VM arrêtée, prise par un job du datacenter qu'elle ne lit pas : comptée");
                Assert.That(report.Jobs, Is.Empty, "le job lui-même n'est pas montré");
                Assert.That(visible.Datastores, Is.Empty, "les datastores PBS : à qui voit tous les PBS");
            });
        }

        void ShareLevel_ShouldFollowTheTwoSettings()
        {
            var fautes = new List<string>();
            foreach (var (share, ok, warning, level) in ShareLevel_ShouldFollowTheTwoSettingsCases)
            {
                try { Check(share, ok, warning, level); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({share}, {ok}, {warning}, {level}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(double share, long ok, long warning, string level)
            {
                Assert.That(BackupsReportRules.ShareLevel(share, ok, warning), Is.EqualTo(level));
            }
        }

        void Build_WhenAPbsJobRanWithWarnings_ShouldNotCountItAsSuccessful()
        {
            var input = Input() with
            {
                PbsJobs =
                [
                    new BackupPbsJobRunDto("pbs1", "PBS Paris", "verify", "v-daily", _Now.AddDays(-1), false),
                    new BackupPbsJobRunDto("pbs1", "PBS Paris", "sync", "s-offsite", _Now.AddDays(-2), false, true)
                ]
            };

            var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 30);
            var withoutPbs = BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 5, 30);

            Assert.That((report.RunsOk, report.RunsTotal), Is.EqualTo((withoutPbs.RunsOk + 1, withoutPbs.RunsTotal + 2)), "l'avertissement compte comme passage, pas comme réussi");
        }

        void Build_WhenGuestsAreBackedUpOrNot_ShouldCountProtectedLateAndUncoveredWithoutTemplatesNorPbs()
        {
            var report = BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 5, 30);

            Assert.Multiple(() =>
            {
                Assert.That(report.Guests, Is.EqualTo(4), "le modèle et la VM du PBS ne sont pas comptés");
                Assert.That((report.Protected, report.Late, report.Uncovered), Is.EqualTo((1, 1, 2)), "gitlab protégée ; sql-paris en retard ; vm-windows et cl-devssh-1 hors sauvegarde");
                Assert.That(report.LateGuests.Select(l => l.Name), Is.EqualTo(new[] { "vm-windows", "sql-paris", "cl-devssh-1" }), "jamais sauvegardée d'abord, puis la plus ancienne");
                Assert.That(report.LateGuests[1].Job, Is.EqualTo("Nocturne"), "nom lisible de la sauvegarde qui la prend");
                Assert.That(report.LateGuests[1].FailedAt, Is.EqualTo(_Now.AddDays(-1).AddHours(9)), "dernier échec depuis sa dernière copie");
                Assert.That(report.LateGuests[0].Job, Is.Null);
            });
        }

        void Filter_WhenSomeReadsFailed_ShouldNameOnlyVisibleDatacentersAndPbsToWhoSeesThem()
        {
            var input = Input() with { UnreadableDatacenters = ["paris", "cob"], UnreadablePbs = ["pbs1"] };

            var visible = BackupsReportRules.Build(BackupsReportRules.Filter(input, id => id == "cob", readsPbs: false), _Now, TimeZoneInfo.Utc, 24, 5, 30);
            var all = BackupsReportRules.Build(BackupsReportRules.Filter(input, _ => true, readsPbs: true), _Now, TimeZoneInfo.Utc, 24, 5, 30);

            Assert.Multiple(() =>
            {
                Assert.That(visible.Unreadable, Is.EqualTo(new[] { "Cobalt" }), "ni Paris (hors périmètre) ni le PBS");
                Assert.That(all.Unreadable, Is.EqualTo(new[] { "Paris", "Cobalt", "pbs1" }));
                Assert.That(BackupsReportRules.Filter(input with { UnplannedDatacenters = ["paris"] }, id => id == "cob", readsPbs: false).UnplannedDatacenters, Is.Empty,
                    "sauvegardes illisibles d'un datacenter hors périmètre : pas citées");
            });
        }

        void Result_WhenMailRecordedAWarning_ShouldPreferItOverThePlannerOutcome()
        {
            var run = Run("job", _Now, ok: false);
            var results = new Dictionary<string, ReportRunResult> { [BackupMailRules.Key(run)] = ReportRunResult.Warning };

            Assert.Multiple(() =>
            {
                Assert.That(BackupsReportRules.Result(run, results), Is.EqualTo(ReportRunResult.Warning));
                Assert.That(BackupsReportRules.Result(run with { Status = "WARNINGS: 1" }, new Dictionary<string, ReportRunResult>()), Is.EqualTo(ReportRunResult.Warning));
                Assert.That(BackupsReportRules.Result(run, new Dictionary<string, ReportRunResult>()), Is.EqualTo(ReportRunResult.Failed));
                Assert.That(BackupsReportRules.Result(Run("job", _Now, missed: true), new Dictionary<string, ReportRunResult>()), Is.EqualTo(ReportRunResult.Missed));
            });
        }

        void Since_WhenZoneDiffersFromTheMachine_ShouldReadTheHourInThatZone()
        {
            var at = new DateTimeOffset(2026, 10, 23, 0, 0, 0, TimeSpan.Zero);
            var now = at.AddHours(2);
            var utc = TimeZoneInfo.Utc;
            var tenAhead = TimeZoneInfo.CreateCustomTimeZone("dix", TimeSpan.FromHours(10), "dix", "dix");

            Assert.Multiple(() =>
            {
                Assert.That(BackupsReportRules.Since(at, now, utc), Is.EqualTo("cette nuit"), "00 h dans le fuseau UTC");
                Assert.That(BackupsReportRules.Since(at, now, tenAhead), Is.EqualTo("aujourd'hui"), "10 h dans le fuseau +10");
            });
        }

        void Build_WhenRunsWroteBytes_ShouldSumThemPerDayOverTheHistory()
        {
            var report = BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 5, 14);

            Assert.Multiple(() =>
            {
                Assert.That(report.Volume, Has.Count.EqualTo(14), "la courbe suit l'historique du planificateur");
                Assert.That(report.Volume.Sum(v => v.Bytes), Is.EqualTo(12_000));
                Assert.That(report.WrittenWeek, Is.EqualTo(12_000));
                Assert.That(report.WrittenPreviousWeek, Is.EqualTo(0), "14 jours lus : la semaine d'avant est connue");
            });
        }

        void DaysToFull_WhenPbsEstimatesAFullDate_ShouldGiveWholeDays()
        {
            var store = new BackupDatastoreDto { ServerId = "p", ServerName = "p", Store = "s", Used = 1, Total = 2, FullAt = _Now.AddDays(23.6) };

            Assert.Multiple(() =>
            {
                Assert.That(BackupsReportRules.DaysToFull(store, _Now), Is.EqualTo(23));
                Assert.That(BackupsReportRules.DaysToFull(store with { FullAt = null }, _Now), Is.Null);
                Assert.That(BackupsReportRules.DaysToFull(store with { FullAt = _Now.AddDays(-3) }, _Now), Is.Null, "date passée : stable, jamais « plein dans 0 j »");
                Assert.That(BackupsReportRules.Fill(store), Is.EqualTo(0.5));
            });
        }

        void Build_WhenTheJobsOfADatacenterAreUnreadable_ShouldNotCallItsGuestsUncovered()
        {
            var input = Input() with { UnplannedDatacenters = ["paris"], Jobs = [] };

            var report = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 30);

            Assert.Multiple(() =>
            {
                Assert.That((report.Guests, report.Uncovered), Is.EqualTo((1, 1)), "seule cl-devssh-1 (Cobalt, lu) ; pas 3 « dans aucune sauvegarde programmée »");
                Assert.That(report.Unreadable, Is.EqualTo(new[] { "Paris" }));
                Assert.That(report.Biggest.Select(b => b.Name), Does.Contain("sql-paris"), "ses copies, elles, sont lues");
            });
        }

        void Build_WhenTodaysRunIsStillAhead_ShouldMarkTheCellPlannedAtItsTime()
        {
            var morning = new DateTimeOffset(2026, 10, 19, 8, 0, 0, TimeSpan.Zero);

            var row = BackupsReportRules.Build(Input(), morning, TimeZoneInfo.Utc, 24, 5, 30).Jobs.Single();

            Assert.Multiple(() =>
            {
                Assert.That(row.Cells[^1].State, Is.EqualTo(BackupDayState.Planned), "lundi, passage de 21:00 pas encore fait : prévu, pas « pas prévu »");
                Assert.That(row.Cells[^1].At, Is.EqualTo(new DateTimeOffset(2026, 10, 19, 21, 0, 0, TimeSpan.Zero)));
                Assert.That(BackupsReportRules.Planned(Input().Jobs[0].Job, morning.AddHours(14), TimeZoneInfo.Utc), Is.Null, "passé l'heure : plus prévu aujourd'hui");
            });
        }

        void Shares_WhenNothingIsCountedOrRun_ShouldBeUnknownRatherThanAGreenHundredPercent()
        {
            var empty = BackupsReportRules.Build(Input() with { UnplannedDatacenters = ["paris", "cob"], Runs = [] }, _Now, TimeZoneInfo.Utc, 24, 5, 30);
            var full = BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 5, 30);

            Assert.Multiple(() =>
            {
                Assert.That((BackupsReportRules.ProtectedShare(empty), BackupsReportRules.RunsShare(empty)), Is.EqualTo(((double?)null, (double?)null)),
                    "planificateur illisible partout : « — », pas « 100 %, toutes sauvegardées »");
                Assert.That(BackupsReportRules.ProtectedShare(full), Is.EqualTo(0.25));
            });
        }

        void Build_WhenTheGuestIsInAWeeklyAllJobAndAFailingNightlyOne_ShouldNameTheFailingOne()
        {
            var weekly = new BackupPlannerJobDto
            {
                DatacenterId = "paris", Job = new BackupJobDto { Id = "backup-hebdo", Comment = "Hebdo complète", Selection = BackupSelection.All, Storage = "pbs", Schedule = "sat 01:10" }
            };
            var input = Input() with { Jobs = [weekly, .. Input().Jobs] };

            var late = BackupsReportRules.Build(input, _Now, TimeZoneInfo.Utc, 24, 5, 30).LateGuests.Single(l => l.Name == "sql-paris");

            Assert.That((late.Job, late.FailedAt), Is.EqualTo(("Nocturne", (DateTimeOffset?)_Now.AddDays(-1).AddHours(9))),
                "l'échec de la nocturne, pas « Hebdo complète » sans échec");
        }

        void Build_WhenCopiesHaveSizes_ShouldListBiggestWithGrowthOverThirtyDays()
        {
            var report = BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 2, 30);

            Assert.Multiple(() =>
            {
                Assert.That(report.Biggest.Select(b => b.Name), Is.EqualTo(new[] { "sql-paris", "gitlab" }), "les plus grosses d'abord, au nombre réglé");
                Assert.That(report.Biggest[0].Growth, Is.EqualTo((400 - 340) / 340d).Within(1e-9));
                Assert.That(report.Biggest[1].SizeBytes, Is.EqualTo(286));
            });
        }

        void Growth_WhenNoCopyIsAWeekOld_ShouldCompareWithTheOldestOneAndGiveItsDate()
        {
            var growth = BackupsReportRules.Growth([Copy(1, _Now.AddDays(-1), 110), Copy(1, _Now.AddDays(-3), 100)], _Now);

            Assert.Multiple(() =>
            {
                Assert.That(growth?.Growth, Is.EqualTo(0.1).Within(1e-9));
                Assert.That(growth?.Since, Is.EqualTo(_Now.AddDays(-3)));
                Assert.That(BackupsReportRules.Growth([Copy(1, _Now, 100)], _Now), Is.Null, "une seule copie : pas de croissance");
            });
        }

        void Late_WhenAGuestIsTaggedLabo_ShouldLeaveItOutOfTheDatacenterBlockToo()
        {
            var lab = Guest(301, "ab-debug-2", tags: "labo");
            var jobs = new[] { Job("backup-438fe994-36a5", "Nocturne", 301) };

            Assert.That(BackupsReportRules.Late([lab], _ => null, jobs, (_, _) => null, [], _Now, 24), Is.Empty);
        }

        void Late_WhenAStoppedGuestIsInNoJob_ShouldLeaveItOutOfTheDatacenterBlockToo()
        {
            Assert.That(BackupsReportRules.Late([Guest(104, "old-crm", status: "stopped"), Guest(103, "vm-windows")], _ => null, [], (_, _) => null, [], _Now, 24)
                .Select(l => l.Name), Is.EqualTo(new[] { "vm-windows" }), "onglet Sauvegardes : comme « VM non couvertes » juste en dessous");
        }

        void Build_WhenHistoryIsShorterThanTwoWeeks_ShouldNotCompareWithThePreviousWeek()
        {
            var report = BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 5, 10);

            Assert.That(report.WrittenPreviousWeek, Is.Null);
        }

        void Filter_WhenTheCallerDoesNotSeeThePbs_ShouldDropItsJobs() =>
            Assert.That(BackupsReportRules.Filter(Input() with { PbsJobs = [new BackupPbsJobRunDto("pbs1", "PBS", "sync", "s", _Now, true)] }, _ => true, false).PbsJobs,
                Is.Empty);

        void Build_WhenNoGuestIsTaggedLabo_ShouldHaveNoLaboGroup() =>
            Assert.That(BackupsReportRules.Build(Input(), _Now, TimeZoneInfo.Utc, 24, 5, 30).Labo, Is.Empty);

        void LaboDaysLeft_ShouldRoundUpComingDaysAndCountPastOnes(double days, int left) =>
            Assert.That(BackupsReportRules.LaboDaysLeft(_Now.AddDays(days), _Now), Is.EqualTo(left));

        // <summary>The reported growth (10% hard-coded) becomes a setting, 10% by default.</summary>
        void GrowthFlagged_ShouldFollowTheSetting(double? growth, long percent, bool flagged) =>
            Assert.That(BackupsReportRules.GrowthFlagged(growth, percent), Is.EqualTo(flagged));

        void LaboDaysLeft_WhenTheEnvironmentIsUnknown_ShouldBeNull() => Assert.That(BackupsReportRules.LaboDaysLeft(null, _Now), Is.Null);
    }

    /// <summary>Configurable ring rates, 90% and 70% by default.</summary>
    private static readonly (double share, long ok, long warning, string level)[] ShareLevel_ShouldFollowTheTwoSettingsCases =
    [
        (0.9, 90, 70, "ok"),
        (0.89, 90, 70, "warn"),
        (0.7, 90, 70, "warn"),
        (0.69, 90, 70, "bad"),
        (0.85, 80, 60, "ok"),
        (0.85, 90, 95, "bad"),
    ];
}
