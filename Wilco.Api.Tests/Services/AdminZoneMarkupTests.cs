using System.Text.RegularExpressions;
using Entities.Localization;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Lab, Clients and Administration, as the repository declares them: page language, singular of failures,
///     title of the operations catalog protected from the same-named classes of proxmox.css.
/// </summary>
[TestFixture]
public sealed class AdminZoneMarkupTests
{
    private string _Front = "";

    [OneTimeSetUp]
    public void FindFront()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var front = Path.Combine(dir.FullName, "Wilco.Web");
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")) && File.Exists(Path.Combine(front, "App.razor")))
            {
                _Front = front;
                break;
            }
        }

        if (_Front.Length == 0)
            Assert.Fail("Wilco.Web/App.razor introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("""IntegrationFailures_WhenOnlyOne_ShouldUseTheSingular ("Pages/Integrations/IntegrationsPage.razor")""", () => IntegrationFailures_WhenOnlyOne_ShouldUseTheSingular("Pages/Integrations/IntegrationsPage.razor")),
            ("""IntegrationFailures_WhenOnlyOne_ShouldUseTheSingular ("Pages/Integrations/IntegrationTile.razor")""", () => IntegrationFailures_WhenOnlyOne_ShouldUseTheSingular("Pages/Integrations/IntegrationTile.razor")),
            ("""HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage ("App.razor")""", () => HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage("App.razor")),
            ("""HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage ("Components/LoginPage.razor")""", () => HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage("Components/LoginPage.razor")),
            ("""HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage ("Components/ErrorPage.razor")""", () => HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage("Components/ErrorPage.razor")),
            ("""HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage ("Components/PendingPage.razor")""", () => HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage("Components/PendingPage.razor")),
            ("""CatalogClass_WhenProxmoxCssIsLoaded_ShouldNotBeDeclaredGlobally (".ops-head")""", () => CatalogClass_WhenProxmoxCssIsLoaded_ShouldNotBeDeclaredGlobally(".ops-head")),
            ("""CatalogClass_WhenProxmoxCssIsLoaded_ShouldNotBeDeclaredGlobally (".ops-title")""", () => CatalogClass_WhenProxmoxCssIsLoaded_ShouldNotBeDeclaredGlobally(".ops-title")),
            ("""CatalogClass_WhenProxmoxCssIsLoaded_ShouldNotBeDeclaredGlobally (".ops-empty")""", () => CatalogClass_WhenProxmoxCssIsLoaded_ShouldNotBeDeclaredGlobally(".ops-empty")),
            ("""Label_WhenInterfaceIsEnglish_ShouldBeTranslated ("Shared/Components/Dialog/ArmingCloseButton.razor", "ArmingPhase.ReadOnly ? T(\"Fermer\")")""", () => Label_WhenInterfaceIsEnglish_ShouldBeTranslated("Shared/Components/Dialog/ArmingCloseButton.razor", "ArmingPhase.ReadOnly ? T(\"Fermer\")")),
            ("""Label_WhenInterfaceIsEnglish_ShouldBeTranslated ("Components/LoginPage.razor", "aria-label=\"@T(\"Les espaces de {app}\")\"")""", () => Label_WhenInterfaceIsEnglish_ShouldBeTranslated("Components/LoginPage.razor", "aria-label=\"@T(\"Les espaces de {app}\")\"")),
            ("""Label_WhenInterfaceIsEnglish_ShouldBeTranslated ("Pages/Clients/ClientOperationsTab.razor", "ClientRunKind.Action => T(\"fiche@@lancement\"), _ => T(\"destruction\")")""", () => Label_WhenInterfaceIsEnglish_ShouldBeTranslated("Pages/Clients/ClientOperationsTab.razor", "ClientRunKind.Action => T(\"fiche@@lancement\"), _ => T(\"destruction\")")),
            ("""Label_WhenInterfaceIsEnglish_ShouldBeTranslated ("Pages/Help/HelpPage.razor", "<span class="tab-fit-label">@T(space)</span>")""", () => Label_WhenInterfaceIsEnglish_ShouldBeTranslated("Pages/Help/HelpPage.razor", "<span class=\"tab-fit-label\">@T(space)</span>")),
            ("""Label_WhenInterfaceIsEnglish_ShouldBeTranslated ("Pages/Audit/AuditList.razor", "LastDaysAsync(7)\">@T(\"{0} j\", 7)</button>")""", () => Label_WhenInterfaceIsEnglish_ShouldBeTranslated("Pages/Audit/AuditList.razor", "LastDaysAsync(7)\">@T(\"{0} j\", 7)</button>")),
            ("""Label_WhenInterfaceIsEnglish_ShouldBeTranslated ("Pages/Dashboard.razor", "WidgetCategory.Direction => T(\"Pilotage (direction)\"), WidgetCategory.Clients => T(\"Clients\"), _ => T(\"Infrastructure\")")""", () => Label_WhenInterfaceIsEnglish_ShouldBeTranslated("Pages/Dashboard.razor", "WidgetCategory.Direction => T(\"Pilotage (direction)\"), WidgetCategory.Clients => T(\"Clients\"), _ => T(\"Infrastructure\")")));

        void IntegrationFailures_WhenOnlyOne_ShouldUseTheSingular(string file)
        {
            var markup = ReadSource(Path.Combine(_Front, file));

            Assert.That(markup, Does.Contain("== 1 ? T(\"échec@@nombre\") : T(\"échecs\")"), "« 1 échecs » s'affichait.");
            Assert.That(Text.English["échec@@nombre"], Is.EqualTo("failure"));
        }

        void HtmlPage_WhenRendered_ShouldDeclareTheInterfaceLanguage(string file)
        {
            var markup = ReadSource(Path.Combine(_Front, file));

            Assert.That(markup, Does.Contain("<html lang=\"@CultureInfo.CurrentUICulture.TwoLetterISOLanguageName\""),
                "En anglais, la page ne doit pas se déclarer en français (lecteurs d'écran, traduction du navigateur).");
        }

        void CatalogClass_WhenProxmoxCssIsLoaded_ShouldNotBeDeclaredGlobally(string selector)
        {
            var css = ReadSource(Path.Combine(_Front, "wwwroot", "css", "proxmox.css"));

            Assert.That(Regex.IsMatch(css, Regex.Escape(selector) + @"(?![\w-])"), Is.False,
                "Une règle globale de ce nom débordait sur le catalogue des opérations (titre en majuscules, décalé) : le menu des opérations utilise opm-*.");
        }

        void Label_WhenInterfaceIsEnglish_ShouldBeTranslated(string file, string expected) =>
            Assert.That(ReadSource(Path.Combine(_Front, file)), Does.Contain(expected), "Texte français resté en dur dans l'interface anglaise.");
    }
}
