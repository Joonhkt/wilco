using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using static Entities.Localization.Text;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Infrastructure: single RAM threshold, packages, three-step wizard,
///     resume of a maintenance, dated scheduling, named slow OSDs.
/// </summary>
[TestFixture]
public sealed class InfraDesignRulesTests
{
    /// <summary>The information step "no Ceph" / "guards lifted" carries the label of the noout setting, not its setting.</summary>
    [Test]
    public void NooutSetByUs_WhenTheStepOnlyToldNoCephOrWaived_ShouldBeFalse()
    {
        JobDto With(string message) => Interrupted() with
        {
            Steps = [new JobStepDto { Index = 0, Label = Messages.Maintenance_Step_NooutSet, State = JobState.Ok, Message = message }]
        };

        Assert.Multiple(() =>
        {
            Assert.That(MaintenanceResume.NooutSetByUs(With(Messages.Maintenance_Plan_NooutNoCeph)), Is.False, "pas de Ceph");
            Assert.That(MaintenanceResume.NooutSetByUs(With(Messages.Maintenance_Plan_NooutWaived)), Is.False, "gardes levées");
            Assert.That(MaintenanceResume.NooutSetByUs(With(Messages.Maintenance_NooutAlready)), Is.False, "déjà posé");
            Assert.That(MaintenanceResume.NooutSetByUs(With(Messages.Maintenance_NooutSet)), Is.True, "posé par elle");
        });
    }

    /// <summary>The mark written just before the noout order belongs to the maintenance cut during that order, never to anyone else's flag.</summary>
    [TestCase(JobState.Interrupted, 5, true)]
    [TestCase(JobState.Cancelled, 5, true)]
    [TestCase(JobState.Error, 5, true)]
    [TestCase(JobState.Ok, 5, false)]
    [TestCase(JobState.Interrupted, -60, false)]
    [TestCase(JobState.Interrupted, 3600, false)]
    [TestCase(JobState.Interrupted, null, false)]
    public void NooutOrdered_WhenTheOrderWasCut_ShouldOnlyTrustAMarkWrittenDuringItsStep(JobState state, int? markedAfter, bool expected)
    {
        var start = new DateTimeOffset(2026, 12, 25, 6, 0, 0, TimeSpan.Zero);
        var job = Interrupted() with
        {
            Steps = [new JobStepDto { Index = 0, Label = Messages.Maintenance_Step_NooutSet, State = state, StartedAt = start, EndedAt = start.AddSeconds(30) }]
        };

        Assert.That(MaintenanceResume.NooutOrdered(job, markedAfter is { } s ? start.AddSeconds(s) : null), Is.EqualTo(expected));
    }

