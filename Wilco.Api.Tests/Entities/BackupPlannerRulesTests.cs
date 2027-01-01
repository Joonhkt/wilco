using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Backup planner: names, runs, estimated durations, calendar, dragging, written volume.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class BackupPlannerRulesTests
{
    private static readonly TimeSpan _Offset = TimeSpan.FromHours(2);
    private static readonly TimeZoneInfo _Zone = TimeZoneInfo.CreateCustomTimeZone("test+2", _Offset, "test+2", "test+2");
    private static readonly DateOnly _Monday = new(2026, 10, 12);
    private static readonly TimeSpan _Tolerance = TimeSpan.FromMinutes(2);

    private static DateTimeOffset At(int day, int hour, int minute = 0) => new(2026, 10, day, hour, minute, 0, _Offset);

    private static BackupJobDto Job(string id, string schedule, bool enabled = true) => new()
    {
        Id = id, Schedule = schedule, Enabled = enabled, Storage = "pbs-store", Selection = BackupSelection.Pool, Pool = "Prod"
    };

    private static BackupPlannerJobDto Planned(string id, string schedule, int? minutes, string? target = "pbs1/store", string dc = "cob") =>
        new() { DatacenterId = dc, Job = Job(id, schedule), EstimatedMinutes = minutes, TargetKey = target };

    private static BackupRunDto Run(DateTimeOffset scheduled, int minutes) => new()
    {
        DatacenterId = "cob", JobId = "j", ScheduledAt = scheduled, Start = scheduled.AddSeconds(5), End = scheduled.AddSeconds(5).AddMinutes(minutes)
    };

    private static Dictionary<string, IReadOnlyList<DateTimeOffset>> Plan(IEnumerable<BackupJobDto> jobs, DateTimeOffset from, DateTimeOffset to) =>
        jobs.ToDictionary(j => j.Id, j => BackupPlannerRules.Occurrences(j.Schedule, from, to, _Zone, 500));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Runs_WhenTasksStartJustAfterAPlannedRun_ShouldGroupThemPerRun", Runs_WhenTasksStartJustAfterAPlannedRun_ShouldGroupThemPerRun),
            ("Written_WhenLogTellsSizes_ShouldAddWhatWasReallyWritten", Written_WhenLogTellsSizes_ShouldAddWhatWasReallyWritten),
            ("GuestName_WhenTheLogNamesTheGuest_ShouldGiveTheNameOfThatRun", GuestName_WhenTheLogNamesTheGuest_ShouldGiveTheNameOfThatRun),
            ("HoursWindow_WhenChosenByThePerson_ShouldMapClockHoursOnTheRow", HoursWindow_WhenChosenByThePerson_ShouldMapClockHoursOnTheRow),
            ("Runs_WhenTheScheduleChangedSince_ShouldRecognizeOldRunsByTheirCommand", Runs_WhenTheScheduleChangedSince_ShouldRecognizeOldRunsByTheirCommand),
            ("Layout_WhenTwoBackupsRunAtTheSameTime_ShouldPutThemOnTwoLanesAndFlagTheSameTarget", Layout_WhenTwoBackupsRunAtTheSameTime_ShouldPutThemOnTwoLanesAndFlagTheSameTarget),
            ("ParseHours_WhenEmptyOrWrong_ShouldFallBackToTheBackups", ParseHours_WhenEmptyOrWrong_ShouldFallBackToTheBackups),
            ("Shift_WhenBlockIsDragged_ShouldKeepTheDaysAndMoveTheTime", Shift_WhenBlockIsDragged_ShouldKeepTheDaysAndMoveTheTime),
            ("Conflict_WhenSameNodeOrNextNight_ShouldBeFlagged", Conflict_WhenSameNodeOrNextNight_ShouldBeFlagged),
            ("Runs_WhenTwoJobsArePlannedAtTheSameMinute_ShouldLeaveTheTaskOutUnlessItsCommandTells", Runs_WhenTwoJobsArePlannedAtTheSameMinute_ShouldLeaveTheTaskOutUnlessItsCommandTells),
            ("Name_WhenNoCommentAndAGeneratedId_ShouldSayWhatAndItsStorage", Name_WhenNoCommentAndAGeneratedId_ShouldSayWhatAndItsStorage),
            ("AverageEnd_WhenTheLastThreeRunsFinishAfterTheDeadline_ShouldBeLate", AverageEnd_WhenTheLastThreeRunsFinishAfterTheDeadline_ShouldBeLate),
            ("Selection_WhenCommandLineIsRead_ShouldTellStorageAndGuests", Selection_WhenCommandLineIsRead_ShouldTellStorageAndGuests),
            ("Blocks_WhenJobIsDisabledOrUnknown_ShouldSkipItOrDrawItGrey", Blocks_WhenJobIsDisabledOrUnknown_ShouldSkipItOrDrawItGrey),
            ("Blocks_WhenANightlyJobRunsAfterMidnight_ShouldSitOnTheRowOfItsNight", Blocks_WhenANightlyJobRunsAfterMidnight_ShouldSitOnTheRowOfItsNight),
            ("Window_WhenBlocksAreGiven_ShouldFitThemToEvenHours", Window_WhenBlocksAreGiven_ShouldFitThemToEvenHours),
            ("Missed_WhenAPlannedRunDidNotHappen_ShouldListItButNotAShiftedOne", Missed_WhenAPlannedRunDidNotHappen_ShouldListItButNotAShiftedOne),
            ("RowTitle_WhenAChosenId_ShouldBeTheTitleWithTheCommentBelow", RowTitle_WhenAChosenId_ShouldBeTheTitleWithTheCommentBelow),
            ("RowTitle_WhenAGeneratedId_ShouldKeepTheReadableNameWithoutNote", RowTitle_WhenAGeneratedId_ShouldKeepTheReadableNameWithoutNote),
            ("Layout_WhenShortBlocksGetAMinimalWidth_ShouldNotStackThemOnOneLane", Layout_WhenShortBlocksGetAMinimalWidth_ShouldNotStackThemOnOneLane),
            ("""ParseHours_WhenKept_ShouldReadItBack ("18-8", 18, 8)""", () => ParseHours_WhenKept_ShouldReadItBack("18-8", 18, 8)),
            ("""ParseHours_WhenKept_ShouldReadItBack ("0-23", 0, 23)""", () => ParseHours_WhenKept_ShouldReadItBack("0-23", 0, 23)),
            ("Occurrences_WhenMoreThanTheMax_ShouldKeepTheMostRecent", Occurrences_WhenMoreThanTheMax_ShouldKeepTheMostRecent),
            ("Missed_WhenOnlyAManualLookingRunPrecedesTheJob_ShouldNotListDaysBeforeItsFirstScheduledRun", Missed_WhenOnlyAManualLookingRunPrecedesTheJob_ShouldNotListDaysBeforeItsFirstScheduledRun),
            ("Estimate_WhenTheFirstRunEverIsKnown_ShouldLeaveItOut", Estimate_WhenTheFirstRunEverIsKnown_ShouldLeaveItOut),
            ("Blocks_WhenTheLongestIsAsked_ShouldUseIt", Blocks_WhenTheLongestIsAsked_ShouldUseIt),
            ("AverageEnd_WhenAnEndIsBeforeMidnight_ShouldCountItBeforeAnEndAfterMidnight", AverageEnd_WhenAnEndIsBeforeMidnight_ShouldCountItBeforeAnEndAfterMidnight),
            ("Estimate_WhenSeveralRuns_ShouldGiveTheMeanAndTheLongestOfTheLastOnes", Estimate_WhenSeveralRuns_ShouldGiveTheMeanAndTheLongestOfTheLastOnes),
            ("Estimate_WhenTheFirstRunFailed_ShouldLeaveItOutAndKeepTheNextOnes", Estimate_WhenTheFirstRunFailed_ShouldLeaveItOutAndKeepTheNextOnes),
            ("FirstError_ShouldTakeTheFirstErrorLine", FirstError_ShouldTakeTheFirstErrorLine),
            ("AverageEnd_WhenNoFinishedScheduledRun_ShouldBeNull", AverageEnd_WhenNoFinishedScheduledRun_ShouldBeNull),
            ("Name_WhenAGeneratedIdHasAComment_ShouldUseItsFirstLine", Name_WhenAGeneratedIdHasAComment_ShouldUseItsFirstLine),
            ("Name_WhenAChosenId_ShouldShowTheIdEvenWithAComment", Name_WhenAChosenId_ShouldShowTheIdEvenWithAComment),
            ("Estimate_WhenNoFinishedRun_ShouldBeUnknown", Estimate_WhenNoFinishedRun_ShouldBeUnknown),
            ("Window_WhenNoBlock_ShouldShowTheNight", Window_WhenNoBlock_ShouldShowTheNight),
            ("AverageEnd_WhenOneOfTheLastThreeRunsIsInTime_ShouldNotBeLate", AverageEnd_WhenOneOfTheLastThreeRunsIsInTime_ShouldNotBeLate),
            ("AverageEnd_WhenLateRunsSettingIsTwo_ShouldJudgeOnTheLastTwoRuns", AverageEnd_WhenLateRunsSettingIsTwo_ShouldJudgeOnTheLastTwoRuns),
            ("AverageEnd_WhenFewerThanThreeRuns_ShouldNotBeLate", AverageEnd_WhenFewerThanThreeRuns_ShouldNotBeLate),
            ("Duration_ShouldReadNaturally (0)", () => Assert.That(Duration_ShouldReadNaturally(0), Is.EqualTo("< 1 min"))),
            ("Duration_ShouldReadNaturally (18)", () => Assert.That(Duration_ShouldReadNaturally(18), Is.EqualTo("18 min"))),
            ("Duration_ShouldReadNaturally (65)", () => Assert.That(Duration_ShouldReadNaturally(65), Is.EqualTo("1h05"))),
            ("Duration_ShouldReadNaturally (120)", () => Assert.That(Duration_ShouldReadNaturally(120), Is.EqualTo("2h"))));

        void Runs_WhenTasksStartJustAfterAPlannedRun_ShouldGroupThemPerRun()
        {
            var jobs = new[] { Job("nuit", "21:00"), Job("prod", "23:30") };
            var tasks = new[]
            {
                new VzdumpTask("pve1", "U1", At(13, 21, 0).AddSeconds(4), At(13, 21, 40), "OK"),
                new VzdumpTask("pve2", "U2", At(13, 21, 0).AddSeconds(6), At(13, 21, 55), "job errors"),
                new VzdumpTask("pve1", "U3", At(13, 23, 30).AddSeconds(3), At(14, 0, 10), "OK")
            };

            var runs = BackupPlannerRules.Runs("cob", jobs, Plan(jobs, At(13, 0), At(14, 8)), tasks, _Tolerance);

            Assert.That(runs, Has.Count.EqualTo(2));
            Assert.Multiple(() =>
            {
                Assert.That(runs[0].JobId, Is.EqualTo("prod"));
                Assert.That(runs[1].JobId, Is.EqualTo("nuit"));
                Assert.That(runs[1].End, Is.EqualTo(At(13, 21, 55)));
                Assert.That(runs[1].Ok, Is.False);
                Assert.That(runs[1].Upid, Is.EqualTo("U2"));
                Assert.That(runs[1].Tasks.Select(t => (t.Node, t.Start)), Is.EqualTo(new[] { ("pve1", At(13, 21).AddSeconds(4)), ("pve2", At(13, 21).AddSeconds(6)) }));
            });
        }

        // The VM name in the run comes from the log, not from the VM that has taken over its number since.
        void GuestName_WhenTheLogNamesTheGuest_ShouldGiveTheNameOfThatRun()
        {
            Assert.Multiple(() =>
            {
                Assert.That(BackupPlannerRules.GuestName(["INFO: Starting Backup of VM 110 (qemu)", "INFO: VM Name: ancienne-vm", "INFO: include disk 'scsi0'"]), Is.EqualTo("ancienne-vm"));
                Assert.That(BackupPlannerRules.GuestName(["INFO: CT Name: ct-web"]), Is.EqualTo("ct-web"));
                Assert.That(BackupPlannerRules.GuestName(["INFO: status = running"]), Is.Null);
            });
        }

        void Written_WhenLogTellsSizes_ShouldAddWhatWasReallyWritten()
        {
            string[] log =
            [
                "INFO: Starting Backup of VM 100 (qemu)",
                "INFO: backup was done incrementally, reused 30.00 GiB (93%)",
                "INFO: transferred 32.00 GiB in 54 seconds (606.8 MiB/s)",
                "INFO: Starting Backup of VM 212 (qemu)",
                "INFO: using fast incremental mode (dirty-bitmap), 224.0 MiB dirty of 10.0 GiB total",
                "INFO: backup was done incrementally, reused 9.79 GiB (97%)",
                "INFO: transferred 224.00 MiB in 7 seconds (32.0 MiB/s)",
                "INFO: Starting Backup of VM 101 (lxc)",
                "INFO: root.pxar: had to backup 512.0 MiB of 3.4 GiB (compressed 200 MiB) in 20.50s",
                "INFO: Starting Backup of VM 102 (lxc)",
                "INFO: archive file size: 1.50GB"
            ];

            Assert.Multiple(() =>
            {
                Assert.That(BackupPlannerRules.Written(log), Is.EqualTo((2L << 30) + (224L << 20) + (512L << 20) + (3L << 29)));
                Assert.That(BackupPlannerRules.Written(["INFO: status = running"]), Is.Null);
            });
        }

        void HoursWindow_WhenChosenByThePerson_ShouldMapClockHoursOnTheRow()
        {
            var night = BackupPlannerRules.HoursWindow(18, 8, 12);
            var whole = BackupPlannerRules.HoursWindow(12, 12, 12);
            var crossing = BackupPlannerRules.HoursWindow(8, 14, 12);

            Assert.Multiple(() =>
            {
                Assert.That((night.From, night.To), Is.EqualTo((6 * 60, 20 * 60)), "Nuit 18 → 08 sur une ligne de midi à midi");
                Assert.That((night.Ticks[0], night.Ticks[^1], night.Ticks.Count), Is.EqualTo((360, 1200, 8)), "graduations toutes les 2 h");
                Assert.That((whole.From, whole.To), Is.EqualTo((0, 24 * 60)), "24 h : la ligne entière");
                Assert.That(BackupPlannerRules.HoursWindow(18, 18, 12) is { From: 0, To: 24 * 60 }, Is.True, "deux heures égales : 24 h");
                Assert.That((crossing.From, crossing.To), Is.EqualTo((20 * 60, 24 * 60)), "fin au-delà du début de ligne : fin de ligne");
                Assert.That(BackupPlannerRules.Clock(night.From, 12), Is.EqualTo("18:00"));
                Assert.That(BackupPlannerRules.HourOf(night.To, 12), Is.EqualTo(8));
                Assert.That(BackupPlannerRules.HourOf(24 * 60, 12), Is.EqualTo(12));
            });
        }

        void Runs_WhenTheScheduleChangedSince_ShouldRecognizeOldRunsByTheirCommand()
        {
            var jobs = new[] { Job("nuit", "22:00") with { Selection = BackupSelection.VmIds, VmIds = [212, 211], Pool = null } };
            const string command = "INFO: starting new backup job: vzdump 211 212 --mode snapshot --storage pbs-store --quiet 1";
            var tasks = new[]
            {
                new VzdumpTask("pve1", "U1", At(12, 21).AddSeconds(3), At(12, 21, 5), "OK", command),
                new VzdumpTask("pve2", "U2", At(12, 21).AddSeconds(9), At(12, 21, 7), "OK", command),
                new VzdumpTask("pve1", "U:pve1:1:2:3:vzdump:104:root@pam:", At(12, 15), At(12, 15, 2), "OK")
            };

            var runs = BackupPlannerRules.Runs("cob", jobs, Plan(jobs, At(12, 0), At(13, 0)), tasks, _Tolerance);

            Assert.Multiple(() =>
            {
                Assert.That(runs.Where(r => !r.Manual).Select(r => (r.JobId, r.Tasks.Count)), Is.EqualTo(new[] { ("nuit", 2) }));
                Assert.That(runs.Single(r => r.Manual).VmId, Is.EqualTo(104), "lancée à la main : hors planning");
            });
        }

        void Layout_WhenTwoBackupsRunAtTheSameTime_ShouldPutThemOnTwoLanesAndFlagTheSameTarget()
        {
            var blocks = BackupPlannerRules.Layout(
            [
                new PlannerBlock("cob", "a", 0, 540, 60, true, "pbs1/store"),
                new PlannerBlock("cob", "b", 0, 560, 60, true, "pbs1/store"),
                new PlannerBlock("orion", "c", 0, 570, 10, true, "orion/nas"),
                new PlannerBlock("cob", "d", 0, 600, 30, true, "pbs1/store")
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(blocks.Select(b => b.Lane), Is.EqualTo(new[] { 0, 1, 2, 0 }));
                Assert.That(blocks.Select(b => b.Overlap), Is.EqualTo(new[] { true, true, false, true }));
                Assert.That(BackupPlannerRules.Overlaps(blocks), Is.EqualTo(new[] { ("target:pbs1/store", 2) }));
            });
        }

        void ParseHours_WhenEmptyOrWrong_ShouldFallBackToTheBackups()
        {
            var fautes = new List<string>();
            foreach (var value in ParseHours_WhenEmptyOrWrong_ShouldFallBackToTheBackupsCases)
            {
                try { Check(value); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({value}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? value)
            {
                Assert.That(BackupPlannerRules.ParseHours(value), Is.Null);
            }
        }

        void Shift_WhenBlockIsDragged_ShouldKeepTheDaysAndMoveTheTime()
        {
            var fautes = new List<string>();
            foreach (var (schedule, start, expected) in Shift_WhenBlockIsDragged_ShouldKeepTheDaysAndMoveTheTimeCases)
            {
                try { Check(schedule, start, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({schedule}, {start}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string schedule, int start, string? expected)
            {
                Assert.That(BackupPlannerRules.Shift(schedule, start, 12), Is.EqualTo(expected));
            }
        }

        void Conflict_WhenSameNodeOrNextNight_ShouldBeFlagged()
        {
            var limited = new PlannerBlock("cob", "a", 0, 540, 60, true, "x", "pve1");

            Assert.Multiple(() =>
            {
                Assert.That(BackupPlannerRules.Conflict(limited, new PlannerBlock("cob", "b", 0, 560, 30, true, "y")), Is.EqualTo("node:cob"), "tous les nœuds");
                Assert.That(BackupPlannerRules.Conflict(limited, new PlannerBlock("cob", "b", 0, 560, 30, true, "y", "pve2")), Is.Null, "autre nœud");
                Assert.That(BackupPlannerRules.Conflict(new PlannerBlock("orion", "a", 0, 1400, 120, true, "t"), new PlannerBlock("cob", "b", 1, 10, 30, true, "t")),
                    Is.EqualTo("target:t"), "débordement sur la nuit suivante");
                Assert.That(BackupPlannerRules.Conflict(new PlannerBlock("orion", "a", 6, 1400, 120, true, "t"), new PlannerBlock("cob", "b", 0, 10, 30, true, "t")),
                    Is.EqualTo("target:t"), "dimanche vers lundi");
            });
        }

        void Runs_WhenTwoJobsArePlannedAtTheSameMinute_ShouldLeaveTheTaskOutUnlessItsCommandTells()
        {
            var jobs = new[] { Job("a", "21:00"), Job("b", "21:00") with { Pool = "Dev" } };
            var plan = Plan(jobs, At(13, 0), At(14, 8));
            var task = new VzdumpTask("pve1", "U1", At(13, 21, 0).AddSeconds(4), At(13, 21, 40), "OK");

            Assert.Multiple(() =>
            {
                Assert.That(BackupPlannerRules.Runs("cob", jobs, plan, [task], _Tolerance), Is.Empty, "sans journal : à personne, ni manuelle");
                var told = BackupPlannerRules.Runs("cob", jobs, plan,
                    [task with { Command = "INFO: starting new backup job: vzdump --pool Dev --mode snapshot --storage pbs-store" }], _Tolerance);
                Assert.That(told.Select(r => r.JobId), Is.EqualTo(new[] { "b" }));
            });
        }

        void Name_WhenNoCommentAndAGeneratedId_ShouldSayWhatAndItsStorage()
        {
            const string generated = "backup-1a2b3c4d-5e6f";
            Assert.Multiple(() =>
            {
                Assert.That(BackupPlannerRules.Name(Job(generated, "21:00")), Is.EqualTo("pool Prod → pbs-store"));
                Assert.That(BackupPlannerRules.Name(Job(generated, "21:00") with { Selection = BackupSelection.VmIds, VmIds = [104] }), Is.EqualTo("VM 104 → pbs-store"));
                Assert.That(BackupPlannerRules.Name(Job(generated, "21:00") with { Selection = BackupSelection.All, Excluded = [1, 2] }),
                    Is.EqualTo("toutes les VM sauf 2 → pbs-store"));
                Assert.That(BackupPlannerRules.LogName("nightly", "Every night"), Is.EqualTo("nightly"), "the audit says the name of the page");
                Assert.That(BackupPlannerRules.LogName(generated, "Every night\nmore"), Is.EqualTo("Every night"));
                Assert.That(BackupPlannerRules.LogName(generated, null), Is.EqualTo(generated));
            });
        }

        void AverageEnd_WhenTheLastThreeRunsFinishAfterTheDeadline_ShouldBeLate()
        {
            var runs = new[] { Night(10, 5), Night(11, 8), Night(12, 8, 30), Night(13, 9) };

            var stats = BackupPlannerRules.AverageEnd(runs, 12, 7, 3, _Zone)!;

            Assert.Multiple(() =>
            {
                Assert.That(stats.Late, Is.True);
                Assert.That(stats.Average, Is.EqualTo("07:38"));
                Assert.That(stats.Latest.End, Is.EqualTo(At(14, 9)));
            });
        }

        void Selection_WhenCommandLineIsRead_ShouldTellStorageAndGuests()
        {
            var selection = BackupPlannerRules.Selection("INFO: starting new backup job: vzdump 211 212 --mode snapshot --notes-template '{{guestname}}' --storage pbs-demo");

            Assert.Multiple(() =>
            {
                Assert.That(selection?.Storage, Is.EqualTo("pbs-demo"));
                Assert.That(selection?.VmIds, Is.EqualTo(new[] { 211, 212 }));
                Assert.That(BackupPlannerRules.Selection("INFO: status = running"), Is.Null);
            });
        }

        void Blocks_WhenJobIsDisabledOrUnknown_ShouldSkipItOrDrawItGrey()
        {
            var disabled = Planned("off", "21:00", 10) with { Job = Job("off", "21:00", enabled: false) };
            var blocks = BackupPlannerRules.Blocks([disabled, Planned("new", "01:00", null)], _Monday, 12, 30, _Zone);

            Assert.Multiple(() =>
            {
                Assert.That(blocks.Select(b => b.JobId).Distinct(), Is.EqualTo(new[] { "new" }));
                Assert.That(blocks.All(b => !b.Known && b.Minutes == 30), Is.True);
            });
        }

        void Blocks_WhenANightlyJobRunsAfterMidnight_ShouldSitOnTheRowOfItsNight()
        {
            var blocks = BackupPlannerRules.Blocks([Planned("prod", "mon..fri 00:00", 130)], _Monday, 12, 30, _Zone);

            Assert.Multiple(() =>
            {
                Assert.That(blocks.Select(b => b.Day), Is.EqualTo(new[] { 0, 1, 2, 3, 6 }));
                Assert.That(blocks.All(b => b.Start == 12 * 60 && b.Minutes == 130), Is.True);
            });
        }

        void Window_WhenBlocksAreGiven_ShouldFitThemToEvenHours()
        {
            var window = BackupPlannerRules.Window([new PlannerBlock("cob", "a", 0, 9 * 60 + 10, 30, true, null), new PlannerBlock("cob", "b", 1, 12 * 60, 130, true, null)], 12);

            Assert.Multiple(() =>
            {
                Assert.That((window.From, window.To), Is.EqualTo((8 * 60, 16 * 60)));
                Assert.That(window.Ticks.Select(t => BackupPlannerRules.Clock(t, 12)), Is.EqualTo(new[] { "20:00", "22:00", "00:00", "02:00", "04:00" }));
            });
        }

        void Missed_WhenAPlannedRunDidNotHappen_ShouldListItButNotAShiftedOne()
        {
            var jobs = new[] { Job("nuit", "21:00") };
            var plan = Plan(jobs, At(12, 0), At(16, 0));
            var runs = new[] { Run(At(12, 21), 5) with { JobId = "nuit" }, Run(At(14, 22), 5) with { JobId = "nuit", ScheduledAt = At(14, 22) } };

            var missed = BackupPlannerRules.Missed("cob", jobs, plan, runs, At(16, 0), _Tolerance);

            Assert.That(missed.Select(m => m.ScheduledAt), Is.EqualTo(new[] { At(13, 21), At(15, 21) }), "le 14, décalée d'une heure : passée");
        }

        // <summary>A manual backup (same VM, same storage) linked by its command to the job created afterwards: "not started" on the days before.</summary>
        void Missed_WhenOnlyAManualLookingRunPrecedesTheJob_ShouldNotListDaysBeforeItsFirstScheduledRun()
        {
            var jobs = new[] { Job("nuit", "21:00") };
            var plan = Plan(jobs, At(10, 0), At(16, 0));
            var early = Run(At(11, 9), 5) with { JobId = "nuit", ScheduledAt = At(11, 9, 0) };

            Assert.Multiple(() =>
            {
                Assert.That(BackupPlannerRules.Missed("cob", jobs, plan, [early], At(16, 0), _Tolerance), Is.Empty, "aucun passage à une heure prévue : rien d'avant sa création");
                var started = Run(At(13, 21), 5) with { JobId = "nuit" };
                Assert.That(BackupPlannerRules.Missed("cob", jobs, plan, [early, started], At(16, 0), _Tolerance).Select(m => m.ScheduledAt),
                    Is.EqualTo(new[] { At(14, 21), At(15, 21) }), "après son premier passage prévu seulement");
            });
        }

        void RowTitle_WhenAChosenId_ShouldBeTheTitleWithTheCommentBelow() => Assert.Multiple(() =>
        {
            Assert.That(BackupPlannerRules.RowTitle(Job("claudetest-off", "21:00") with { Comment = "test Claude\nnuit" }),
                Is.EqualTo(("claudetest-off", (string?)"test Claude")));
            Assert.That(BackupPlannerRules.RowTitle(Job("passe18", "21:00")), Is.EqualTo(("passe18", (string?)null)), "sans commentaire");
        });

        void RowTitle_WhenAGeneratedId_ShouldKeepTheReadableNameWithoutNote() => Assert.Multiple(() =>
        {
            const string generated = "backup-1a2b3c4d-5e6f";
            Assert.That(BackupPlannerRules.RowTitle(Job(generated, "21:00") with { Comment = "Archive" }), Is.EqualTo(("Archive", (string?)null)));
            Assert.That(BackupPlannerRules.RowTitle(Job(generated, "21:00")), Is.EqualTo(("pool Prod → pbs-store", (string?)null)));
        });

        void Layout_WhenShortBlocksGetAMinimalWidth_ShouldNotStackThemOnOneLane()
        {
            var blocks = BackupPlannerRules.Layout(
                [new PlannerBlock("cob", "a", 0, 540, 3, true, "x"), new PlannerBlock("orion", "b", 0, 550, 3, true, "y")], minMinutes: 15);

            Assert.That(blocks.Select(b => b.Lane), Is.EqualTo(new[] { 0, 1 }));
        }

        void ParseHours_WhenKept_ShouldReadItBack(string value, int from, int to)
        {
            Assert.That(BackupPlannerRules.ParseHours(value), Is.EqualTo(((int, int)?)(from, to)));
            Assert.That(BackupPlannerRules.HoursKey(from, to), Is.EqualTo(value));
        }

        void Occurrences_WhenMoreThanTheMax_ShouldKeepTheMostRecent()
        {
            var found = BackupPlannerRules.Occurrences("*:00", At(13, 0), At(14, 0), _Zone, 3);

            Assert.That(found, Is.EqualTo(new[] { At(13, 21), At(13, 22), At(13, 23) }));
        }

        void Estimate_WhenTheFirstRunEverIsKnown_ShouldLeaveItOut()
        {
            var planned = new[] { At(11, 21), At(12, 21), At(13, 21) };

            Assert.That(BackupPlannerRules.Estimate([Run(At(12, 21), 120), Run(At(13, 21), 10)], planned, 5).Mean, Is.EqualTo(10));
        }

        void Blocks_WhenTheLongestIsAsked_ShouldUseIt()
        {
            var job = Planned("prod", "21:00", 20) with { LongestMinutes = 45 };

            Assert.That(BackupPlannerRules.Blocks([job], _Monday, 12, 30, _Zone, longest: true).All(b => b.Minutes == 45), Is.True);
        }

        void AverageEnd_WhenAnEndIsBeforeMidnight_ShouldCountItBeforeAnEndAfterMidnight()
        {
            var runs = new[] { new BackupRunDto { DatacenterId = "cob", JobId = "job1", Start = At(10, 20), End = At(10, 23, 0) }, Night(11, 1) };

            Assert.That(BackupPlannerRules.AverageEnd(runs, 12, 7, 3, _Zone)!.Average, Is.EqualTo("00:00"));
        }

        void Estimate_WhenSeveralRuns_ShouldGiveTheMeanAndTheLongestOfTheLastOnes() =>
            Assert.That(BackupPlannerRules.Estimate([Run(At(12, 21), 100), Run(At(13, 21), 10), Run(At(14, 21), 20), Run(At(15, 21), 30)], [], 3),
                Is.EqualTo(new PlannerEstimate(20, 30)));

        void Estimate_WhenTheFirstRunFailed_ShouldLeaveItOutAndKeepTheNextOnes() =>
            Assert.That(BackupPlannerRules.Estimate([Run(At(13, 21), 0) with { Ok = false }, Run(At(14, 21), 3), Run(At(15, 21), 5)], [At(12, 21)], 5).Mean,
                Is.EqualTo(4));

        void FirstError_ShouldTakeTheFirstErrorLine() =>
            Assert.That(BackupPlannerRules.FirstError(["INFO: x", "ERROR: could not activate storage 'pbs-demo'", "ERROR: other"]),
                Is.EqualTo("could not activate storage 'pbs-demo'"));

        void AverageEnd_WhenNoFinishedScheduledRun_ShouldBeNull() =>
            Assert.That(BackupPlannerRules.AverageEnd([new BackupRunDto { DatacenterId = "cob", JobId = "job1", Start = At(10, 22) }, Night(11, 5) with { Manual = true }],
                12, 7, 3, _Zone), Is.Null);

        void Name_WhenAGeneratedIdHasAComment_ShouldUseItsFirstLine() =>
            Assert.That(BackupPlannerRules.Name(Job("backup-1a2b3c4d-5e6f", "21:00") with { Comment = "Archive\nnuit" }), Is.EqualTo("Archive"));

        // A single name everywhere: that of the row, of the toast, of Run and of Delete.
        void Name_WhenAChosenId_ShouldShowTheIdEvenWithAComment() =>
            Assert.That(BackupPlannerRules.Name(Job("passe18", "21:00") with { Comment = "test Claude" }), Is.EqualTo("passe18"), "le « Nom » saisi dans la fenêtre");

        void Estimate_WhenNoFinishedRun_ShouldBeUnknown() =>
            Assert.That(BackupPlannerRules.Estimate([Run(At(12, 21), 10) with { End = null }], [], 5), Is.EqualTo(new PlannerEstimate(null, null)));

        void Window_WhenNoBlock_ShouldShowTheNight() =>
            Assert.That(BackupPlannerRules.Window([], 12) is { From: 8 * 60, To: 20 * 60 }, Is.True);

        void AverageEnd_WhenOneOfTheLastThreeRunsIsInTime_ShouldNotBeLate() =>
            Assert.That(BackupPlannerRules.AverageEnd([Night(10, 8), Night(11, 6), Night(12, 8)], 12, 7, 3, _Zone)!.Late, Is.False);

        void AverageEnd_WhenLateRunsSettingIsTwo_ShouldJudgeOnTheLastTwoRuns() =>
            Assert.That(BackupPlannerRules.AverageEnd([Night(10, 5), Night(11, 8), Night(12, 8)], 12, 7, 2, _Zone)!.Late, Is.True);

        void AverageEnd_WhenFewerThanThreeRuns_ShouldNotBeLate() =>
            Assert.That(BackupPlannerRules.AverageEnd([Night(10, 9), Night(11, 9)], 12, 7, 3, _Zone)!.Late, Is.False);

        string Duration_ShouldReadNaturally(int minutes) => BackupPlannerRules.Duration(minutes);
    }

    private static readonly string?[] ParseHours_WhenEmptyOrWrong_ShouldFallBackToTheBackupsCases =
    [
        null,
        "",
        "24-8",
        "18",
        "a-b",
        "-1-8",
    ];

    private static readonly (string schedule, int start, string? expected)[] Shift_WhenBlockIsDragged_ShouldKeepTheDaysAndMoveTheTimeCases =
    [
        ("21:00", 10 * 60, "22:00"),
        ("mon..fri 21:00", 10 * 60 + 30, "mon..fri 22:30"),
        ("mon 21:00", 13 * 60, "tue 01:00"),
        ("sat,sun 00:30", 11 * 60, "fri,sat 23:00"),
        ("daily", 13 * 60, "01:00"),
        ("*-01 02:00", 13 * 60, null),
        ("00:30:00", 13 * 60, "01:00"),
        ("*-*-* 0:30", 13 * 60, "01:00"),
        ("Mon..Fri 00:30", 11 * 60, "sun..thu 23:00"),
    ];

    private static BackupRunDto Night(int day, int endHour, int endMinute = 0) => new()
    {
        DatacenterId = "cob", JobId = "job1", Start = At(day, 22), ScheduledAt = At(day, 22), End = At(day + 1, endHour, endMinute)
    };
}
