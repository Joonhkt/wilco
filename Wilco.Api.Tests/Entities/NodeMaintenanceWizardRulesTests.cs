using System.Globalization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     Defects of the node maintenance wizard: one test per fixed defect. PO's rules followed: a manageable error is
///     analyzed in advance and the human informed; message as soon as the value goes out of bounds, while typing; no truncated text, names in
///     full; a single dialog per action.
/// </summary>
[TestFixture]
public sealed class NodeMaintenanceWizardRulesTests
{
    private static MaintenancePreviewDto Preview(string? blocked, params MaintenanceCheckDto[] checks) =>
        new() { Datacenter = new DatacenterRef("dc", "Labo", DatacenterProtection.Test), Node = "pve-demo3", Blocked = blocked, Checks = checks };

    private static MaintenanceCheckDto Check(string code, MaintenanceCheckStatus status, string message) =>
        new() { Code = code, Label = code, Status = status, Message = message };

    private static string Source(params string[] path) => File.ReadAllText(Path.Combine([RepositoryRoot(), .. path]));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Verdict_WhenThePreviewRefusesWithoutARefusingCheck_ShouldSayBlockedLikeTheTestAndTheButton", Verdict_WhenThePreviewRefusesWithoutARefusingCheck_ShouldSayBlockedLikeTheTestAndTheButton),
            ("Wizard_WhenItShowsTheVerdict_ShouldReadThePreviewRefusal", Wizard_WhenItShowsTheVerdict_ShouldReadThePreviewRefusal),
            ("NodeSimulation_WhenTheNodeStaysUp_ShouldNotSayAStuckVmBlocks", NodeSimulation_WhenTheNodeStaysUp_ShouldNotSayAStuckVmBlocks),
            ("Unavailable_WhenHvmIsOffOrTheLastStartFailedForKvm_ShouldSayTheNodeCannotHostVms", Unavailable_WhenHvmIsOffOrTheLastStartFailedForKvm_ShouldSayTheNodeCannotHostVms),
            ("Merge_WhenANodeHasNoKvm_ShouldRefuseItAsATargetWithANamedReason", Merge_WhenANodeHasNoKvm_ShouldRefuseItAsATargetWithANamedReason),
            ("FailureReason_WhenTheTargetRefusedToStartTheVm_ShouldGiveTheCauseOfTheTarget", FailureReason_WhenTheTargetRefusedToStartTheVm_ShouldGiveTheCauseOfTheTarget),
            ("ReturnWarning_WhenTheReturnedNodeHasNoKvm_ShouldWarn", ReturnWarning_WhenTheReturnedNodeHasNoKvm_ShouldWarn),
            ("Hvm_WhenReadFromTheNodeStatus_ShouldFollowCpuinfo", Hvm_WhenReadFromTheNodeStatus_ShouldFollowCpuinfo),
            ("ShortLabel_WhenOnlyStoppedVmsAreLeft_ShouldCountThemNotOneNonMigratable", ShortLabel_WhenOnlyStoppedVmsAreLeft_ShouldCountThemNotOneNonMigratable),
            ("ScheduleLabel_WhenTheHourIsRefused_ShouldNotPromiseADate", ScheduleLabel_WhenTheHourIsRefused_ShouldNotPromiseADate),
            ("LaunchDialog_WhenADateIsTyped_ShouldValidateAtTheKeystroke", LaunchDialog_WhenADateIsTyped_ShouldValidateAtTheKeystroke),
            ("Wizard_WhenReopenedFromASchedule_ShouldSayItIsEdited", Wizard_WhenReopenedFromASchedule_ShouldSayItIsEdited),
            ("Planner_WhenCancellingAScheduledMaintenance_ShouldUseTwoDifferentVerbsAndTheNodeAsTarget", Planner_WhenCancellingAScheduledMaintenance_ShouldUseTwoDifferentVerbsAndTheNodeAsTarget),
            ("StoppedQuestion_WhenMoreNamesThanShown_ShouldSayOthersOnce", StoppedQuestion_WhenMoreNamesThanShown_ShouldSayOthersOnce),
            ("English_WhenTheWizardIsRead_ShouldUseRightWordsAndPlurals", English_WhenTheWizardIsRead_ShouldUseRightWordsAndPlurals),
            ("NodeSimulation_WhenItPasses_ShouldCountOnlyChecksAndNameTheNodeOnce", NodeSimulation_WhenItPasses_ShouldCountOnlyChecksAndNameTheNodeOnce),
            ("DecideRows_WhenAVmHasTwoOrThreeChoices_ShouldKeepTheSameShape", DecideRows_WhenAVmHasTwoOrThreeChoices_ShouldKeepTheSameShape),
            ("EntryDoor_WhenTheNodeDoesNotRestart_ShouldNotTalkAboutItsRestart", EntryDoor_WhenTheNodeDoesNotRestart_ShouldNotTalkAboutItsRestart));

        // "All" on an up-to-date node: green verdict "It passes" while "Run" is greyed out and the test says "Blocked".
        void Verdict_WhenThePreviewRefusesWithoutARefusingCheck_ShouldSayBlockedLikeTheTestAndTheButton()
        {
            var nothing = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NothingToUpdate, "pve-demo3");
            var preview = Preview(nothing, Check("quorum", MaintenanceCheckStatus.Ok, "Quorum garde 2 sur 3"), Check("console", MaintenanceCheckStatus.Info, "Aucune console"));
            var test = ClusterSimulationRules.Node("pve-demo3", armed: true, null, preview, shutdownAll: false);
            var verdict = MaintenanceWizardLabelRules.Verdict(preview.Blocked, refused: 0, warned: 0);
            Assert.Multiple(() =>
            {
                Assert.That(verdict, Is.EqualTo(MaintenanceVerdict.Blocked));
                Assert.That(MaintenanceWizardLabelRules.VerdictTitle(verdict), Is.EqualTo("Bloqué"));
                Assert.That(MaintenanceWizardLabelRules.VerdictLook(verdict).Css, Is.EqualTo("blocking"));
                Assert.That(test.Passes, Is.False, "le test refuse aussi");
                Assert.That(test.Summary, Does.StartWith(MaintenanceWizardLabelRules.VerdictTitle(verdict)).And.Contain(nothing), "le même mot et la même raison");
                Assert.That(MaintenanceWizardLabelRules.Verdict(null, 0, 0), Is.EqualTo(MaintenanceVerdict.Ok));
                Assert.That(MaintenanceWizardLabelRules.Verdict(null, 0, 2), Is.EqualTo(MaintenanceVerdict.Warning));
                Assert.That(MaintenanceWizardLabelRules.Verdict("Quorum perdu", 1, 0), Is.EqualTo(MaintenanceVerdict.Refused), "une vérification refuse : « Refusé »");
            });
        }

        void Wizard_WhenItShowsTheVerdict_ShouldReadThePreviewRefusal()
        {
            var razor = Source("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor");
            Assert.Multiple(() =>
            {
                Assert.That(razor, Does.Contain("MaintenanceWizardLabelRules.Verdict(preview.Blocked, refused, warned)"));
                Assert.That(razor, Does.Not.Contain("refused > 0 ? T(\"Refusé\")"), "plus de verdict tiré des seules vérifications");
                Assert.That(razor, Does.Contain("title=\"@(preview.Blocked ?? ArrivalReason(preview) ?? T(\"Fait le même test"), "« Tester puis lancer » grisé dit pourquoi");
            });
        }

        // "Evacuate", VM without a host: the test result said "→ Blocks the maintenance" in red while the test passed.
        void NodeSimulation_WhenTheNodeStaysUp_ShouldNotSayAStuckVmBlocks()
        {
            var stays = Check(MaintenancePlanner.NonMigratableCode, MaintenanceCheckStatus.Warning, "1 VM en marche restera sur pve-demo1");
            var preview = Preview(null, stays) with
            {
                Guests = [new MaintenanceGuestDto { VmId = 141051, Name = "t-opus-medium-5", Status = "running", Blocker = MaintenanceBlocker.NoRoom }]
            };
            var result = ClusterSimulationRules.Node("pve-demo1", armed: true, null, preview, shutdownAll: false, nodeGoesDown: false);
            var vm = result.Lines.Single(l => l.Label == "t-opus-medium-5 (141051)");
            Assert.Multiple(() =>
            {
                Assert.That(result.Passes, Is.True);
                Assert.That(vm.Status, Is.EqualTo(MaintenanceCheckStatus.Warning));
                Assert.That(vm.Reason, Does.Contain(Messages.Maintenance_Outcome_StaysPartial).And.Not.Contain(Messages.Maintenance_Outcome_Blocks));
            });
        }

        // pve-demo3 no longer virtualizes ("KVM virtualisation configured, but not available") and remains the best target.
        void Unavailable_WhenHvmIsOffOrTheLastStartFailedForKvm_ShouldSayTheNodeCannotHostVms()
        {
            const string error = "KVM virtualisation configured, but not available. Either disable in VM configuration or enable in BIOS.";
            Assert.Multiple(() =>
            {
                Assert.That(NodeKvmRules.Unavailable(hvm: false, lastStartStatus: null), Is.True, "ni VT-x ni AMD-V");
                Assert.That(NodeKvmRules.Unavailable(hvm: true, lastStartStatus: error), Is.True, "/dev/kvm absent : le dernier « Démarrer » le dit");
                Assert.That(NodeKvmRules.Unavailable(hvm: true, lastStartStatus: "OK"), Is.False);
                Assert.That(NodeKvmRules.Unavailable(hvm: null, lastStartStatus: null), Is.False, "illisible : jamais retiré sur un doute");
                Assert.That(NodeKvmRules.Unavailable(hvm: true, lastStartStatus: "start failed: QEMU exited with code 1"), Is.False, "un autre échec n'est pas KVM");
                Assert.That(NodeKvmRules.ParseHvm("1"), Is.True);
                Assert.That(NodeKvmRules.ParseHvm("0"), Is.False);
                Assert.That(NodeKvmRules.ParseHvm(null), Is.Null);
            });
        }

        void Merge_WhenANodeHasNoKvm_ShouldRefuseItAsATargetWithANamedReason()
        {
            var maintenance = new Dictionary<string, string> { ["pve-demo2"] = "en maintenance HA", ["pve-demo3"] = "en maintenance HA" };
            var merged = NodeKvmRules.Merge(maintenance, ["pve-demo3", "pve-demo1"], source: "pve-demo1");
            Assert.Multiple(() =>
            {
                Assert.That(merged["pve-demo3"], Is.EqualTo(Messages.Placement_NodeNoKvm), "la raison KVM l'emporte : elle dure après la maintenance");
                Assert.That(merged["pve-demo2"], Is.EqualTo("en maintenance HA"));
                Assert.That(merged.ContainsKey("pve-demo1"), Is.False, "le nœud de départ n'est jamais listé");
                Assert.That(Messages.Placement_NodeNoKvm, Does.Contain("KVM"));
            });
        }

        void FailureReason_WhenTheTargetRefusedToStartTheVm_ShouldGiveTheCauseOfTheTarget()
        {
            string[] log =
            [
                "2026-11-12 23:20:01 starting migration of VM 142081 to node 'pve-demo3' (192.0.2.13)",
                "2026-11-12 23:20:02 starting VM 142081 on remote node 'pve-demo3'",
                "2026-11-12 23:20:03 [pve-demo3] KVM virtualisation configured, but not available. Either disable in VM configuration or enable in BIOS.",
                "2026-11-12 23:20:03 ERROR: online migrate failure - remote command failed with exit code 255",
                "2026-11-12 23:20:03 aborting phase 2 - cleanup resources",
                "2026-11-12 23:20:04 ERROR: migration finished with problems (duration 00:00:03)",
                "TASK ERROR: migration problems"
            ];
            string[] other =
            [
                "2026-11-12 23:20:02 starting VM 142081 on remote node 'pve-demo2'",
                "2026-11-12 23:20:03 [pve-demo2] storage 'zfs-fast' is not available on node 'pve-demo2'",
                "2026-11-12 23:20:04 ERROR: migration finished with problems (duration 00:00:03)"
            ];
            Assert.Multiple(() =>
            {
                Assert.That(HaMigrationRules.FailureReason(log, "migration problems"),
                    Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Migration_TargetNoKvm, "pve-demo3")));
                Assert.That(HaMigrationRules.FailureReason(other, "migration problems"), Does.StartWith("pve-demo2").And.Contain("storage 'zfs-fast' is not available"));
                Assert.That(NodeKvmRules.RemoteCause(["2026-11-12 23:20:01 starting migration"]), Is.Null);
            });
        }

        // End of maintenance: "OK" on a returned node that can no longer host VMs (rule: the human is informed).
        void ReturnWarning_WhenTheReturnedNodeHasNoKvm_ShouldWarn() => Assert.Multiple(() =>
        {
            Assert.That(NodeKvmRules.ReturnWarning("pve-demo3", unavailable: true), Does.Contain("pve-demo3").And.Contain("KVM"));
            Assert.That(NodeKvmRules.ReturnWarning("pve-demo3", unavailable: false), Is.Null);
        });

        void Hvm_WhenReadFromTheNodeStatus_ShouldFollowCpuinfo()
        {
            static System.Text.Json.JsonElement Status(string cpuinfo) => System.Text.Json.JsonDocument.Parse($$"""{"uptime":120,"cpuinfo":{{cpuinfo}}}""").RootElement;
            Assert.Multiple(() =>
            {
                Assert.That(NodeParsers.Hvm(Status("""{"cpus":8,"flags":"fpu vme svm","hvm":"1"}""")), Is.True);
                Assert.That(NodeParsers.Hvm(Status("""{"cpus":8,"flags":"fpu vme","hvm":"0"}""")), Is.False);
                Assert.That(NodeParsers.Hvm(Status("""{"cpus":8,"flags":"fpu vme","hvm":0}""")), Is.False);
                Assert.That(NodeParsers.Hvm(Status("""{"cpus":8}""")), Is.Null);
                // The node page says "KVM missing" only on an hvm read as false.
                Assert.That(NodeParsers.Status(Status("""{"cpus":8,"hvm":"0"}""")).NoKvm, Is.True);
                Assert.That(NodeParsers.Status(Status("""{"cpus":8,"hvm":"1"}""")).NoKvm, Is.False);
                Assert.That(NodeParsers.Status(Status("""{"cpus":8}""")).NoKvm, Is.False, "non lu : on ne dit rien");
            });
        }

        // Pill "1 not migratable" for 13 stopped VMs left on the node.
        void ShortLabel_WhenOnlyStoppedVmsAreLeft_ShouldCountThemNotOneNonMigratable()
        {
            var guests = Enumerable.Range(1, 13).Select(i => new MaintenanceGuestDto { VmId = i, Name = $"vm{i}", Status = "stopped", Migratable = false }).ToArray();
            var preview = Preview(null) with { Guests = [.. guests, new MaintenanceGuestDto { VmId = 20, Name = "web", Status = "running", Migratable = true }] };
            var check = new MaintenanceCheckDto { Code = MaintenancePlanner.NonMigratableCode, Label = "VM non migrables", Status = MaintenanceCheckStatus.Info };
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardStepRules.ShortLabel(check, preview, []), Is.EqualTo("13 arrêtées laissées"));
                Assert.That(MaintenanceWizardStepRules.ShortLabel(check, preview with { Guests = [guests[0]] }, []), Is.EqualTo("1 arrêtée laissée"));
            });
        }

        // "Schedule on 11/11 at 10:00" button for yesterday; a date without a year for 7 months ahead (rule: message as soon as the value goes out of bounds).
        void ScheduleLabel_WhenTheHourIsRefused_ShouldNotPromiseADate()
        {
            var today = new DateOnly(2026, 11, 12);
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceScheduleRules.ScheduleLabel(new DateOnly(2026, 11, 11), new TimeOnly(10, 0), invalid: true, today), Is.EqualTo(Messages.Maintenance_Schedule_ButtonShort));
                Assert.That(MaintenanceScheduleRules.ScheduleLabel(new DateOnly(2026, 11, 14), new TimeOnly(4, 30), invalid: false, today), Does.Contain("14/11").And.Not.Contain("2026"));
                Assert.That(MaintenanceScheduleRules.ScheduleLabel(new DateOnly(2027, 1, 2), new TimeOnly(1, 0), invalid: false, today), Does.Contain("02/01/2027"));
            });
        }

        void LaunchDialog_WhenADateIsTyped_ShouldValidateAtTheKeystroke()
        {
            var razor = Source("Wilco.Web", "Shared", "Components", "Proxmox", "MaintenanceLaunchDialog.razor");
            Assert.Multiple(() =>
            {
                Assert.That(razor, Does.Contain("@bind=\"_Day\" @bind:event=\"oninput\"").And.Contain("@bind=\"_Time\" @bind:event=\"oninput\""));
                Assert.That(razor, Does.Contain("ScheduleLabel(_Day, _Time, Invalid is not null"));
            });
        }

        // Reopened from Scheduled actions, the wizard did not say that a schedule was being edited.
        void Wizard_WhenReopenedFromASchedule_ShouldSayItIsEdited() =>
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor"),
                Does.Contain("@if (Schedule is { } editing)").And.Contain("Vous modifiez la programmation du {0}"));

        // "Cancel" next to "Cancel the schedule"; target "Labo pve-demo3" next to the datacenter column.
        void Planner_WhenCancellingAScheduledMaintenance_ShouldUseTwoDifferentVerbsAndTheNodeAsTarget()
        {
            var razor = Source("Wilco.Web", "Pages", "Tools", "ActionPlannerPage.razor");
            Assert.Multiple(() =>
            {
                Assert.That(razor, Does.Not.Contain("T(\"Annuler la programmation\")"));
                Assert.That(razor, Does.Contain("T(\"Déprogrammer\")"));
                Assert.That(razor, Does.Not.Contain("{item.DatacenterName} {targeted.Node}").And.Not.Contain("{i.DatacenterName} {targeted.Node}"));
            });
        }

        // "essai-armement et 1 autre et 2 autres"; "des hôtes" for only one.
        void StoppedQuestion_WhenMoreNamesThanShown_ShouldSayOthersOnce()
        {
            var text = MaintenanceWizardLabelRules.StoppedQuestion(["a", "b", "c", "d", "e", "f"]);
            Assert.Multiple(() =>
            {
                Assert.That(text, Does.EndWith("a\nb\nc\net 3 autres"));
                Assert.That(text, Does.Contain("de l'hôte").And.Not.Contain("des hôtes"));
                Assert.That(MaintenanceWizardLabelRules.StoppedQuestion(["a", "b"]), Does.EndWith("a\nb"));
            });
        }

        // "left" for "reste", "11 VM", "before Launch" for a "Run" button, "Not enough RAM elsewhere : ".
        void English_WhenTheWizardIsRead_ShouldUseRightWordsAndPlurals()
        {
            var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
                var preview = Preview(null) with { PendingReturn = [.. Enumerable.Range(1, 11).Select(i => new MaintenanceReturnDto { VmId = i, Name = $"vm{i}", Node = "pve-demo2" })] };
                Assert.Multiple(() =>
                {
                    Assert.That(global::Entities.Localization.Text.T("reste"), Is.EqualTo("stays"));
                    Assert.That(MaintenanceWizardStepRules.ReturnSub(preview, MaintenancePlanner.ReturnOnly), Is.EqualTo("11 VMs"));
                    Assert.That(global::Entities.Localization.Text.T("avant Lancer : une ligne par choix, la réponse actuelle est visible"), Does.StartWith("before Run:"));
                    Assert.That(global::Entities.Localization.Text.T("+ 1 autre VM"), Is.EqualTo("+ 1 more VM"));
                    Assert.That(global::Entities.Localization.Text.T("1 VM de la HA : tentée, sinon la HA"), Is.EqualTo("1 HA VM: tried, otherwise HA"));
                });
            }
            finally
            {
                (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui);
            }

            var razor = Source("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor");
            Assert.That(razor, Does.Not.Contain("$\" : {detail}\""), "les deux-points de la langue, pas « : » en dur");
        }

        // Verdict "9 checks", result "2 lines + 9 without a problem"; "Bloqué : … (pve-demo3)" repeats the node.
        void NodeSimulation_WhenItPasses_ShouldCountOnlyChecksAndNameTheNodeOnce()
        {
            var checks = new[]
            {
                Check("quorum", MaintenanceCheckStatus.Ok, "Quorum garde 2 sur 3"), Check("ceph", MaintenanceCheckStatus.Info, "HEALTH_WARN"),
                Check("load", MaintenanceCheckStatus.Ok, "Place suffisante")
            };
            var passes = ClusterSimulationRules.Node("pve-demo3", armed: true, null, Preview(null, checks), shutdownAll: false);
            var nothing = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_NothingToUpdate, "pve-demo3");
            var blocked = ClusterSimulationRules.Node("pve-demo3", armed: true, null, Preview(nothing, checks), shutdownAll: false);
            Assert.Multiple(() =>
            {
                Assert.That(passes.Lines, Has.Count.EqualTo(checks.Length), "autant de lignes que de vérifications");
                Assert.That(passes.Lines.Count(l => l.Status == MaintenanceCheckStatus.Ok), Is.EqualTo(2));
                Assert.That(blocked.Summary, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.ClusterSimulation_Blocked, nothing)));
                Assert.That(blocked.Summary, Does.Not.EndWith("(pve-demo3)"));
            });
        }

        // "To decide" rows of different shapes depending on the number of buttons (below or to the right).
        void DecideRows_WhenAVmHasTwoOrThreeChoices_ShouldKeepTheSameShape() =>
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Proxmox", "NodeMaintenanceWizard.razor.css"),
                Does.Contain(".mw-decide-row.mw-blocker { flex-direction: column;"));

        // "during its reboot, wilco goes through…" in "Evacuate" mode, which does not reboot.
        void EntryDoor_WhenTheNodeDoesNotRestart_ShouldNotTalkAboutItsRestart() => Assert.Multiple(() =>
        {
            Assert.That(EntryDoorRules.Relevant(MaintenanceOperations.Evacuate), Is.False);
            Assert.That(EntryDoorRules.Relevant(MaintenancePlanner.ReturnOnly), Is.False);
            Assert.That(EntryDoorRules.Relevant(MaintenanceOperations.Evacuate | MaintenanceOperations.Reboot), Is.True);
            Assert.That(EntryDoorRules.Relevant(MaintenanceOperations.Shutdown), Is.True);
        });
    }
}
