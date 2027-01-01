using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class HealthSolutionRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("GoTarget_WhenCheckIsFixedSomewhere_ShouldLeadToTheExactPageAndTab", GoTarget_WhenCheckIsFixedSomewhere_ShouldLeadToTheExactPageAndTab),
            ("RightOfGo_WhenTheLandingPageIgnoresTheActionWithoutTheFunction_ShouldNameThatFunction", RightOfGo_WhenTheLandingPageIgnoresTheActionWithoutTheFunction_ShouldNameThatFunction),
            ("GoTarget_WhenVmsAreNotRelocatable_ShouldCarryTheirNumbersToTheDiskTool", GoTarget_WhenVmsAreNotRelocatable_ShouldCarryTheirNumbersToTheDiskTool),
            ("GoTarget_WhenSeveralNodesLagBehind_ShouldOpenOneClusterWidePass", GoTarget_WhenSeveralNodesLagBehind_ShouldOpenOneClusterWidePass),
            ("For_WhenAWindowOrToolSettlesTheCheck_ShouldNameTheGestureWithItsVerb", For_WhenAWindowOrToolSettlesTheCheck_ShouldNameTheGestureWithItsVerb),
            ("For_WhenNothingSimpleExists_ShouldProposeNothing", For_WhenNothingSimpleExists_ShouldProposeNothing),
            ("RowSolutionOf_WhenTheDiagnosisChoseAnotherGesture_ShouldTakeItsVerbIconAndTone", RowSolutionOf_WhenTheDiagnosisChoseAnotherGesture_ShouldTakeItsVerbIconAndTone),
            ("For_WhenAnyCheckOfTheHealthService_ShouldHaveAnExplanation", For_WhenAnyCheckOfTheHealthService_ShouldHaveAnExplanation),
            ("For_WhenEveryBackupItemIsAlreadyInAJob_ShouldProposeBackupNow", For_WhenEveryBackupItemIsAlreadyInAJob_ShouldProposeBackupNow),
            ("For_WhenNodeNeedsARestart_ShouldOfferMaintenanceInTheColorOfTheMaintenanceButtons", For_WhenNodeNeedsARestart_ShouldOfferMaintenanceInTheColorOfTheMaintenanceButtons),
            ("GoTarget_WhenNodeNeedsARestart_ShouldUseARestartPresetOfTheWizard", GoTarget_WhenNodeNeedsARestart_ShouldUseARestartPresetOfTheWizard),
            ("For_WhenSolutionProposed_ShouldTakeItsColourFromTheVerbOfItsLabel", For_WhenSolutionProposed_ShouldTakeItsColourFromTheVerbOfItsLabel),
            ("VmIds_WhenItemsMixGuestsAndNodes_ShouldKeepGuestNumbersOnceInOrder", VmIds_WhenItemsMixGuestsAndNodes_ShouldKeepGuestNumbersOnceInOrder),
            ("""For_WhenCheckHasAnExistingGesture_ShouldProposeIt ("backups-missing", HealthSolutionKind.BackupAdd)""", () => For_WhenCheckHasAnExistingGesture_ShouldProposeIt("backups-missing", HealthSolutionKind.BackupAdd)),
            ("""For_WhenCheckHasAnExistingGesture_ShouldProposeIt ("ssh-script", HealthSolutionKind.ScriptUpdate)""", () => For_WhenCheckHasAnExistingGesture_ShouldProposeIt("ssh-script", HealthSolutionKind.ScriptUpdate)),
            ("""For_WhenCheckHasAnExistingGesture_ShouldProposeIt ("node-stats", HealthSolutionKind.TokenRights)""", () => For_WhenCheckHasAnExistingGesture_ShouldProposeIt("node-stats", HealthSolutionKind.TokenRights)),
            ("""For_WhenCheckHasAnExistingGesture_ShouldProposeIt ("node-certificate-default", HealthSolutionKind.Go)""", () => For_WhenCheckHasAnExistingGesture_ShouldProposeIt("node-certificate-default", HealthSolutionKind.Go)),
            ("""For_WhenCheckHasAnExistingGesture_ShouldProposeIt ("sdn-audit", HealthSolutionKind.TokenRights)""", () => For_WhenCheckHasAnExistingGesture_ShouldProposeIt("sdn-audit", HealthSolutionKind.TokenRights)),
            ("Also_WhenAVmIsNotInAJobYet_ShouldOfferBackupNowNextToAddToAJob", Also_WhenAVmIsNotInAJobYet_ShouldOfferBackupNowNextToAddToAJob),
            ("WithBackupPanel_WhenSeveralVmsLackABackup_ShouldOpenTheInventoryBackupPanelOnThem", () =>
            {
                Assert.That(HealthSolutionRules.WithBackupPanel("/inventory?dc=lab&ids=104,211"), Is.EqualTo("/inventory?dc=lab&ids=104,211&preset=backup"));
                Assert.That(HealthSolutionRules.WithBackupPanel("/inventory?dc=lab&preset=ha-add"), Is.EqualTo("/inventory?dc=lab&preset=ha-add"));
                Assert.That(HealthSolutionRules.ReleasesRamWhenStuck("node-peak-ram") && HealthSolutionRules.ReleasesRamWhenStuck("node-ram"), Is.True);
                Assert.That(HealthSolutionRules.ReleasesRamWhenStuck("node-peak-cpu"), Is.False, "un pic de CPU garde « Migrer » grisé avec sa raison");
            }),
            ("Explanation_WhenThePointNeedsHardware_ShouldSayThePhysicalGesture", Explanation_WhenThePointNeedsHardware_ShouldSayThePhysicalGesture),
            ("""ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty ("node-ram", null)""", () => ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty("node-ram", null)),
            ("""ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty ("ceph.pg_degraded", null)""", () => ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty("ceph.pg_degraded", null)),
            ("""ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty ("inconnue", "Le détail du point")""", () => ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty("inconnue", "Le détail du point")),
            ("""ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty (null, "Le détail du point")""", () => ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty(null, "Le détail du point")),
            ("ExplanationOrDetail_WhenNothingIsKnown_ShouldBeEmptyAndLeaveTheTitleToTheDialog", ExplanationOrDetail_WhenNothingIsKnown_ShouldBeEmptyAndLeaveTheTitleToTheDialog),
            ("""Explanation_WhenChecksHaveDifferentCauses_ShouldNotShareTheSameText ("disk-lvmthin-metadata", "disk-zfs")""", () => Explanation_WhenChecksHaveDifferentCauses_ShouldNotShareTheSameText("disk-lvmthin-metadata", "disk-zfs")),
            ("""Explanation_WhenChecksHaveDifferentCauses_ShouldNotShareTheSameText ("vm-locked", "replication-failed")""", () => Explanation_WhenChecksHaveDifferentCauses_ShouldNotShareTheSameText("vm-locked", "replication-failed")),
            ("""Explanation_WhenChecksHaveDifferentCauses_ShouldNotShareTheSameText ("disk-lvmthin-metadata", "vm-locked")""", () => Explanation_WhenChecksHaveDifferentCauses_ShouldNotShareTheSameText("disk-lvmthin-metadata", "vm-locked")),
            ("""GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode ("host-clock", "/datacenters/dc1/nodes/pve1?action=setup&check=clock#np-setup")""", () => GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode("host-clock", "/datacenters/dc1/nodes/pve1?action=setup&check=clock#np-setup")),
            ("""GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode ("host-repo-none", "/datacenters/dc1/nodes/pve1?action=setup&check=repos#np-setup")""", () => GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode("host-repo-none", "/datacenters/dc1/nodes/pve1?action=setup&check=repos#np-setup")),
            ("""GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode ("host-dns", "/datacenters/dc1/nodes/pve1?action=setup&check=dns#np-setup")""", () => GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode("host-dns", "/datacenters/dc1/nodes/pve1?action=setup&check=dns#np-setup")),
            ("""GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode ("certificate", "/datacenters/dc1/nodes/pve1?action=renew")""", () => GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode("certificate", "/datacenters/dc1/nodes/pve1?action=renew")),
            ("""GoTarget_WhenNodeNeedsARestart_ShouldOpenTheMaintenanceWizardOfThatNodeOnReboot ("/datacenters/dc1/nodes/pve-node-13?tab=updates", "/tools?dc=dc1&tool=maintenance&choice=pve-node-13&ops=reboot")""", () => GoTarget_WhenNodeNeedsARestart_ShouldOpenTheMaintenanceWizardOfThatNodeOnReboot("/datacenters/dc1/nodes/pve-node-13?tab=updates", "/tools?dc=dc1&tool=maintenance&choice=pve-node-13&ops=reboot")),
            ("""GoTarget_WhenNodeNeedsARestart_ShouldOpenTheMaintenanceWizardOfThatNodeOnReboot ("/datacenters/dc1", "/tools?dc=dc1&tool=maintenance&choice=pve-node-13&ops=reboot")""", () => GoTarget_WhenNodeNeedsARestart_ShouldOpenTheMaintenanceWizardOfThatNodeOnReboot("/datacenters/dc1", "/tools?dc=dc1&tool=maintenance&choice=pve-node-13&ops=reboot")),
            ("GoTarget_WhenCertificateLinkHasNoDatacenter_ShouldUseTheSectionOfThePoint", GoTarget_WhenCertificateLinkHasNoDatacenter_ShouldUseTheSectionOfThePoint),
            ("GoTarget_WhenNodeIsNotReadable_ShouldHideTheButton", GoTarget_WhenNodeIsNotReadable_ShouldHideTheButton),
            ("Explanation_WhenCheckIsUnknown_ShouldBeNull", Explanation_WhenCheckIsUnknown_ShouldBeNull),
            ("GoTarget_WhenSeveralGuestsShareThePoint_ShouldChainTheNextOnesOneByOne", GoTarget_WhenSeveralGuestsShareThePoint_ShouldChainTheNextOnesOneByOne),
            ("Missing_WhenTheLostNodeDoesNotFitOnTheOthers_ShouldCountTheRamThatIsShortAndZeroWhenOnlyBadlySpread", Missing_WhenTheLostNodeDoesNotFitOnTheOthers_ShouldCountTheRamThatIsShortAndZeroWhenOnlyBadlySpread));

        void Missing_WhenTheLostNodeDoesNotFitOnTheOthers_ShouldCountTheRamThatIsShortAndZeroWhenOnlyBadlySpread()
        {
            Assert.That(CapacityShortageRules.Missing(300, [100, 120]), Is.EqualTo(80));
            Assert.That(CapacityShortageRules.Missing(200, [100, 120]), Is.Zero);
        }

        void GoTarget_WhenSeveralGuestsShareThePoint_ShouldChainTheNextOnesOneByOne()
        {
            string?[] links = ["/datacenters/dc1/vms/101", "/datacenters/dc1/vms/102", "/datacenters/dc1/vms/103"];
            var go = HealthSolutionRules.GoTarget("vm-duplicate-name", "/datacenters/dc1", null, links);
            Assert.That(go?.Url, Is.EqualTo("/datacenters/dc1/vms/101?action=rename&next=102,103"));
            Assert.That(HealthSolutionRules.NextGuestUrl("dc1", "rename", "102,103"), Is.EqualTo("/datacenters/dc1/vms/102?action=rename&next=103"));
            Assert.That(HealthSolutionRules.NextGuestUrl("dc1", "rename", "103"), Is.EqualTo("/datacenters/dc1/vms/103?action=rename"));
            Assert.That(HealthSolutionRules.NextGuestUrl("dc1", "rename", null), Is.Null);
            Assert.That(HealthSolutionRules.NextGuestUrl("dc1", "rename", "x1"), Is.Null);
            // The names the chain has just given travel with it: the next VM does not suggest "test-3-2" a second time.
            Assert.That(HealthSolutionRules.NextGuestUrl("dc1", "rename", "103", ["test-3-2"]), Is.EqualTo("/datacenters/dc1/vms/103?action=rename&taken=test-3-2"));
            Assert.That(HealthSolutionRules.TakenNames("a-2, b.c,x y,<s>,A-2"), Is.EqualTo(new[] { "a-2", "b.c" }));
            Assert.That(GuestNameRules.FreeVariant("test-3", ["test-3", "test-3-2"]), Is.EqualTo("test-3-3"));
        }

        void RightOfGo_WhenTheLandingPageIgnoresTheActionWithoutTheFunction_ShouldNameThatFunction()
        {
            Assert.Multiple(() =>
            {
                Assert.That(HealthSolutionRules.RightOfGo(HealthSolutionRules.CephResume), Is.EqualTo(new HealthSolutionRules.GoRight(Capabilities.NodesMaintenance, true)));
                Assert.That(HealthSolutionRules.RightOfGo(HealthSolutionRules.Rebalance), Is.EqualTo(new HealthSolutionRules.GoRight(Capabilities.Tools, true)));
                Assert.That(HealthSolutionRules.RolesOfGo(HealthSolutionRules.PublicAddressSet), Is.EqualTo(UserRoles.ManageSettings), "Régler l'adresse : Paramètres");
                Assert.That(UserRoles.ManageSettings.Split(','), Does.Not.Contain(UserRoles.Support), "Support (lecture) : bouton masqué");
                Assert.That(HealthSolutionRules.RightOfGo(HealthSolutionRules.Balloon), Is.EqualTo(new HealthSolutionRules.GoRight(Capabilities.VmConfig, false)), "sur des VM du datacenter");
                Assert.That(HealthSolutionRules.RightOfGo(HealthSolutionRules.PbsRights), Is.Null, "le droit est décidé ailleurs");
            });
        }

        void GoTarget_WhenCheckIsFixedSomewhere_ShouldLeadToTheExactPageAndTab()
        {
            var fautes = new List<string>();
            foreach (var (check, link, subject, expected) in GoTarget_WhenCheckIsFixedSomewhere_ShouldLeadToTheExactPageAndTabCases)
            {
                try { Check(check, link, subject, expected); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({check}, {link}, {subject}, {expected}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string check, string link, string? subject, string? expected)
            {
                var items = check switch
                {
                    "host-versions" => new[] { "/datacenters/dc1/nodes/pve3?tab=updates" },
                    "backup-job-disabled" => ["/datacenters/dc1?tab=backups&job=job-2", "/datacenters/dc1?tab=backups&job=job-3"],
                    "vm-duplicate-name" => ["/datacenters/dc1/vms/102", "/datacenters/dc1/vms/103"],
                    _ => Array.Empty<string>()
                };
                var target = HealthSolutionRules.GoTarget(check, link, subject, items);
                Assert.That(target?.Url, Is.EqualTo(expected));
            }
        }

        void GoTarget_WhenVmsAreNotRelocatable_ShouldCarryTheirNumbersToTheDiskTool()
        {
            var target = HealthSolutionRules.GoTarget("capacity-not-relocatable", "/pra?dc=dc1", null, ["/datacenters/dc1/vms/102", "/datacenters/dc1/vms/103"], "dc1");
            Assert.That(target?.Url, Does.EndWith("&vms=102,103"));
        }

        void GoTarget_WhenSeveralNodesLagBehind_ShouldOpenOneClusterWidePass()
        {
            var many = HealthSolutionRules.GoTarget("host-versions", "/datacenters/dc1", null, ["/datacenters/dc1/nodes/pve2?tab=updates", "/datacenters/dc1/nodes/pve3?tab=updates"]);
            var one = HealthSolutionRules.GoTarget("host-versions", "/datacenters/dc1", null, ["/datacenters/dc1/nodes/pve3?tab=updates"]);
            Assert.Multiple(() =>
            {
                Assert.That(many?.Url, Is.EqualTo("/tools?dc=dc1&tool=" + ToolIds.Maintenance + "&choice=%2A"));
                Assert.That(one?.Url, Does.Contain("choice=pve3"));
            });
        }

        void For_WhenAWindowOrToolSettlesTheCheck_ShouldNameTheGestureWithItsVerb()
        {
            var fautes = new List<string>();
            foreach (var (check, label) in For_WhenAWindowOrToolSettlesTheCheck_ShouldNameTheGestureWithItsVerbCases)
            {
                try { Check(check, label); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({check}, {label}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string check, string label)
            {
                Assert.That(HealthSolutionRules.For(check)?.Label, Is.EqualTo(label));
            }
        }

        void For_WhenNothingSimpleExists_ShouldProposeNothing()
        {
            var fautes = new List<string>();
            foreach (var check in For_WhenNothingSimpleExists_ShouldProposeNothingCases)
            {
                try { Check(check); }
                catch (Exception e) when (Scenarios.EstUneFaute(e)) { fautes.Add($"({check}) : {e.Message}"); }
            }
            Assert.That(fautes, Is.Empty, string.Join("\n", fautes));

            void Check(string? check)
            {
                Assert.That(HealthSolutionRules.For(check), Is.Null);
            }
        }

        void RowSolutionOf_WhenTheDiagnosisChoseAnotherGesture_ShouldTakeItsVerbIconAndTone()
        {
            var settle = HealthSolutionRules.SettleOf("node-offline", [])!;
            var cycle = HealthSolutionRules.RowSolutionOf(settle, new HealthFixDto { Check = "node-offline", Cause = "c", Gesture = "Redémarrer par l'IPMI", Icon = "bi-arrow-repeat" });
            Assert.Multiple(() =>
            {
                Assert.That(settle.Label, Is.EqualTo("Régler"), "lecture légère : le geste (Allumer ou Redémarrer) n'est pas connu, verbe neutre");
                Assert.That(cycle.Label, Is.EqualTo("Redémarrer par l'IPMI"));
                Assert.That(cycle.Icon, Is.EqualTo("bi-arrow-repeat"));
                Assert.That(cycle.Tone, Is.EqualTo(ActionTones.OfLabel("Redémarrer par l'IPMI") ?? settle.Tone));
                Assert.That(HealthSolutionRules.RowSolutionOf(settle, null).Label, Is.EqualTo("Régler"), "pas encore lu");
            });
        }

        void For_WhenAnyCheckOfTheHealthService_ShouldHaveAnExplanation()
        {
            var checks = typeof(HealthCheckIds).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).Append("ceph.pg_degraded").ToList();
            Assert.That(checks, Has.Count.GreaterThan(50));
            foreach (var check in checks)
            {
                var steps = HealthSolutionRules.Explanation(check);
                Assert.That(steps, Is.Not.Null.And.Not.Empty, $"{check} : une explication (même avec un geste)");
                Assert.That(steps!.Count, Is.InRange(1, 2), check);
                Assert.That(steps, Has.All.Matches<string>(line => line is { Length: > 0 and <= 120 }), $"{check} : lignes courtes");
            }
        }

        void For_WhenEveryBackupItemIsAlreadyInAJob_ShouldProposeBackupNow() =>
            Assert.Multiple(() =>
            {
                var inJob = new HealthItemDto { Label = "a", InJob = true };
                var outJob = new HealthItemDto { Label = "b", InJob = false };
                var unknown = new HealthItemDto { Label = "c" };
                Assert.That(HealthSolutionRules.For("backups-missing", [inJob, inJob])?.Kind, Is.EqualTo(HealthSolutionKind.BackupNow));
                Assert.That(HealthSolutionRules.For("backups-missing", [inJob, outJob])?.Kind, Is.EqualTo(HealthSolutionKind.BackupAdd));
                Assert.That(HealthSolutionRules.For("backups-missing", [inJob, unknown])?.Kind, Is.EqualTo(HealthSolutionKind.BackupAdd));
                Assert.That(HealthSolutionRules.For("backups-missing", [])?.Kind, Is.EqualTo(HealthSolutionKind.BackupAdd));
            });

        void For_WhenNodeNeedsARestart_ShouldOfferMaintenanceInTheColorOfTheMaintenanceButtons()
        {
            var solution = HealthSolutionRules.For("node-reboot");
            Assert.Multiple(() =>
            {
                Assert.That(solution, Is.SameAs(HealthSolutionRules.Maintenance));
                Assert.That(solution!.Label, Is.EqualTo("Maintenance"));
                Assert.That(solution.Tone, Is.EqualTo(ActionTones.OfLabel(solution.Label)));
            });
        }

        void GoTarget_WhenNodeNeedsARestart_ShouldUseARestartPresetOfTheWizard()
        {
            var url = HealthSolutionRules.GoTarget("node-reboot", "/datacenters/dc1/nodes/pve1?tab=updates", "pve1", [])!.Url;
            var preset = url[(url.IndexOf("ops=", StringComparison.Ordinal) + 4)..];
            Assert.That(MaintenancePlanner.Preset(preset), Is.EqualTo(MaintenancePlanner.RebootOnly).And.Not.EqualTo(MaintenanceOperations.None));
        }

        void For_WhenSolutionProposed_ShouldTakeItsColourFromTheVerbOfItsLabel()
        {
            foreach (var solution in HealthSolutionRules.All)
                Assert.That(ActionTones.OfLabel(solution.Label), Is.EqualTo(solution.Tone), solution.Label);
        }

        void VmIds_WhenItemsMixGuestsAndNodes_ShouldKeepGuestNumbersOnceInOrder() =>
            Assert.That(HealthSolutionRules.VmIds(["/datacenters/dc1/vms/105", null, "/datacenters/dc1/nodes/pve1", "/datacenters/dc1/vms/101", "/datacenters/dc1/vms/105"]),
                Is.EqualTo(new[] { 105, 101 }));

        void For_WhenCheckHasAnExistingGesture_ShouldProposeIt(string check, HealthSolutionKind expected) =>
            Assert.That(HealthSolutionRules.For(check)?.Kind, Is.EqualTo(expected));

        void Also_WhenAVmIsNotInAJobYet_ShouldOfferBackupNowNextToAddToAJob()
        {
            HealthItemDto[] mixed = [new() { Label = "a", InJob = true }, new() { Label = "b", InJob = false }];
            HealthItemDto[] allInJob = [new() { Label = "a", InJob = true }];
            Assert.Multiple(() =>
            {
                Assert.That(HealthSolutionRules.For("backups-missing", mixed), Is.EqualTo(HealthSolutionRules.BackupAdd));
                Assert.That(HealthSolutionRules.Also("backups-missing", mixed), Is.EqualTo(HealthSolutionRules.BackupNow));
                Assert.That(HealthSolutionRules.Also("backups-missing", allInJob), Is.Null, "déjà BackupNow seul");
                Assert.That(HealthSolutionRules.Also("backups-late", mixed), Is.Null);
            });
        }

        void Explanation_WhenThePointNeedsHardware_ShouldSayThePhysicalGesture()
        {
            Assert.Multiple(() =>
            {
                foreach (var check in new[] { "corosync-single-link", "corosync-missing-link", "ipmi-unreachable", "disk-smart", "disk-zfs", "disk-wearout" })
                    Assert.That(HealthSolutionRules.Explanation(check), Has.Some.StartsWith("Côté matériel"), check);
            });
        }

        void ExplanationOrDetail_WhenCheckOrDetailIsKnown_ShouldNeverBeEmpty(string? check, string? detail) =>
            Assert.That(HealthSolutionRules.ExplanationOrDetail(check, detail), Is.Not.Empty.And.None.Matches<string>(string.IsNullOrWhiteSpace));

        void ExplanationOrDetail_WhenNothingIsKnown_ShouldBeEmptyAndLeaveTheTitleToTheDialog() =>
            Assert.That(HealthSolutionRules.ExplanationOrDetail("inconnue", " "), Is.Empty);

        void Explanation_WhenChecksHaveDifferentCauses_ShouldNotShareTheSameText(string first, string second) =>
            Assert.That(HealthSolutionRules.Explanation(first), Is.Not.EqualTo(HealthSolutionRules.Explanation(second)));

        void GoTarget_WhenGestureOpensOnArrival_ShouldCarryTheActionOfTheNode(string check, string expected) =>
            Assert.That(HealthSolutionRules.GoTarget(check, "/datacenters/dc1/nodes/pve1", "pve1", [])?.Url, Is.EqualTo(expected));

        void GoTarget_WhenNodeNeedsARestart_ShouldOpenTheMaintenanceWizardOfThatNodeOnReboot(string link, string expected) =>
            Assert.That(HealthSolutionRules.GoTarget("node-reboot", link, "pve-node-13", ["/datacenters/dc1/nodes/pve-node-13"])?.Url, Is.EqualTo(expected));

        void GoTarget_WhenCertificateLinkHasNoDatacenter_ShouldUseTheSectionOfThePoint() =>
            Assert.That(HealthSolutionRules.GoTarget("certificate", null, "pve1", [], "dc9")?.Url, Is.EqualTo("/datacenters/dc9/nodes/pve1?action=renew"));

        void GoTarget_WhenNodeIsNotReadable_ShouldHideTheButton() =>
            Assert.That(HealthSolutionRules.GoTarget("network-names", "/datacenters/dc1", null, []), Is.Null);

        void Explanation_WhenCheckIsUnknown_ShouldBeNull() => Assert.That(HealthSolutionRules.Explanation("inconnue"), Is.Null);
    }

    private static readonly (string check, string label)[] For_WhenAWindowOrToolSettlesTheCheck_ShouldNameTheGestureWithItsVerbCases =
    [
        ("ceph.recent_crash", "Nettoyer les événements"),
        ("host-versions", "Mettre à jour le nœud"),
        ("backup-job-disabled", "Réactiver la tâche"),
        ("ceph.mon_clock_skew", "Mettre à jour l'heure"),
        ("vm-locked", "Déverrouiller la VM"),
        ("vm-duplicate-name", "Renommer la VM"),
        ("pbs-gc", "Nettoyer le datastore"),
        ("pbs-full-soon", "Purger le datastore"),
        ("capacity-not-relocatable", "Déplacer les disques"),
        ("ceph-noout", "Terminer la maintenance Ceph"),
        ("ceph-flags", "Terminer la maintenance Ceph"),
        ("host-clock", "Mettre à jour l'heure"),
        ("host-dns-differ", "Mettre à jour le DNS"),
        ("node-swap", "Rééquilibrer la RAM"),
        ("governor", "Mettre à jour le profil CPU"),
        ("pbs-access", "Vérifier les droits"),
    ];

    private static readonly string?[] For_WhenNothingSimpleExists_ShouldProposeNothingCases =
    [
        "dc-quorum",
        "node-cpu",
        "account-2fa",
        "storage-full",
        "ceph.pg_degraded",
        "",
        null,
    ];

    private static readonly (string check, string link, string? subject, string? expected)[] GoTarget_WhenCheckIsFixedSomewhere_ShouldLeadToTheExactPageAndTabCases =
    [
        ("storage-full", "/datacenters/dc1", null, "/datacenters/dc1?tab=storages"),
        ("ha-error", "/datacenters/dc1/vms/101?tab=ha", null, "/datacenters/dc1?tab=ha"),
        ("backups-late", "/inventory?dc=dc1", null, "/datacenters/dc1?tab=backups"),
        ("disk-zfs", "/datacenters/dc1", "pve2/rpool", "/datacenters/dc1/nodes/pve2?tab=disks"),
        ("host-dns", "/datacenters/dc1/nodes/pve1?tab=network", "pve1", "/datacenters/dc1/nodes/pve1?action=setup&check=dns#np-setup"),
        ("host-versions", "/datacenters/dc1", null, "/tools?dc=dc1&tool=maintenance&choice=pve3&ops=update"),
        ("node-swap", "/datacenters/dc1/nodes/pve1", null, "/tools?dc=dc1&tool=rebalance"),
        ("ceph.recent_crash", "/datacenters/dc1?tab=ceph", null, "/datacenters/dc1?tab=ceph&action=events#ceph-alerts-title"),
        ("ceph-noout", "/datacenters/dc1?tab=ceph", null, "/datacenters/dc1?tab=ceph&action=resume"),
        ("pbs-access", "/pbs/pbs1", null, "/pbs/pbs1?rights=1"),
        ("pbs-gc", "/pbs/pbs1", null, "/pbs/pbs1?tab=jobs"),
        ("pbs-gc", "/pbs/pbs1", "store1", "/pbs/pbs1?store=store1&action=gc"),
        ("pbs-datastore-full", "/pbs/pbs1", "store1", "/pbs/pbs1?store=store1&action=prune"),
        ("backup-fleecing", "/datacenters/dc1?tab=backups", "job-1", "/datacenters/dc1?tab=backups&job=job-1&action=edit"),
        ("backup-job-disabled", "/datacenters/dc1?tab=backups", null, "/datacenters/dc1?tab=backups&job=job-2&action=enable"),
        ("pbs-unreachable", "/pbs/pbs1", null, "/infrastructure?tab=pbs"),
        ("dc-unreachable", "/datacenters/dc1", null, "/infrastructure"),
        ("dc-unreachable", "/infrastructure?edit=dc1&test=1", null, "/infrastructure?edit=dc1&test=1"),
        ("vm-duplicate-name", "/datacenters/dc1", null, "/datacenters/dc1/vms/102?action=rename&next=103"),
    ];
}