    /// <summary>A big node carries the identity of all its machines: its resume data exceed the former limit of the column.</summary>
    [Test]
    public void ResumeData_WhenManyMachinesAreKept_ShouldComeBackWhole()
    {
        var machines = Enumerable.Range(100, 200).Select(id => new GuestIdentity("dc", id, $"vm-{id}", DateTimeOffset.UnixEpoch, new string('a', 64))).ToList();
        var json = MaintenanceResume.Serialize(new MaintenanceResumeData { Node = "n1", Request = new MaintenanceRequest(), Guests = machines });

        Assert.Multiple(() =>
        {
            Assert.That(json, Has.Length.GreaterThan(8000));
            Assert.That(MaintenanceResume.Deserialize(json)?.Guests.Select(g => (g.VmId, g.Name, g.Fingerprint)), Is.EqualTo(machines.Select(g => (g.VmId, g.Name, g.Fingerprint))));
        });
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ResumeData_WhenSerialized_ShouldRoundTripAndReadWhatTheDonePhasesSet", ResumeData_WhenSerialized_ShouldRoundTripAndReadWhatTheDonePhasesSet),
            ("ShutDownLeft_WhenVmsWereRestartedElsewhere_ShouldOfferOnlyThoseStillStopped", ShutDownLeft_WhenVmsWereRestartedElsewhere_ShouldOfferOnlyThoseStillStopped),
            ("ShutDownLeft_WhenTheShutdownWasCutHalfway_ShouldOfferTheVmNotedByThisJob", ShutDownLeft_WhenTheShutdownWasCutHalfway_ShouldOfferTheVmNotedByThisJob),
            ("SuggestShutdown_WhenThePlaceIsShort_ShouldProposeTheBiggestVmsFirstUntilTheRestFits", SuggestShutdown_WhenThePlaceIsShort_ShouldProposeTheBiggestVmsFirstUntilTheRestFits),
            ("Prepare_WhenResuming_ShouldKeepTheDonePhasesAndReplanTheRest", Prepare_WhenResuming_ShouldKeepTheDonePhasesAndReplanTheRest),
            ("Validate_WhenOutOfRangeOrCriticalBelowWarning_ShouldRefuse", Validate_WhenOutOfRangeOrCriticalBelowWarning_ShouldRefuse),
            ("Summary_WhenTheKernelIsUpdated_ShouldSayItsVersionsAndCountTheOthers", Summary_WhenTheKernelIsUpdated_ShouldSayItsVersionsAndCountTheOthers),
            ("CanResume_WhenJobStoppedBeforeTheEnd_ShouldNeedItsData", CanResume_WhenJobStoppedBeforeTheEnd_ShouldNeedItsData),
            ("Resume_WhenOldOrSupersededOrChecksAreStale_ShouldRefuseOrRedoTheChecks", Resume_WhenOldOrSupersededOrChecksAreStale_ShouldRefuseOrRedoTheChecks),
            ("Validator_WhenShutdownVmsOrManualOperationsAreWrong_ShouldRefuse", Validator_WhenShutdownVmsOrManualOperationsAreWrong_ShouldRefuse),
            ("Resolve_WhenTheDatacenterHasItsOwn_ShouldUseThemAndKeepCriticalAboveWarning", Resolve_WhenTheDatacenterHasItsOwn_ShouldUseThemAndKeepCriticalAboveWarning),
            ("Normalize_WhenShutdown_ShouldKeepWhatComesAfterAndAddControl", Normalize_WhenShutdown_ShouldKeepWhatComesAfterAndAddControl),
            ("Resumable_WhenSentToTheInterface_ShouldBeABooleanWithoutTheResumeData", Resumable_WhenSentToTheInterface_ShouldBeABooleanWithoutTheResumeData),
            ("SlowOsdLabels_WhenOsdsAreSlow_ShouldNameEachWithItsHostAndLatency", SlowOsdLabels_WhenOsdsAreSlow_ShouldNameEachWithItsHostAndLatency),
            ("List_WhenJoiningNames_ShouldUseTheFrenchWay", List_WhenJoiningNames_ShouldUseTheFrenchWay),
            ("Validate_WhenTheCriticalIsBelowTheWarningInService_ShouldSaySoWithBothValues", Validate_WhenTheCriticalIsBelowTheWarningInService_ShouldSaySoWithBothValues),
            ("Validator_WhenAListIsNullInTheJson_ShouldRefuseInsteadOfFailing", Validator_WhenAListIsNullInTheJson_ShouldRefuseInsteadOfFailing),
            ("Plan_WhenShuttingDown_ShouldWaitForThePowerOnThenControl", Plan_WhenShuttingDown_ShouldWaitForThePowerOnThenControl),
            ("NeedsRestart_ShouldNameKernelsAndMicrocodeOnly", NeedsRestart_ShouldNameKernelsAndMicrocodeOnly),
            ("""IsKernel_WhenTheKernelHelperScriptsAreUpdated_ShouldNotCallItAKernel ("proxmox-kernel-helper")""", () => IsKernel_WhenTheKernelHelperScriptsAreUpdated_ShouldNotCallItAKernel("proxmox-kernel-helper")),
            ("""IsKernel_WhenTheKernelHelperScriptsAreUpdated_ShouldNotCallItAKernel ("pve-kernel-helper")""", () => IsKernel_WhenTheKernelHelperScriptsAreUpdated_ShouldNotCallItAKernel("pve-kernel-helper")),
            ("ScheduleLabel_WhenScheduling_ShouldGiveTheDayAndTheHour", ScheduleLabel_WhenScheduling_ShouldGiveTheDayAndTheHour),
            ("SlowOsdLabels_WhenCephNamesAnOsdWhoseLatencyIsLow_ShouldNotShowItsLatency", SlowOsdLabels_WhenCephNamesAnOsdWhoseLatencyIsLow_ShouldNotShowItsLatency),
            ("Ordered_WhenPackagesAreListed_ShouldPutTheKernelFirstThenSecurity", Ordered_WhenPackagesAreListed_ShouldPutTheKernelFirstThenSecurity),
            ("ReservePercent_WhenGivenTheWarning_ShouldKeepFreeWhatIsAbove (80, 20)", () => ReservePercent_WhenGivenTheWarning_ShouldKeepFreeWhatIsAbove(80, 20)),
            ("ReservePercent_WhenGivenTheWarning_ShouldKeepFreeWhatIsAbove (100, 0)", () => ReservePercent_WhenGivenTheWarning_ShouldKeepFreeWhatIsAbove(100, 0)),
            ("ReservePercent_WhenGivenTheWarning_ShouldKeepFreeWhatIsAbove (50, 50)", () => ReservePercent_WhenGivenTheWarning_ShouldKeepFreeWhatIsAbove(50, 50)),
            ("MaintenanceCeiling_WhenTheCeilingIsTheCritical_ShouldKeepIt", () => MaintenanceCeiling_ShouldStayBetweenWarningAndCritical(80, 95, 95, 95)),
            ("MaintenanceCeiling_WhenAboveTheDatacenterCritical_ShouldStopAtTheCritical", () => MaintenanceCeiling_ShouldStayBetweenWarningAndCritical(80, 92, 95, 92)),
            ("MaintenanceCeiling_WhenBelowTheWarning_ShouldRiseToTheWarning", () => MaintenanceCeiling_ShouldStayBetweenWarningAndCritical(85, 98, 80, 85)),
            ("MaintenanceCeiling_WhenBetween_ShouldKeepTheSetting", () => MaintenanceCeiling_ShouldStayBetweenWarningAndCritical(80, 95, 90, 90)),
            ("Severity_WhenTheRamGrows_ShouldWarnThenBecomeCritical (0.79, null)", () => Severity_WhenTheRamGrows_ShouldWarnThenBecomeCritical(0.79, null)),
            ("Severity_WhenTheRamGrows_ShouldWarnThenBecomeCritical (0.80, HealthSeverity.Warning)", () => Severity_WhenTheRamGrows_ShouldWarnThenBecomeCritical(0.80, HealthSeverity.Warning)),
            ("Severity_WhenTheRamGrows_ShouldWarnThenBecomeCritical (0.95, HealthSeverity.Critical)", () => Severity_WhenTheRamGrows_ShouldWarnThenBecomeCritical(0.95, HealthSeverity.Critical)),
            ("Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch (false, false, false, WizardStep.Prepare)", () => Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch(false, false, false, WizardStep.Prepare)),
            ("Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch (true, false, false, WizardStep.Verify)", () => Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch(true, false, false, WizardStep.Verify)),
            ("Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch (true, true, true, WizardStep.Verify)", () => Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch(true, true, true, WizardStep.Verify)),
            ("Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch (true, true, false, WizardStep.Launch)", () => Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch(true, true, false, WizardStep.Launch)));

