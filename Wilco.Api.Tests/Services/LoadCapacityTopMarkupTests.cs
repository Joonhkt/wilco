namespace Wilco.Api.Tests.Services;

/// <summary>Capacity Load report, top of the page: everything comes from Capacity, nothing without it, local filters, "Ask the AI" disabled,
/// a single source.</summary>
[TestFixture]
public sealed class LoadCapacityTopMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LoadCapacityTop_ShouldNotCallTheApiNorUseUnderlinesOrSideBorders", LoadCapacityTop_ShouldNotCallTheApiNorUseUnderlinesOrSideBorders),
            ("ReportBar_WhenNarrow_ShouldWrapTheFiltersAmongThemselvesAndKeepTheActionsAtTheEnd", ReportBar_WhenNarrow_ShouldWrapTheFiltersAmongThemselvesAndKeepTheActionsAtTheEnd),
            ("IowaitGauge_WhenScaleNoteIsShown_ShouldKeepTheValueOverTheArcAndTheNoteBelow", IowaitGauge_WhenScaleNoteIsShown_ShouldKeepTheValueOverTheArcAndTheNoteBelow),
            ("CpuSplitAndContention_WhenLabelsCollide_ShouldSpreadTheLabelsAndKeepTheThresholdOutOfTheDrawing", CpuSplitAndContention_WhenLabelsCollide_ShouldSpreadTheLabelsAndKeepTheThresholdOutOfTheDrawing),
            ("LoadCapacityTop_ShouldPassTheTargetCpuProjectionToCpuTileAndN1Tile", LoadCapacityTop_ShouldPassTheTargetCpuProjectionToCpuTileAndN1Tile),
            ("LoadCapacityTopLimits_ShouldFilterByWhenAndNodeWithPressedButtons", LoadCapacityTopLimits_ShouldFilterByWhenAndNodeWithPressedButtons),
            ("AskTheAiButtons_ShouldBeLiveOnTilesAndStaySoonOnHosts", AskTheAiButtons_ShouldBeLiveOnTilesAndStaySoonOnHosts),
            ("AiAnswer_WhenOpened_ShouldSitFullWidthUnderTheTilesNotInsideOne", AiAnswer_WhenOpened_ShouldSitFullWidthUnderTheTilesNotInsideOne),
            ("AskTheAiButton_WhenTheTileIsNarrow_ShouldKeepTheIconInsteadOfCuttingTheLabel", AskTheAiButton_WhenTheTileIsNarrow_ShouldKeepTheIconInsteadOfCuttingTheLabel),
            ("LoadCapacityTop_ShouldShowNothingWithoutCapacityAndComposeTheFiveParts", LoadCapacityTop_ShouldShowNothingWithoutCapacityAndComposeTheFiveParts),
            ("TokenLink_WhenTheWizardAlreadyShowsTheCommands_ShouldBeHiddenAndTheCommandCountComputed", TokenLink_WhenTheWizardAlreadyShowsTheCommands_ShouldBeHiddenAndTheCommandCountComputed),
            ("PercentileLegend_WhenShownOnTilesAndHosts_ShouldBeTheSameSharedText", PercentileLegend_WhenShownOnTilesAndHosts_ShouldBeTheSameSharedText),
            ("NodeFilter_WhenShownNextToThePills_ShouldBeAMultiSelectLikeTheInventory", NodeFilter_WhenShownNextToThePills_ShouldBeAMultiSelectLikeTheInventory),
            ("CpuSplit_WhenCoresEqualThreads_ShouldDrawOneLabelOnly", CpuSplit_WhenCoresEqualThreads_ShouldDrawOneLabelOnly));

        void LoadCapacityTop_ShouldNotCallTheApiNorUseUnderlinesOrSideBorders()
        {
            var files = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports"), "LoadCapacityTop*");
            var all = string.Concat(files.Select(File.ReadAllText));

            Assert.Multiple(() =>
            {
                // Only LoadCapacityTop.razor calls the API, and only for a tile's AI opinion.
                Assert.That(files.Where(f => File.ReadAllText(f).Contains("@inject", StringComparison.Ordinal)).Select(Path.GetFileName), Is.EqualTo(new[] { "LoadCapacityTop.razor" }));
                Assert.That(Read("LoadCapacityTop.razor"), Does.Contain("AskCapacityAdviceAsync").And.Not.Contain("GetLoadReportAsync"));
                Assert.That(all, Does.Not.Contain("text-decoration"));
                Assert.That(all, Does.Not.Contain("border-left"));
                Assert.That(all, Does.Not.Contain("border-bottom"));
            });
        }

        void ReportBar_WhenNarrow_ShouldWrapTheFiltersAmongThemselvesAndKeepTheActionsAtTheEnd()
        {
            var page = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports", "LoadReport.razor"));
            var css = Read("LoadReport.razor.css");
            Assert.Multiple(() =>
            {
                Assert.That(page.IndexOf("class=\"lr-filters\"", StringComparison.Ordinal), Is.GreaterThan(page.IndexOf("class=\"lr-bar\"", StringComparison.Ordinal)));
                // The export and the AI move to the top of the page, next to Refresh; the bar only keeps the filters.
                Assert.That(page.IndexOf("<SectionContent SectionName=\"@ReportsPage.HeadActions\">", StringComparison.Ordinal), Is.LessThan(page.IndexOf("class=\"lr-bar\"", StringComparison.Ordinal)));
                Assert.That(css, Does.Contain(".lr-bar { display: flex; flex-wrap: nowrap;").And.Contain(".lr-filters { display: flex; flex: 1 1 auto; flex-wrap: wrap;"));
                Assert.That(css, Does.Contain(".lr-bar { flex-wrap: wrap; }"), "en dessous de 640 px, la barre repasse sur plusieurs lignes");
            });
        }

        void IowaitGauge_WhenScaleNoteIsShown_ShouldKeepTheValueOverTheArcAndTheNoteBelow()
        {
            var gauge = Read("LoadCapacityTopGauge.razor");
            Assert.Multiple(() =>
            {
                Assert.That(gauge, Does.Contain("<div class=\"lct-arc\">"));
                Assert.That(gauge.IndexOf("lct-gv", StringComparison.Ordinal), Is.LessThan(gauge.IndexOf("lct-scale", StringComparison.Ordinal)), "la valeur est dans le bloc de l'arc, la note dessous");
                Assert.That(gauge.IndexOf("</div>", gauge.IndexOf("lct-gv", StringComparison.Ordinal), StringComparison.Ordinal), Is.LessThan(gauge.IndexOf("lct-scale", StringComparison.Ordinal)));
                Assert.That(Read("LoadCapacityTop.razor.css"), Does.Contain(".lct ::deep .lct-arc { position: relative; }"));
            });
        }

        void CpuSplitAndContention_WhenLabelsCollide_ShouldSpreadTheLabelsAndKeepTheThresholdOutOfTheDrawing()
        {
            var cpu = Read("LoadCapacitySectionsCpu.razor");
            var contention = Read("LoadCapacitySectionsContention.razor");
            Assert.Multiple(() =>
            {
                Assert.That(cpu, Does.Contain("LoadCapacitySectionRules.LabelYs(").And.Contain("LoadCapacitySectionRules.FineMax("));
                Assert.That(contention, Does.Not.Contain("text-anchor=\"end\">@T(\"Seuil"));
                Assert.That(contention, Does.Contain("<div class=\"lcs-legend\"><span><i class=\"lcs-sw lcc-sw-threshold\"></i>@T(\"Seuil {0} %\", threshold)</span></div>"));
            });
        }

        void LoadCapacityTop_ShouldPassTheTargetCpuProjectionToCpuTileAndN1Tile()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Read("LoadCapacityTop.razor"), Does.Contain("Projection=\"capacity.Projection\"").And.Contain("<LoadCapacityTopN1 N1=\"n1\" Thresholds=\"capacity.Thresholds\" Projection=\"capacity.Projection\""));
                Assert.That(Read("LoadCapacityTopTile.razor"), Does.Contain("CpuProjectionLine(Projection)"));
                Assert.That(Read("LoadCapacityTopN1.razor"), Does.Contain("N1ProjectionLine(Projection)"));
                Assert.That(Read("LoadCapacitySectionsPower.razor"), Does.Contain("Projection : TDP du CPU cible inconnu"));
            });
        }

        void LoadCapacityTopLimits_ShouldFilterByWhenAndNodeWithPressedButtons()
        {
            var limits = Read("LoadCapacityTopLimits.razor");

            Assert.Multiple(() =>
            {
                Assert.That(limits, Does.Contain("aria-pressed"));
                Assert.That(limits, Does.Contain("FilterLimits"));
                Assert.That(limits, Does.Contain("TraceTip(limit.Trace)"), "la mesure porte sa source, sa période et son pas");
            });
        }

        void AskTheAiButtons_ShouldBeLiveOnTilesAndStaySoonOnHosts()
        {
            var tile = Read("LoadCapacityTopTile.razor");
            Assert.Multiple(() =>
            {
                Assert.That(tile, Does.Contain("@onclick=\"OnAsk\"").And.Contain("disabled=\"@(!Available || Busy)\"").And.Not.Contain("Bientôt"));
                Assert.That(tile, Does.Contain("IA désactivée ou sans clé d'API"), "raison en infobulle quand l'IA n'est pas configurée");
                Assert.That(Read("LoadCapacityTopHosts.razor"), Does.Contain("class=\"lct-ia\" disabled title=\"@T(\"Bientôt\")\""));
            });
        }

        void AiAnswer_WhenOpened_ShouldSitFullWidthUnderTheTilesNotInsideOne()
        {
            var top = Read("LoadCapacityTop.razor");
            Assert.Multiple(() =>
            {
                Assert.That(Read("LoadCapacityTopTile.razor"), Does.Not.Contain("lct-answer"));
                Assert.That(top.IndexOf("lct-answer", StringComparison.Ordinal), Is.GreaterThan(top.IndexOf("lct-tiles", StringComparison.Ordinal)));
                Assert.That(top.IndexOf("lct-answer", StringComparison.Ordinal), Is.LessThan(top.IndexOf("<LoadCapacityTopLimits", StringComparison.Ordinal)));
            });
        }

        void AskTheAiButton_WhenTheTileIsNarrow_ShouldKeepTheIconInsteadOfCuttingTheLabel()
        {
            var css = Read("LoadCapacityTop.razor.css");
            Assert.Multiple(() =>
            {
                Assert.That(Read("LoadCapacityTopTile.razor"), Does.Contain("<span class=\"lct-ia-label\">@T(\"Demander à l'IA\")</span>").And.Contain("<span class=\"lct-ia-short\">@T(\"IA\")</span>"));
                Assert.That(css, Does.Contain("container-type: inline-size").And.Contain("@container (max-width: 14rem) { .lct ::deep .lct-ia-label { display: none; } .lct ::deep .lct-ia-short { display: inline; } }"));
                Assert.That(css, Does.Contain(".lct ::deep .lct-ia { display: inline-flex; flex: none;"));
            });
        }

        void LoadCapacityTop_ShouldShowNothingWithoutCapacityAndComposeTheFiveParts()
        {
            var top = Read("LoadCapacityTop.razor");

            Assert.Multiple(() =>
            {
                Assert.That(top, Does.Contain("@if (Dc.Capacity is { } capacity)"));
                Assert.That(top, Does.Contain("<LoadCapacityTopTile").And.Contain("<LoadCapacityTopN1").And.Contain("<LoadCapacityTopLimits")
                    .And.Contain("<LoadCapacityTopHealth").And.Contain("<LoadCapacityTopHosts"));
            });
        }

        void TokenLink_WhenTheWizardAlreadyShowsTheCommands_ShouldBeHiddenAndTheCommandCountComputed()
        {
            var infra = Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Infrastructure");
            Assert.Multiple(() =>
            {
                Assert.That(ReadSource(Path.Combine(infra, "DatacenterFormDialog.razor")), Does.Contain("@if (ProxmoxValidator.TokenId(_TokenId) is null && !(IsWizard && !IsPbs))"));
                Assert.That(ReadSource(Path.Combine(infra, "DatacenterTokenHelp.razor")), Does.Contain("Aide pour créer le jeton Proxmox").And.Contain("dth-steps"));
            });
        }

        void PercentileLegend_WhenShownOnTilesAndHosts_ShouldBeTheSameSharedText()
        {
            Assert.That(global::Entities.Services.LoadCapacityTopDisplay.PercentileLegend, Does.Contain("p95").And.Contain("Pic"));
            Assert.That(Read("LoadCapacityTop.razor"), Does.Contain("LoadCapacityTopDisplay.PercentileLegend"));
            Assert.That(Read("LoadCapacityTopHosts.razor"), Does.Contain("LoadCapacityTopDisplay.PercentileLegend"));
        }

        void NodeFilter_WhenShownNextToThePills_ShouldBeAMultiSelectLikeTheInventory() =>
            Assert.That(Read("LoadReport.razor"), Does.Contain("<MultiSelect TValue=\"string\" Label=\"Nœud\""));

        void CpuSplit_WhenCoresEqualThreads_ShouldDrawOneLabelOnly() =>
            Assert.That(Read("LoadCapacitySectionsCpu.razor"), Does.Contain("Math.Abs(coreCount - split.Threads) < 0.5").And.Contain("T(\"{0} cœurs et threads\""));
    }

    private static string Read(string file) => ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports", file));
}
