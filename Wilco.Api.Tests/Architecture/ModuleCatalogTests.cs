extern alias WilcoWeb;

using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Modules;
using Entities.Services;
using Entities.Settings;

namespace Wilco.Api.Tests.Architecture;

/// <summary>Module declarations: discovered on their own, consistent, and read by every screen that uses them.</summary>
[TestFixture]
public sealed partial class ModuleCatalogTests
{
    [Test]
    public void All_WhenDiscovered_ShouldFindJournauxAndHaveUniqueNames() =>
        Assert.Multiple(() =>
        {
            Assert.That(ModuleCatalog.All.Select(m => m.Name), Does.Contain("Journaux"));
            Assert.That(ModuleCatalog.All.Select(m => m.Name), Is.Unique);
        });

    [Test]
    public void HealthChecks_WhenDeclared_ShouldBeUniqueAndExplainedByTheSolutionRules()
    {
        var checks = ModuleCatalog.HealthChecks.ToList();
        Assert.Multiple(() =>
        {
            Assert.That(checks.Select(c => c.Id), Is.Unique);
            foreach (var check in checks)
            {
                Assert.That(check.Explanation, Has.Count.InRange(1, 2), check.Id);
                Assert.That(check.Explanation, Has.All.Matches<string>(l => l is { Length: > 0 and <= 120 }), $"{check.Id} : lignes courtes");
                Assert.That(HealthSolutionRules.Explanation(check.Id), Is.EqualTo(check.Explanation),
                    $"{check.Id} : une explication écrite aussi dans HealthSolutionRules masque celle du module");
            }
        });
    }

    [Test]
    public void AuditActions_WhenDeclaredByAModule_ShouldBeNewFiledNumberedIconedAndTranslated()
    {
        var builtIn = typeof(AuditActions).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToHashSet();
        var declared = ModuleCatalog.AuditActions.ToList();
        Assert.Multiple(() =>
        {
            Assert.That(declared.Select(a => a.Action), Is.Unique);
            foreach (var action in declared)
            {
                Assert.That(builtIn, Does.Not.Contain(action.Action), $"{action.Action} : déjà une action d'AuditActions");
                Assert.That(AuditActions.All, Does.Contain(action.Action));
                Assert.That(AuditModules.Actions.GetValueOrDefault(action.Filter), Does.Contain(action.Action), $"{action.Action} : filtre « {action.Filter} »");
                Assert.That(OperationCodes.ForAudit(action.Action, null), Is.EqualTo(action.Code), action.Action);
                Assert.That(action.Code.Function, Is.InRange(0, 99), $"{action.Action} : fonction à deux chiffres");
                Assert.That(AuditDisplay.ActionIcon(action.Action), Is.EqualTo(action.Icon).And.StartsWith("bi-"), action.Action);
                Assert.That(Text.English.ContainsKey(action.Label), Is.True, $"{action.Action} : « {action.Label} » sans anglais (Ui/en/*.json)");
            }
        });
    }

    [Test]
    public void EveryController_ShouldBeInADomainOfTheApiTokens()
    {
        // A controller missing from ApiTokenScopes is silently refused to any restricted token: declared in the table, or by its module.
        var missing = typeof(Program).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Select(t => t.Name)
            .Where(name => ApiTokenScopes.DomainOfController(name) is null)
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.That(missing, Is.Empty, "contrôleurs sans domaine des jetons (ApiTokenScopes._Controllers ou ModuleDeclaration.ApiControllers)");
    }

    [Test]
    public void HealthChecks_WhenDeclaredByAModule_ShouldHaveTheirLineInTheHealthHelp()
    {
        var page = ReadSource(Path.Combine(RepositoryRoot(), "docs/sante.md"));

        Assert.That(ModuleCatalog.HealthChecks.Where(c => !page.Contains($"| {c.DocLabel} |", StringComparison.Ordinal)).Select(c => c.Id), Is.Empty,
            "vérification d'un module sans sa ligne « | DocLabel | … » dans docs/sante.md");
    }

