using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Operations and Backups in English: texts left in French in the English interface.</summary>
[TestFixture]
public sealed class OperationsEnglishTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("English_WhenOperationsTextShown_ShouldHaveATranslation", English_WhenOperationsTextShown_ShouldHaveATranslation),
            ("ErrorInLanguage_WhenReadInFrenchAndShownInEnglish_ShouldTranslateKnownReasonsOnly", ErrorInLanguage_WhenReadInFrenchAndShownInEnglish_ShouldTranslateKnownReasonsOnly),
            ("ForPeriod_WhenReadInFrenchAndShownInEnglish_ShouldGiveTheReasonInEnglish", ForPeriod_WhenReadInFrenchAndShownInEnglish_ShouldGiveTheReasonInEnglish),
            ("ToolOsType_WhenEnglish_ShouldNameTheUndefinedTypeAndTheRebootInEnglish", ToolOsType_WhenEnglish_ShouldNameTheUndefinedTypeAndTheRebootInEnglish),
            ("""BackupPlannerDay_WhenShortened_ShouldFollowTheLanguage ("fr-FR", "Lun.")""", () => BackupPlannerDay_WhenShortened_ShouldFollowTheLanguage("fr-FR", "Lun.")),
            ("""BackupPlannerDay_WhenShortened_ShouldFollowTheLanguage ("en-GB", "Mon")""", () => BackupPlannerDay_WhenShortened_ShouldFollowTheLanguage("en-GB", "Mon")),
            ("""BackupsAndReportsMarkup_WhenCountingVms_ShouldUseTheEnglishPlural ("Datacenters", "DatacenterBackupsTab.razor")""", () => BackupsAndReportsMarkup_WhenCountingVms_ShouldUseTheEnglishPlural("Datacenters", "DatacenterBackupsTab.razor")),
            ("""BackupsAndReportsMarkup_WhenCountingVms_ShouldUseTheEnglishPlural ("Datacenters", "BackupJobDialog.razor")""", () => BackupsAndReportsMarkup_WhenCountingVms_ShouldUseTheEnglishPlural("Datacenters", "BackupJobDialog.razor")),
            ("""BackupsAndReportsMarkup_WhenCountingVms_ShouldUseTheEnglishPlural ("Reports", "ServicesReport.razor")""", () => BackupsAndReportsMarkup_WhenCountingVms_ShouldUseTheEnglishPlural("Reports", "ServicesReport.razor")),
            ("ErrorInLanguage_WhenTheSshKeyReasonWasWrittenInEnglish_ShouldShowItInFrenchWithTheNode", ErrorInLanguage_WhenTheSshKeyReasonWasWrittenInEnglish_ShouldShowItInFrenchWithTheNode),
            ("ArmingFooterStyles_WhenEnglish_ShouldSayConfirm", ArmingFooterStyles_WhenEnglish_ShouldSayConfirm),
            ("ArmingCloseButton_WhenReadOnly_ShouldTranslateClose", ArmingCloseButton_WhenReadOnly_ShouldTranslateClose),
            ("""CephSetupMarkup_WhenNarrow_ShouldTranslateTheCellLabels ("Installer")""", () => CephSetupMarkup_WhenNarrow_ShouldTranslateTheCellLabels("Installer")),
            ("""CephSetupMarkup_WhenNarrow_ShouldTranslateTheCellLabels ("Moniteur")""", () => CephSetupMarkup_WhenNarrow_ShouldTranslateTheCellLabels("Moniteur")),
            ("""CephSetupMarkup_WhenNarrow_ShouldTranslateTheCellLabels ("Disques")""", () => CephSetupMarkup_WhenNarrow_ShouldTranslateTheCellLabels("Disques")),
            ("CliHelp_WhenCommandNamesANode_ShouldShowThePlaceholderInTheLanguage", CliHelp_WhenCommandNamesANode_ShouldShowThePlaceholderInTheLanguage),
            ("""English_WhenOperationsWindowShown_ShouldHaveATranslation ("Armer {0}")""", () => English_WhenOperationsWindowShown_ShouldHaveATranslation("Armer {0}")),
            ("""English_WhenOperationsWindowShown_ShouldHaveATranslation ("Pare-feu « {0} »")""", () => English_WhenOperationsWindowShown_ShouldHaveATranslation("Pare-feu « {0} »")),
            ("""English_WhenOperationsWindowShown_ShouldHaveATranslation ("API REST")""", () => English_WhenOperationsWindowShown_ShouldHaveATranslation("API REST")),
            ("""English_WhenOperationsWindowShown_ShouldHaveATranslation ("{0} : {1}")""", () => English_WhenOperationsWindowShown_ShouldHaveATranslation("{0} : {1}")),
            ("""English_WhenOperationsWindowShown_ShouldHaveATranslation ("Les lecteurs CD de {0} sont vidés ({1}) ; les lecteurs restent, les VM continuent de tourner.")""", () => English_WhenOperationsWindowShown_ShouldHaveATranslation("Les lecteurs CD de {0} sont vidés ({1}) ; les lecteurs restent, les VM continuent de tourner.")),
            ("""OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle ("Shared/Components/Proxmox/ArmingControl.razor", "T(\"Armer {0}\", Datacenter.Name)")""", () => OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle("Shared/Components/Proxmox/ArmingControl.razor", "T(\"Armer {0}\", Datacenter.Name)")),
            ("""OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle ("Pages/Reports/ReseauFirewallDialog.razor", "T(\"Pare-feu « {0} »\", _Existing.Name)")""", () => OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle("Pages/Reports/ReseauFirewallDialog.razor", "T(\"Pare-feu « {0} »\", _Existing.Name)")),
            ("""OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle ("Pages/Tools/ToolsPage.razor.cs", "T(\"{0} : {1}\", tool.Title,")""", () => OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle("Pages/Tools/ToolsPage.razor.cs", "T(\"{0} : {1}\", tool.Title,")),
            ("""OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle ("Pages/Isos/IsoPage.razor", "Words.N(vms, \"VM\", T(\"VM@@pluriel\"))")""", () => OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle("Pages/Isos/IsoPage.razor", "Words.N(vms, \"VM\", T(\"VM@@pluriel\"))")),
            ("""OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle ("Pages/Reports/LinksView.razor", "Words.N(source.Count, \"VM\", T(\"VM@@pluriel\"))")""", () => OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle("Pages/Reports/LinksView.razor", "Words.N(source.Count, \"VM\", T(\"VM@@pluriel\"))")),
            ("""ReportsMarkup_WhenShowingAServiceName_ShouldTranslateIt ("LinksView.razor", "T(link.Service)")""", () => ReportsMarkup_WhenShowingAServiceName_ShouldTranslateIt("LinksView.razor", "T(link.Service)")),
            ("""ReportsMarkup_WhenShowingAServiceName_ShouldTranslateIt ("NetworkServicesBlock.razor", "T(service.Name)")""", () => ReportsMarkup_WhenShowingAServiceName_ShouldTranslateIt("NetworkServicesBlock.razor", "T(service.Name)")),
            ("""ReportsMarkup_WhenShowingAServiceName_ShouldTranslateIt ("ServicesVmCard.razor", "T(link.Service)")""", () => ReportsMarkup_WhenShowingAServiceName_ShouldTranslateIt("ServicesVmCard.razor", "T(link.Service)")));

        void English_WhenOperationsTextShown_ShouldHaveATranslation()
        {
            var faults = new List<string>();
            string[] table =
            [
                ("Fermer"),
                ("maintenant"),
                ("Bureau à distance"),
                ("PowerShell à distance"),
                ("Test de débit"),
                ("Site web"),
                ("<nœud>"),
                ("VM@@pluriel"),
            ];

            foreach (var french in table)
            {
                if (!Text.English.ContainsKey(french))
                    faults.Add($"pas de traduction : {french}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void ErrorInLanguage_WhenReadInFrenchAndShownInEnglish_ShouldTranslateKnownReasonsOnly()
        {
            string french;
            using (new CultureScope(Languages.FrenchCulture))
                french = Messages.Services_ExecBlocked;
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.Multiple(() =>
            {
                Assert.That(GuestServiceRules.ErrorInLanguage(french), Is.EqualTo("Agent: execution blocked in the VM."));
                Assert.That(GuestServiceRules.ErrorInLanguage("ssh: connexion refusée"), Is.EqualTo("ssh: connexion refusée"));
                Assert.That(GuestServiceRules.ErrorInLanguage(null), Is.Null);
            });
        }

        void ForPeriod_WhenReadInFrenchAndShownInEnglish_ShouldGiveTheReasonInEnglish()
        {
            string french;
            using (new CultureScope(Languages.FrenchCulture))
                french = Messages.Services_NoAgent;
            var read = new GuestServicesDto { VmId = 100, Name = "vm", Address = "10.0.0.1", Error = french };
            using var _ = new CultureScope(Languages.EnglishCulture);

            var now = DateTimeOffset.UtcNow;
            Assert.That(GuestServiceRules.ForPeriod(read, now.AddDays(-1), now).Error, Is.EqualTo("QEMU agent missing."));
        }

        void ToolOsType_WhenEnglish_ShouldNameTheUndefinedTypeAndTheRebootInEnglish()
        {
            using var _ = new CultureScope(Languages.EnglishCulture);

            Assert.Multiple(() =>
            {
                Assert.That(Messages.Tool_OsType_Undefined, Is.EqualTo("undefined"));
                Assert.That(string.Format(CultureInfo.CurrentCulture, Messages.Tool_OsType_WithReboot, "ostype=l26"), Is.EqualTo("ostype=l26 + restart"));
            });
        }

        void BackupPlannerDay_WhenShortened_ShouldFollowTheLanguage(string culture, string expected)
        {
            var info = CultureInfo.GetCultureInfo(culture);

            Assert.Multiple(() =>
            {
                Assert.That(info.TextInfo.ToTitleCase(info.DateTimeFormat.GetAbbreviatedDayName(DayOfWeek.Monday)), Is.EqualTo(expected));
                Assert.That(Source("Wilco.Web", "Shared", "Components", "Planning", "PlanningAgenda.razor"), Does.Contain("GetAbbreviatedDayName").And.Not.Contain("\"Lun.\""));
            });
        }

        void BackupsAndReportsMarkup_WhenCountingVms_ShouldUseTheEnglishPlural(string folder, string file)
        {
            var source = Source("Wilco.Web", "Pages", folder, file);

            Assert.Multiple(() =>
            {
                Assert.That(source, Does.Contain("T(\"VM@@pluriel\")"));
                Assert.That(source, Does.Not.Contain("T(\"VM\"), T(\"VM\")").And.Not.Contain("\"VM\", \"VM\")").And.Not.Contain("Count VM"));
            });
        }

        void ErrorInLanguage_WhenTheSshKeyReasonWasWrittenInEnglish_ShouldShowItInFrenchWithTheNode()
        {
            string english;
            using (new CultureScope(Languages.EnglishCulture))
                english = string.Format(CultureInfo.CurrentCulture, Messages.NodeSsh_NotJoined, "pve-node-02");
            using var _ = new CultureScope(Languages.FrenchCulture);

            Assert.That(GuestServiceRules.ErrorInLanguage(english),
                Is.EqualTo("La clé SSH n'a pas encore été essayée sur pve-node-02 : cliquez d'abord « Essayer » dans Intégrations › Clé SSH de maintenance."));
        }

        void ArmingFooterStyles_WhenEnglish_ShouldSayConfirm()
        {
            var css = Source("Wilco.Web", "wwwroot", "css", "proxmox.css");

            Assert.That(css.Split('\n').Count(l => l.StartsWith("html[lang=\"en\"]", StringComparison.Ordinal) && l.Contains("content: \"Confirm:\"", StringComparison.Ordinal)),
                Is.EqualTo(css.Split('\n').Count(l => l.Contains("content: \"Confirmer\\00a0:\"", StringComparison.Ordinal))));
        }

        void ArmingCloseButton_WhenReadOnly_ShouldTranslateClose() =>
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Dialog", "ArmingCloseButton.razor"), Does.Contain("T(\"Fermer\")").And.Not.Contain("? \"Fermer\""));

        void CephSetupMarkup_WhenNarrow_ShouldTranslateTheCellLabels(string french) =>
            Assert.That(Source("Wilco.Web", "Pages", "Tools", "CephSetupPanel.razor"), Does.Contain($"data-label=\"@T(\"{french}\")\""));

        void CliHelp_WhenCommandNamesANode_ShouldShowThePlaceholderInTheLanguage() =>
            Assert.That(Source("Wilco.Web", "Shared", "Components", "Proxmox", "CliHelp.razor"), Does.Contain("<code>@InLanguage(command)</code>"));

        void English_WhenOperationsWindowShown_ShouldHaveATranslation(string french) =>
            Assert.That(Text.English.ContainsKey(french), Is.True, french);

        void OperationsWindowsMarkup_WhenEnglish_ShouldTranslateTheTitle(string file, string expected) =>
            Assert.That(Source(["Wilco.Web", .. file.Split('/')]), Does.Contain(expected));

        void ReportsMarkup_WhenShowingAServiceName_ShouldTranslateIt(string file, string expected) =>
            Assert.That(Source("Wilco.Web", "Pages", "Reports", file), Does.Contain(expected));
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
