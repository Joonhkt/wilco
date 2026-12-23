namespace Wilco.Api.Tests.Services;

/// <summary>Phone menu with labels, Escape, a single "not found": the markup that keeps these defects from coming back.</summary>
[TestFixture]
public sealed class MobileNotFoundMarkupTests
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

    private string Read(string file) => ReadSource(Path.Combine(_Front, file)).Replace("\r\n", "\n", StringComparison.Ordinal);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Theme_WhenPhoneWidth_ShouldNeverCollapseTheSidebarToIcons", Theme_WhenPhoneWidth_ShouldNeverCollapseTheSidebarToIcons),
            ("Theme_WhenEscapeAndPhoneDrawerOpen_ShouldCloseIt", Theme_WhenEscapeAndPhoneDrawerOpen_ShouldCloseIt),
            ("ApiErrorAlert_WhenNotFound_ShouldNotOfferRetry", ApiErrorAlert_WhenNotFound_ShouldNotOfferRetry),
            ("Pages_WhenIdUnknown_ShouldShowTheSameNotFoundScreen", Pages_WhenIdUnknown_ShouldShowTheSameNotFoundScreen),
            ("Css_WhenNarrowPhone_ShouldWrapInsteadOfOverflow", Css_WhenNarrowPhone_ShouldWrapInsteadOfOverflow));

        void Theme_WhenPhoneWidth_ShouldNeverCollapseTheSidebarToIcons() =>
            Assert.That(Read("wwwroot/js/theme.js"), Does.Contain("if (window.innerWidth < 768) return false;"), "téléphone : menu jamais réduit aux icônes");

        void Theme_WhenEscapeAndPhoneDrawerOpen_ShouldCloseIt() =>
            Assert.That(Read("wwwroot/js/theme.js"), Does.Contain(".sidebar-overlay"), "Échap ferme le menu du téléphone");

        void ApiErrorAlert_WhenNotFound_ShouldNotOfferRetry() =>
            Assert.That(Read("Shared/Components/ApiErrorAlert.razor"), Does.Contain("error.Code is not (ApiErrorCodes.NotFound or ApiErrorCodes.Forbidden)"), "un refus de droit ne se relit pas");

        void Pages_WhenIdUnknown_ShouldShowTheSameNotFoundScreen() =>
            Assert.Multiple(() =>
            {
                foreach (var page in new[] { "Pages/Jobs/JobPage.razor", "Pages/Pbs/PbsDetail.razor", "Pages/Tasks/ConversationPage.razor", "Pages/Tools/ActionPlannerFormPage.razor" })
                    Assert.That(Read(page), Does.Contain("<NotFoundScreen/>"), "« introuvable » unique : " + page);
            });

        void Css_WhenNarrowPhone_ShouldWrapInsteadOfOverflow() =>
            Assert.Multiple(() =>
            {
                Assert.That(Read("Shared/Components/Layout/NotificationBell.razor.css"), Does.Contain("-webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden;"), "cloche : deux lignes au plus");
                Assert.That(Read("Pages/Clients/AccueilClients.razor.css"), Does.Contain(".cb-segments { flex-wrap: wrap; max-width: 100%; }"), "retour à la ligne sur téléphone");
                Assert.That(Read("Pages/Vms/VmInventory.razor.css"), Does.Contain(".inv-head { flex-wrap: wrap; max-width: 100%; }"), "retour à la ligne sur téléphone");
            });
    }
}
