using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>Markup of the CPU/RAM tile: no Blazor rendering library in the tests, the sources are read.</summary>
[TestFixture]
public sealed class UsageTileMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("UsageTile_Legend_ShouldWrapTheTimeInsteadOfOverflowing", UsageTile_Legend_ShouldWrapTheTimeInsteadOfOverflowing),
            ("GuestSummaryTab_Caption_ShouldPassTheVariableNotTheWord", GuestSummaryTab_Caption_ShouldPassTheVariableNotTheWord),
            ("UsageTile_Total_ShouldSitCenteredBelowTheRingNotInTheTitle", UsageTile_Total_ShouldSitCenteredBelowTheRingNotInTheTitle),
            ("GuestSummaryTab_WhenFicheVm_ShouldRenderNowDotOnHoverOnly", GuestSummaryTab_WhenFicheVm_ShouldRenderNowDotOnHoverOnly),
            ("UsageTile_WhenHoveringADiscZone_ShouldShowThatSampleByCssOnly", UsageTile_WhenHoveringADiscZone_ShouldShowThatSampleByCssOnly),
            ("UsageTile_WhenHoveringTheRing_ShouldShowThe24HourMaxByCssOnly", UsageTile_WhenHoveringTheRing_ShouldShowThe24HourMaxByCssOnly),
            ("UsageTile_Total_ShouldSitAtTheBottomAndLetTheRingGrow", UsageTile_Total_ShouldSitAtTheBottomAndLetTheRingGrow),
            ("DatacenterOverview_WhenBottomRow_ShouldShowCpuRamAndCephAsSmallRings", DatacenterOverview_WhenBottomRow_ShouldShowCpuRamAndCephAsSmallRings));

        void DatacenterOverview_WhenBottomRow_ShouldShowCpuRamAndCephAsSmallRings()
        {
            var razor = Source("Wilco.Web", "Pages", "Datacenters", "DatacenterOverview.razor");
            var css = Source("Wilco.Web", "Pages", "Datacenters", "DatacenterOverview.razor.css");
            Assert.Multiple(() =>
            {
                Assert.That(Regex.Count(razor, "<UsageTile Label=\"(CPU|RAM|Ceph)\"[^>]*CssClass=\"dco-ring\""), Is.EqualTo(3), "CPU, RAM et Ceph partagent la classe de l'anneau");
                Assert.That(razor, Does.Contain("<UsageTile Label=\"Ceph\"").And.Contain("OfLabel=\"@cephOf\""), "Ceph en anneau, « 13,0 sur 17,5 To » dessous");
                Assert.That(razor, Does.Not.Contain("T(\"Ceph utilisé"), "plus de tuile Ceph à gros nombre et courbe");
                Assert.That(razor, Does.Contain("private const int _BigChart = 50;"), "la courbe IOPS suit la hauteur de la tuile");
                Assert.That(css, Does.Contain(".dco-ring:not(.ut-s4):not(.is-detailed) .ut-ring { width: 105px; height: 105px;"), "anneau de 105 px, moitié de l'ancien (210 px)");
                Assert.That(css, Does.Contain(".dco-ring.ut:not(.ut-s4):not(.is-detailed) { min-height: 10.5rem; }").And.Contain(".px-stat-card.dco-big {"), "tuiles de 10,5 rem, même hauteur pour les quatre");
                Assert.That(css, Does.Not.Contain("17rem").And.Not.Contain("14rem"));
            });
        }

        void UsageTile_WhenHoveringTheRing_ShouldShowThe24HourMaxByCssOnly()
        {
            var razor = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor");
            var css = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor.css");
            var zone = razor.IndexOf("@if (Peak is { } pkv)", StringComparison.Ordinal);
            Assert.Multiple(() =>
            {
                Assert.That(zone, Is.GreaterThan(0), "la zone d'anneau n'existe que si le max est connu");
                Assert.That(Regex.Count(razor, "class=\"ut-ringhit\""), Is.EqualTo(1));
                Assert.That(razor.IndexOf("class=\"ut-ringhit\"", StringComparison.Ordinal), Is.GreaterThan(zone), "la zone est dans le bloc Peak");
                Assert.That(Regex.Match(razor, "<circle class=\"ut-ringhit\"[^\n]*").Value, Does.Contain("data-no-tip").And.Contain("r=\"@N(ringR)\""), "sur le rayon de l'arc, sans bulle de la tuile");
                Assert.That(razor.IndexOf("class=\"ut-ringhit\"", StringComparison.Ordinal), Is.GreaterThan(razor.IndexOf("class=\"ut-band\"", StringComparison.Ordinal)), "dessinée après les bandes du disque");
                Assert.That(razor, Does.Contain("UsageTileMath.PeakWhen(pka, DateTimeOffset.Now)").And.Contain("T(\"Max {0} h\", PeakHours)"));
                Assert.That(razor, Does.Not.Contain("@onmousemove").And.Not.Contain("@onmouseover"));
                Assert.That(css, Does.Contain(".ut-ringhit:hover ~ .ut-pklab").And.Contain(".ut-ring:has(.ut-ringhit:hover) .ut-max").And.Contain(".ut-ring:has(.ut-ringhit:hover) .ut-pt-hover").And.Contain(".ut-ring:has(.ut-ringhit:hover) .ut-num"), "le grand nombre s'efface sous l'étiquette");
                Assert.That(Regex.Match(css, @"\.ut-ringhit \{[^}]*\}").Value, Does.Contain("pointer-events: stroke").And.Not.Match("#[0-9a-fA-F]{3,8}\\b|rgba?\\("));
            });
        }

        void UsageTile_Total_ShouldSitAtTheBottomAndLetTheRingGrow()
        {
            var css = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor.css");
            Assert.Multiple(() =>
            {
                Assert.That(css, Does.Contain(".ut:not(.ut-s4):not(.is-detailed) .ut-of { position: absolute;").And.Contain("bottom: 6px"));
                Assert.That(css, Does.Contain(".ut:not(.ut-s4):not(.is-detailed) .ut-ring { width: 124px; height: 124px; }"));
                Assert.That(css, Does.Contain("min-height: 162px"), "la tuile garde la hauteur de la rangée");
            });
        }

        void UsageTile_WhenHoveringADiscZone_ShouldShowThatSampleByCssOnly()
        {
            var razor = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor");
            var css = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor.css");
            var summary = Source("Wilco.Web", "Pages", "Vms", "GuestSummaryTab.razor");
            Assert.Multiple(() =>
            {
                Assert.That(razor, Does.Contain("class=\"ut-band\"").And.Contain("UsageTileMath.HitBands"), "une bande par relevé, boucle sur les relevés");
                Assert.That(razor, Does.Contain("for (var i = 0; i < samples.Count; i++)").And.Contain("UsageTileMath.AgeSeconds(samples[hv].At, latest)"), "valeur et âge du relevé survolé");
                Assert.That(razor, Does.Contain("T(\"maintenant\")").And.Contain("T(\"il y a {0} s\", age)"));
                Assert.That(razor, Does.Not.Contain("@onmousemove").And.Not.Contain("@onmouseover"), "aucun aller-retour serveur au mouvement de la souris");
                Assert.That(razor, Does.Contain("\"usageDisc.push\"").And.Contain("s.At > _SentLast"), "perf : après le premier envoi, seulement les nouveaux relevés");
                Assert.That(Source("Wilco.Web", "wwwroot", "js", "usage-disc.js"), Does.Contain("scopeOf(hits)"), "les zones créées par le script gardent la portée CSS de la tuile");
                var disc = Source("Wilco.Web", "wwwroot", "js", "usage-disc.js");
                Assert.That(Regex.Count(disc, "'class': 'ut-lab'"), Is.EqualTo(1), "perf : une seule étiquette, créée au survol (fill), pas une par relevé");
                Assert.That(disc, Does.Contain("addEventListener('pointerover'").And.Contain("fill(s, i)"));
                Assert.That(Regex.Count(razor, "<g class=\"ut-lab\" style"), Is.EqualTo(1), "perf : style barres comprises, une seule étiquette de relevé (celle du survol)");
                foreach (var (folder, file) in new[] { ("Pbs", "PbsCurve.razor"), ("Datacenters", "NodePlanLoad.razor") })
                    Assert.That(Regex.Count(Source("Wilco.Web", "Pages", folder, file), "<span class=\"sparkline-tip"), Is.EqualTo(1), $"perf : {file} : une seule bulle, remplie au survol");
                Assert.That(css, Does.Contain(".ut-tip.on .ut-hpt, .ut-tip.on .ut-lab { opacity: 1; }"));
                Assert.That(css, Does.Contain(".ut-band:hover ~ .ut-hpt").And.Contain(".ut-band:hover ~ .ut-lab").And.Contain(".ut-ring:has(.ut-band:hover) .ut-pt-hover"));
                Assert.That(Regex.Match(css, @"\.ut-lab rect \{[^}]*\}").Value, Does.Contain("var(--bg-card)").And.Contain("var(--border-color)"));
                Assert.That(css.Substring(css.IndexOf(".ut-band {", StringComparison.Ordinal), 700), Does.Not.Match("#[0-9a-fA-F]{3,8}\\b|rgba?\\("));
                Assert.That(summary, Does.Contain("UsageTileMath.RecentPoints(cpuLine, UsageTileMath.DiscRecentCount)").And.Contain("UsageTileMath.RecentPoints(memLine, UsageTileMath.DiscRecentCount)"));
                Assert.That(Regex.Count(summary, "RecentCount=\"UsageTileMath.DiscRecentCount\""), Is.EqualTo(2), "dix zones, CPU et RAM");
                Assert.That(UsageTileMath.DiscRecentCount, Is.EqualTo(10));
            });
        }

        void GuestSummaryTab_WhenFicheVm_ShouldRenderNowDotOnHoverOnly()
        {
            var razor = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor");
            var css = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor.css");
            var summary = Source("Wilco.Web", "Pages", "Vms", "GuestSummaryTab.razor");
            Assert.Multiple(() =>
            {
                Assert.That(razor, Does.Contain("@if (ShowNowDot && !bars && values.Count > 0 && !_ScriptOwned)"), "le point reste dessiné");
                Assert.That(razor, Does.Contain("@if (ShowArcFloor || arcValue >= .005)"), "le trait minimal de l'arc a son propre paramètre");
                Assert.That(Regex.Count(summary, "NowDotOnHover=\"true\""), Is.EqualTo(2), "CPU et RAM");
                Assert.That(Regex.Count(summary, "ShowArcFloor=\"false\""), Is.EqualTo(2));
                Assert.That(summary, Does.Not.Contain("ShowNowDot=\"false\""));
                Assert.That(Regex.Match(css, @"\.ut-pt-hover \{[^}]*\}").Value, Does.Contain("opacity: 0").And.Contain("transition"));
                Assert.That(css, Does.Contain(".ut:hover .ut-pt-hover").And.Contain(".ut:focus-visible .ut-pt-hover"));
            });
        }

        void UsageTile_Total_ShouldSitCenteredBelowTheRingNotInTheTitle()
        {
            var razor = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor");
            var css = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor.css");
            var summary = Source("Wilco.Web", "Pages", "Vms", "GuestSummaryTab.razor");
            var title = Regex.Match(razor, "<span class=\"ut-title\"><b>@Label</b>[^\n]*").Value;
            Assert.Multiple(() =>
            {
                Assert.That(title, Does.Not.Contain("sur"), "le titre ne garde que CPU ou RAM");
                Assert.That(razor, Does.Contain("<span class=\"ut-of\">@ofText</span>"));
                Assert.That(razor.IndexOf("</svg>", StringComparison.Ordinal), Is.LessThan(razor.IndexOf("class=\"ut-of\"", StringComparison.Ordinal)), "sous le cercle");
                Assert.That(Regex.Match(css, @"\.ut-of \{[^}]*\}").Value, Does.Contain("text-align: center").And.Contain("var(--text-muted)"));
                Assert.That(summary, Does.Contain("Vcpus=\"cpuShown.Vcpus\""));
            });
        }

        void UsageTile_Legend_ShouldWrapTheTimeInsteadOfOverflowing()
        {
            var css = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor.css");
            var razor = Source("Wilco.Web", "Shared", "Components", "Charts", "UsageTile.razor");
            var legend = Regex.Match(css, @"\.ut-legend \{[^}]*\}").Value;
            var at = Regex.Match(css, @"\.ut-at \{[^}]*\}").Value;
            Assert.Multiple(() =>
            {
                Assert.That(legend, Does.Not.Contain("nowrap"));
                Assert.That(legend, Does.Contain("min-width: 0"));
                Assert.That(at, Does.Contain("inline-block").And.Contain("nowrap"));
                Assert.That(razor, Does.Contain("<span class=\"ut-at\">"));
                Assert.That(css, Does.Not.Contain("text-overflow"));
            });
        }

        void GuestSummaryTab_Caption_ShouldPassTheVariableNotTheWord()
        {
            var summary = Source("Wilco.Web", "Pages", "Vms", "GuestSummaryTab.razor");
            Assert.Multiple(() =>
            {
                Assert.That(summary, Does.Not.Contain("Caption=\"lastCaption\""));
                Assert.That(Regex.Count(summary, "Caption=\"@(lastCaption|cpuCaption)\""), Is.EqualTo(2));
            });
        }
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
