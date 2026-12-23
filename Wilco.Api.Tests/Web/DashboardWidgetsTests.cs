extern alias WilcoWeb;

using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WilcoWeb::Wilco.Shared.Components.Charts;
using WilcoWeb::Wilco.Shared.Components.Widgets;

namespace Wilco.Api.Tests.Web;

/// <summary>Widgets of the dashboard and walls: texts that follow the settings, counts that agree, states that do not lie.</summary>
[TestFixture]
public sealed partial class DashboardWidgetsTests
{
    private static string Source(params string[] parts) => RepositoryFiles.ReadSource(Path.Combine([RepositoryFiles.RepositoryRoot(), .. parts]));

    private static string Widget(string name) => Source("Wilco.Web", "Shared", "Components", "Widgets", name);

    private static string EnglishTexts(string file) => File.ReadAllText(Path.Combine(RepositoryFiles.RepositoryRoot(), "Entities", "Resources", "Ui", "en", file));

    private static string AllEnglishTexts() =>
        string.Join("\n", Directory.GetFiles(Path.Combine(RepositoryFiles.RepositoryRoot(), "Entities", "Resources", "Ui", "en"), "*.json").Select(File.ReadAllText));

    // --- Period of the maxima -------------------------------------------------------------------------------------------------------

    [Test]
    public void PeakLabel_WhenSettingChanged_ShouldFollowIt()
    {
        var summary = Widget("SummaryGaugesWidget.razor");
        var thresholds = Widget("ThresholdsWidget.razor");
        var rings = Widget("NodeRingsWidget.razor");

        Assert.Multiple(() =>
        {
            Assert.That(summary, Does.Not.Contain("T(\"Max 24 h\")").And.Contain("PeakHours"));
            Assert.That(thresholds, Does.Not.Contain("Maximum 24 h").And.Not.Contain("maximum 24 h").And.Contain("Board.Data.PeakHours"));
            Assert.That(rings, Does.Not.Contain("sur 24 h\"").And.Contain("Board.Data.PeakHours"));
            Assert.That(AllEnglishTexts(), Does.Contain("\"Max {0} h\"").And.Contain("\"Maximum {0} h : {1}\"").And.Contain("\"pic à {0} sur {1} h\""));
        });
    }

    [Test]
    public async Task ArcGauge_WithPeakInEnglish_ShouldNameThePeriodFromTheSetting()
    {
        string french, english;
        using (new CultureScope("fr-FR"))
            french = await RenderGaugeAsync(12);
        using (new CultureScope("en-GB"))
            english = await RenderGaugeAsync(12);

        Assert.Multiple(() =>
        {
            Assert.That(french, Does.Contain("maximum 12 h").And.Not.Contain("24 h"), "la période réglée, pas 24 h figé");
            Assert.That(english, Does.Contain("12 h maximum").And.Not.Contain("24 h").And.Not.Contain("maximum 12 h"), "texte anglais, période réglée");
        });
    }

    private static async Task<string> RenderGaugeAsync(int peakHours)
    {
        await using var renderer = new HtmlRenderer(new ServiceCollection().BuildServiceProvider(), NullLoggerFactory.Instance);
        var parameters = new Dictionary<string, object?> { ["Label"] = "CPU", ["Fraction"] = 0.4, ["Peak"] = 0.6, ["PeakHours"] = peakHours };
        return await renderer.Dispatcher.InvokeAsync(async () => System.Net.WebUtility.HtmlDecode((await renderer.RenderComponentAsync<ArcGauge>(ParameterView.FromDictionary(parameters))).ToHtmlString()));
    }