        void ShutDownLeft_WhenVmsWereRestartedElsewhere_ShouldOfferOnlyThoseStillStopped()
        {
            // 3 VMs stopped, one started again by the job, one by a "Bring back" (no longer stopped): the 3rd remains.
            var job = Interrupted() with
            {
                Steps =
                [
                    new JobStepDto { Index = 1, Label = F(Messages.Maintenance_Step_Shutdown, "a", 101), State = JobState.Ok },
                    new JobStepDto { Index = 2, Label = F(Messages.Maintenance_Step_Shutdown, "b", 102), State = JobState.Ok },
                    new JobStepDto { Index = 3, Label = F(Messages.Maintenance_Step_Shutdown, "c", 103), State = JobState.Ok },
                    new JobStepDto { Index = 4, Label = F(Messages.Maintenance_Step_Restart, "a", 101), State = JobState.Ok }
                ]
            };
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceResume.ShutDownLeft(job, [Noted(101, "a"), Noted(103, "c")]), Is.EqualTo(new Dictionary<int, string> { [103] = "c" }));
                Assert.That(MaintenanceResume.ShutDownLeft(job, []), Is.Empty, "toutes rallumées : plus de bouton");
                Assert.That(MaintenanceResume.ShutDownLeft(job with { State = JobState.Ok }, [Noted(103, "c")]), Is.Empty, "maintenance allée au bout");
            });
            ShutDownGuestDto Noted(int vmId, string name) => new(vmId, name, "another-job");
        }

        void ShutDownLeft_WhenTheShutdownWasCutHalfway_ShouldOfferTheVmNotedByThisJob()
        {
            var job = Interrupted() with
            {
                Steps =
                [
                    new JobStepDto { Index = 1, Label = F(Messages.Maintenance_Step_Shutdown, "a", 101), State = JobState.Interrupted },
                    new JobStepDto { Index = 2, Label = "b (102) n1 → n2", State = JobState.Interrupted }
                ]
            };
            ShutDownGuestDto[] noted = [new(101, "a", job.Id), new(102, "b", job.Id), new(103, "c", "another-job")];
            Assert.That(MaintenanceResume.ShutDownLeft(job, noted), Is.EqualTo(new Dictionary<int, string> { [101] = "a", [102] = "b" }));
        }

        void ResumeData_WhenSerialized_ShouldRoundTripAndReadWhatTheDonePhasesSet()
        {
            var data = new MaintenanceResumeData
            {
                Node = "n1", Request = new MaintenanceRequest { ShutdownVmIds = [104], ManualOperations = MaintenanceOperations.Return },
                Operations = MaintenanceOperations.Evacuate | MaintenanceOperations.Return, UpdateMode = MaintenanceUpdateMode.Ssh, Parallelism = 3
            };
            var job = Interrupted() with
            {
                Steps =
                [
                    new JobStepDto { Index = 0, Label = Messages.Maintenance_Step_NooutSet, State = JobState.Ok, Message = Messages.Maintenance_NooutSet },
                    new JobStepDto { Index = 1, Label = F(Messages.Maintenance_Step_Shutdown, "agt test", 104), State = JobState.Ok },
                    new JobStepDto { Index = 2, Label = F(Messages.Maintenance_Step_Shutdown, "eval-2", 105), State = JobState.Error },
                    new JobStepDto { Index = 3, Label = "x", State = JobState.Ok, Message = F(Messages.Maintenance_HaAlreadyOn, "n1") }
                ]
            };

            var read = MaintenanceResume.Deserialize(MaintenanceResume.Serialize(data));

            Assert.Multiple(() =>
            {
                Assert.That(read, Is.Not.Null);
                Assert.That((read!.Node, read.Operations, read.UpdateMode, read.Parallelism), Is.EqualTo((data.Node, data.Operations, data.UpdateMode, 3)));
                Assert.That(read.Request.ShutdownVmIds, Is.EqualTo(new[] { 104 }));
                Assert.That(read.Request.ManualOperations, Is.EqualTo(MaintenanceOperations.Return));
                Assert.That(MaintenanceResume.Deserialize("pas du json"), Is.Null);
                Assert.That(MaintenanceResume.NooutSetByUs(job), Is.True);
                Assert.That(MaintenanceResume.NooutSetByUs(Interrupted()), Is.False);
                Assert.That(MaintenanceResume.HaMaintenanceKept(job, "n1"), Is.True);
                // Resume: the HA maintenance step had succeeded, the replayed subtask found it "already there": it belongs to this job.
                var replayed = job with
                {
                    Steps = [.. job.Steps, new JobStepDto { Index = 4, Label = F(Messages.Maintenance_Step_HaEnable, "n1"), State = JobState.Ok, Message = "ok" }]
                };
                Assert.That(MaintenanceResume.HaEnabledByUs(replayed, "n1"), Is.True);
                Assert.That(MaintenanceResume.HaMaintenanceKept(replayed, "n1"), Is.False, "posée par ce job : levée à la fin, jamais laissée");
                Assert.That(MaintenanceResume.HaEnabledByUs(job, "n1"), Is.False);
                // "set noout" replayed by a resume: the flag found there stays with the maintenance that set it.
                Assert.That(MaintenanceResume.NooutFoundMessage(setByUs: true), Is.EqualTo(Messages.Maintenance_NooutSet));
                Assert.That(MaintenanceResume.NooutFoundMessage(setByUs: false), Is.EqualTo(Messages.Maintenance_NooutAlready));
                Assert.That(MaintenanceResume.ShutDown(job), Is.EqualTo(new Dictionary<int, string> { [104] = "agt test" }), "seules les VM vraiment éteintes");
                Assert.That(MaintenanceResume.Baseline(["OSDMAP_FLAGS", "OSD_DOWN", "POOL_NO_REDUNDANCY"]), Is.EquivalentTo(new[] { "POOL_NO_REDUNDANCY" }),
                    "les alertes de la maintenance elle-même sont attendues au contrôle");
            });
        }

        void SuggestShutdown_WhenThePlaceIsShort_ShouldProposeTheBiggestVmsFirstUntilTheRestFits()
        {
            const long gb = 1L << 30;
            // Two other 100 GB nodes with 70 GB used, 80% threshold: 2 × 10 GB of room.
            IReadOnlyList<MaintenanceNodeLoad> nodes =
            [
                new("n1", true, 50 * gb, 100 * gb), new("n2", true, 70 * gb, 100 * gb), new("n3", true, 70 * gb, 100 * gb)
            ];
            var moving = new[] { (101, 8 * gb), (102, 12 * gb), (103, 6 * gb), (104, 4 * gb) };

            var suggestion = MaintenancePlanner.SuggestShutdown(nodes, "n1", moving, reservePercent: 20);
            var none = MaintenancePlanner.SuggestShutdown(nodes, "n1", moving.Take(2), reservePercent: 20);

            Assert.Multiple(() =>
            {
                Assert.That(suggestion, Is.EqualTo(new[] { 102 }), "30 Go à placer, 20 Go de place : la plus grosse suffit");
                Assert.That(none, Is.Empty, "tout tient");
            });
        }

        void Prepare_WhenResuming_ShouldKeepTheDonePhasesAndReplanTheRest()
        {
            var now = new DateTimeOffset(2026, 10, 18, 9, 0, 0, TimeSpan.Zero);

            var resumed = JobResume.Prepare(Interrupted(), "b@x.example", now);

            Assert.Multiple(() =>
            {
                Assert.That(resumed.State, Is.EqualTo(JobState.Running));
                Assert.That(resumed.EndedAt, Is.Null);
                Assert.That((resumed.RequestedBy, resumed.ResumedBy, resumed.ResumedAt), Is.EqualTo(("a@x.example", (string?)"b@x.example", (DateTimeOffset?)now)), "les deux auteurs");
                Assert.That(resumed.OperationNumber, Is.EqualTo("23871.26A-3"));
                Assert.That(resumed.Phases.Select(p => p.Planned), Is.EqualTo(new[] { true, false, false }));
                Assert.That(resumed.Steps.Select(s => s.State), Is.EqualTo(new[] { JobState.Ok, JobState.Ok, JobState.Skipped }), "l'aboutie reste, l'échouée est refaite");
                Assert.That(resumed.Steps[2].Message, Is.EqualTo(Messages.Jobs_StepResumed));
                Assert.That(JobPhases.Next(resumed, cancelled: false).Phase, Is.EqualTo(1), "la suite repart d'Évacuer");
                // The subtask reschedules its two steps; one counter per pass (3 steps, not 5), the earlier failure no longer counts.
                var replanned = resumed with
                {
                    Steps = [.. resumed.Steps, new JobStepDto { Index = 3, Label = "web-01 → n2", Phase = 1, State = JobState.Ok },
                        new JobStepDto { Index = 4, Label = "web-02 → n2", Phase = 1, State = JobState.Error }]
                };
                Assert.That((replanned.Steps.Count, replanned.StepTotal, replanned.Done, replanned.Failed), Is.EqualTo((5, 3, 3, 1)));
                // The resumed evacuation only reschedules the VM that stayed; web-01, already migrated, stays counted (3 steps, not 2).
                var onlyFailed = resumed with
                {
                    Steps = [.. resumed.Steps, new JobStepDto { Index = 3, Label = "web-02 → n3", Phase = 1, State = JobState.Ok }]
                };
                Assert.That((onlyFailed.StepTotal, onlyFailed.Done, onlyFailed.Succeeded, onlyFailed.Failed), Is.EqualTo((3, 3, 3, 0)));
                Assert.That(resumed.StepTotal, Is.EqualTo(3), "avant la replanification : les étapes d'avant comptent toutes");
            });
        }

        void Validate_WhenOutOfRangeOrCriticalBelowWarning_ShouldRefuse()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RamThresholdRules.Validate(null), Is.Null);
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto()), Is.Null, "vide : ceux des Paramètres");
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto { RamWarningPercent = 75, RamCriticalPercent = 90 }), Is.Null);
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto { RamWarningPercent = 40 }), Does.Contain("50"));
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto { RamCriticalPercent = 101 }), Does.Contain("100"));
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto { RamWarningPercent = 90, RamCriticalPercent = 80 }),
                    Is.EqualTo(Messages.Datacenter_RamThreshold_Order));
            });
        }

        void Summary_WhenTheKernelIsUpdated_ShouldSayItsVersionsAndCountTheOthers()
        {
            Assert.Multiple(() =>
            {
                Assert.That(PackageListRules.Summary([]), Is.Empty);
                Assert.That(PackageListRules.CopyText([P("zstd", "1.5.4", "1.5.5"), P("proxmox-kernel-6.8", "6.8.12-4", "6.8.12-5")]),
                    Is.EqualTo("proxmox-kernel-6.8 : 6.8.12-4 → 6.8.12-5\nzstd : 1.5.4 → 1.5.5"));
                Assert.That(PackageListRules.Summary([P("apt"), P("zstd")]), Is.EqualTo("2 paquets"));
                Assert.That(PackageListRules.Summary([P("proxmox-kernel-6.8", "6.8.12-4", "6.8.12-5"), P("apt")]), Is.EqualTo("noyau 6.8.12-4 → 6.8.12-5 + 1 paquet"));
                Assert.That(PackageListRules.Summary([P("pve-kernel-6.2")]), Is.EqualTo(Messages.Packages_Kernel), "versions inconnues");
            });
        }

        void CanResume_WhenJobStoppedBeforeTheEnd_ShouldNeedItsData()
        {
            var job = Interrupted();
            Assert.Multiple(() =>
            {
                Assert.That(JobResume.CanResume(job), Is.True);
                Assert.That(JobResume.FirstToRedo(job), Is.EqualTo(1));
                Assert.That(JobResume.CanResume(job with { ResumeData = null }), Is.False, "job d'avant la reprise");
                Assert.That(JobResume.CanResume(job with { State = JobState.Ok }), Is.False);
                Assert.That(JobResume.CanResume(job with { State = JobState.Running, EndedAt = null }), Is.False, "il tourne");
                // "With warnings" without a failed action (go-ahead passed) = went to the end, no "Resume".
                var warned = job with { State = JobState.Warning, Steps = [.. job.Steps.Select(s => s.State == JobState.Error ? s with { State = JobState.Skipped, Passed = true } : s)] };
                Assert.That(JobResume.RanToEnd(warned), Is.True);
                Assert.That(JobResume.CanResume(warned), Is.False, "allé au bout : rien à reprendre");
                Assert.That(JobResume.RanToEnd(job), Is.False, "interrompu : se reprend");
            });
        }

        // Maintenance: a late resume, or one overtaken by a more recent maintenance, is refused; the earlier checks are never used.
        void Resume_WhenOldOrSupersededOrChecksAreStale_ShouldRefuseOrRedoTheChecks()
        {
            var start = new DateTimeOffset(2026, 11, 3, 22, 56, 0, TimeSpan.Zero);
            var job = Interrupted() with { StartedAt = start, EndedAt = start.AddMinutes(5) };
            var data = new MaintenanceResumeData { Node = "pve-demo1" };
            var max = TimeSpan.FromHours(2);
            (string, DateTimeOffset, IReadOnlyCollection<string>) Other(string id, int hours, params string[] nodes) => (id, start.AddHours(hours), nodes);

            var resumed = JobResume.Prepare(job, "b@x.example", start.AddHours(1), alsoRedo: [0]);

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceResume.ResumeRefusal(job, data, [], max, start.AddHours(1)), Is.Null, "dans le délai, rien de plus récent");
                Assert.That(MaintenanceResume.ResumeRefusal(job, data, [], max, start.AddHours(3)), Is.EqualTo(MaintenanceResume.RefusedOld), "finie depuis plus de 2 h");
                Assert.That(MaintenanceResume.ResumeRefusal(job, data, [Other("j2", 1, "pve-demo1")], max, start.AddHours(1)), Is.EqualTo(MaintenanceResume.RefusedNewer));
                Assert.That(MaintenanceResume.ResumeRefusal(job, data, [Other("j2", 1, "pve-demo2")], max, start.AddHours(1)), Is.Null, "autre nœud");
                Assert.That(MaintenanceResume.ResumeRefusal(job, data, [Other("j2", -1, "pve-demo1")], max, start.AddHours(1)), Is.Null, "plus ancienne");
                Assert.That(MaintenanceResume.ResumeRefusal(job, data, [Other("j1", 1, "pve-demo1")], max, start.AddHours(1)), Is.Null, "elle-même");
                Assert.That(MaintenanceResume.ResumeRefusal(job, data, [Other("j2", 1, "pve-demo1", "pve-demo2")], max, start.AddHours(3)), Is.EqualTo(MaintenanceResume.RefusedNewer), "cluster");
                Assert.That(MaintenanceResume.ChecksToRedo(job, powerSent: false), Is.EqualTo(new[] { 0 }), "repart d'Évacuer : les vérifications d'abord");
                Assert.That(MaintenanceResume.ChecksToRedo(job, powerSent: true), Is.Empty, "redémarrage parti : le nœud est éteint");
                Assert.That(MaintenanceResume.ChecksToRedo(job with { Steps = [.. job.Steps.Select(x => x with { State = JobState.Error })] }, powerSent: false), Is.Empty, "déjà à refaire");
                Assert.That(resumed.Phases.Select(p => p.Planned), Is.EqualTo(new[] { false, false, false }), "vérifications replanifiées");
                Assert.That(resumed.Steps[0].Resumed, Is.True, "l'ancien résultat reste à l'historique, la sous-tâche replanifie les siens");
                Assert.That(JobPhases.Next(resumed, cancelled: false).Phase, Is.EqualTo(0), "les vérifications passent avant « Évacuer »");
            });
        }

        // ============================================================================ request: VMs to stop, manual steps
        void Validator_WhenShutdownVmsOrManualOperationsAreWrong_ShouldRefuse()
        {
            var ok = new MaintenanceRequest { ShutdownVmIds = [101, 102], ManualOperations = MaintenanceOperations.Evacuate };
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceValidator.Request(ok, 10), Is.Null);
                Assert.That(MaintenanceValidator.Request(ok with { ShutdownVmIds = [0] }, 10), Is.EqualTo(Messages.Maintenance_Validation_Unknown));
                Assert.That(MaintenanceValidator.Request(ok with { ManualOperations = (MaintenanceOperations)4096 }, 10), Is.EqualTo(Messages.Maintenance_Validation_Unknown));
                Assert.That(MaintenanceValidator.Request(ok with { ShutdownVmIds = [.. Enumerable.Range(1, MaintenanceValidator.MaxShutdownVms + 1)] }, 10),
                    Is.EqualTo(Messages.Maintenance_Validation_Unknown));
            });
        }

        // ============================================================================ single RAM threshold
        void Resolve_WhenTheDatacenterHasItsOwn_ShouldUseThemAndKeepCriticalAboveWarning()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RamThresholdRules.Resolve(null, 80, 95), Is.EqualTo((80, 95)), "ceux des Paramètres");
                Assert.That(RamThresholdRules.Resolve(new HealthThresholdsDto { RamWarningPercent = 70 }, 80, 95), Is.EqualTo((70, 95)));
                Assert.That(RamThresholdRules.Resolve(new HealthThresholdsDto { RamWarningPercent = 90, RamCriticalPercent = 85 }, 80, 95), Is.EqualTo((90, 90)),
                    "critique jamais sous l'avertissement");
                Assert.That(RamThresholdRules.Resolve(null, 20, 120), Is.EqualTo((50, 100)), "bornes 50 à 100 %");
            });
        }

        // ============================================================================ "Stop" then "Start again and check"
        void Normalize_WhenShutdown_ShouldKeepWhatComesAfterAndAddControl()
        {
            var requested = MaintenanceOperations.Prepare | MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown | MaintenanceOperations.Return;

            var (operations, adjustments) = MaintenancePlanner.Normalize(requested, nodeEmpty: false, pendingReturn: 0);

            Assert.Multiple(() =>
            {
                Assert.That(operations, Is.EqualTo(requested | MaintenanceOperations.Control), "Récupérer gardé, Contrôler ajouté");
                Assert.That(adjustments, Is.EqualTo(new[] { Messages.Maintenance_Adjust_AfterShutdown }));
                Assert.That(MaintenancePlanner.ShutdownOnly.HasFlag(MaintenancePlanner.AfterShutdown), Is.True, "le préréglage « Arrêter » récupère aussi");
            });
        }

        void Resumable_WhenSentToTheInterface_ShouldBeABooleanWithoutTheResumeData()
        {
            var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
            var json = System.Text.Json.JsonSerializer.Serialize(Interrupted() with { ResumeData = new string('x', 8000) }, options);
            var read = System.Text.Json.JsonSerializer.Deserialize<JobDto>(json, options)!;

            Assert.Multiple(() =>
            {
                Assert.That(json, Does.Not.Contain("resumeData").And.Contain("\"resumable\":true"), "8 Ko jamais envoyés à tous");
                Assert.That(JobResume.CanResume(read), Is.True, "l'interface sait qu'il se reprend");
            });
        }

        // ============================================================================ named slow OSDs
        void SlowOsdLabels_WhenOsdsAreSlow_ShouldNameEachWithItsHostAndLatency()
        {
            CephOsdHostDto[] hosts =
            [
                new() { Name = "pve2", Osds = [new CephOsdDto { Id = 4, Name = "osd.4", ApplyLatencyMs = 182, CommitLatencyMs = 90 }, new CephOsdDto { Id = 5, Name = "osd.5", ApplyLatencyMs = 3 }] },
                new() { Name = "pve3", Osds = [new CephOsdDto { Id = 7, Name = "osd.7" }] }
            ];
            CephCheckDto[] checks = [new() { Code = "SLOW_OPS", Severity = "HEALTH_WARN", Message = "1 slow ops, oldest one blocked on osd.7" }];

            var labels = CephPageRules.SlowOsdLabels(hosts, 100, checks);

            Assert.That(labels, Is.EqualTo(new[] { "osd.4 lent (pve2, 182 ms)", "osd.7 lent (pve3)" }));
        }

        void List_WhenJoiningNames_ShouldUseTheFrenchWay()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Words.List([]), Is.Empty);
                Assert.That(Words.List(["a"]), Is.EqualTo("a"));
                Assert.That(Words.List(["eval-test-1", "eval-test-2"]), Is.EqualTo("eval-test-1 et eval-test-2"));
                Assert.That(Words.List(["a", "b", "c", "d", "e"]), Is.EqualTo("a, b, c et 2 autres"));
            });
        }

        void Validate_WhenTheCriticalIsBelowTheWarningInService_ShouldSaySoWithBothValues()
        {
            Assert.Multiple(() =>
            {
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto { RamCriticalPercent = 70 }, 80, 95), Does.Contain("70 %").And.Contain("80 %"),
                    "critique du DC sous l'avertissement des Paramètres : refusé, plus remonté sans rien dire");
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto { RamWarningPercent = 97 }, 80, 95), Does.Contain("95 %").And.Contain("97 %"));
                Assert.That(RamThresholdRules.Validate(new HealthThresholdsDto { RamCriticalPercent = 85 }, 80, 95), Is.Null);
            });
        }

        void Validator_WhenAListIsNullInTheJson_ShouldRefuseInsteadOfFailing()
        {
            var request = System.Text.Json.JsonSerializer.Deserialize<MaintenanceRequest>("""{ "excludedNodes": null }""", Integration.ApiFactory.Json)!;

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceValidator.Request(request, 10), Is.EqualTo(Messages.Maintenance_Validation_Unknown));
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { ExcludedNodes = ["pve 2"] }, 10), Is.EqualTo(Messages.Maintenance_Validation_Unknown));
                Assert.That(MaintenanceValidator.Request(new MaintenanceRequest { ExcludedNodes = ["pve2"] }, 10), Is.Null);
            });
        }

        void Plan_WhenShuttingDown_ShouldWaitForThePowerOnThenControl()
        {
            var facts = new MaintenanceFacts(false, false, false, 2, 0, 0, MaintenanceUpdateMode.Manual, MaintenanceRebootMode.IfRequired, false, false, 1);

            var plan = MaintenancePlanner.Plan("n1", MaintenanceOperations.Evacuate | MaintenanceOperations.Shutdown | MaintenanceOperations.Control, facts);

            Assert.Multiple(() =>
            {
                Assert.That(plan.Single(p => p.Operation == MaintenanceOperations.Shutdown).Actions[^1], Is.EqualTo(F(Messages.Maintenance_Plan_ShutdownEnd, "n1")));
                Assert.That(plan.Single(p => p.Operation == MaintenanceOperations.Control).Actions[0], Is.EqualTo(F(Messages.Maintenance_Plan_PowerOnWait, "n1")));
            });
        }

        void NeedsRestart_ShouldNameKernelsAndMicrocodeOnly() =>
            Assert.That(new[] { "proxmox-kernel-6.14.11-2-pve-signed", "pve-kernel-6.2", "linux-image-amd64", "proxmox-default-kernel", "intel-microcode", "amd64-microcode",
                "openssl", "pve-manager", "proxmox-kernel-helper", "linux-libc-dev" }.TakeWhile(PackageListRules.NeedsRestart).Count(), Is.EqualTo(6));

        void IsKernel_WhenTheKernelHelperScriptsAreUpdated_ShouldNotCallItAKernel(string package)
        {
            Assert.Multiple(() =>
            {
                Assert.That(PackageListRules.IsKernel(package), Is.False, "proxmox-boot-tool, pas un noyau");
                Assert.That(PackageListRules.Summary([P(package, "8.1.0", "8.1.1"), P("apt")]), Is.EqualTo("2 paquets"));
            });
        }

        void ScheduleLabel_WhenScheduling_ShouldGiveTheDayAndTheHour()
        {
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceScheduleRules.ScheduleLabel(new DateOnly(2026, 10, 18), new TimeOnly(1, 0)), Is.EqualTo("Programmer le 18/10 à 01:00"));
                Assert.That(MaintenanceScheduleRules.ScheduleLabel(null, new TimeOnly(1, 0)), Is.EqualTo("Programmer"), "saisie incomplète");
            });
        }

        void SlowOsdLabels_WhenCephNamesAnOsdWhoseLatencyIsLow_ShouldNotShowItsLatency()
        {
            CephOsdHostDto[] hosts = [new() { Name = "pve3", Osds = [new CephOsdDto { Id = 7, Name = "osd.7", ApplyLatencyMs = 4 }] }];
            CephCheckDto[] checks = [new() { Code = "SLOW_OPS", Severity = "HEALTH_WARN", Message = "1 slow ops, oldest one blocked on osd.7" }];

            Assert.That(CephPageRules.SlowOsdLabels(hosts, 100, checks), Is.EqualTo(new[] { "osd.7 lent (pve3)" }), "« lent » avec 4 ms se contredirait");
        }

        void Ordered_WhenPackagesAreListed_ShouldPutTheKernelFirstThenSecurity()
        {
            var ordered = PackageListRules.Ordered([P("zstd"), P("libssl3", security: true), P("proxmox-kernel-6.8", "6.8.12-4", "6.8.12-5"), P("apt")]);

            Assert.That(ordered.Select(p => p.Package), Is.EqualTo(new[] { "proxmox-kernel-6.8", "libssl3", "apt", "zstd" }));
        }

        void ReservePercent_WhenGivenTheWarning_ShouldKeepFreeWhatIsAbove(int warning, int expected) =>
            Assert.That(RamThresholdRules.ReservePercent(warning), Is.EqualTo(expected));

        void MaintenanceCeiling_ShouldStayBetweenWarningAndCritical(int warning, int critical, int ceiling, int expected) =>
            Assert.That(RamThresholdRules.MaintenanceCeiling((warning, critical), ceiling), Is.EqualTo(expected));

        void Severity_WhenTheRamGrows_ShouldWarnThenBecomeCritical(double ratio, HealthSeverity? expected) =>
            Assert.That(RamThresholdRules.Severity(ratio, (80, 95)), Is.EqualTo(expected));

        // ============================================================================ a single wizard model
        void Current_WhenTheWizardAdvances_ShouldPrepareThenVerifyThenLaunch(bool chosen, bool previewed, bool blocked, WizardStep expected) =>
            Assert.That(WizardSteps.Current(chosen, previewed, blocked), Is.EqualTo(expected));
    }

    // ============================================================================ paquets

    private static PackageUpdateDto P(string name, string? from = null, string? to = null, bool security = false) =>
        new() { Package = name, OldVersion = from, Version = to, Security = security };

    // ============================================================================ resume of a maintenance

    private static JobDto Interrupted() => new()
    {
        Id = "j1", Tool = ToolIds.Maintenance, Title = "Maintenance de n1", DatacenterId = "dc", DatacenterName = "DC", RequestedBy = "a@x.example",
        State = JobState.Interrupted, EndedAt = DateTimeOffset.UnixEpoch, ResumeData = "{}", OperationNumber = "23871.26A-3",
        Phases =
        [
            new JobPhaseDto { Index = 0, Label = "Vérifier", Planned = true, State = JobState.Ok },
            new JobPhaseDto { Index = 1, Label = "Évacuer", Planned = true, State = JobState.Error },
            new JobPhaseDto { Index = 2, Label = "Récupérer", Planned = false, State = JobState.Skipped }
        ],
        Steps =
        [
            new JobStepDto { Index = 0, Label = "Quorum", Phase = 0, State = JobState.Ok },
            new JobStepDto { Index = 1, Label = "web-01 → n2", Phase = 1, State = JobState.Ok },
            new JobStepDto { Index = 2, Label = "web-02 → n2", Phase = 1, State = JobState.Error, Message = Messages.Jobs_StepInterrupted }
        ]
    };
}
