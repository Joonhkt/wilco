using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Markup guards of the report pages (the repository has no bUnit): each guard names the behavior it protects.</summary>
[TestFixture]
public sealed partial class ReportPagesMarkupGuardTests
{
    private static string Read(params string[] parts) => RepositoryFiles.ReadSource(Path.Combine([RepositoryFiles.RepositoryRoot(), .. parts]));

    [Test]
    public void LoadMemory_WhenSorted_ShouldShowEveryGuestNotOnlyTheFirstTen()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "LoadMemory.razor");
        var table = Between(page, "<SortableTable TItem=\"LoadMemoryGuestDto\" Items=\"Shown\"", ">");

        Assert.That(table, Does.Contain("SortChanged="), "un tri demandé trie toutes les VM, pas les dix premières de l'ordre d'origine");
    }

    [Test]
    public void VulnerabilitiesReport_WhenFilteringByObject_ShouldWriteTheQueryNameTheComponentReads()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "VulnerabilitiesReport.razor");
        var read = QueryNames().Matches(page).Select(m => m.Groups[1].Value).ToHashSet();
        var written = FilterNames().Matches(page).Select(m => m.Groups[1].Value).ToList();

        Assert.That(written, Is.Not.Empty);
        Assert.That(written.Where(w => !read.Contains(w)), Is.Empty, "chaque filtre écrit dans l'adresse un paramètre que la page relit");
    }

    [Test]
    public void UpdatesReport_WhenAMaintenanceEnds_ShouldReadThePackagesAgain()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "UpdatesReport.razor");
        var handler = Between(page, "private void OnJobUpdated(JobDto job)", "public void Dispose()");

        Assert.That(handler, Does.Contain("LoadAsync(id, true)"), "après une maintenance, la liste des paquets du datacenter est relue à Proxmox");
    }

    [Test]
    public void VulnerabilityTableDialog_WhenTheExportFails_ShouldKeepTheTable()
    {
        var page = Read("Wilco.Web", "Shared", "Components", "VulnerabilityTableDialog.razor");
        var export = Between(page, "private async Task ExportAsync()", "var csv = CsvExport.Build");

        Assert.That(export, Does.Not.Contain("_Error ="), "l'échec d'export a son propre champ : _Error remplace tout le tableau");
    }

    [Test]
    public void ReportsPage_WhenAReportIsOpenedDirectly_ShouldReadTheSettingsToo()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor");
        var load = Between(page, "private Task LoadSummaryAsync()", "return Task.WhenAll(reads);");
        var beforeHome = load[..load.IndexOf("if (Report is null)", StringComparison.Ordinal)];

        Assert.That(beforeHome, Does.Contain("ReadSettingsAsync()"), "le rythme de relecture réglé est lu aussi sur une page de rapport");
    }

    [Test]
    public void LinksView_WhenFilteredByDatacenter_ShouldCountThePublishedLinksOfThatDatacenterAsTheClickShowsThem()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "LinksView.razor");
        var tile = Between(page, "@Kpi(LinkFilter.Published", "\"lkv-kpi-pub\")");

        Assert.Multiple(() =>
        {
            Assert.That(tile, Does.Contain("PublishedLinks").And.Contain("T(\"lien publié\")").And.Not.Contain("Links.Sites.Count").And.Not.Contain("_Sites.Count"),
                "le clic filtre les liens publiés : la tuile compte et nomme ces liens");
            Assert.That(Between(page, "<div class=\"lkv-kpis\"", "lkv-kpi-pub"), Does.Not.Contain("Links.Sites.Count"));
            Assert.That(page, Does.Contain("private int PublishedLinks => Links.Links.Count(l => InDatacenter(l) && l.Published is not null);"));
        });
    }

    [Test]
    public void ReportsPage_WhenCephIsNotReadYet_ShouldWaitInsteadOfSayingNoCeph() =>
        Assert.That(Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor"), Does.Contain("{ Ceph: null, ReadAt: not null, CephUnread: false }"));

    [Test]
    public void PraDatacenter_WhenQuorumIsLost_ShouldNotClaimThereIsNothingToMoveNorAnAmountToRelocate()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "PraDatacenter.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("@if (lost.GuestsRunning == 0)").And.Not.Contain("lost.Placements.Count == 0 && lost.NotRelocatable.Count == 0"),
                "« aucune VM en marche » se lit sur les VM en marche, pas sur des placements vides");
            Assert.That(Between(page, "@if (isLost)", "else if (receiver"), Does.Contain("NodeLossVerdict.QuorumLost"), "la puce du nœud perdu dit le quorum perdu, pas « 0 à reloger »");
        });
    }

    [Test]
    public void BackupsReport_WhenFilteredOnAClient_ShouldKeepTheClientInEveryTileLink()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "BackupsReport.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Not.Contain("href=\"/reports/backups#"), "un lien de tuile sans ?client= perd le filtre");
            Assert.That(Regex.Count(page, "BackupsReportRules\\.TileLink\\("), Is.EqualTo(4));
        });
    }

    [Test]
    public void NetworkServicesBlock_ShouldListTheServicesOfTheRuleNotTheInternalOnes() =>
        Assert.That(Read("Wilco.Web", "Pages", "Reports", "NetworkServicesBlock.razor"), Does.Contain("GuestServiceRules.NetworkListed(Services)"));

    [Test]
    public void NetworkSummary_ShouldPlaceTheTunnelOnBothExternalEndsAndKeepTheSiteOfTheFragment()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "NetworkSummary.razor");

        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("NetworkSiteLinks.ExternalEnd(t, site.Id)"));
            Assert.That(page, Does.Not.Contain("t.DatacenterA is null ? t.EndpointALabel"));
            Assert.That(page, Does.Contain("ReportsPageRules.FragmentTargets(Fragment, Anchor(site.Id))"), "un site visé par #site-…-vlan n'est pas masqué");
            Assert.That(page, Does.Contain("scrollHelper.scrollToElement\", Fragment"), "défilement vers l'ancre une fois les sections dessinées");
        });
    }

    [Test]
    public void ReportsPage_WhenThereIsNothingToRead_ShouldNotStartAReading()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "ReportsPage.razor");
        var refresh = Between(page, "private void Refresh()", "_RefreshKey++;");

        Assert.That(refresh.IndexOf("ReportsPageRules.NothingToRead(", StringComparison.Ordinal), Is.InRange(0, refresh.IndexOf("_Reading = true;", StringComparison.Ordinal)),
            "la règle est testée avant de griser le bouton");
    }

    [Test]
    public void UpdatesReport_WhenThePbsListArrivesAfterTheFirstReading_ShouldReadThePbsAgain()
    {
        var page = Read("Wilco.Web", "Pages", "Reports", "UpdatesReport.razor");
        var load = Between(page, "protected override async Task OnParametersSetAsync()", "_Loaded++;");
        var sameKey = Between(load, "if (RefreshKey == _LoadedKey)", "return;");

        Assert.Multiple(() =>
        {
            Assert.That(load, Does.Contain("ReportsPageRules.PbsKey("));
            Assert.That(sameKey, Does.Contain("LoadPbsAsync()"), "sans nouvelle clé de relecture, une liste de PBS changée relit les PBS");
        });
    }

    [Test]
    public void StatsPages_WhenTheDetailSaidOfflineOrStopped_ShouldReadItAgain()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Read("Wilco.Web", "Pages", "Stats", "NodeStats.razor"), Does.Contain("StatsRules.MustReadDetail(_Detail is not null"));
            Assert.That(Read("Wilco.Web", "Pages", "Stats", "GuestStats.razor"), Does.Contain("StatsRules.MustReadDetail(_Guest is not null"));
        });
    }

    [Test]
    public void StatsSlide_WhenTheFallbackCardIsShown_ShouldLinkItsMetric()
    {
        var page = Read("Wilco.Web", "Pages", "Stats", "StatsSlide.razor");

        Assert.That(Regex.Count(page, "PageHref\\([^)]*metric: _Card\\?\\.Metric\\)"), Is.EqualTo(2), "« Toutes les stats » et « Page dédiée » portent la mesure de la carte");
    }

    [Test]
    public void VulnerabilityDetail_WhenTheFixIsNotAPackage_ShouldGiveTheTrueReason() =>
        Assert.That(Read("Wilco.Web", "Shared", "Components", "VulnerabilityDetail.razor"), Does.Contain("VulnerabilityListRules.ResolveBlock(vulnerability, Fix)")
            .And.Contain("ResolveBlockReason.FixedOutsidePackages"));

    [Test]
    public void ReportMailPage_WhenTheMeasureHasNoPlace_ShouldNotOfferTheWhereChoice() =>
        Assert.That(Read("Wilco.Web", "Pages", "Settings", "ReportMailPage.razor"), Does.Contain("@if (ReportKeywordRules.UsesPlace(keyword.Measure))"));

    private static string Between(string text, string from, string to)
    {
        var start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0), $"« {from} » introuvable");
        var end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        Assert.That(end, Is.GreaterThan(start), $"« {to} » introuvable après « {from} »");
        return text[start..(end + to.Length)];
    }

    [GeneratedRegex("SupplyParameterFromQuery\\(Name = \"([a-z-]+)\"\\)")]
    private static partial Regex QueryNames();

    [GeneratedRegex("NavigateFilter\\(\"([a-z-]+)\"")]
    private static partial Regex FilterNames();
}