    [Test]
    public void EverySidebarPage_ShouldBeInTheCommandPalette()
    {
        // Ctrl+K finds every sidebar page (Logs was missing); module pages: both read from the declaration.
        var sidebar = SidebarHref().Matches(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Shared/Components/Layout/Sidebar.razor")))
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.Ordinal);
        var palette = PaletteCatalog.Pages.Concat(PaletteCatalog.NearHelp).Select(p => p.Href).ToHashSet(StringComparer.Ordinal);

        Assert.That(sidebar.Where(href => !palette.Contains(href)).Order(StringComparer.Ordinal), Is.Empty, "pages de Sidebar.razor absentes de PaletteCatalog");
    }

    [Test]
    public void InfrastructureSidebar_ShouldFollowTheOrderChosenByJme()
    {
        // Order chosen by the PO: Health 2nd, Reverse proxy at the top; separator; Tools, Reports, Logs (module pages), Backups, ISO; at the bottom Web links, Help, separator, Tasks.
        var source = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web/Shared/Components/Layout/Sidebar.razor"));
        static string Between(string text, string from, string to)
        {
            var start = text.IndexOf(from, StringComparison.Ordinal);
            return text[start..text.IndexOf(to, start, StringComparison.Ordinal)];
        }

        static string[] Order(string region) => SidebarEntry().Matches(region)
            .Select(m => !m.Groups[1].Success ? "---" : m.Groups[1].Value switch { "@modulePage.Href" => "module", "@HelpHref" => "help", var href => href })
            .ToArray();

        var top = Order(Between(source, "else if (view.InAny(UserRoles.ReadInventory) || view.InAny(UserRoles.ReadPbs))", "view.InAny(UserRoles.ReadPilotage))"));
        var bottom = Order(Between(source, "nav-list-bottom\"", "sidebar-footer"));

        Assert.Multiple(() =>
        {
            Assert.That(top, Is.EqualTo(new[] { "/", "/health", "/datacenters", "/inventory", "/docker", "/reverse-proxy", "---", "/tools", "/reports", "module", "/pbs", "/isos" }));
            Assert.That(bottom, Is.EqualTo(new[] { "/links", "help", "---", "/tasks" }));
        });
    }

