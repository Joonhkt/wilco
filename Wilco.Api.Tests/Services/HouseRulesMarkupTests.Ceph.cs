using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Ceph page then the whole app: icon buttons in the shared style, normal-size loading spinner in a dialog,
///     equivalent command folded by default.
/// </summary>
public sealed partial class HouseRulesMarkupTests
{
    // Commands to run yourself: they are the content of the dialog (wilco does not do the action), not the equivalent of an action.
    private static readonly Dictionary<string, string> CommandShownAsContent = new(StringComparer.Ordinal)
    {
        ["CephNetworkDialog.razor"] = "Proxmox ne sait pas écrire ce réglage : commandes à lancer sur un nœud",
        ["AjouterProdDialog.razor"] = "commandes d'installation à lancer sur l'hôte de la prod",
        ["IdentitiesPrepDialog.razor"] = "commande du jeton à lancer sur le datacenter distant",
        ["IsoMoveDialog.razor"] = "copie à faire à la main quand wilco ne peut pas la faire",
        ["TokenRightsDialog.razor"] = "commande de vérification à copier, avec son bouton Copier",
        ["DockerConnectDialog.razor"] = "script à coller en root sur la VM (« Faire manuellement »), avec son bouton Copier",
    };

    [GeneratedRegex(@"class=""([^""]*)""")]
    private static partial Regex CephClassAttribute();

    [GeneratedRegex(@"^[ \t]*<LoadingSpinner Inline\s*/>[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex SpinnerAlone();

    [GeneratedRegex(@"<(?:pre|code)\b[^>]*>(?:\s*<code>)?\s*@[\w.]*Command")]
    private static partial Regex CommandBlock();

    [GeneratedRegex(@"@if \(_Detail is ([^)]*)\)\s*\{\s*<CsvExportButton")]
    private static partial Regex CsvCondition();

    private static IEnumerable<(string Name, string Markup)> CephMarkups(string suffix = ".razor") =>
        WebFiles(suffix).Where(f => f.Contains($"{Path.DirectorySeparatorChar}Ceph{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetFileName(f), Razor(f)));
    // Icon buttons kept bare (file|2nd class): their style sheet gives them their whole style.
    private static readonly Dictionary<string, string> BareIconButtonsKept = new(StringComparer.Ordinal)
    {
        ["TaskTray.razor|task-tray-fold"] = "chevron du bandeau, couleur de l'en-tête (proxmox.css .task-tray-fold)",
        ["BulkBar.razor|gbar-dots-btn"] = "disque « ⋯ » de la barre de sélection, style complet dans BulkBar.razor.css",
    };

    // "Inline" plane allowed in a dialog (number per file): a value that loads under its label or an indicator next to a text.
    private static readonly Dictionary<string, (int Count, string Why)> InlineSpinnerKept = new(StringComparer.Ordinal)
    {
        ["ClientCatalogDialog.razor"] = (1, "sous le libellé « Template », à la place de la liste"),
        ["ClientFormDialog.razor"] = (1, "sous le libellé « Environnement Semaphore », à la place de la liste"),
        ["GuestAddNetworkDialog.razor"] = (1, "à la place d'une liste, sous son libellé"),
        ["GuestConvertDialog.razor"] = (1, "à la place d'une liste, sous son libellé"),
        ["DockerConnectDialog.razor"] = (1, "dans le cadre de la commande pendant la lecture de la clé"),
        ["NodeShellDialog.razor"] = (1, "à côté de « Connexion en cours »"),
        ["GuestCommandDialog.razor"] = (1, "à côté de la commande envoyée"),
        ["ReverseProxySiteDialog.razor"] = (1, "aperçu relu sous un formulaire rempli"),
        ["SignInProviderDialog.razor"] = (1, "ligne du résultat de l'essai"),
        ["ClientDirectoryDialog.razor"] = (1, "voyant d'une étape en cours, à côté de son libellé"),
        ["EntraAppDialog.razor"] = (1, "voyant d'une étape en cours, à côté de son libellé"),
    };

    [Test]
    public void IconButtons_WhenReadingAnyMarkup_ShouldUseTheSharedButtonClasses()
    {
        var bare = WebFiles(".razor").Select(f => (Name: Path.GetFileName(f), Markup: Razor(f)))
            .SelectMany(f => CephClassAttribute().Matches(f.Markup)
                .Select(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Where(c => c.Contains("btn-icon") && !c.Contains("btn") && !BareIconButtonsKept.ContainsKey($"{f.Name}|{(c.Length > 1 ? c[1] : "")}"))
                .Select(c => $"{f.Name} : class=\"{string.Join(' ', c)}\""))
            .ToList();

        Assert.That(bare, Is.Empty, "un bouton d'icône porte « btn btn-icon » " +
                                    "(skin.css ; petit : btn-sm) et sa couleur ActionTones, jamais « btn-icon » seul :\n" + string.Join("\n", bare));
    }

    [Test]
    public void Dialogs_WhenLoadingTheirBody_ShouldShowTheStandardSpinnerNotTheInlineOne()
    {
        var tiny = WebFiles(".razor").Where(f => Path.GetFileName(f).EndsWith("Dialog.razor", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileName(f), Markup: Razor(f)))
            .Select(f => (f.Name, Count: SpinnerAlone().Matches(f.Markup).Count(m =>
            {
                // Alone on its line in a button (busy): allowed, it is an indicator next to a label.
                var before = f.Markup[..m.Index];
                return before.LastIndexOf("<button", StringComparison.Ordinal) <= before.LastIndexOf("</button>", StringComparison.Ordinal);
            })))
            .Where(f => f.Count > (InlineSpinnerKept.TryGetValue(f.Name, out var kept) ? kept.Count : 0))
            .Select(f => $"{f.Name} ({f.Count})").ToList();

        Assert.That(tiny, Is.Empty, "une fenêtre qui charge son contenu montre <LoadingSpinner/> " +
                                    "(Inline seulement dans un bouton ou une ligne de texte) :\n" + string.Join("\n", tiny));
    }

    [Test]
    public void CephRulesTab_WhenOpen_ShouldOfferTheCsvExport()
    {
        var page = CephMarkups().Single(f => f.Name == "CephPage.razor").Markup;

        Assert.That(CsvCondition().Match(page).Groups[1].Value, Does.Contain("DetailRules"),
            "Chaque liste a un export CSV de ce qui est affiché ; l'onglet « Règles CRUSH » aussi.");
    }

    [Test]
    public void Dialogs_WhenShowingTheEquivalentCommand_ShouldFoldItByDefault()
    {
        var dialogs = WebFiles(".razor").Where(f => Path.GetFileName(f).EndsWith("Dialog.razor", StringComparison.Ordinal)).Select(f => (Name: Path.GetFileName(f), Markup: Razor(f))).ToList();
        var shown = dialogs.Where(f => !CommandShownAsContent.ContainsKey(f.Name) && CommandBlock().IsMatch(f.Markup)).Select(f => f.Name).ToList();
        var folded = dialogs.Where(f => f.Markup.Contains("<FoldedCommand", StringComparison.Ordinal)).Select(f => f.Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(shown, Is.Empty, "la commande équivalente passe par " +
                                         "<FoldedCommand> (« Voir la commande », repliée par défaut), jamais en <pre> ou <code> direct :\n" + string.Join("\n", shown));
            Assert.That(folded, Is.SupersetOf(new[] { "CephPoolCreateDialog.razor", "CephFsCreateDialog.razor", "CephQuotaDialog.razor", "CephAlertsDialog.razor", "CephCrushRuleDialog.razor", "NetworkAlignDialog.razor" }));
        });
    }
}
