using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Clients area and portal: fixed screen defects, guarded in the sources.</summary>
[TestFixture]
public sealed partial class ClientsZoneMarkupTests
{
    [Test]
    public void ClientsRegistry_WhenTheClientsViewIsWrapped_ShouldKeepThePageRhythm()
    {
        var markup = Source("Wilco.Web", "Pages", "Clients", "ClientsRegistry.razor");
        var css = Source("Wilco.Web", "Pages", "Clients", "ClientsRegistry.razor.css");
        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("<div class=\"cr-clients\" hidden=\"@(_ShowPartners || _ShowDetected)\">"), "tuiles, filtres et liste dans une colonne espacée");
            Assert.That(css, Does.Match(@"\.clients-registry,\s*\.cr-clients\s*\{[^}]*gap: 1\.25rem;"), "même écart qu'entre les blocs de la page");
            Assert.That(css, Does.Contain(".cr-clients[hidden] { display: none; }"), "la vue reste cachée sous « Partenaires »");
            Assert.That(css, Does.Contain(".cr-filters { display: flex; align-items: center; gap: 0.5rem; margin: 0; }"), "l'écart vient de la colonne, pas d'une marge en plus");
            Assert.That(css, Does.Match(@"\.cr-fiche \{[^}]*flex-wrap: nowrap;"), "icônes de Fiche sur une ligne");
            Assert.That(css, Does.Contain(".cr-pool { white-space: nowrap; }"), "datacenter · pool jamais coupé");
        });
    }

    [Test]
    public void ClientsRegistry_WhenANameHasNoSpace_ShouldWrapInsteadOfOverflowingTheTable()
    {
        var css = Source("Wilco.Web", "Pages", "Clients", "ClientsRegistry.razor.css");
        Assert.That(css, Does.Match(@"\.cr-name \{[^}]*overflow-wrap: anywhere;"), "un nom de 200 caractères sans espace revient à la ligne, sans « … »");
    }

    [Test]
    public void ConsoleWindow_WhenTheVmIsNotResolved_ShouldNotPutAnEllipsisInTheTitle()
    {
        var markup = Source("Wilco.Web", "Pages", "Vms", "ConsoleWindow.razor");
        var title = markup[markup.IndexOf("private string WindowTitle", StringComparison.Ordinal)..];
        title = title[..title.IndexOf("private DatacenterRef", StringComparison.Ordinal)];
        Assert.That(title, Does.Not.Match(@"VmId, Name\b").And.Not.Contain("…"), "le titre n'utilise pas le nom de secours « … » (VM non résolue)");
    }

    [TestCase("Messages.resx")]
    [TestCase("Messages.en.resx")]
    public void PartnerDeleteConfirmation_WhenTheCaseIsIgnored_ShouldNotAskForTheExactCode(string resx)
    {
        var text = Source("Entities", "Resources", resx);
        var line = text.Split('\n').Single(l => l.Contains("name=\"Partners_Error_ConfirmName\"", StringComparison.Ordinal));
        Assert.Multiple(() =>
        {
            Assert.That(global::Entities.Services.ClientPartnerRules.DeleteConfirmed("labo", "LABO"), Is.True, "comme la suppression d'un client : casse libre");
            Assert.That(line, Does.Not.Contain("exact"), "le texte ne promet pas la casse exacte");
        });
    }

    [Test]
    public void PartnersList_WhenPartnersAreListed_ShouldExportWhatIsShown()
    {
        var list = Source("Wilco.Web", "Pages", "Clients", "PartnersList.razor");
        var registry = Source("Wilco.Web", "Pages", "Clients", "ClientsRegistry.razor");
        Assert.Multiple(() =>
        {
            Assert.That(list, Does.Contain("<CsvExportButton FileName=\"partenaires\" Build=\"BuildCsv\"/>"), "la liste des partenaires s'exporte en CSV");
            Assert.That(list, Does.Contain("partner.Clients.Count == 0 ? \"—\""), "sans client : un tiret, jamais une case vide");
            Assert.That(ClientsExportUnderItsView().IsMatch(registry), "l'export des clients ne s'affiche pas au-dessus de la liste des partenaires");
        });
    }

    [Test]
    public void PartnerDetail_WhenTwoCardsFollowEachOther_ShouldSeparateThem()
    {
        var css = Source("Wilco.Web", "Pages", "Clients", "PartnerDetail.razor.css");
        Assert.That(css, Does.Contain(".card-section + .card-section { margin-top: 1rem; }"));
    }

    [Test]
    public void PartnerDetail_WhenAClientIsUnreadable_ShouldNotShowItInGreen()
    {
        var markup = Source("Wilco.Web", "Pages", "Clients", "PartnerDetail.razor");
        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("client.Unknown || client.Servers == 0 ? \"text-muted\" : client.Alerts == 0 ? \"pd-ok\" : \"pd-warn\""), "illisible ou sans VM : gris, jamais le vert de « Tout va bien »");
            Assert.That(markup, Does.Contain("client.Servers == 0 ? \"—\" : client.Alerts == 0 ? T(\"Tout va bien\")"), "aucune VM lue, « — »");
            Assert.That(markup, Does.Contain("<td class=\"@HealthCss(client)\">@HealthLabel(client)</td>"), "la liste lit la règle commune");
            Assert.That(markup, Does.Contain("new(T(\"Santé\"), HealthLabel)"), "l'export dit la même chose que l'écran");
        });
    }

    [Test]
    public void ClientDeploy_WhenTheNewClientPageOpens_ShouldShowItsTitleOutsideTheFormCard()
    {
        // Template of the creation pages, title then form card.
        var markup = Source("Wilco.Web", "Pages", "Clients", "ClientDeploy.razor");
        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("<div class=\"deploy-page\">\n    @* Layout of the creation pages").Or.Contain("<div class=\"deploy-page\">\r\n    @* Layout of the creation pages"));
            Assert.That(markup.Split("deploy-title").Length - 1, Is.EqualTo(1), "un seul titre, hors de la carte");
        });
    }

    [Test]
    public void ClientCompose_WhenStepThreeIsShown_ShouldListTheBaseApplicationsAndAddPackagesOnDemand()
    {
        // Firewall checked and locked; without installation at deployment, "soon"; packages through "Add a package".
        var markup = Source("Wilco.Web", "Pages", "Clients", "ClientCompose.razor");
        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("<input type=\"checkbox\" class=\"form-check-input\" checked=\"@mandatory\" disabled/>"));
            Assert.That(markup, Does.Contain("yield return (T(\"Pare-feu (règles du modèle)\"), true);"));
            Assert.That(markup, Does.Contain("T(\"obligatoire · bientôt\") : T(\"bientôt\")"));
            Assert.That(markup, Does.Contain("offered.Where(p => picking || _Apps.ContainsKey((machine.Name, p.Id)))"), "paquets cochés toujours montrés, les autres sur « Ajouter un paquet »");
        });
    }

    [Test]
    public void Portal_WhenATextNamesTheProduct_ShouldWriteItInLowercase()
    {
        var root = Root();
        var offenders = Directory.EnumerateFiles(Path.Combine(root, "Wilco.Portail"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && CapitalisedProductInText().IsMatch(l))
                .Select(l => $"{Path.GetFileName(f)} : {l.Trim()}"))
            .ToList();
        Assert.That(offenders, Is.Empty, "règle : « wilco » en minuscules dans les textes du portail");
    }

    [GeneratedRegex(@"@if \(!_ShowPartners && !_ShowDetected\)\s*\{\s*<CsvExportButton FileName=""registre-clients""")]
    private static partial Regex ClientsExportUnderItsView();

    // "Wilco" in a string, outside a namespace ("Wilco.Contrats") and outside an identifier ("WilcoXxx").
    [GeneratedRegex(@"""[^""]*\bWilco\b(?![.\w])[^""]*""")]
    private static partial Regex CapitalisedProductInText();

    private static string Source(params string[] parts) => ReadSource(Path.Combine([Root(), .. parts]));

    private static string Root() => RepositoryRoot();
}
