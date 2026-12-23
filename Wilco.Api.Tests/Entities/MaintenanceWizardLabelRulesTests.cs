using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Labels and icons of the maintenance wizard moved out of the page.</summary>
[TestFixture]
public sealed class MaintenanceWizardLabelRulesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("ModeOptions_WhenOneModeUnavailable_ShouldStartWithAutoAndGreyItOut", ModeOptions_WhenOneModeUnavailable_ShouldStartWithAutoAndGreyItOut),
            ("ClusterActionSub_WhenActionGiven_ShouldDescribeTheNode", ClusterActionSub_WhenActionGiven_ShouldDescribeTheNode),
            ("ClusterNodeSub_WhenNodeStateVaries_ShouldSayIt", ClusterNodeSub_WhenNodeStateVaries_ShouldSayIt),
            ("ChoiceLead_WhenToolGiven_ShouldNameWhatToChoose", ChoiceLead_WhenToolGiven_ShouldNameWhatToChoose),
            ("""Simulation_WhenStatusGiven_ShouldPickClassAndIcon (MaintenanceCheckStatus.Blocking, "mw-sim-bad", "bi-x-circle-fill")""", () => Simulation_WhenStatusGiven_ShouldPickClassAndIcon(MaintenanceCheckStatus.Blocking, "mw-sim-bad", "bi-x-circle-fill")),
            ("""Simulation_WhenStatusGiven_ShouldPickClassAndIcon (MaintenanceCheckStatus.Warning, "mw-sim-warn", "bi-exclamation-triangle-fill")""", () => Simulation_WhenStatusGiven_ShouldPickClassAndIcon(MaintenanceCheckStatus.Warning, "mw-sim-warn", "bi-exclamation-triangle-fill")),
            ("""Simulation_WhenStatusGiven_ShouldPickClassAndIcon (MaintenanceCheckStatus.Ok, "mw-sim-ok", "bi-check-circle-fill")""", () => Simulation_WhenStatusGiven_ShouldPickClassAndIcon(MaintenanceCheckStatus.Ok, "mw-sim-ok", "bi-check-circle-fill")),
            ("""Simulation_WhenStatusGiven_ShouldPickClassAndIcon (MaintenanceCheckStatus.Info, "mw-sim-info", "bi-info-circle-fill")""", () => Simulation_WhenStatusGiven_ShouldPickClassAndIcon(MaintenanceCheckStatus.Info, "mw-sim-info", "bi-info-circle-fill")),
            ("ManualTitle_WhenTwoManualSteps_ShouldListThemAfterTheLead", ManualTitle_WhenTwoManualSteps_ShouldListThemAfterTheLead),
            ("""StepIcon_WhenOperationGiven_ShouldPickItsIcon (MaintenanceOperations.Prepare, "bi-pause-circle-fill")""", () => StepIcon_WhenOperationGiven_ShouldPickItsIcon(MaintenanceOperations.Prepare, "bi-pause-circle-fill")),
            ("""StepIcon_WhenOperationGiven_ShouldPickItsIcon (MaintenanceOperations.Shutdown, "bi-power")""", () => StepIcon_WhenOperationGiven_ShouldPickItsIcon(MaintenanceOperations.Shutdown, "bi-power")),
            ("""StepIcon_WhenOperationGiven_ShouldPickItsIcon (MaintenanceOperations.Return, "bi-box-arrow-in-left")""", () => StepIcon_WhenOperationGiven_ShouldPickItsIcon(MaintenanceOperations.Return, "bi-box-arrow-in-left")),
            ("""CheckIcon_WhenStatusGiven_ShouldPickItsIcon (MaintenanceCheckStatus.Ok, "bi-check-circle-fill")""", () => CheckIcon_WhenStatusGiven_ShouldPickItsIcon(MaintenanceCheckStatus.Ok, "bi-check-circle-fill")),
            ("""CheckIcon_WhenStatusGiven_ShouldPickItsIcon (MaintenanceCheckStatus.Info, "bi-info-circle-fill")""", () => CheckIcon_WhenStatusGiven_ShouldPickItsIcon(MaintenanceCheckStatus.Info, "bi-info-circle-fill")),
            ("""CheckIcon_WhenStatusGiven_ShouldPickItsIcon (MaintenanceCheckStatus.Warning, "bi-exclamation-triangle-fill")""", () => CheckIcon_WhenStatusGiven_ShouldPickItsIcon(MaintenanceCheckStatus.Warning, "bi-exclamation-triangle-fill")),
            ("""CheckIcon_WhenStatusGiven_ShouldPickItsIcon (MaintenanceCheckStatus.Blocking, "bi-x-octagon-fill")""", () => CheckIcon_WhenStatusGiven_ShouldPickItsIcon(MaintenanceCheckStatus.Blocking, "bi-x-octagon-fill")),
            ("Hint_WhenPrepare_ShouldSayNoout", Hint_WhenPrepare_ShouldSayNoout));

        void ModeOptions_WhenOneModeUnavailable_ShouldStartWithAutoAndGreyItOut()
        {
            var options = MaintenanceWizardLabelRules.ModeOptions(MaintenanceUpdateMode.Ssh,
            [
                new MaintenanceUpdateModeDto { Mode = MaintenanceUpdateMode.Ssh, Available = true, Description = "clé posée" },
                new MaintenanceUpdateModeDto { Mode = MaintenanceUpdateMode.Semaphore, Available = false, Description = "non relié" }
            ]);

            Assert.Multiple(() =>
            {
                Assert.That(options.Select(o => o.Value), Is.EqualTo(new MaintenanceUpdateMode?[] { null, MaintenanceUpdateMode.Ssh, MaintenanceUpdateMode.Semaphore }));
                Assert.That(options[0].Label, Is.EqualTo("clé SSH (auto)"));
                Assert.That(options[0].Hint, Is.EqualTo("premier mode disponible : Clé SSH de l'application"));
                Assert.That(options[2].Label, Is.EqualTo("Semaphore (Ansible)"));
                Assert.That(options[2].Disabled, Is.True);
                Assert.That(options[2].Hint, Is.EqualTo("indisponible · non relié"));
            });
        }

        void ClusterActionSub_WhenActionGiven_ShouldDescribeTheNode()
        {
            var master = new ClusterUpdateNodeDto { Node = "pve1", Online = true, HaMaster = true, Packages = 3 };

            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardLabelRules.ClusterActionSub(ClusterMaintenanceAction.Reboot, master), Is.EqualTo("à redémarrer, en dernier (maître HA)"));
                Assert.That(MaintenanceWizardLabelRules.ClusterActionSub(ClusterMaintenanceAction.MoveOnly, master), Is.EqualTo("à vider, en dernier (maître HA)"));
                Assert.That(MaintenanceWizardLabelRules.ClusterActionSub(ClusterMaintenanceAction.Update, master), Is.EqualTo("3 paquets"));
                Assert.That(MaintenanceWizardLabelRules.ClusterActionSub(ClusterMaintenanceAction.MoveOnly, master with { Online = false }), Is.EqualTo("hors ligne"));
            });
        }

        void ClusterNodeSub_WhenNodeStateVaries_ShouldSayIt() =>
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardLabelRules.ClusterNodeSub(new ClusterUpdateNodeDto { Node = "a", Online = true, Error = "x" }), Is.EqualTo("mises à jour illisibles"));
                Assert.That(MaintenanceWizardLabelRules.ClusterNodeSub(new ClusterUpdateNodeDto { Node = "a", Online = true }), Is.EqualTo("à jour, passé"));
                Assert.That(MaintenanceWizardLabelRules.ClusterNodeSub(new ClusterUpdateNodeDto { Node = "a", Online = true, RebootRequired = true }), Is.EqualTo("redémarrage"));
                Assert.That(MaintenanceWizardLabelRules.RebootSub(new ClusterUpdateNodeDto { Node = "a", Online = true, Rebooted = true }), Is.EqualTo("déjà redémarré : passé"));
            });

        void ChoiceLead_WhenToolGiven_ShouldNameWhatToChoose() =>
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardLabelRules.ChoiceLead(null), Does.EndWith("le serveur à mettre en maintenance."));
                Assert.That(MaintenanceWizardLabelRules.ChoiceLead(MaintenancePlanner.ReturnOnly), Does.EndWith("le serveur dont ramener les VM."));
                Assert.That(MaintenanceWizardLabelRules.ChoiceLead(MaintenanceOperations.Evacuate), Does.EndWith("le serveur à vider."));
            });

        void Simulation_WhenStatusGiven_ShouldPickClassAndIcon(MaintenanceCheckStatus status, string css, string icon) =>
            Assert.Multiple(() =>
            {
                Assert.That(MaintenanceWizardLabelRules.SimulationClass(status), Is.EqualTo(css));
                Assert.That(MaintenanceWizardLabelRules.SimulationIcon(status), Is.EqualTo(icon));
            });

        void ManualTitle_WhenTwoManualSteps_ShouldListThemAfterTheLead()
        {
            var title = MaintenanceWizardLabelRules.ManualTitle([MaintenanceOperations.Update, MaintenanceOperations.HaExit]);

            Assert.That(title, Does.StartWith("Actions manuelles").And.Contain("mise à jour du nœud à la main").And.Contain(Words.Semicolon + "sortie de maintenance HA"));
        }

        void StepIcon_WhenOperationGiven_ShouldPickItsIcon(MaintenanceOperations operation, string expected) =>
            Assert.That(MaintenanceWizardLabelRules.StepIcon(operation), Is.EqualTo(expected));

        void CheckIcon_WhenStatusGiven_ShouldPickItsIcon(MaintenanceCheckStatus status, string expected) =>
            Assert.That(MaintenanceWizardLabelRules.CheckIcon(status), Is.EqualTo(expected));

        void Hint_WhenPrepare_ShouldSayNoout() => Assert.That(MaintenanceWizardLabelRules.Hint(MaintenanceOperations.Prepare), Is.EqualTo("noout sur Ceph"));
    }
}
