using Entities.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>Screenshot review: text of the State diagram, maintenance colour, Ceph thresholds, gauge track.</summary>
[TestFixture]
public sealed class ScreenshotReviewFixesTests
{
    private static string Web(params string[] path) => RepositoryFiles.ReadSource(Path.Combine([RepositoryFiles.RepositoryRoot(), "Wilco.Web", .. path])).ReplaceLineEndings("\n");

    [Test]
    public void FactLines_WhenTheTextFitsThePiece_ShouldStayOnOneLine() =>
        Assert.That(EtatWilcoSchema.FactLines("1.0.0 · 53 min", 190), Is.EqualTo(new[] { "1.0.0 · 53 min" }));

    [Test]
    public void FactLines_WhenTheTextIsWiderThanThePiece_ShouldBreakAtASeparatorAndKeepEveryPart()
    {
        const string text = "1.0.0-beta.2 · ping 350 ms · 53 min";

        var lines = EtatWilcoSchema.FactLines(text, 190);

        Assert.Multiple(() =>
        {
            Assert.That(lines.Count, Is.GreaterThan(1), "le texte débordait de la carte Portail");
            Assert.That(string.Join(" · ", lines), Is.EqualTo(text), "rien n'est coupé ni perdu");
            Assert.That(lines.Select(line => line.Length), Is.All.LessThanOrEqualTo((190 - 28) / 6.6), "chaque ligne tient dans la pièce");
        });
    }

    [Test]
    public void CephCapacityThresholds_PercentScale_ShouldMatchTheFractions()
    {
        var thresholds = CephCapacityThresholds.Default;

        Assert.That((thresholds.WarningPercent, thresholds.CriticalPercent), Is.EqualTo((75d, 85d)));
    }

    [Test]
    public void ResumeDuDatacenter_CephTile_ShouldUseTheCephThresholdsNotTheCpuRamOnes()
    {
        var overview = Web("Pages", "Datacenters", "DatacenterOverview.razor");
        var tile = overview[overview.IndexOf("<UsageTile Label=\"Ceph\"", StringComparison.Ordinal)..];
        tile = tile[..tile.IndexOf("/>", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(tile, Does.Contain("Warning=\"_Ceph.WarningPercent\"").And.Contain("Critical=\"_Ceph.CriticalPercent\""));
            Assert.That(tile, Does.Not.Contain("Warning=\"_Warning\""), "61 % était vert ici, orange sur la page Ceph");
        });
    }

    [Test]
    public void CephPage_BelowTheWarningThreshold_ShouldNotPaintTheAccentOrange()
    {
        var css = Web("Pages", "Ceph", "CephPage.razor.css");
        var code = Web("Pages", "Ceph", "CephPage.razor.cs");

        Assert.Multiple(() =>
        {
            Assert.That(css, Does.Not.Contain(".ceph-stroke-blue"), "l'accent (orange) se lisait comme un avertissement");
            Assert.That(code, Does.Contain("_ => \"ok\""));
        });
    }

    [TestCase("Pages/Health/HealthPage.razor", "MaintenancePlanner.ClusterChoice)\"")]
    [TestCase("Pages/Datacenters/DatacenterHeader.razor", "dhd-maint")]
    [TestCase("Pages/Ceph/CephPage.razor", "ceph-pause-btn")]
    public void MaintenanceButtons_EverywhereTheyAppear_ShouldUseTheNavyActionTone(string file, string marker)
    {
        var source = Web(file.Split('/'));
        var at = source.IndexOf(marker, StringComparison.Ordinal);
        Assert.That(at, Is.GreaterThanOrEqualTo(0), marker);
        var tag = source[source.LastIndexOf('<', at)..];
        tag = tag[..(tag.IndexOf('>', StringComparison.Ordinal) + 1)];

        Assert.That(tag, Does.Contain("ActionTones.Css(ActionTone.Navy)"), "un seul geste « Maintenance », une seule couleur (ActionTones)");
    }

    [Test]
    public void ArcGauge_Track_ShouldUseTheSharedRailVisibleInDarkTheme()
    {
        var css = Web("Shared", "Components", "Charts", "ArcGauge.razor.css");

        Assert.That(css, Does.Contain(".hg-track { stroke: var(--bar-track); }"));
    }

    [Test]
    public void AdministrationTiles_ShouldNotForceASquareThatPushesThemOutOfTheirColumn() =>
        Assert.That(Web("Pages", "Administration", "AdministrationPage.razor.css"), Does.Not.Contain("aspect-ratio: 1 / 1"));
}
