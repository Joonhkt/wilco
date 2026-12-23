using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Interface: the "…" menu (More actions) serves about ten pages, so its style lives in a global style sheet of
///     <c>wwwroot/css</c>. Moved into a page's <c>.razor.css</c>, it only applies to that page: everywhere else the menu
///     shows flat, under the button, as on the VM page.
/// </summary>
[TestFixture]
public sealed partial class SharedMenuStylesTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("SharedMenuClass_ShouldBeStyledInAGlobalStylesheet", SharedMenuClass_ShouldBeStyledInAGlobalStylesheet),
            ("SharedMenu_ShouldOpenAsADropdown", SharedMenu_ShouldOpenAsADropdown));

        void SharedMenuClass_ShouldBeStyledInAGlobalStylesheet()
        {
            var faults = new List<string>();
            string[] table =
            [
                ("vm-more"),
                ("vm-more-backdrop"),
                ("vm-more-menu"),
                ("vm-more-item"),
                ("inv-act"),
                ("inv-act-bar"),
                ("inv-act-dots"),
                ("inv-console"),
            ];

            var css = string.Concat(Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css"), "*.css").Select(File.ReadAllText));

            foreach (var cssClass in table)
            {
                if (!Regex.IsMatch(css, $@"(^|[\s,}}])\.{Regex.Escape(cssClass)}\s*\{{", RegexOptions.Multiline))
                    faults.Add($".{cssClass} doit rester dans wwwroot/css (proxmox.css), pas dans le .razor.css d'une page.");
            }

            Assert.That(faults, Is.Empty, string.Join("\n", faults));
        }

        void SharedMenu_ShouldOpenAsADropdown() =>
            Assert.That(MenuRule().Match(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css"))).Value,
                Does.Contain("position: absolute"));
    }

    [GeneratedRegex(@"\.vm-more-menu\s*\{[^}]*\}")]
    private static partial Regex MenuRule();
}