    [Test]
    public void SettingGroups_WhenDeclaredByAModule_ShouldBeNewShownInTheirSectionAndTranslated()
    {
        var declared = ModuleCatalog.SettingGroups.ToList();
        var builtIn = SettingGroups.All.Except(declared.Select(g => g.Group)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(SettingGroups.All, Is.Unique, "un thème de module reprend un thème d'ici");
            foreach (var group in declared)
            {
                Assert.That(builtIn, Does.Not.Contain(group.Group));
                Assert.That(SettingGroups.Section(group.Group), Is.EqualTo(group.Section), group.Group);
                Assert.That(Text.English.ContainsKey(group.Group), Is.True, $"« {group.Group} » sans anglais (Ui/en/*.json)");
            }
        });
    }

    [TestCase(ModuleSlots.Widget)]
    [TestCase(ModuleSlots.VmTab)]
    [TestCase(ModuleSlots.NodeTab)]
    [TestCase(ModuleSlots.SettingsCard)]
    public void Slots_WhenDeclaredByAModule_ShouldHaveExactlyTheirComponent(string slot)
    {
        var declared = ModuleCatalog.SlotIds(slot).ToList();
        var components = WilcoWeb::Wilco.Services.ModuleComponents.All.Keys.Where(k => k.Slot == slot).Select(k => k.Id).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(declared, Is.Unique);
            Assert.That(declared.Where(id => WilcoWeb::Wilco.Services.ModuleComponents.Find(slot, id) is null), Is.Empty, $"{slot} déclaré sans composant [ModuleSlot]");
            Assert.That(components.Except(declared), Is.Empty, $"composant [ModuleSlot({slot}, …)] sans déclaration dans Entities/Modules");
        });
    }

    [Test]
    public void Tabs_WhenDeclaredByAModule_ShouldNotReuseABuiltInTabId()
    {
        // A module tab with the same id as a native tab (or as an old window address) would be hidden or hijacked.
        var moduleVm = ModuleCatalog.VmTabs.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        string[] builtInVm = [.. VmDetailTabRules.Tabs.SkipLast(moduleVm.Count).Select(t => t.Key), .. VmDetailTabRules.DialogTabs];
        var builtInNode = (string[])typeof(WilcoWeb::Wilco.Pages.Datacenters.NodeDetail)
            .GetField("_TabKeys", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        Assert.Multiple(() =>
        {
            Assert.That(builtInVm, Does.Contain("summary").And.Contain("ha"), "onglets natifs de la fiche VM lus");
            Assert.That(builtInNode, Does.Contain("summary").And.Contain("history"), "onglets natifs de la fiche nœud lus");
            foreach (var tab in ModuleCatalog.VmTabs.Where(t => builtInVm.Contains(t.Id, StringComparer.Ordinal)))
                Assert.Fail($"onglet de VM du module « {tab.Label} » : id « {tab.Id} » déjà pris par un onglet natif de la fiche VM ; choisir un autre id");
            foreach (var tab in ModuleCatalog.NodeTabs.Where(t => builtInNode.Contains(t.Id, StringComparer.Ordinal)))
                Assert.Fail($"onglet de nœud du module « {tab.Label} » : id « {tab.Id} » déjà pris par un onglet natif de la fiche nœud ; choisir un autre id");
            Assert.That(ModuleCatalog.NodeTabs.Select(t => t.Id), Is.Unique, "onglet de nœud d'un module déjà pris par un autre module");
        });
    }

    [Test]
    public void ReportTiles_WhenBodyComponentExists_ShouldBeDeclared() =>
        Assert.That(WilcoWeb::Wilco.Services.ModuleComponents.All.Keys.Where(k => k.Slot == ModuleSlots.ReportTile).Select(k => k.Id).Except(ModuleCatalog.SlotIds(ModuleSlots.ReportTile)),
            Is.Empty);

    [Test]
    public void WallBlocks_WhenBodyComponentExists_ShouldBeDeclared() =>
        Assert.That(WilcoWeb::Wilco.Services.ModuleComponents.All.Keys.Where(k => k.Slot == ModuleSlots.WallBlock).Select(k => k.Id).Except(ModuleCatalog.SlotIds(ModuleSlots.WallBlock)),
            Is.Empty, "composant [ModuleSlot(wall-block, …)] sans bloc déclaré dans WallBlocks");

    [Test]
    public void Pages_WhenDeclaredByAModule_ShouldHaveTheirHelpPage()
    {
        // Every page of a module (sidebar or Administration) has its help: the help button, the palette and the table of contents find it.
        var root = RepositoryRoot();
        var missing = ModuleCatalog.Pages.Concat(ModuleCatalog.AdministrationPages.Select(a => a.Page))
            .Where(p => p.Help is null || !File.Exists(Path.Combine(root, "docs", p.Help + ".md")) || !File.Exists(Path.Combine(root, "docs", "en", p.Help + ".md")))
            .Select(p => $"{p.Href} (Help = {p.Help ?? "null"})")
            .ToList();

        Assert.That(missing, Is.Empty,
            "page de module sans aide : donner ModulePage.Help = « <page> », écrire docs/<page>.md et docs/en/<page>.md, puis le lien dans docs/README.md");
    }

    [Test]
    public void Declarations_WhenAModuleAddsBlocksCardsPagesColumnsFunctionsOrEvents_ShouldBeNewAndInTheirScreen()
    {
        var administration = ModuleCatalog.AdministrationPages.ToList();
        var functions = ModuleCatalog.Functions.ToList();
        var events = ModuleCatalog.NotificationEvents.ToList();
        Assert.Multiple(() =>
        {
            Assert.That(ModuleCatalog.WallBlocks.Select(b => b.Id), Is.Unique, "bloc mural d'un module déjà pris");
            Assert.That(ModuleCatalog.WallBlocks.Where(b => b.W is < 1 or > WallGrid.Columns || b.H < 1).Select(b => b.Id), Is.Empty, "taille hors de la grille du mur");
            Assert.That(ModuleCatalog.SettingsCards.Where(c => !SettingGroups.All.Contains(c.Group)).Select(c => c.Id), Is.Empty,
                "carte des Paramètres sous un thème inconnu (SettingDefinition.Group ou SettingGroups du module)");
            Assert.That(ModuleCatalog.Pages.Select(p => p.Href).Concat(administration.Select(a => a.Page.Href)), Is.Unique, "adresse de page déjà prise");
            foreach (var page in administration)
                Assert.That(AdministrationMenu.Find(page.Page.Href)?.Href, Is.EqualTo(page.Page.Href), $"{page.Page.Href} : absente du menu Administration");
            Assert.That(ModuleCatalog.InventoryColumns.Select(c => c.Id), Is.Unique, "colonne d'inventaire d'un module déjà prise");
            Assert.That(Capabilities.All, Is.Unique, "fonction d'un module qui reprend une fonction d'ici");
            Assert.That(FunctionCatalog.All.Select(f => f.Id), Is.EqualTo(Capabilities.All), "catalogue des fonctions et Capabilities.All dans le même ordre");
            Assert.That(functions.SelectMany(f => f.Implies ?? []).Where(id => !FunctionCatalog.IsKnown(id)), Is.Empty, "fonction impliquée inconnue");
            Assert.That(NotificationCatalog.Events.Select(e => e.Id), Is.Unique, "événement de notification d'un module déjà pris");
            foreach (var notification in events)
                Assert.That(notification.HealthChecks.Where(c => !ModuleCatalog.HealthChecks.Any(h => h.Id == c)), Is.Empty,
                    $"{notification.Id} : vérification de la Santé hors du module (HealthChecks)");
        });
    }

    [Test]
    public void Screens_WhenAModuleIsDeclared_ShouldListItsItemsOnceWithTheirEnglishText()
    {
        string[] texts =
        [
            .. ModuleCatalog.Pages.SelectMany(p => new[] { p.Label, p.Hint }),
            .. ModuleCatalog.Widgets.SelectMany(w => new[] { w.Title, w.Description }),
            .. ModuleCatalog.VmTabs.Concat(ModuleCatalog.NodeTabs).Select(t => t.Label),
            .. ModuleCatalog.ReportTiles.SelectMany(t => new[] { t.Title, t.Usage }),
            .. ModuleCatalog.WallBlocks.SelectMany(b => new[] { b.Title, b.AllGood }),
            .. ModuleCatalog.AdministrationPages.SelectMany(a => new[] { a.Page.Label, a.Page.Hint }),
            .. ModuleCatalog.InventoryColumns.Select(c => c.Label),
            .. ModuleCatalog.Functions.SelectMany(f => new[] { f.Label, f.Description }),
            // Group of an event: often a group from here (translated by Messages); a new group has its line in Ui/en/*.json (guide).
            .. ModuleCatalog.NotificationEvents.SelectMany(e => e.Note is null ? new[] { e.Label } : [e.Label, e.Note])
        ];
        Assert.Multiple(() =>
        {
            Assert.That(texts.Where(t => !Text.English.ContainsKey(t)), Is.Empty, "textes des modules sans anglais (Entities/Resources/Ui/en/*.json)");
            Assert.That(DashboardCatalog.All.Select(w => w.Type), Is.Unique, "type de widget d'un module déjà pris");
            Assert.That(VmDetailTabRules.Tabs.Select(t => t.Key), Is.Unique, "onglet de VM d'un module déjà pris");
            Assert.That(ModuleCatalog.Pages.Select(p => p.Href), Is.Unique);
        });
    }

    [Test]
    public void Accepted_WhenTheScreenOffersMoreValues_ShouldPassOnlyTheComponentParametersThatAreSet()
    {
        var offered = new Dictionary<string, object?> { ["Board"] = new object(), ["Widget"] = null, ["Guest"] = new object() };

        var accepted = WilcoWeb::Wilco.Services.ModuleComponents.Accepted(typeof(WilcoWeb::Wilco.Shared.Components.Widgets.HealthWidget), offered);

        Assert.That(accepted.Keys, Is.EquivalentTo(new[] { "Board" }));
    }

    [TestCase("/exemple", true)]
    [TestCase("/exemple/test?x=1", true)]
    [TestCase("exemple", false)]
    [TestCase("//evil.example/x", false)]
    [TestCase("/../datacenters", false)]
    [TestCase("/x/https://evil", false)]
    public void ModulePath_WhenAModuleCallsItsApi_ShouldStayUnderTheApi(string path, bool allowed) =>
        Assert.That(() => WilcoWeb::Wilco.Services.ProxmoxApiClient.ModulePath(path), allowed ? Throws.Nothing : Throws.ArgumentException);

    [GeneratedRegex("<NavItem Href=\"(/[^\"]*)\"")]
    private static partial Regex SidebarHref();

    [GeneratedRegex("<NavItem Href=\"(/[^\"]*|@modulePage\\.Href|@HelpHref)|<NavSection Text=\"\"/>")]
    private static partial Regex SidebarEntry();
}
