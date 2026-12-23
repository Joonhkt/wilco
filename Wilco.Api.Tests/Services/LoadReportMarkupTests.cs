extern alias WilcoWeb;

using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using RawDownload = WilcoWeb::Wilco.Services.LoadRawDownloadEndpoint;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Reports › Load and optimization, markup: the report is in the catalog and on the Reports page, one block per datacenter without a sum,
///     read only, labels asked by the PO (snapshot for Ceph, "at read time" for KSM, never "peak"), and the zip goes through the interface.
/// </summary>
[TestFixture]
public sealed partial class LoadReportMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("LoadReport_ShouldPutTheZipAndTheChatInTheHeadNextToRefresh", LoadReport_ShouldPutTheZipAndTheChatInTheHeadNextToRefresh),
            ("LoadReport_ShouldAskTheDatacenterLikeTheMaintenanceBeforeReadingAnything", LoadReport_ShouldAskTheDatacenterLikeTheMaintenanceBeforeReadingAnything),
            ("AiDisabledReason_ShouldGiveTheRealCause", AiDisabledReason_ShouldGiveTheRealCause),
            ("ReportsPage_ShouldRenderAtOnceAndLoadEachTileOnItsOwn", ReportsPage_ShouldRenderAtOnceAndLoadEachTileOnItsOwn),
            ("LoadReportFiles_ShouldNeverSumAcrossDatacentersNorWriteAnything", LoadReportFiles_ShouldNeverSumAcrossDatacentersNorWriteAnything),
            ("ReportsPage_ShouldOfferTheLoadReportWithItsTile", ReportsPage_ShouldOfferTheLoadReportWithItsTile),
            ("LoadReport_ShouldShowOneBlockPerDatacenterAndFilterByDatacenterNodePeriodAndValue", LoadReport_ShouldShowOneBlockPerDatacenterAndFilterByDatacenterNodePeriodAndValue),
            ("RawDownload_ShouldBeRelayedByTheInterfaceAndMapped", RawDownload_ShouldBeRelayedByTheInterfaceAndMapped),
            ("CephAndKsm_ShouldBeLabeledAsReadingsNeverAsPeaks", CephAndKsm_ShouldBeLabeledAsReadingsNeverAsPeaks),
            ("MemoryAndVcpu_ShouldCarryTheMigrationNoteAndRamColumns", MemoryAndVcpu_ShouldCarryTheMigrationNoteAndRamColumns),
            ("RawDownload_ShouldRequireTheSameRolesAsTheReportsPage", RawDownload_ShouldRequireTheSameRolesAsTheReportsPage));

        // The export button of the Load and optimization page is prominent, at the top.
        void LoadReport_ShouldPutTheZipAndTheChatInTheHeadNextToRefresh()
        {
            var report = Read("Wilco.Web", "Pages", "Reports", "LoadReport.razor");
            var head = Between(report, "<SectionContent SectionName=\"@ReportsPage.HeadActions\">", "</SectionContent>");
            var bar = Between(report, "<div class=\"lr-bar\">", "@if (LoadReportDisplay.UpperBoundNote");

            Assert.Multiple(() =>
            {
                Assert.That(head, Does.Contain("LoadRawDownloadEndpoint.Url(").And.Contain("@T(\"Données brutes (zip)\")").And.Contain("@T(\"Discuter avec l'IA\")").And.Contain("UserRoles.ExplainAlerts"));
                Assert.That(Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor"), Does.Contain("rpt-refresh-label").And.Contain("@T(\"Rafraîchir\")"), "un seul Rafraîchir : celui de l'en-tête de la page");
                Assert.That(bar, Is.Not.Empty.And.Not.Contain("LoadRawDownloadEndpoint").And.Not.Contain("Discuter avec l'IA").And.Not.Contain("lr-hint"), "ni zip ni IA dans la barre des filtres");
                Assert.That(report.Split("LoadRawDownloadEndpoint.Url(").Length, Is.EqualTo(2), "un seul zip, en haut");
                Assert.That(report, Does.Contain("LoadCapacityAdviceRules.ConversationRequest(").And.Contain("<AiExplainCard"));
            });
        }

        // The datacenter is asked before launching, only the chosen datacenter is shown, and the choice page follows that of the
        // maintenance.
        void LoadReport_ShouldAskTheDatacenterLikeTheMaintenanceBeforeReadingAnything()
        {
            var report = Read("Wilco.Web", "Pages", "Reports", "LoadReport.razor");
            var choice = Read("Wilco.Web", "Pages", "Reports", "LoadDatacenterChoice.razor");
            var code = Between(report, "@code {", null);
            // Body of the parameters method up to the first read (RendererInfo.IsInteractive guard or other tolerated).
            var start = code.IndexOf("protected override async Task OnParametersSet", StringComparison.Ordinal);
            var parameters = start < 0 ? "" : code[start..];
            parameters = parameters[..Math.Max(0, parameters.IndexOf("LoadAsync(", StringComparison.Ordinal))];

            Assert.Multiple(() =>
            {
                Assert.That(report, Does.Contain("@if (!_Launched)").And.Contain("<LoadDatacenterChoice Datacenters=\"Datacenters\"").And.Contain("OnLaunch=\"LaunchAsync\""));
                Assert.That(choice, Does.Contain("mw-square-btn").And.Contain("mw-pick-list").And.Contain("MaintenanceWizardLabelRules.DatacenterHint(dc)").And.Contain("@T(\"Lancer\")"),
                    "le carré et la liste de l'assistant de maintenance");
                Assert.That(NoQueryDcReturns().IsMatch(parameters) && NotLaunchedReturns().IsMatch(parameters), Is.True,
                    "rien n'est lu sans « ?dc= » ni « Lancer » : les deux gardes rendent la main avant la première lecture");
                Assert.That(code, Does.Contain("localStorage.getItem").And.Contain("localStorage.setItem").And.Contain("JSException"), "dernier choix gardé dans le navigateur");
                Assert.That(code, Does.Not.Contain("protected override async Task OnInitializedAsync"), "rien d'attendu avant le premier rendu");
                Assert.That(report, Does.Contain("class=\"lr-crumb\"").And.Contain("@T(\"Changer de datacenter\")").And.Not.Contain("<DatacenterPills"),
                    "seul le datacenter choisi, et la pastille pour en changer");
                Assert.That(Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor"), Does.Contain("<LoadReport Datacenters=\"_LoadDatacenters\""));
            });
        }

        // "Chat with the AI" greyed out: the real reason, and the setting one click away.
        void AiDisabledReason_ShouldGiveTheRealCause()
        {
            var withCapacity = new LoadReportDto { Datacenters = [new LoadDatacenterDto { DatacenterId = "a", DatacenterName = "A", Capacity = new LoadCapacityDto() }] };
            var without = new LoadReportDto { Datacenters = [new LoadDatacenterDto { DatacenterId = "a", DatacenterName = "A" }] };

            Assert.Multiple(() =>
            {
                Assert.That(LoadReportDisplay.AiDisabledReason(false, withCapacity), Does.StartWith("L'IA n'est pas configurée"));
                Assert.That(LoadReportDisplay.AiDisabledReason(true, null), Is.EqualTo("Lancez d'abord la lecture d'un datacenter"));
                Assert.That(LoadReportDisplay.AiDisabledReason(true, without), Does.StartWith("Pas de chiffres de capacité"));
                Assert.That(LoadReportDisplay.AiDisabledReason(true, withCapacity), Is.Null);
                Assert.That(LoadReportDisplay.AiDisabledReason(false, without, reading: true), Is.EqualTo("Lecture en cours"), "while reading: the reading, never the AI or capacity");
                Assert.That(LoadReportDisplay.AiDisabledReason(true, null, reading: true), Is.EqualTo("Lecture en cours"));
                Assert.That(Read("Wilco.Web", "Pages", "Reports", "LoadReport.razor"), Does.Contain("<DisabledReason Reason=\"@why\">").And.Contain("href=\"/settings?p=ia.active\""));
            });
        }

        // The page right away, each part loads on its own with its spinner.
        void ReportsPage_ShouldRenderAtOnceAndLoadEachTileOnItsOwn()
        {
            var page = Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor").ReplaceLineEndings("\n");
            var all = page;
            // Parameters method (synchronous or not), up to the next method: nothing is awaited in it before the first render.
            var parameters = ParametersMethod().Match(all).Value;

            Assert.Multiple(() =>
            {
                Assert.That(all, Does.Not.Match(@"protected override async Task OnInitializedAsync\(\)[^{]*\{[^}]*await "), "rien d'attendu avant le premier rendu");
                Assert.That(parameters, Is.Not.Empty, "méthode des paramètres trouvée");
                Assert.That(parameters, Does.Contain("LoadSummaryAsync()").And.Contain("LoadDatacentersAsync()"));
                Assert.That(AwaitedRead().IsMatch(parameters), Is.False, "les lectures partent sans être attendues");
                Assert.That(all, Does.Not.Contain("@if (_Summary is null && _Error is null)"), "plus de page entière qui attend les lectures");
                foreach (var source in new[] { "Summary", "Services", "Backups", "Vulnerabilities", "Availability", "Walls", "Audit" })
                    Assert.That(all, Does.Contain($"ReadTileAsync(HomeSource.{source},"), source + " : sa propre lecture");
                Assert.That(all, Does.Contain("TilePending(SourceOf(tab))").And.Contain("TilePending(HomeSource.Walls)").And.Contain("TilePending(HomeSource.Audit)"));
                Assert.That(all, Does.Contain("<LoadingSpinner Inline=\"true\"/>").And.Contain("@T(\"Réessayer\")").And.Contain("RetryAsync(source)"), "indicateur, erreur et « Réessayer » par tuile");
            });
        }

        void LoadReportFiles_ShouldNeverSumAcrossDatacentersNorWriteAnything()
        {
            foreach (var file in Files())
            {
                var text = Read("Wilco.Web", "Pages", "Reports", file);
                Assert.Multiple(() =>
                {
                    Assert.That(text, Does.Not.Contain(".Sum(").And.Not.Contain("PostAsync").And.Not.Contain("PutAsync").And.Not.Contain("DeleteAsync").And.Not.Contain("GuestActionRunner").And.Not.Contain("InFormAsync"), file);
                    Assert.That(Ellipsis().IsMatch(text), Is.False, file + " : pas de « … » dans les libellés");
                    Assert.That(text, Does.Not.Contain("text-decoration").And.Not.Contain("border-left"), file);
                });
            }
        }

        void ReportsPage_ShouldOfferTheLoadReportWithItsTile()
        {
            var page = Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor");
            var catalog = Read("Wilco.Web", "Services", "ToolCatalog.cs");

            Assert.Multiple(() =>
            {
                Assert.That(catalog, Does.Contain("new(\"load\""));
                Assert.That(page, Does.Contain("<LoadReport Datacenters=\"_LoadDatacenters\" RefreshKey=\"_RefreshKey\" Reading=\"OnReading\"/>"));
                Assert.That(page, Does.Contain("case \"load\" when _Home.Load"), "tuile de l'accueil des rapports");
                Assert.That(page, Does.Match("""CurrentTab is not \("services".*"load"\)"""), "pas de « Seulement à traiter » ni « Tout replier »");
            });
        }

        void LoadReport_ShouldShowOneBlockPerDatacenterAndFilterByDatacenterNodePeriodAndValue()
        {
            var report = Read("Wilco.Web", "Pages", "Reports", "LoadReport.razor");

            Assert.Multiple(() =>
            {
                Assert.That(report, Does.Contain("@foreach (var dc in report.Datacenters)").And.Contain("<LoadDatacenterBlock"));
                Assert.That(report, Does.Contain("lr-crumb").And.Contain("_Timeframes = [\"hour\", \"day\", \"week\", \"month\", \"year\"]").And.Contain("_Cfs = [\"MAX\", \"AVERAGE\"]"));
                Assert.That(report, Does.Contain("private string _Cf = \"MAX\"").And.Contain("LoadRawDownloadEndpoint.Url("));
            });
        }

        void RawDownload_ShouldBeRelayedByTheInterfaceAndMapped()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Read("Wilco.Web", "Program.cs"), Does.Contain("app.MapLoadRawDownload();"));
                Assert.That(RawDownload.Url(null, null, "month", "MAX"), Is.EqualTo("/rapports/charge/brut?timeframe=month&cf=MAX"));
                Assert.That(RawDownload.Url("lab 1", "pve-demo1", "week", "AVERAGE"),
                    Is.EqualTo("/rapports/charge/brut?timeframe=week&cf=AVERAGE&datacenter=lab%201&node=pve-demo1"));
            });
        }

        void CephAndKsm_ShouldBeLabeledAsReadingsNeverAsPeaks()
        {
            var ceph = Read("Wilco.Web", "Pages", "Reports", "LoadCeph.razor");
            var memory = Read("Wilco.Web", "Pages", "Reports", "LoadMemory.razor");

            Assert.Multiple(() =>
            {
                Assert.That(ceph, Does.Contain("instantané à {0}").And.Contain("Ceph.Health").And.Contain("Ceph.RawUsed"));
                Assert.That(memory, Does.Contain("\"KSM à la lecture\"").And.Not.Contain("KSM pic"));
            });
        }

        void MemoryAndVcpu_ShouldCarryTheMigrationNoteAndRamColumns()
        {
            var block = Read("Wilco.Web", "Pages", "Reports", "LoadDatacenterBlock.razor");
            var memory = Read("Wilco.Web", "Pages", "Reports", "LoadMemory.razor");

            Assert.Multiple(() =>
            {
                Assert.That(block, Does.Contain("LoadReportDisplay.MigrationNote").And.Contain("\"Cœurs\"").And.Contain("PSI cpu moyenne / pic"));
                Assert.That(memory, Does.Contain("LoadReportDisplay.MigrationNote").And.Contain("\"Statut\"").And.Contain("RamAboveAllocatedPercent").And.Contain("LoadReportDisplay.SortGuests"));
            });
        }

        void RawDownload_ShouldRequireTheSameRolesAsTheReportsPage()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Services.AddSingleton(Substitute.For<global::Entities.Interfaces.IProxmoxApiClient>());
            using var app = builder.Build();
            RawDownload.MapLoadRawDownload(app);

            var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).Single();
            var rules = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();

            Assert.That(rules.Select(r => r.Roles), Is.EqualTo(new[] { UserRoles.ReadInventory }), "relais du zip : mêmes droits que le rapport, jamais ouvert");
        }
    }

    /// <summary>Text from <paramref name="start" /> to <paramref name="end" /> (excluded; null: to the end); empty if a marker is missing, never
    /// an exception.</summary>
    private static string Between(string text, string start, string? end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        if (from < 0)
            return "";
        var to = end is null ? text.Length : text.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? "" : text[from..to];
    }

    private static string[] Files() =>
        ["LoadReport.razor", "LoadDatacenterChoice.razor", "LoadDatacenterChoice.razor.css", "LoadDatacenterBlock.razor", "LoadHeatmap.razor", "LoadMemory.razor", "LoadCeph.razor", "LoadReport.razor.css"];

    [GeneratedRegex(@"protected override (?:async Task|void) OnParametersSet(?:Async)?\(\)[\s\S]*?\n    }\n")]
    private static partial Regex ParametersMethod();

    [GeneratedRegex(@"await (?:LoadSummaryAsync|LoadDatacentersAsync)\(")]
    private static partial Regex AwaitedRead();

    [GeneratedRegex(@"string\.IsNullOrEmpty\(QueryDc\)\)\s*(\{[^}]*?)?return;")]
    private static partial Regex NoQueryDcReturns();

    [GeneratedRegex(@"if \(!_Launched\)\s*\{[^}]*?return;\s*\}|if \(!_Launched\)\s*return;")]
    private static partial Regex NotLaunchedReturns();

    [GeneratedRegex("…|\\.\\.\\.")]
    private static partial Regex Ellipsis();

    private static string Read(params string[] path) => ReadSource(Path.Combine([RepositoryRoot(), .. path]));
}
