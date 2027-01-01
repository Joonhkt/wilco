using System.Text.RegularExpressions;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed partial class HelpRoutesTests
{
    /// <summary>Screens without a dedicated help page (the "?" button is absent there): to be removed from here as soon as a page describes
    /// them.</summary>
    private static readonly string[] _WithoutHelp =
    [
        "/wall", "/wall/{Name}", "/no-access", "/not-found", "/help", "/help/{Slug}", "/isos"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SlugOf_WhenKnownScreen_ShouldGiveItsPage", SlugOf_WhenKnownScreen_ShouldGiveItsPage),
            ("SlugOf_WhenAnyPageRoute_ShouldGiveAnExistingDocOrBeListedWithoutHelp", SlugOf_WhenAnyPageRoute_ShouldGiveAnExistingDocOrBeListedWithoutHelp),
            ("SlugOf_WhenNoPage_ShouldBeNull (null)", () => SlugOf_WhenNoPage_ShouldBeNull(null)),
            ("""SlugOf_WhenNoPage_ShouldBeNull ("")""", () => SlugOf_WhenNoPage_ShouldBeNull("")),
            ("""SlugOf_WhenNoPage_ShouldBeNull ("/isos")""", () => SlugOf_WhenNoPage_ShouldBeNull("/isos")),
            ("""SlugOf_WhenNoPage_ShouldBeNull ("/inconnu")""", () => SlugOf_WhenNoPage_ShouldBeNull("/inconnu")));

        void SlugOf_WhenKnownScreen_ShouldGiveItsPage()
        {
            var faults = new List<string>();
            (string Address, string Expected)[] table =
            [
                ("/", "dashboard"),
                ("/health", "sante"),
                ("/tools/app-templates", "modeles-applications"),
                ("/health?x=1#a", "sante"),
                ("/lyon/vm/web01", "fiche-vm"),
                ("/lyon/inventory", "inventaire"),
                ("/datacenters/3/vms/101", "fiche-vm"),
                ("/datacenters/3/sdn", "reseau"),
                ("/datacenters/3", "datacenters"),
                ("/lab/settings", "labo-admin"),
                ("/lab/templates", "labo-admin"),
                ("/lab/all", "labo-admin"),
                ("/lab/requests", "labo"),
                ("/clients/registry", "clients-admin"),
                ("/clients/ACME", "clients"),
                ("/clients/catalog", "clients-admin"),
                ("/administration", "parametres"),
                ("/modules/abc/accept", "parametres"),
                ("/certificates", "securite"),
                ("/reports", "rapports"),
                ("/reports/backups/x", "rapports"),
            ];

            foreach (var (address, expected) in table)
            {
                var slug = HelpRoutes.SlugOf(address);
                if (slug != expected)
                    faults.Add($"{address} : attendu {expected}, obtenu {slug}");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void SlugOf_WhenAnyPageRoute_ShouldGiveAnExistingDocOrBeListedWithoutHelp()
        {
            var root = RepositoryRoot();
            var problems = new List<string>();
            foreach (var file in Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                         .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            {
                foreach (Match match in PageRegex().Matches(File.ReadAllText(file)))
                {
                    var route = match.Groups["route"].Value;
                    var slug = HelpRoutes.SlugOf(ParameterRegex().Replace(route, "x"));
                    if (slug is null && !_WithoutHelp.Contains(route) && global::Entities.Modules.ModuleCatalog.Page(route) is not { Help: null })
                        problems.Add($"{route} : aucune page d'aide (ajouter la règle à HelpRoutes, ou le lister dans _WithoutHelp)");
                    else if (slug is not null && !File.Exists(Path.Combine(root, "docs", slug + ".md")))
                        problems.Add($"{route} : docs/{slug}.md n'existe pas");
                }
            }

            Assert.That(problems, Is.Empty);
        }

        void SlugOf_WhenNoPage_ShouldBeNull(string? address) => Assert.That(HelpRoutes.SlugOf(address), Is.Null);
    }

    [GeneratedRegex(@"^@page\s+""(?<route>[^""]+)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PageRegex();

    [GeneratedRegex(@"\{[^}]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterRegex();
}
