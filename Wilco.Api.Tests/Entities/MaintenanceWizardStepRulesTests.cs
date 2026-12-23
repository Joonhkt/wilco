using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of the maintenance wizard drawn from the preview, and cluster order, moved out of the page.</summary>
[TestFixture]
public sealed class MaintenanceWizardStepRulesTests
{
    private static MaintenancePreviewDto Preview(params MaintenanceGuestDto[] guests) =>
        new() { Datacenter = new DatacenterRef("dc", "DC", DatacenterProtection.Test), Node = "pve1", Guests = guests };

    private static MaintenanceGuestDto Guest(int vmId, string name, bool migratable = true, string status = "running") =>
        new() { VmId = vmId, Name = name, Migratable = migratable, Status = status };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("PlanChanges_WhenAVmArrivesOrATargetChanges_ShouldListWhatChanged", PlanChanges_WhenAVmArrivesOrATargetChanges_ShouldListWhatChanged),
            ("PlanChanges_WhenAStuckVmNowLeaves_ShouldSayItMigrates", PlanChanges_WhenAStuckVmNowLeaves_ShouldSayItMigrates),
            ("StepSub_WhenPreviewGiven_ShouldSumUpEachStep", StepSub_WhenPreviewGiven_ShouldSumUpEachStep),
            ("Ordered_WhenOrderChosen_ShouldPutUnknownNodesLast", Ordered_WhenOrderChosen_ShouldPutUnknownNodesLast),
            ("ShortLabel_WhenNonMigratableAndSomeShutDown_ShouldCountTheOthers", ShortLabel_WhenNonMigratableAndSomeShutDown_ShouldCountTheOthers),
            ("StepTitle_WhenLockedOrPlanned_ShouldExplain", StepTitle_WhenLockedOrPlanned_ShouldExplain),
            ("LaunchDetails_WhenShutdownAndManualSteps_ShouldGiveOneLineEach", LaunchDetails_WhenShutdownAndManualSteps_ShouldGiveOneLineEach),
            ("LaunchDetails_WhenNonMigratableAreShutDown_ShouldNameThemWithTheChosenOnes", LaunchDetails_WhenNonMigratableAreShutDown_ShouldNameThemWithTheChosenOnes),
            ("DroppedAndMoved_WhenNodeMoved_ShouldReorder", DroppedAndMoved_WhenNodeMoved_ShouldReorder),
            ("GuestName_WhenVmUnknownOrNoPreview_ShouldFallBackToItsNumber", GuestName_WhenVmUnknownOrNoPreview_ShouldFallBackToItsNumber),
            ("ShortLabel_WhenStoppedVmsStayOnTheNode_ShouldNotCountThemAsNonMigratable", ShortLabel_WhenStoppedVmsStayOnTheNode_ShouldNotCountThemAsNonMigratable),
            ("StuckRunning_WhenSomeCannotLeave_ShouldCountOnlyRunningOnes", StuckRunning_WhenSomeCannotLeave_ShouldCountOnlyRunningOnes),
            ("LaunchDetails_WhenNothingChosen_ShouldBeEmpty", LaunchDetails_WhenNothingChosen_ShouldBeEmpty),
            ("ReturnCount_WhenAWaitingVmIsLeftWhereItIs_ShouldNotCountIt", ReturnCount_WhenAWaitingVmIsLeftWhereItIs_ShouldNotCountIt),
            ("OpeningInPlaceAndCd_WhenScheduleReopenedOrNodeSwitched_ShouldRestoreOrClear", OpeningInPlaceAndCd_WhenScheduleReopenedOrNodeSwitched_ShouldRestoreOrClear),
            ("ShortLabel_WhenHaMovesSomeVms_ShouldNeverCountThemNonMigratableOrShutDown", ShortLabel_WhenHaMovesSomeVms_ShouldNeverCountThemNonMigratableOrShutDown),
            ("WhyLine_WhenNoRoomOrOtherReason_ShouldSayItPlainlyNameFirst", WhyLine_WhenNoRoomOrOtherReason_ShouldSayItPlainlyNameFirst),
            ("LoadMargin_WhenNeededAndFreeDisplayAlike_ShouldSayWhatIsLeft", LoadMargin_WhenNeededAndFreeDisplayAlike_ShouldSayWhatIsLeft),
            ("UpdatesStep_WhenUpdatesReadFailed_ShouldSayUnreadable", UpdatesStep_WhenUpdatesReadFailed_ShouldSayUnreadable));

        // Failed reading of updates: neither "up to date" nor "0 package", the timeline and the pill say "unreadable".
        void UpdatesStep_WhenUpdatesReadFailed_ShouldSayUnreadable()
        {
            var preview = Preview(Guest(1, "a")) with { UpdatesError = "apt illisible" };
            var check = new MaintenanceCheckDto { Code = "updates", Label = "Mises à jour", Status = MaintenanceCheckStatus.Info };
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Update, preview, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.EqualTo("illisible"));
                Assert.That(MaintenanceWizardStepRules.ShortLabel(check, preview, []), Is.EqualTo("illisible"));
                Assert.That(MaintenanceWizardStepRules.ShortLabel(check, preview with { UpdatesError = null }, []), Is.EqualTo("0 paquet"));
            });
        }

        // pve-node-13: "23 not migratable", "Shut down during the maintenance" for 24, while HA moves 23 of them.
        void ShortLabel_WhenHaMovesSomeVms_ShouldNeverCountThemNonMigratableOrShutDown()
        {
            var preview = Preview(Guest(1, "gatus", false), Guest(2, "kuma", false) with { HaMoved = true }, Guest(3, "netbox", false) with { HaMoved = true },
                Guest(4, "local", false));
            var stuck = new MaintenanceCheckDto { Code = "non-migratable", Label = "VM", Status = MaintenanceCheckStatus.Warning };
            var off = new MaintenanceCheckDto { Code = "shutdown-chosen", Label = "VM", Status = MaintenanceCheckStatus.Info, Guests = ["gatus (1)", "local (4)"] };
            var ha = new MaintenanceCheckDto { Code = "ha-moved", Label = "VM", Status = MaintenanceCheckStatus.Info, Guests = ["kuma", "netbox"] };
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.ShortLabel(stuck, preview, [1]), Is.EqualTo("1 non migrable"), "les VM de la HA partent");
                Assert.That(MaintenanceWizardStepRules.StuckRunning(preview), Is.EqualTo(2));
                Assert.That(MaintenanceWizardStepRules.ShortLabel(off, preview, [1]), Is.EqualTo("2 éteintes pendant la maintenance"), "le compte de la ligne, pas les seules choisies");
                Assert.That(MaintenanceWizardStepRules.ShortLabel(ha, preview, []), Is.EqualTo("2 déplacées par la HA"));
            });
        }

        void WhyLine_WhenNoRoomOrOtherReason_ShouldSayItPlainlyNameFirst()
        {
            var full = MaintenancePlanner.WhyLine("vm-dc-a", true, 4L << 30, 95, "pve-node-12", "4 Go ne tiennent sur aucun nœud sous la réserve (libre : 3,7 / 3,8 / 2,7 Go)");
            Assert.Multiple(() =>
            {
                Assert.That(full, Does.StartWith("vm-dc-a : 4 Go de RAM, les autres nœuds sont pleins à 95 %").And.EndWith("pve-node-12 la prendrait en passant la réserve"));
                Assert.That(full, Does.Not.Contain("libre"), "jamais le relevé libre par nœud");
                Assert.That(MaintenancePlanner.WhyLine("db", true, 1L << 30, 95, null, null), Does.Not.Contain("réserve"));
                Assert.That(MaintenancePlanner.WhyLine("usb", false, 0, 95, null, "Périphérique local : usb0"), Is.EqualTo("usb : Périphérique local : usb0"));
            });
        }

        // 335.2 GB to move, 335.2 GB free: the plan fills the nodes up to the threshold, 38 MB remain.
        void LoadMargin_WhenNeededAndFreeDisplayAlike_ShouldSayWhatIsLeft()
        {
            const long available = 359_920_000_000;
            Assert.Multiple(() =>
            {
                Assert.That(MaintenancePlanner.LoadMargin(available - (38L << 20), available), Does.Contain("il restera 38").And.Contain("Mo"));
                Assert.That(MaintenancePlanner.CheckText(new MaintenanceCheckDto { Code = "x", Label = "x", Message = "2 VM.", Guests = ["a (1)", "b (2)"] }), Is.EqualTo("2 VM. a (1), b (2)."));
                Assert.That(MaintenancePlanner.LoadMargin(available / 2, available), Is.Empty, "de la marge : rien à ajouter");
                Assert.That(MaintenancePlanner.LoadMargin(available + 1, available), Is.Empty, "ne tient pas : la phrase le dit déjà");
            });
        }

        void PlanChanges_WhenAVmArrivesOrATargetChanges_ShouldListWhatChanged()
        {
            var before = Preview(Guest(1, "web1") with { Target = "pve2" }, Guest(2, "db1") with { Target = "pve2" });
            var after = Preview(Guest(1, "web1") with { Target = "pve3" }, Guest(2, "db1") with { Target = "pve2" }, Guest(3, "new1") with { Target = "pve2" });
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.PlanChanges(before, after), Has.Count.EqualTo(2));
                Assert.That(MaintenanceWizardStepRules.PlanChanges(before, after).Single(l => l.Contains("new1", StringComparison.Ordinal)), Does.Contain("pve1"));
                Assert.That(MaintenanceWizardStepRules.PlanChanges(before, before), Is.Empty, "rien de changé : rien d'affiché");
                Assert.That(MaintenanceWizardStepRules.PlanChanges(null, after), Is.Empty, "premier aperçu");
            });
        }

        // "Remove the CD then migrate": never "stays in place → pve2", which says the opposite of the choice.
        void PlanChanges_WhenAStuckVmNowLeaves_ShouldSayItMigrates()
        {
            var before = Preview(Guest(1, "cd1", migratable: false), Guest(2, "web1") with { Target = "pve2" });
            var after = Preview(Guest(1, "cd1") with { Target = "pve2", EjectCd = true }, Guest(2, "web1"));
            var lines = MaintenanceWizardStepRules.PlanChanges(before, after);
            Assert.Multiple(() =>
            {
                Assert.That(lines, Is.EqualTo(new[] { "cd1 : CD retiré, puis migrée vers pve2", "web1 : reste sur place (au lieu de pve2)" }));
                Assert.That(MaintenanceWizardStepRules.PlanChanges(Preview(Guest(3, "db1")), Preview(Guest(3, "db1") with { Target = "pve3" })),
                    Is.EqualTo(new[] { "db1 : migrée vers pve3" }));
            });
        }

        void ReturnCount_WhenAWaitingVmIsLeftWhereItIs_ShouldNotCountIt()
        {
            var preview = Preview() with
            {
                PendingReturn = [new MaintenanceReturnDto { VmId = 1, Name = "a" }, new MaintenanceReturnDto { VmId = 2, Name = "b", Stays = true }]
            };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.ReturnSub(preview, MaintenanceOperations.Return), Is.EqualTo("1 VM"));
                // VMs outside their scope that leave (counted by Evacuate) also counted on return, never named.
                Assert.That(MaintenanceWizardStepRules.ReturnSub(Preview() with { HiddenMoving = 2 }, MaintenanceOperations.Evacuate | MaintenanceOperations.Return),
                    Is.EqualTo("2 VM"));
            });
        }

        void StepSub_WhenPreviewGiven_ShouldSumUpEachStep()
        {
            var preview = Preview(Guest(1, "a"), Guest(2, "b", false)) with { PackagesPending = 23, InstalledKernel = "6.8.12-9-pve", RebootRequired = true };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Shutdown, null, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.EqualTo("rallumage à la main"));
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Update, null, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.Empty);
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Prepare, preview, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.EqualTo("sans Ceph"));
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Update, preview, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.EqualTo("23 paquets"));
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Reboot, preview, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.EqualTo("noyau 6.8.12-9"));
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Reboot, preview, MaintenanceOperations.All, MaintenanceRebootMode.Always), Is.EqualTo("toujours"));
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Return, preview, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.EqualTo("1 VM"));
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Return, preview, MaintenanceOperations.Return, MaintenanceRebootMode.IfRequired), Is.EqualTo("rien"));
                var waiting = preview with { PendingReturn = [new MaintenanceReturnDto { VmId = 9, Name = "z", Node = "pve2" }] };
                Assert.That(MaintenanceWizardStepRules.StepSub(MaintenanceOperations.Return, waiting, MaintenanceOperations.All, MaintenanceRebootMode.IfRequired), Is.EqualTo("1 évacuée + 1 à ramener"), "deux nombres, jamais une VM comptée deux fois");
            });
        }

        void Ordered_WhenOrderChosen_ShouldPutUnknownNodesLast()
        {
            IReadOnlyList<ClusterUpdateNodeDto> nodes = [new() { Node = "a" }, new() { Node = "b" }, new() { Node = "c" }];

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.Ordered(nodes, null).Select(n => n.Node), Is.EqualTo(new[] { "a", "b", "c" }));
                Assert.That(MaintenanceWizardStepRules.Ordered(nodes, ["c", "a"]).Select(n => n.Node), Is.EqualTo(new[] { "c", "a", "b" }));
                Assert.That(MaintenanceWizardStepRules.KeptOrder(nodes, ["a", "b", "c"]), Is.Null);
                Assert.That(MaintenanceWizardStepRules.KeptOrder(nodes, ["b", "a", "c"]), Is.EqualTo(new[] { "b", "a", "c" }));
            });
        }

        void ShortLabel_WhenNonMigratableAndSomeShutDown_ShouldCountTheOthers()
        {
            var preview = Preview(Guest(1, "a", false), Guest(2, "b", false), Guest(3, "c", false));
            var check = new MaintenanceCheckDto { Code = "non-migratable", Label = "VM", Status = MaintenanceCheckStatus.Blocking };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.ShortLabel(check, preview, [1]), Is.EqualTo("2 non migrables"));
                Assert.That(MaintenanceWizardStepRules.ShortLabel(check, preview, [1, 2]), Is.EqualTo("1 non migrable"));
                Assert.That(MaintenanceWizardStepRules.ShortLabel(check with { Code = "other" }, preview, []), Is.EqualTo("VM"));
            });
        }

        void StepTitle_WhenLockedOrPlanned_ShouldExplain()
        {
            var preview = Preview() with { Plan = [new MaintenancePlanStepDto { Label = "x", Operation = MaintenanceOperations.Prepare, Actions = ["noout"] }] };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.StepTitle(MaintenanceOperations.Return, false, true, preview), Does.StartWith("Aucune VM évacuée"));
                Assert.That(MaintenanceWizardStepRules.StepTitle(MaintenanceOperations.Evacuate, true, true, preview), Does.Contain("imposée par une autre opération"));
                Assert.That(MaintenanceWizardStepRules.StepTitle(MaintenanceOperations.Prepare, true, false, preview), Does.EndWith("noout sur Ceph\n· noout"));
            });
        }

        void LaunchDetails_WhenShutdownAndManualSteps_ShouldGiveOneLineEach()
        {
            var lines = MaintenanceWizardStepRules.LaunchDetails([Guest(101, "web")], [101, 102], MaintenanceOperations.Update | MaintenanceOperations.Reboot,
                MaintenanceOperations.Update);

            Assert.That(lines, Is.EqualTo(new[]
            {
                "Éteintes pendant la maintenance : web, 102",
                $"À la main (« Lancer l'étape ») : {MaintenancePlanner.Label(MaintenanceOperations.Update)}"
            }));
        }

        void LaunchDetails_WhenNonMigratableAreShutDown_ShouldNameThemWithTheChosenOnes()
        {
            // "Non-migratable VMs: shut them down" named only the VM chosen one by one.
            MaintenanceGuestDto[] guests =
            [
                Guest(101, "web"), Guest(102, "ve2-b", migratable: false), Guest(103, "garde", migratable: false) with { StayChosen = true },
                Guest(104, "froide", migratable: false, status: "stopped"), Guest(105, "db")
            ];
            const MaintenanceOperations effective = MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot;
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.LaunchDetails(guests, [101], MaintenanceOperations.None, effective, shutdownAll: true),
                    Is.EqualTo(new[] { "Éteintes pendant la maintenance : web, ve2-b" }));
                Assert.That(MaintenanceWizardStepRules.LaunchDetails(guests, [], MaintenanceOperations.None, effective, shutdownAll: true),
                    Is.EqualTo(new[] { "Éteintes pendant la maintenance : ve2-b" }), "sans choix une à une : jamais rien");
                Assert.That(MaintenanceWizardStepRules.LaunchDetails(guests, [], MaintenanceOperations.None, effective), Is.Empty);
            });
        }

        void DroppedAndMoved_WhenNodeMoved_ShouldReorder() =>
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.Dropped(["a", "b", "c"], "c", "a"), Is.EqualTo(new[] { "c", "a", "b" }));
                Assert.That(MaintenanceWizardStepRules.Dropped(["a", "b", "c"], "a", "c"), Is.EqualTo(new[] { "b", "c", "a" }));
                Assert.That(MaintenanceWizardStepRules.Moved(["a", "b", "c"], "b", -1), Is.EqualTo(new[] { "b", "a", "c" }));
                Assert.That(MaintenanceWizardStepRules.Moved(["a", "b", "c"], "c", 1), Is.Null);
            });

        void GuestName_WhenVmUnknownOrNoPreview_ShouldFallBackToItsNumber() =>
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.GuestName([Guest(101, "web")], 101), Is.EqualTo("web"));
                Assert.That(MaintenanceWizardStepRules.GuestName([Guest(101, "web")], 102), Is.EqualTo("102"));
                Assert.That(MaintenanceWizardStepRules.GuestName(null, 103), Is.EqualTo("103"));
            });

        void ShortLabel_WhenStoppedVmsStayOnTheNode_ShouldNotCountThemAsNonMigratable() =>
            Assert.That(MaintenanceWizardStepRules.ShortLabel(
                new MaintenanceCheckDto { Code = MaintenancePlanner.NonMigratableCode, Label = "x", Status = MaintenanceCheckStatus.Warning },
                Preview(Guest(1, "a", false), Guest(2, "b", false, "stopped"), Guest(3, "c", false, "stopped")), []), Is.EqualTo("1 non migrable"));

        void StuckRunning_WhenSomeCannotLeave_ShouldCountOnlyRunningOnes()
        {
            Assert.That(MaintenanceWizardStepRules.StuckRunning(Preview(Guest(1, "a", false), Guest(2, "b", false, "stopped"), Guest(3, "c"))), Is.EqualTo(1));
            // Member node, the hidden VMs that stay are counted ("1 not migratable" for 4 hidden).
            var hidden = Preview(Guest(1, "a", false)) with { HiddenStuck = 3 };
            Assert.That(MaintenanceWizardStepRules.StuckRunning(hidden), Is.EqualTo(4));
            Assert.That(MaintenanceWizardStepRules.ShortLabel(
                new MaintenanceCheckDto { Code = MaintenancePlanner.NonMigratableCode, Label = "x", Status = MaintenanceCheckStatus.Warning },
                Preview() with { HiddenStuck = 4 }, []), Is.EqualTo("4 non migrables"));
        }

        void LaunchDetails_WhenNothingChosen_ShouldBeEmpty() =>
            Assert.That(MaintenanceWizardStepRules.LaunchDetails(null, [], MaintenanceOperations.None, MaintenanceOperations.All), Is.Empty);

        void OpeningInPlaceAndCd_WhenScheduleReopenedOrNodeSwitched_ShouldRestoreOrClear()
        {
            var scheduled = new MaintenanceRequest { Operations = MaintenancePlanner.UpdateOnly, UpdateInPlace = true, EjectCdVmIds = [101, 102] };
            var reopened = MaintenanceWizardStepRules.OpeningInPlaceAndCd(scheduled);
            var switched = MaintenanceWizardStepRules.OpeningInPlaceAndCd(null);
            Assert.Multiple(() =>
            {
                Assert.That(reopened.InPlace, Is.True);
                Assert.That(reopened.EjectCdVmIds, Is.EqualTo(new[] { 101, 102 }));
                Assert.That(switched.InPlace, Is.False);
                Assert.That(switched.EjectCdVmIds, Is.Empty);
            });
        }
    }
}
