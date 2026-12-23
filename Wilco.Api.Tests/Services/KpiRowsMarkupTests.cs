using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Rows never on two lines: top key figures (data-row-fit="kpi"), rows of action
///     buttons and page headers (data-row-fit="actions"), filter bars (data-row-fit="filters"), all adjusted by
///     wwwroot/js/row-fit.js; each SingleSelect / MultiSelect filter carries an icon, like the Inventory. Pages not yet converted
///     are listed with their reason; a converted page must leave the list (a stale entry makes the test fail).
/// </summary>
[TestFixture]
public sealed partial class KpiRowsMarkupTests
{
    private const string NotYet = "pas encore converti";

    private const string Cell = "cellule de tableau : les boutons d'une ligne, pas une rangée d'action de la page";

    // Key figure containers: known classes, plus any future "…-kpis" or "…-kpi-row" class.
    [GeneratedRegex(@"^(?:[a-z]+-)?kpis$|^[a-z]+-kpi-row$|^(?:dk|dks|crt|lct|bkr|svr|av|pra|cb|pd)-tiles$|^idb-stats$|^ceph-figures$|^integrations-summary$|^px-summary-grid$")]
    private static partial Regex KpiClass();

    // Rows of action buttons and page headers (title, tabs, commands).
    [GeneratedRegex(@"^(?:page-header|header-actions|sheet-actions|page-actions|rpt-toolbar|dk-actions|inv-actions|itile-foot|rtile-foot|rp-card-foot|nssh-fold-row|nssh-test-actions)$")]
    private static partial Regex ActionClass();

    [GeneratedRegex(@"^(?:filters-bar|mw-options)$")]
    private static partial Regex FilterClass();

    [GeneratedRegex("""class="([^"]*)""")]
    private static partial Regex ClassAttribute();

    [GeneratedRegex(@"<(?:SingleSelect|MultiSelect)\b[^>]*?/?>", RegexOptions.Singleline)]
    private static partial Regex SelectTag();

    // "file:class" entries still allowed without data-row-fit, each with its reason.
    private static readonly Dictionary<string, string> _Allowed = new(StringComparer.Ordinal)
    {
        ["Pages/Administration/AdministrationPage.razor:page-header"] = NotYet,
        ["Pages/Arming/TokenArmingRequestPage.razor:page-header"] = NotYet,
        ["Pages/Configuration/ConfigurationPage.razor:page-header"] = NotYet,
        ["Pages/Docker/DockerHostPage.razor:dk-actions"] = Cell,
        ["Pages/Docker/DockerStackPage.razor:dk-actions"] = Cell,
        ["Pages/ReverseProxy/ReverseProxyPage.razor:page-header"] = NotYet,
        ["Pages/Vms/VmInventory.razor:inv-actions"] = Cell,
        ["Shared/Components/Layout/HeaderBar.razor:header-actions"] = NotYet,
    };

