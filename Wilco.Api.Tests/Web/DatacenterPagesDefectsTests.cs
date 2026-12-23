extern alias WilcoWeb;

using Entities.Models;
using ClusterOptionsText = WilcoWeb::Wilco.Pages.Datacenters.ClusterOptionsText;
using NodeStats = WilcoWeb::Wilco.Pages.Stats.NodeStats;

namespace Wilco.Api.Tests.Web;

/// <summary>Datacenters pages, a node's page, Infrastructure, Configuration: markup guards (no bUnit) and small pure cores of the screen.</summary>
[TestFixture]
[SetCulture("fr-FR")]
public sealed class DatacenterPagesDefectsTests
{
    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([RepositoryFiles.RepositoryRoot(), .. parts]));

    private static string Dc(string file) => Read("Wilco.Web", "Pages", "Datacenters", file);

    [Test]
    public void Dates_WhenWrittenInWeb_ShouldNeverUseTheGeneralFormatOfTheCurrentCulture()
    {
        var offenders = Directory.EnumerateFiles(Path.Combine(RepositoryFiles.RepositoryRoot(), "Wilco.Web"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => x.line.Contains("ToString(\"g\"", StringComparison.Ordinal) || x.line.Contains("ToString(\"G\"", StringComparison.Ordinal))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}")
            .ToList();

        Assert.That(offenders, Is.Empty, "jour d'abord, comme DisplayFormat.DateTime");
    }

    [Test]
    public void Times_WhenOnTheCardAndIdentities_ShouldCarryTheDateOutsideToday()
    {
        var card = Dc("DatacenterCard.razor");
        var identities = Dc("DatacenterIdentities.razor");
        Assert.Multiple(() =>
        {
            Assert.That(card, Does.Contain("DisplayFormat.TimeOrDate(HealthOverview.CheckedAt"));
            Assert.That(identities, Does.Not.Contain("ToString(\"t\""));
            Assert.That(identities, Does.Contain("DisplayFormat.TimeOrDate("));
        });
    }

    [Test]
    public void BrickTitle_WhenStatsUnavailable_ShouldNotShowZeroPercent()
    {
        var card = Dc("DatacenterCard.razor");
        var start = card.IndexOf("private static string BrickTitle", StringComparison.Ordinal);
        var body = card[start..card.IndexOf("private string CephTitle", StringComparison.Ordinal)];
        Assert.That(body, Does.Contain("s.StatsUnavailable").And.Contain("UnreadableTitle"));
    }

    [Test]
    public void Summary_ShouldLabelNodesNotQuorum()
    {
        var cluster = Dc("DatacenterCluster.razor");
        Assert.Multiple(() =>
        {
            Assert.That(cluster, Does.Contain("T(\"nœuds en ligne {0}/{1}\""));
            Assert.That(cluster, Does.Not.Contain("T(\"quorum {0}/{1}\""));
        });
    }

    [Test]
    public void Texts_WhenAddressingThePerson_ShouldUseVous()
    {
        var files = new[] { Dc("DatacenterIdentities.razor"), Dc("DatacenterOptions.razor"), Read("Entities", "Resources", "Ui", "en", "datacenters.json") };
        Assert.Multiple(() =>
        {
            foreach (var text in files)
                Assert.That(text, Does.Not.Contain("Sors-le").And.Not.Contain("Retire-le dans").And.Not.Contain("Choisis « Tout »"));
        });
    }

    [Test]
    public void BuildCsv_WhenDatacenterUnreachable_ShouldLeaveCellsEmpty()
    {
        var page = Dc("DatacentersPage.razor");
        foreach (var label in new[] { "T(\"Nœuds en ligne\")", "T(\"Nœuds\")", "T(\"VM en marche\")", "T(\"VM\")", "T(\"CPU (%)\")" })
        {
            var line = page.Split('\n').Single(l => l.Contains($"new({label}", StringComparison.Ordinal));
            Assert.That(line, Does.Contain("Health.Reachable"), label);
        }
    }

    [Test]
    public void ViewAs_hides_DisarmAll() =>
        Assert.That(Dc("DatacentersPage.razor"), Does.Contain("ArmedDatacenters.Count > 0 && _ViewAs.Target is null"));

    [Test]
    public void Reload_WhenReloadKeyChanges_ShouldReadAgain()
    {
        var detail = Dc("NodeDetail.razor");
        Assert.Multiple(() =>
        {
            Assert.That(detail, Does.Contain("<NodeDevicesTab Detail=\"d\" ReloadKey=\"_ManualKey\"/>"));
            Assert.That(detail, Does.Contain("<NodeFirewallTab Detail=\"d\" ReloadKey=\"_ManualKey\"/>"));
            foreach (var tab in new[] { "NodeDevicesTab.razor", "NodeFirewallTab.razor" })
            {
                var text = Dc(tab);
                Assert.That(text, Does.Contain("public int ReloadKey").And.Contain("_LoadedKey == ReloadKey"), tab);
            }
        });
    }

    [Test]
    public void ModifierEffaceLeResultatDeTest()
    {
        var page = Read("Wilco.Web", "Pages", "Infrastructure", "Infrastructure.razor");
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Contain("OnSaved=\"SavedAsync\"").And.Not.Contain("OnSaved=\"LoadAsync\""));
            Assert.That(page, Does.Contain("_Tests.Clear()"));
        });
    }

    [Test]
    public void TestEnEchecGardeLesDetailsTechniques() =>
        Assert.That(Read("Wilco.Web", "Pages", "Infrastructure", "Infrastructure.razor"), Does.Contain("TechnicalDetails = response.Error?.TechnicalDetails"));

    [Test]
    public void Jeton_Manuel_Pendant_Creation_Ne_Montre_Pas_Le_Secret()
    {
        Assert.That(Read("Wilco.Web", "Pages", "Infrastructure", "DatacenterFormDialog.razor"), Does.Contain("@onclick=\"UseManualToken\" disabled=\"@_Busy\""));
    }

    [Test]
    public void Forget_WhenHostIsPbs_ShouldNameThePbs() =>
        Assert.That(Read("Wilco.Web", "Pages", "Integrations", "NodeSshCard.razor"), Does.Contain("host.Kind == EndpointKind.Pbs ? host.DatacenterName : host.Node"));

    [Test]
    public void Disabled_ShouldExplainWhy()
    {
        var dialog = Read("Wilco.Web", "Pages", "Configuration", "ConfigurationExportDialog.razor");
        Assert.That(dialog, Does.Contain("caractères au moins").And.Contain("Les deux mots de passe diffèrent"));
    }

    [Test]
    public void ReopenAfterImport_ShouldListCurrentDatacenters()
    {
        var dialog = Read("Wilco.Web", "Pages", "Configuration", "ConfigurationImportDialog.razor");
        var start = dialog.IndexOf("public async Task ShowAsync", StringComparison.Ordinal);
        Assert.That(dialog[start..(start + 400)], Does.Contain("_Targets = []"));
    }

    [Test]
    public void Limit_WhenFiftyKib_ShouldNotShowZero()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ClusterOptionsText.Limit(50), Is.Not.EqualTo("0 Mo/s"));
            Assert.That(ClusterOptionsText.Limit(50), Does.Contain("0,1"));
            Assert.That(ClusterOptionsText.Limit(102400), Is.EqualTo("100 Mo/s"));
            Assert.That(ClusterOptionsText.Limit(null), Is.EqualTo("sans limite"));
        });
    }

    [Test]
    public void LoadAverageSubtitle_ShouldSayThreads()
    {
        IReadOnlyList<NodeRrdPointDto> points = [new() { Time = DateTimeOffset.UnixEpoch, Cpu = 0.2, LoadAverage = 1.5 }];

        var load = NodeStats.Build(points, 64).Single(c => c.Metric == "load");

        Assert.That(load.Subtitle, Is.EqualTo("moyenne sur 1 minute, 64 threads"));
    }
}
