using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Texts of a job written in one language, kept in each language, read in the viewer's.</summary>
[TestFixture]
public sealed class JobTextsTests
{
    private static string F(string language, Func<string> format, params object[] args) =>
        LanguageScope.Render(language, () => string.Format(CultureInfo.CurrentCulture, format(), args));

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("JobInEachLanguage_WhenWrittenInFrench_ShouldReadEachTextInEnglish", JobInEachLanguage_WhenWrittenInFrench_ShouldReadEachTextInEnglish),
            ("JobInEachLanguage_WhenAMessageChanges_ShouldRewriteItsLanguages", JobInEachLanguage_WhenAMessageChanges_ShouldRewriteItsLanguages),
            ("Pick_WhenTheTextChangedSince_ShouldKeepTheNewText", Pick_WhenTheTextChangedSince_ShouldKeepTheNewText),
            ("InEachLanguage_WhenATitleComesFromMessages_ShouldGiveItInEachLanguage (Languages.French)", () => InEachLanguage_WhenATitleComesFromMessages_ShouldGiveItInEachLanguage(Languages.French)),
            ("InEachLanguage_WhenATitleComesFromMessages_ShouldGiveItInEachLanguage (Languages.English)", () => InEachLanguage_WhenATitleComesFromMessages_ShouldGiveItInEachLanguage(Languages.English)),
            ("InEachLanguage_WhenTheTextIsTheSameInEachLanguage_ShouldGiveNothing", InEachLanguage_WhenTheTextIsTheSameInEachLanguage_ShouldGiveNothing),
            ("InEachLanguage_WhenAValueIsItselfAMessage_ShouldTranslateItToo", InEachLanguage_WhenAValueIsItselfAMessage_ShouldTranslateItToo),
            ("InEachLanguage_WhenAFixedMessage_ShouldGiveItsTranslation", InEachLanguage_WhenAFixedMessage_ShouldGiveItsTranslation),
            ("InEachLanguage_WhenAValueIsASingleWord_ShouldKeepIt", InEachLanguage_WhenAValueIsASingleWord_ShouldKeepIt),
            ("JobInEachLanguage_WhenAJobWasKeptBefore_ShouldShowItsOnlyText", JobInEachLanguage_WhenAJobWasKeptBefore_ShouldShowItsOnlyText),
            ("InEachLanguage_WhenAMaintenanceTitleListsItsSteps_ShouldTranslateEachStep", InEachLanguage_WhenAMaintenanceTitleListsItsSteps_ShouldTranslateEachStep),
            ("TaskDescription_WhenWrittenInFrench_ShouldReadInEnglish", TaskDescription_WhenWrittenInFrench_ShouldReadInEnglish),
            ("InEachLanguage_WhenANameEndsWithDigitsAndD_ShouldNeverRewriteItAsDays", InEachLanguage_WhenANameEndsWithDigitsAndD_ShouldNeverRewriteItAsDays),
            ("InEachLanguage_WhenARealDurationIsAlone_ShouldStillTranslateIt", InEachLanguage_WhenARealDurationIsAlone_ShouldStillTranslateIt),
            ("InEachLanguage_WhenTheCountIsOne_ShouldAgreeTheEnglishPlural", InEachLanguage_WhenTheCountIsOne_ShouldAgreeTheEnglishPlural),
            ("HistoryTitle_WhenItIsATemplateName_ShouldNeverBeHalfTranslated", HistoryTitle_WhenItIsATemplateName_ShouldNeverBeHalfTranslated),
            ("InEachLanguage_WhenAStepFailsOnANodeWithVmsLeft_ShouldKeepNoFrenchInEnglish", InEachLanguage_WhenAStepFailsOnANodeWithVmsLeft_ShouldKeepNoFrenchInEnglish),
            ("InEachLanguage_WhenATimeIsWritten_ShouldLeaveIt", InEachLanguage_WhenATimeIsWritten_ShouldLeaveIt));

        // The whole chain of the planner: the label of the step, its error (from Proxmox, or from the application without its final dot), the VMs left.
        void InEachLanguage_WhenAStepFailsOnANodeWithVmsLeft_ShouldKeepNoFrenchInEnglish()
        {
            foreach (var (error, vms) in new (Func<string>, string[])[]
                     {
                         (() => "VM quit/powerdown failed - got timeout", ["web 1 (920)", "db (921)", "922"]), (() => "VM quit/powerdown failed - got timeout", ["web (920)"]),
                         (() => Messages.Error_ViewAs_ReadOnly, ["web (920)", "db (921)"])
                     })
            {
                string Written(string language) => LanguageScope.Render(language, () =>
                {
                    var step = string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Step_Failed, ActionScheduleRules.Label(ActionStepKind.Shutdown), error());
                    return string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Node_GuestFailedRest, "mail (900)", step.TrimEnd('.'), ObjectList.Block(vms));
                });
                Assert.That(ResourceTexts.InEachLanguage(Written(Languages.French))?[Languages.English], Is.EqualTo(Written(Languages.English)));

                // The last VM of the node: nothing left after it.
                string Last(string language) => LanguageScope.Render(language, () => string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Node_GuestFailed, vms[0],
                    string.Format(CultureInfo.CurrentCulture, Messages.ActionPlanner_Step_Failed, ActionScheduleRules.Label(ActionStepKind.Shutdown), error())));
                Assert.That(ResourceTexts.InEachLanguage(Last(Languages.French))?[Languages.English], Is.EqualTo(Last(Languages.English)));
            }
        }

        // "{0}:{1}" (a name, then its list) must not take the time of a log line.
        void InEachLanguage_WhenATimeIsWritten_ShouldLeaveIt() =>
            Assert.That(ResourceTexts.InEachLanguage("11:53:33")?[Languages.French] ?? "11:53:33", Is.EqualTo("11:53:33"));

        // Name of a Semaphore template: chosen by the user, kept as is; a text of the application in the same place is still translated.
        void HistoryTitle_WhenItIsATemplateName_ShouldNeverBeHalfTranslated()
        {
            using var english = new LanguageScope(Languages.English);
            foreach (var name in new[] { "Contrôler le tunnel VPN", "Lire les règles du pare-feu", "Essai de restauration", "Mettre à jour l'application" })
                Assert.That(new ClientHistoryEntryDto { Source = ClientHistorySource.Semaphore, Title = name }.Title, Is.EqualTo(name));
            var known = F(Languages.French, () => Messages.ClientActions_RelaunchApp);
            Assert.That(new ClientHistoryEntryDto { Source = ClientHistorySource.Semaphore, Title = known }.Title, Is.EqualTo("Restart of the application services"));
        }

        // User name (datacenter, node) ending with digits + "d": "{0}d" (days, English) never rewrites it as "{0}j".
        void InEachLanguage_WhenANameEndsWithDigitsAndD_ShouldNeverRewriteItAsDays()
        {
            foreach (var name in new[] { "DC 12345d", "DC 01401d", "srv-2d", "lab srv 10d" })
            {
                var title = F(Languages.French, () => Messages.ClusterPower_ShutdownTitle, name);
                Assert.Multiple(() =>
                {
                    Assert.That(ResourceTexts.InEachLanguage(name), Is.Null, name);
                    Assert.That(ResourceTexts.InViewerLanguage(name), Is.EqualTo(name), name);
                    Assert.That(ResourceTexts.InEachLanguage(title)?[Languages.English], Does.EndWith(" " + name), title);
                    Assert.That(ResourceTexts.InEachLanguage(title)?[Languages.French], Does.EndWith(" " + name), title);
                    Assert.That(ResourceTexts.InViewerLanguage(title), Is.EqualTo(title), title);
                });
            }
        }

        // A real duration on its own ("3j" in French) is still translated.
        void InEachLanguage_WhenARealDurationIsAlone_ShouldStillTranslateIt()
        {
            Assert.That(ResourceTexts.InEachLanguage("3j")?[Languages.English], Is.EqualTo("3d"));
        }

        // Job title "Changer le CPU de 1 VM": the English must not say "1 VMs" (plural agreed per language, not only in the person's).
        void InEachLanguage_WhenTheCountIsOne_ShouldAgreeTheEnglishPlural()
        {
            var title = F(Languages.French, () => Messages.CpuBulk_Title, 1);
            var many = F(Languages.French, () => Messages.CpuBulk_Title, 3);

            Assert.Multiple(() =>
            {
                Assert.That(ResourceTexts.InEachLanguage(title)?[Languages.English], Is.EqualTo("Change the CPU of 1 VM"));
                Assert.That(ResourceTexts.InEachLanguage(many)?[Languages.English], Is.EqualTo("Change the CPU of 3 VMs"));
            });
        }

        // Task names that stayed in French in the English interface (Latest tasks, task banner).
        void TaskDescription_WhenWrittenInFrench_ShouldReadInEnglish()
        {
            var french = F(Languages.French, () => Messages.Task_MoveDisk, "p1-vm", "scsi0", "ceph-test2");
            var task = new TaskDto { Upid = "UPID:x", DatacenterId = "dc", DatacenterName = "Labo", Node = "pve1", Description = french, JobTitle = "web-01" };
            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render(Languages.English, () => task.Description), Is.EqualTo(F(Languages.English, () => Messages.Task_MoveDisk, "p1-vm", "scsi0", "ceph-test2")));
                Assert.That(LanguageScope.Render(Languages.French, () => task.Description), Is.EqualTo(french));
                Assert.That(LanguageScope.Render(Languages.English, () => task.JobTitle), Is.EqualTo("web-01"), "un nom reste tel quel");
            });
        }

        void InEachLanguage_WhenAMaintenanceTitleListsItsSteps_ShouldTranslateEachStep()
        {
            // The title said "Maintenance of pve-demo3: évacuer, mettre à jour…" in the English interface.
            var ops = MaintenanceOperations.Evacuate | MaintenanceOperations.Update | MaintenanceOperations.Reboot;
            var french = LanguageScope.Render(Languages.French, () => MaintenancePlanner.Title("pve-demo3", ops));
            var english = LanguageScope.Render(Languages.English, () => MaintenancePlanner.Title("pve-demo3", ops));
            var texts = LanguageScope.Render(Languages.French, () => ResourceTexts.InEachLanguage(french));
            var names = LanguageScope.Render(Languages.French, () => ResourceTexts.InEachLanguage(F(Languages.French, () => Messages.Maintenance_Title, "pve1", "web, db")));
            Assert.Multiple(() =>
            {
                Assert.That(texts?[Languages.English], Is.EqualTo(english));
                Assert.That(texts?[Languages.French], Is.EqualTo(french));
                Assert.That(names?[Languages.English], Does.EndWith(": web, db"), "noms de VM : gardés tels quels");
            });
        }

        void JobInEachLanguage_WhenWrittenInFrench_ShouldReadEachTextInEnglish()
        {
            var job = LanguageScope.Render(Languages.French, () => JobTexts.InEachLanguage(new JobDto
            {
                Id = "j1", Tool = "labo", Title = string.Format(CultureInfo.CurrentCulture, Messages.Labo_Job_Create, "env1"), DatacenterId = "dc",
                DatacenterName = "Labo", RequestedBy = "alice",
                Phases = [new JobPhaseDto { Index = 0, Label = string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Gate_Label, "pve-node-02") }],
                Steps =
                [
                    new JobStepDto { Index = 0, Label = "env1-web (140101)", Message = Messages.Jobs_StepInterruptedTaskLaunched }
                ]
            }));

            var english = LanguageScope.Render(Languages.English, () => (job.Title, Phase: job.Phases[0].Label, job.Steps[0].Label, job.Steps[0].Message));

            Assert.Multiple(() =>
            {
                Assert.That(english.Title, Is.EqualTo("Create env1"));
                Assert.That(english.Phase, Is.EqualTo("Green light: pve-node-02"));
                Assert.That(english.Label, Is.EqualTo("env1-web (140101)"));
                Assert.That(english.Message, Is.EqualTo(LanguageScope.Render(Languages.English, () => Messages.Jobs_StepInterruptedTaskLaunched)));
                Assert.That(JobRules.Summary(job).TitleTexts, Is.SameAs(job.TitleTexts), "ligne de l'historique");
            });
        }

        void JobInEachLanguage_WhenAMessageChanges_ShouldRewriteItsLanguages()
        {
            var first = LanguageScope.Render(Languages.French, () => JobTexts.InEachLanguage(new JobStepDto
            {
                Index = 0, Label = "x", Message = string.Format(CultureInfo.CurrentCulture, Messages.Labo_Job_Create, "env1")
            }));

            var second = LanguageScope.Render(Languages.French, () => JobTexts.InEachLanguage(first with
            {
                Message = string.Format(CultureInfo.CurrentCulture, Messages.Labo_Job_Create, "env2")
            }));

            Assert.That(LanguageScope.Render(Languages.English, () => second.Message), Is.EqualTo("Create env2"));
        }

        void Pick_WhenTheTextChangedSince_ShouldKeepTheNewText()
        {
            var texts = ResourceTexts.InEachLanguage(F(Languages.French, () => Messages.Labo_Job_Create, "env1"));

            Assert.Multiple(() =>
            {
                Assert.That(LanguageScope.Render(Languages.English, () => ResourceTexts.Pick("Créer env1", texts)), Is.EqualTo("Create env1"));
                Assert.That(LanguageScope.Render(Languages.French, () => ResourceTexts.Pick("Create env1", texts)), Is.EqualTo("Créer env1"));
                Assert.That(LanguageScope.Render(Languages.English, () => ResourceTexts.Pick("autre texte", texts)), Is.EqualTo("autre texte"));
                Assert.That(LanguageScope.Render(Languages.English, () => ResourceTexts.Pick("texte seul", null)), Is.EqualTo("texte seul"));
            });
        }

        void InEachLanguage_WhenATitleComesFromMessages_ShouldGiveItInEachLanguage(string written)
        {
            var title = F(written, () => Messages.Labo_Job_Create, "env1");

            var texts = ResourceTexts.InEachLanguage(title);

            Assert.That(texts, Is.EqualTo(new Dictionary<string, string>
            {
                [Languages.French] = "Créer env1",
                [Languages.English] = "Create env1"
            }));
        }

        void InEachLanguage_WhenTheTextIsTheSameInEachLanguage_ShouldGiveNothing()
        {
            Assert.Multiple(() =>
            {
                Assert.That(ResourceTexts.InEachLanguage("web-01 (101) → pve-node-02"), Is.Null);
                Assert.That(ResourceTexts.InEachLanguage("Erreur 500 : volume introuvable sur pve-node-02 (local-lvm)"), Is.Null, "sortie de Proxmox");
                Assert.That(ResourceTexts.InEachLanguage(null), Is.Null);
            });
        }

        void InEachLanguage_WhenAValueIsItselfAMessage_ShouldTranslateItToo()
        {
            var phase = LanguageScope.Render(Languages.French, () => Messages.Jobs_StepInterruptedTaskLaunched);
            var gate = F(Languages.French, () => Messages.Maintenance_Gate_Label, phase);

            var texts = ResourceTexts.InEachLanguage(gate);

            Assert.That(texts?[Languages.English],
                Is.EqualTo(F(Languages.English, () => Messages.Maintenance_Gate_Label, LanguageScope.Render(Languages.English, () => Messages.Jobs_StepInterruptedTaskLaunched))));
        }

        void InEachLanguage_WhenAFixedMessage_ShouldGiveItsTranslation()
        {
            var french = LanguageScope.Render(Languages.French, () => Messages.Jobs_StepInterruptedTaskLaunched);

            var texts = ResourceTexts.InEachLanguage(french);

            Assert.That(texts?[Languages.English], Is.EqualTo(LanguageScope.Render(Languages.English, () => Messages.Jobs_StepInterruptedTaskLaunched)));
        }

        void InEachLanguage_WhenAValueIsASingleWord_ShouldKeepIt()
        {
            var title = F(Languages.French, () => Messages.Labo_Job_Create, "Sauvegarde");

            Assert.That(ResourceTexts.InEachLanguage(title)?[Languages.English], Is.EqualTo("Create Sauvegarde"), "un nom reste un nom");
        }

        void JobInEachLanguage_WhenAJobWasKeptBefore_ShouldShowItsOnlyText()
        {
            var old = new JobStepDto { Index = 0, Label = "Labo : création de env1" };

            Assert.That(LanguageScope.Render(Languages.English, () => old.Label), Is.EqualTo("Labo : création de env1"));
        }
    }
}