    // Files in which a SingleSelect / MultiSelect filter does not have an icon yet.
    private static readonly Dictionary<string, string> _SelectsWithoutIcon = new(StringComparer.Ordinal)
    {
        ["Pages/Tools/FirewallProfileEditorDialog.razor"] = "champs de l'éditeur d'un profil de pare-feu (sens, action, protocole, nature), pas un filtre",
        ["Pages/Docker/DockerStackPage.razor"] = "choix de la cible du terminal dans sa fenêtre, pas un filtre",
        ["Pages/Isos/IsoPage.razor"] = NotYet,
        ["Pages/Isos/ReadyTemplateDialog.razor"] = NotYet,
        ["Pages/Vms/BulkMigrationDialog.razor"] = NotYet,
        ["Pages/Vms/CloudInitDialog.razor"] = NotYet,
        ["Pages/Vms/GuestAddNetworkDialog.razor"] = NotYet,
        ["Pages/Vms/GuestBackupDialog.razor"] = NotYet,
        ["Pages/Vms/GuestBackupFilesDialog.razor"] = NotYet,
        ["Pages/Vms/GuestCdromDialog.razor"] = NotYet,
        ["Pages/Vms/GuestCloneDialog.razor"] = NotYet,
        ["Pages/Vms/GuestConfigCard.razor"] = NotYet,
        ["Pages/Vms/GuestCpuTypeDialog.razor"] = NotYet,
        ["Pages/Vms/GuestFirewallRuleDialog.razor"] = NotYet,
        ["Pages/Vms/GuestTagsPoolDialog.razor"] = NotYet,
        ["Pages/Vms/NewStackForm.razor"] = NotYet,
        ["Pages/Vms/NewVmDialog.razor"] = NotYet,
        ["Pages/Vms/RelocationDialog.razor"] = NotYet,
        ["Shared/Components/Admin/AjouterProdDialog.razor"] = NotYet,
        ["Shared/Components/Guests/GuestPicker.razor"] = NotYet,
        ["Shared/Components/Planning/PlanningAgenda.razor"] = NotYet,
        ["Shared/Components/Proxmox/NodeMaintenanceWizard.razor"] = NotYet,
        ["Shared/Components/Select/MultiSelect.razor"] = NotYet,
        ["Shared/Components/Select/SingleSelect.razor"] = NotYet,
        ["Shared/Components/VulnerabilityTableDialog.razor"] = NotYet,
        ["Shared/Components/Widgets/WidgetFrame.razor"] = NotYet,
    };

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Rows_WhenAKpiActionOrFilterRowIsRendered_ShouldUseTheSharedNoWrapMechanism", Rows_WhenAKpiActionOrFilterRowIsRendered_ShouldUseTheSharedNoWrapMechanism),
            ("Selects_WhenAFilterIsAList_ShouldShowAnIcon", Selects_WhenAFilterIsAList_ShouldShowAnIcon),
            ("IntegrationTiles_WhenTheyHaveButtons_ShouldKeepThemOnOneLine", IntegrationTiles_WhenTheyHaveButtons_ShouldKeepThemOnOneLine),
            ("RowFit_ShouldBeLoadedAndFoldIntoMoreThenIcons", RowFit_ShouldBeLoadedAndFoldIntoMoreThenIcons),
            ("VmSheetActions_WhenRowFolds_ShouldReuseItsOwnMoreMenu", VmSheetActions_WhenRowFolds_ShouldReuseItsOwnMoreMenu),
            ("InventoryTiles_WhenOneLabelIsLong_ShouldKeepEveryTileTheSameWidth", InventoryTiles_WhenOneLabelIsLong_ShouldKeepEveryTileTheSameWidth),
            ("Tasks_WhenTheHeaderIsRendered_ShouldHaveASingleSearchField", Tasks_WhenTheHeaderIsRendered_ShouldHaveASingleSearchField),
            ("TabBarsInARow_WhenCounted_ShouldWeighTheirMinimumNotTheirCurrentWidth", TabBarsInARow_WhenCounted_ShouldWeighTheirMinimumNotTheirCurrentWidth));
    }

    // Rows on one line: key figures, buttons ("⋯" and Refresh tidied), filters.
    private static void Rows_WhenAKpiActionOrFilterRowIsRendered_ShouldUseTheSharedNoWrapMechanism()
    {
        var offenders = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (path, text) in RazorFiles())
        {
            foreach (Match m in ClassAttribute().Matches(text))
            {
                var tag = TagAround(text, m.Index);
                foreach (var token in m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var need = KpiClass().IsMatch(token) ? "kpi" : ActionClass().IsMatch(token) ? "actions" : FilterClass().IsMatch(token) ? "filters" : null;
                    if (need is not null && !tag.Contains($"data-row-fit=\"{need}\"", StringComparison.Ordinal))
                        offenders.Add($"{path}:{token}");
                }
            }
        }

        Report(offenders, _Allowed, "data-row-fit manquant");
    }

    // Each filter and each view choice has its small icon, like the Inventory.
    private static void Selects_WhenAFilterIsAList_ShouldShowAnIcon()
    {
        var offenders = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (path, text) in RazorFiles())
        {
            if (SelectTag().Matches(text).Any(m => !m.Value.Contains("Icon=", StringComparison.Ordinal)))
                offenders.Add(path);
        }

        Report(offenders, _SelectsWithoutIcon, "SingleSelect / MultiSelect sans Icon");
    }

    // Wizard, Test and Set up of an integration tile stay
    // on a single line (row-fit.js: "⋯" then icons only), never "Set up" below; the switch and the "⋮" menu remain.
    private static void IntegrationTiles_WhenTheyHaveButtons_ShouldKeepThemOnOneLine()
    {
        var tile = Source("Wilco.Web", "Pages", "Integrations", "IntegrationTile.razor");
        var registry = Source("Wilco.Web", "Pages", "Integrations", "RegistryTile.razor");
        var css = Source("Wilco.Web", "Pages", "Integrations", "IntegrationTile.razor.css");
        Assert.Multiple(() =>
        {
            Assert.That(tile, Does.Contain("class=\"itile-foot\" data-row-fit=\"actions\""), "IntegrationTile : rangée Assistant / Tester / Régler sans data-row-fit");
            Assert.That(registry, Does.Contain("class=\"rtile-foot\" data-row-fit=\"actions\""), "RegistryTile : rangée Assistant sans data-row-fit");
            Assert.That(tile, Does.Contain("itile-switch").And.Contain("data-rf-keep"), "l'interrupteur et le menu restent affichés");
            var foot = Regex.Match(css, @"\.itile-foot \{[^}]*\}", RegexOptions.Singleline).Value;
            Assert.That(foot, Does.Not.Contain("flex-wrap: wrap"), "la rangée des boutons ne passe jamais à la ligne");
        });
    }

    // The VM page has its "⋯" menu (DropdownMenu, not PageMoreMenu); without data-rf-more-host, row-fit.js added a second "More actions" to it.
    private static void VmSheetActions_WhenRowFolds_ShouldReuseItsOwnMoreMenu() =>
        Assert.That(Source("Wilco.Web", "Pages", "Vms", "VmDetail.razor"), Does.Match(@"<span class=""vm-more-wrap""[^>]*data-rf-more-host"));

    private static void RowFit_ShouldBeLoadedAndFoldIntoMoreThenIcons()
    {
        var script = Source("Wilco.Web", "wwwroot", "js", "row-fit.js");
        Assert.Multiple(() =>
        {
            Assert.That(Source("Wilco.Web", "App.razor"), Does.Contain("js/row-fit.js"));
            Assert.That(script, Does.Contain("rf-over").And.Contain("rf-icons").And.Contain("rf-tight").And.Contain("data-rf-keep"));
            // No Blazor node moved or removed: the script sets classes and adds its single button at the end of the container.
            Assert.That(script, Does.Not.Contain(".remove()").And.Not.Contain("insertBefore").And.Not.Contain("replaceWith"));
            // A single "⋯" per row: with a PageMoreMenu (or data-rf-more-host), the folded entries go into its menu.
            Assert.That(script, Does.Contain("'.page-more, [data-rf-more-host]'").And.Contain("rf-host-section").And.Contain("rf-hosted"));
            Assert.That(Source("Wilco.Web", "wwwroot", "css", "proxmox.css"), Does.Contain("[data-row-fit].rf-hosted > .rf-more { display: none !important; }"));
        });
    }

    // The Inventory tiles all have the same width; the kpi row forces "min-width: max-content", which
    // widened the total tile (401 px against 235): the Inventory tile sets it back to 0 (the label wraps).
    private static void InventoryTiles_WhenOneLabelIsLong_ShouldKeepEveryTileTheSameWidth()
    {
        var css = Source("Wilco.Web", "Pages", "Vms", "VmInventory.razor.css");
        var card = Regex.Match(css, @"\.inv-tiles ::deep \.px-stat-card \{[^}]*\}", RegexOptions.Singleline).Value;
        Assert.Multiple(() =>
        {
            Assert.That(card, Does.Contain("flex: 0 1 var(--tile-s-w);"), "même base pour toutes les tuiles");
            Assert.That(card, Does.Contain("min-width: 0 !important;"), "pas de largeur du libellé en une ligne (règle kpi de proxmox.css)");
        });
    }

    // Tasks has only one search field, that of the filter bar (Enter on a number opens the operation).
    private static void Tasks_WhenTheHeaderIsRendered_ShouldHaveASingleSearchField()
    {
        var page = Source("Wilco.Web", "Pages", "Tasks", "TaskList.razor");
        Assert.Multiple(() =>
        {
            Assert.That(page, Does.Not.Contain("tasks-goto"), "pas de second champ « Aller à un n° » dans l'en-tête");
            Assert.That(Regex.Count(page, "search-input"), Is.EqualTo(1), "un seul champ de recherche dans la page");
            Assert.That(page, Does.Contain("@onkeydown=\"SearchKeyDown\""), "Entrée sur un n° d'opération ouvre sa page");
            var jobs = Source("Wilco.Web", "Pages", "Tasks", "JobHistoryTab.razor");
            Assert.That(jobs, Does.Contain("@onkeydown=\"SearchKeyDown\"").And.Contain("OperationNumber.PagePath(_Search)"), "même geste dans l'onglet Jobs");
            Assert.That(page, Does.Contain("OperationNumber.PagePath(_Search)"));
        });
    }

    // A header row (data-row-fit) does not count the current width of its tab bar
    // (many datacenters: the header widened beyond the screen) but its minimal room (--tf-min, set by tab-fit.js).
    private static void TabBarsInARow_WhenCounted_ShouldWeighTheirMinimumNotTheirCurrentWidth()
    {
        var rowFit = Source("Wilco.Web", "wwwroot", "js", "row-fit.js");
        var tabFit = Source("Wilco.Web", "wwwroot", "js", "tab-fit.js");
        Assert.Multiple(() =>
        {
            Assert.That(rowFit, Does.Contain("--tf-min").And.Contain("tabfit-min"));
            Assert.That(tabFit, Does.Contain("--tf-min").And.Contain("tabfit-min"));
        });
    }

    private static void Report(SortedSet<string> offenders, Dictionary<string, string> allowed, string what)
    {
        var missing = offenders.Where(o => !allowed.ContainsKey(o)).ToList();
        var stale = allowed.Keys.Where(k => !offenders.Contains(k)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(missing, Is.Empty, $"{what} :\n" + string.Join("\n", missing.Select(o => $"        [\"{o}\"] = NotYet,")));
            Assert.That(stale, Is.Empty, "converti : à retirer de la liste");
        });
    }

    // Opening tag that carries the attribute at the given index: from the "<" that precedes it to the ">" that closes it, outside quotes.
    private static string TagAround(string text, int index)
    {
        var start = text.LastIndexOf('<', index);
        var quoted = false;
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '"')
                quoted = !quoted;
            else if (text[i] == '>' && !quoted)
                return text[start..(i + 1)];
        }

        return text[start..];
    }

    private static IEnumerable<(string Path, string Text)> RazorFiles()
    {
        var root = RepositoryRoot();
        var web = Path.Combine(root, "Wilco.Web");
        return Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => (Path.GetRelativePath(web, f).Replace('\\', '/'), File.ReadAllText(f)));
    }

    private static string Source(params string[] parts) => ReadSource(Path.Combine([RepositoryRoot(), .. parts]));
}
