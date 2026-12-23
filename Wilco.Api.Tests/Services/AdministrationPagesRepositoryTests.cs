using System.Text.RegularExpressions;
using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     The pages of the Administration menu, as the repository declares them (Wilco.Web/Pages): each entry opens a page that requires
///     the same set of roles (the menu shows nothing that would be refused) and that has the Administration layout (its menu on the left);
///     no other page has this layout; the sidebar no longer lists them one by one (a single Administration button).
/// </summary>
[TestFixture]
public sealed partial class AdministrationPagesRepositoryTests
{
    private const string Layout = "@layout AdministrationLayout";

    private string _Web = "";
    private Dictionary<string, string> _PagesByRoute = [];

    [OneTimeSetUp]
    public void FindPages()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")) && Directory.Exists(Path.Combine(dir.FullName, "Wilco.Web", "Pages")))
            {
                _Web = Path.Combine(dir.FullName, "Wilco.Web");
                break;
            }
        }

        if (_Web.Length == 0)
            Assert.Fail("Wilco.Web/Pages introuvable au-dessus du dossier des tests.");

        _PagesByRoute = Directory.GetFiles(Path.Combine(_Web, "Pages"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(file => PageRegex().Matches(File.ReadAllText(file)).Select(m => (Route: m.Groups[1].Value, File: file)))
            .ToDictionary(p => p.Route, p => p.File, StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<AdministrationEntry> Entries => AdministrationMenu.Groups.SelectMany(g => g.Entries);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("MenuEntries_ShouldOpenAPageAuthorizedForTheSameRoleSet", MenuEntries_ShouldOpenAPageAuthorizedForTheSameRoleSet),
            ("MenuEntriesAndAdministrationPage_ShouldUseTheAdministrationLayout", MenuEntriesAndAdministrationPage_ShouldUseTheAdministrationLayout),
            ("PagesWithTheAdministrationLayout_ShouldBelongToTheAdministrationMenu", PagesWithTheAdministrationLayout_ShouldBelongToTheAdministrationMenu),
            ("Sidebar_ShouldNotLinkAdministrationPagesOneByOne", Sidebar_ShouldNotLinkAdministrationPagesOneByOne));

        void MenuEntries_ShouldOpenAPageAuthorizedForTheSameRoleSet()
        {
            Assert.Multiple(() =>
            {
                foreach (var entry in Entries)
                {
                    if (!_PagesByRoute.TryGetValue(entry.Href, out var file))
                    {
                        Assert.Fail($"« {entry.Label} » ({entry.Href}) : aucune page @page \"{entry.Href}\" dans Wilco.Web/Pages.");
                        continue;
                    }

                    var roles = AuthorizeRegex().Match(File.ReadAllText(file));
                    Assert.That(roles.Success, Is.True, $"{file} : [Authorize(Roles = UserRoles.<Ensemble>)] (ou <Nom>ModuleDeclaration.<Ensemble> pour un module) attendu.");
                    // Page of a module: its set of roles can be a constant of its declaration (role derived from its function).
                    var holder = roles.Groups[1].Value == "UserRoles" ? typeof(UserRoles)
                        : typeof(global::Entities.Modules.ModuleDeclaration).Assembly.GetType($"Entities.Modules.{roles.Groups[1].Value}");
                    if (roles.Success)
                        Assert.That(holder?.GetField(roles.Groups[2].Value)?.GetValue(null), Is.EqualTo(entry.Roles),
                            $"{file} : la page exige {roles.Groups[1].Value}.{roles.Groups[2].Value}, le menu Administration montre « {entry.Label} » avec un autre ensemble.");
                }
            });
        }

        void MenuEntriesAndAdministrationPage_ShouldUseTheAdministrationLayout()
        {
            var routes = Entries.Select(e => e.Href).Append(AdministrationMenu.BasePath).ToList();

            Assert.Multiple(() =>
            {
                foreach (var route in routes)
                {
                    if (_PagesByRoute.TryGetValue(route, out var file))
                        Assert.That(HasAdministrationLayout(file), Is.True,
                            $"{file} : « {Layout} » attendu dans la page ou dans le _Imports.razor de son dossier (menu Administration à gauche).");
                    else
                        Assert.Fail($"Aucune page @page \"{route}\" dans Wilco.Web/Pages.");
                }
            });
        }

        void PagesWithTheAdministrationLayout_ShouldBelongToTheAdministrationMenu()
        {
            // The _Imports.razor of an administration folder gives the layout to every routed page added there: a page that
            // is not part of the administration (viewing, area) has no business in these folders, nor under this menu.
            var outside = _PagesByRoute.Where(p => HasAdministrationLayout(p.Value) && !AdministrationMenu.IsAdministration(p.Key))
                .Select(p => $"{p.Key} ({Path.GetFileName(p.Value)})").ToList();

            Assert.That(outside, Is.Empty,
                "Page avec la mise en page Administration mais absente du menu : l'ajouter à AdministrationMenu.Groups, ou la ranger hors des dossiers d'administration.");
        }

        void Sidebar_ShouldNotLinkAdministrationPagesOneByOne()
        {
            var sidebar = ReadSource(Path.Combine(_Web, "Shared", "Components", "Layout", "Sidebar.razor"));
            var linked = HrefRegex().Matches(sidebar).Select(m => m.Groups[1].Value).Where(href => AdministrationMenu.Find(href) is not null).ToList();

            Assert.That(linked, Is.Empty,
                "Sidebar.razor : une page d'administration s'ajoute au menu Administration (AdministrationMenu.Groups), pas à la barre latérale.");
        }
    }

    /// <summary>The directive in the page, or in an _Imports.razor of its folder or of a parent folder (up to Pages).</summary>
    private bool HasAdministrationLayout(string file)
    {
        if (File.ReadAllText(file).Contains(Layout, StringComparison.Ordinal))
            return true;
        var pages = Path.GetFullPath(Path.Combine(_Web, "Pages"));
        for (var dir = Path.GetDirectoryName(Path.GetFullPath(file)); dir is not null && dir.StartsWith(pages, StringComparison.OrdinalIgnoreCase);
             dir = Path.GetDirectoryName(dir))
        {
            var imports = Path.Combine(dir, "_Imports.razor");
            if (File.Exists(imports) && File.ReadAllText(imports).Contains(Layout, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    [GeneratedRegex("""^@page\s+"([^"]+)"\s*$""", RegexOptions.Multiline)]
    private static partial Regex PageRegex();

    [GeneratedRegex(@"\[Authorize\(Roles\s*=\s*(UserRoles|\w+ModuleDeclaration)\.(\w+)\)\]")]
    private static partial Regex AuthorizeRegex();

    [GeneratedRegex(@"href=""([^""@]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex HrefRegex();
}
