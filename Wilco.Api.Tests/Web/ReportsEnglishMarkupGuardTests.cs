namespace Wilco.Api.Tests.Web;

/// <summary>Reports texts that must go through T(): guard on the Razor and JavaScript sources.</summary>
[TestFixture]
public sealed class ReportsEnglishMarkupGuardTests
{
    private static string Source(string relative) => RepositoryFiles.ReadSource(Path.Combine(RepositoryFiles.RepositoryRoot(), relative));

    [TestCase("Wilco.Web/Components/LoginPage.razor")]
    [TestCase("Wilco.Web/Components/FirstLaunchPage.razor")]
    public void EyeButton_WhenRendered_ShouldCarryItsEnglishLabelsForTheScript(string page)
    {
        var text = Source(page);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("data-label-show=\"@T(\"Afficher le mot de passe\")\""));
            Assert.That(text, Does.Contain("data-label-hide=\"@T(\"Masquer le mot de passe\")\""));
            Assert.That(text, Does.Contain("data-title-show=\"@T(\"Afficher\")\""));
            Assert.That(text, Does.Contain("data-title-hide=\"@T(\"Masquer\")\""));
        });
    }

    [Test]
    public void EyeButton_AfterClick_ShouldKeepEnglishLabels()
    {
        var script = Source("Wilco.Web/wwwroot/js/login.js");

        Assert.Multiple(() =>
        {
            Assert.That(script, Does.Contain("'data-label-hide'").And.Contain("'data-label-show'"));
            Assert.That(script, Does.Contain("'data-title-hide'").And.Contain("'data-title-show'"));
            Assert.That(script, Does.Not.Contain("'Masquer"), "plus de libellé français écrit dans le script");
            Assert.That(script, Does.Not.Contain("'Afficher"));
        });
    }

    [Test]
    public void NodeLoadCard_WhenEnglish_ShouldTranslateTheThresholdLegend() =>
        Assert.That(Source("Wilco.Web/Shared/Components/Charts/NodeLoadCard.razor"), Does.Contain("@T(\"seuil {0}\", DisplayFormat.WholePercent(RamThreshold))"));

    [Test]
    public void GrafanaFooter_WhenEnglish_ShouldUseTheDateFormatOfTheLanguage() =>
        Assert.That(Source("Wilco.Web/Pages/Settings/ObservabiliteCards.razor"), Does.Contain("DisplayFormat.DateAt(last)"));

    [Test]
    public void PaletteBadge_WhenEnglish_ShouldTranslatePbsBackupKind() =>
        Assert.That(Source("Wilco.Api/Services/PbsService.Operations.cs"), Does.Contain("Kind = T(\"Sauvegarde PBS\")"));

    [Test]
    public void ReportMailPage_ShouldNotShowFrench()
    {
        var page = Source("Wilco.Web/Pages/Settings/ReportMailPage.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("T(setting.Label)"), "réglage refusé nommé dans la langue");
            Assert.That(page, Does.Contain("ReportMailPageRules.PeriodLabel"));
            Assert.That(page, Does.Contain("ReportMailPageRules.EveryDay"));
            Assert.That(page, Does.Not.Contain("T(\"Chaque {0}\", c.Label.ToLowerInvariant())"));
        });
    }

    [Test]
    public void ServicesCsv_WhenEnglish_ShouldUseEnglishHeaders()
    {
        Assert.That(Source("Wilco.Web/Pages/Reports/ServicesReport.razor.cs"), Does.Contain("T(\"Interne\")"));
        Assert.That(File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Entities/Resources/Ui/en/reports.json")), Does.Contain("\"Interne\":"));
    }
}