    [Test]
    public void ArcGaugeCallers_WhenAPeakIsDrawn_ShouldPassThePeriod()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Widget("HalfGaugesWidget.razor"), Does.Match(@"Peak=""[^""]+""\s+PeakHours=""dashboard\.PeakHours"""));
            Assert.That(Widget("DatacenterCardsWidget.razor"), Does.Contain("PeakHours=\"Board.Data.PeakHours\""));
        });
    }

    // --- Failure counts -----------------------------------------------------------------------------------------------------------

    [Test]
    public void KeyFigures_WhenAllDatacenters_ShouldCountFailuresLikeTheOngoingWidget()
    {
        var keyFigures = Widget("KeyFiguresWidget.razor");

        Assert.Multiple(() =>
        {
            Assert.That(keyFigures, Does.Contain("Board.Data.Failures24"), "le compte de « En cours » (direct et archive sur toute la fenêtre)");
            Assert.That(keyFigures, Does.Contain("OngoingWork.Failures("), "un onglet de datacenter garde le compte par datacenter");
        });
    }

    [Test]
    public void TasksWeek_WhenTheLoadedTasksReachTheCap_ShouldSayTheWeekIsPartial()
    {
        var now = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
        TaskDto Task(int i, DateTimeOffset at) => new() { Upid = $"u{i}", DatacenterId = "dc", DatacenterName = "Labo", Node = "n", Type = "qmstart", StartedAt = at, State = TaskState.Ok };
        var recent = Enumerable.Range(0, 300).Select(i => Task(i, now.AddMinutes(-i))).ToList();
        var reachesTheWeek = recent.Append(Task(900, now.AddDays(-6))).ToList();
        var firstDay = DashboardCharts.TasksByDay(recent, now, TimeZoneInfo.Utc, 7)[0].Day;

        Assert.Multiple(() =>
        {
            Assert.That(DashboardCharts.TasksCapped(recent, firstDay, TimeZoneInfo.Utc, 20), Is.True, "300 tâches toutes d'aujourd'hui : la liste est coupée, les jours anciens sont vides ou partiels");
            Assert.That(DashboardCharts.TasksCapped(reachesTheWeek, firstDay, TimeZoneInfo.Utc, 20), Is.False, "la liste remonte jusqu'au premier jour : rien à dire");
            Assert.That(DashboardCharts.TasksCapped(recent.Take(5), firstDay, TimeZoneInfo.Utc, 20), Is.False, "sous le plus petit plafond possible : pas coupée");
            Assert.That(Widget("TasksWeekWidget.razor"), Does.Contain("TasksCapped"));
        });
    }

    // --- Integer setting of a widget ----------------------------------------------------------------------------------------------

    [Test]
    public void Integer_WhenSettingIsHugeOrTiny_ShouldStayWithinTheSettingRange()
    {
        var hours = DashboardCatalog.Find(DashboardCatalog.Ongoing)!.Setting(DashboardCatalog.HoursKey)!;
        WidgetPlacement With(string value) => new() { Id = "o", Type = DashboardCatalog.Ongoing, Settings = new Dictionary<string, string> { [DashboardCatalog.HoursKey] = value } };

        Assert.Multiple(() =>
        {
            Assert.That(WidgetContext.Integer(With("2147483647"), DashboardCatalog.HoursKey, 24), Is.EqualTo(hours.Max));
            Assert.That(WidgetContext.Integer(With("0"), DashboardCatalog.HoursKey, 24), Is.EqualTo(hours.Min));
            Assert.That(WidgetContext.Integer(With("48"), DashboardCatalog.HoursKey, 24), Is.EqualTo(48));
            Assert.That(WidgetContext.Integer(With("abc"), DashboardCatalog.HoursKey, 24), Is.EqualTo(24), "illisible : le repli");
        });
    }

    // --- VMs by state ------------------------------------------------------------------------------------------------------------------

    [Test]
    public void GuestStateCounts_WhenAVmIsPaused_ShouldNotCountItStopped()
    {
        GuestSummary Guest(string status, bool template = false) => new() { DatacenterId = "dc", DatacenterName = "Labo", VmId = 1, Status = status, IsTemplate = template };
        var counts = GuestStateCounts.Of([Guest("running"), Guest("running"), Guest("stopped"), Guest("paused"), Guest("suspended"), Guest("unknown"), Guest("stopped", template: true)]);

        Assert.Multiple(() =>
        {
            Assert.That(counts, Is.EqualTo(new GuestStateCounts(2, 1, 3)), "la VM en pause n'est pas « arrêtée » : le lien status=stopped ne la montre pas");
            Assert.That(Widget("HalfGaugesWidget.razor"), Does.Contain("GuestStateCounts.Of"));
            Assert.That(Widget("GuestsByStateWidget.razor"), Does.Contain("GuestStateCounts.Of"));
        });
    }

    // --- Datacenters en jauges ---------------------------------------------------------------------------------------------------

    [Test]
    public void NodeLoss_WhenQuorumCannotBeRead_ShouldBeWarning()
    {
        var labo = new DatacenterRef("dc-1", "Labo", DatacenterProtection.Test);
        var unknown = new CapacityReportDto { Datacenter = labo, Verdict = NodeLossVerdict.Absorbed, SurvivesNodeLoss = false };
        var sure = new CapacityReportDto { Datacenter = labo, Verdict = NodeLossVerdict.Absorbed, SurvivesNodeLoss = true };

        Assert.Multiple(() =>
        {
            Assert.That(DatacenterCardsWidget.NodeLoss(unknown).Badge, Is.EqualTo("badge-warning"), "quorum non vérifié : pastille orange, comme la capacité N+1");
            Assert.That(DatacenterCardsWidget.NodeLoss(unknown).Label, Does.Contain("?"));
            Assert.That(DatacenterCardsWidget.NodeLoss(sure).Badge, Is.EqualTo("badge-success"));
        });
    }

    [Test]
    public void CephGauge_ShouldUseTheCephHealthThresholds()
    {
        var cards = Widget("DatacenterCardsWidget.razor");

        Assert.Multiple(() =>
        {
            Assert.That(cards, Does.Contain("CephThresholds.ReadAsync"));
            Assert.That(Widget("CephThresholds.cs"), Does.Contain("HealthSettings.CephCapacityWarningPercent").And.Contain("HealthSettings.CephCapacityCriticalPercent"));
            Assert.That(cards, Does.Match(@"Label=""Ceph %""[^>]*Warning=""_CephWarning""[^>]*Critical=""_CephCritical"""), "la jauge Ceph colore comme « Remplissage Ceph »");
        });
    }

    // --- PBS, tendance, charge ------------------------------------------------------------------------------------------------------

    [Test]
    public void Render_WhenUsageUnreadable_ShouldSkipDatastore()
    {
        var pbs = Widget("PbsWidget.razor");
        var loop = pbs[pbs.IndexOf("@foreach (var store in", StringComparison.Ordinal)..];

        Assert.That(loop, Does.Contain("UsageReadable").And.Contain("Total: > 0"), "comme les anneaux PBS : pas de barre à « 0,0 % » pour un datastore dont PBS ne donne pas de chiffres");
    }

    [Test]
    public void Render_ShouldPositionTodayLabelAtNowMark()
    {
        var trend = Widget("RamTrendWidget.razor");

        Assert.Multiple(() =>
        {
            Assert.That(trend, Does.Contain("rt-axis-now").And.Match(@"rt-axis-now""[^>]*left:@"), "« aujourd'hui » posé à la place du trait de maintenant");
            Assert.That(trend, Does.Not.Match(@"<span>@T\(""aujourd'hui""\)</span>"));
            Assert.That(Source("Wilco.Web", "wwwroot", "css", "proxmox.css"), Does.Match(@"\.rt-axis-now\s*\{[^}]*position:\s*absolute"));
        });
    }

    [Test]
    public void RamTip_WhenCurrentAboveStoredPeak_ShouldNotShowLowerMax()
    {
        var card = Source("Wilco.Web", "Shared", "Components", "Charts", "NodeLoadCard.razor");
        var tip = card[card.IndexOf("private IReadOnlyList<string> NodeRamTip", StringComparison.Ordinal)..];
        tip = tip[..tip.IndexOf("return lines;", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(tip, Does.Contain("UsagePeak.Shown(node.MemPeak, ram)").And.Not.Contain("node.MemPeak is { } peak"));
            Assert.That(UsagePeak.Shown(0.79, 0.83), Is.EqualTo(0.83), "le maximum montré n'est jamais sous la valeur actuelle");
        });
    }

    // --- "Getting started" card ----------------------------------------------------------------------------------------------------

    [Test]
    public void GettingStartedCard_WhenReaderCannotManageSettings_ShouldKeepTheNoDatacenterReminder()
    {
        var card = Source("Wilco.Web", "Pages", "GettingStartedCard.razor");
        var init = card[card.IndexOf("OnInitializedAsync", StringComparison.Ordinal)..];
        init = init[..init.IndexOf("/// <summary>A send in progress", StringComparison.Ordinal)];

        Assert.That(init, Does.Contain("UserRoles.ManageSettings").And.Contain("VisibleChanged.InvokeAsync(_Visible && "), "la carte n'est dite ouverte qu'à qui la voit");
    }

    [Test]
    public void GettingStartedCard_WhenTheSaveFails_ShouldShowItAgain()
    {
        var card = Source("Wilco.Web", "Pages", "GettingStartedCard.razor");
        var close = card[card.IndexOf("private async Task CloseAsync", StringComparison.Ordinal)..];

        Assert.Multiple(() =>
        {
            Assert.That(close, Does.Contain("var response = await _Api.SaveSettingAsync").And.Contain("response.Success"));
            Assert.That(close, Does.Contain("_Visible = true").And.Contain("VisibleChanged.InvokeAsync(true)").And.Contain("_Toasts.ShowError"));
        });
    }

    // --- Live: detail window --------------------------------------------------------------------------------------------------

    [Test]
    public void LiveDetailHost_ShouldShowTheChosenPaceAndSkipTheWindowSettingWhenViewingAs()
    {
        var host = Source("Wilco.Web", "Shared", "Components", "Charts", "LiveDetailHost.razor");
        var choose = host[host.IndexOf("private async Task ChooseAsync", StringComparison.Ordinal)..];
        choose = choose[..choose.IndexOf("private void TogglePause", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(host, Does.Contain("<LiveBadge Seconds=\"_Store.DisplaySeconds\"").And.Not.Contain("Seconds=\"_Store.RhythmSeconds\""), "la cadence choisie sur la page, pas celle du serveur");
            Assert.That(choose, Does.Contain("_Access.IsViewingAs").And.Contain("_Minutes = minutes"), "« voir comme » : le choix reste local, sans appel d'écriture refusé");
            Assert.That(choose.IndexOf("IsViewingAs", StringComparison.Ordinal), Is.LessThan(choose.IndexOf("SetMyLiveWindowAsync", StringComparison.Ordinal)));
        });
    }

    // --- Murs --------------------------------------------------------------------------------------------------------------------------------

    [Test]
    public void Chart_AriaLabel_ShouldFollowWindow()
    {
        var view = Source("Wilco.Web", "Shared", "Components", "Walls", "WallView.razor");

        Assert.Multiple(() =>
        {
            Assert.That(view, Does.Not.Contain("aria-label=\"@T(\"Courbes d'une heure\")\""));
            Assert.That(view, Does.Contain("aria-label=\"@T(\"Courbes : {0}\", WindowLabel(block))\""));
            Assert.That(EnglishTexts("murs.json"), Does.Contain("\"Courbes : {0}\""));
        });
    }

    [Test]
    public void Expiry_ShouldShowTheYear()
    {
        var dialog = Source("Wilco.Web", "Pages", "Reports", "WallShareDialog.razor");

        Assert.That(dialog, Does.Match(@"T\(""expire le \{0\}"", link\.ExpiresAt\.ToLocalTime\(\)\.ToString\(""dd/MM/yyyy"""), "un lien à 365 jours ne se lit plus comme expirant le jour même");
    }

    [Test]
    public void PublicWall_WhenTheFragmentIsBadlyEncoded_ShouldShowTheInvalidLinkMessage()
    {
        var script = Source("Wilco.Web", "wwwroot", "js", "public-wall.js");

        Assert.That(script, Does.Match(@"try\s*\{[^}]*decodeURIComponent\([^}]*\}\s*catch"), "un « %E » dans l'adresse ne donne pas un écran blanc");
    }

    [Test]
    public void WallEditor_WhenSavedWithAnEmptyPage_ShouldAdoptTheServerPagesAndSearchAcrossCategories()
    {
        var editor = Source("Wilco.Web", "Pages", "Reports", "WallEditor.razor");
        var save = editor[editor.IndexOf("private async Task SaveAsync", StringComparison.Ordinal)..];
        save = save[..save.IndexOf("private async Task ConfirmLeaveAsync", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(save, Does.Contain("if (Json() == sent)").And.Contain("(_Blocks, _Pages) = (saved.Blocks, saved.Pages"), "rien n'a bougé pendant l'envoi : blocs et pages de la réponse (pages vides retirées, renumérotées)");
            Assert.That(editor, Does.Match(@"@oninput=""e => \{ _Query = e\.Value\?\.ToString\(\) \?\? string\.Empty; _Category = Category\.All; \}"""), "la recherche porte sur toutes les catégories");
        });
    }
}
