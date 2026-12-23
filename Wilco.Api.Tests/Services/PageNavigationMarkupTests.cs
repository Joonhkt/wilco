using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>Navigation: what is checked in the page sources.</summary>
[TestFixture]
public sealed partial class PageNavigationMarkupTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("RoutedPage_WhenItsAddressHasAParameter_ShouldReloadOnParameterChange", RoutedPage_WhenItsAddressHasAParameter_ShouldReloadOnParameterChange),
            ("PageTitle_WhenAPageSetsIt_ShouldComeFromAnExpression", PageTitle_WhenAPageSetsIt_ShouldComeFromAnExpression),
            ("JobPage_WhenAnotherJobOpens_ShouldForgetThePreviousArrivals", JobPage_WhenAnotherJobOpens_ShouldForgetThePreviousArrivals),
            ("ClientSheet_WhenAnotherClientOpens_ShouldForgetThePreviousChecks", ClientSheet_WhenAnotherClientOpens_ShouldForgetThePreviousChecks),
            ("NoAccess_WhenShown_ShouldTitleTheTab", NoAccess_WhenShown_ShouldTitleTheTab),
            ("NotFoundTitle_WhenEnglish_ShouldBeTranslated", NotFoundTitle_WhenEnglish_ShouldBeTranslated));

        // <summary>
        // Page with an address parameter ("/lab/environments/{Id}"): Blazor reuses it from one object to another (palette, link of a
        // notification); it therefore rereads the object in OnParametersSet, otherwise it shows the old one and its buttons act on the new one.
        // Separate windows (@layout: console, packages) never go from one object to another.
        // </summary>
        void RoutedPage_WhenItsAddressHasAParameter_ShouldReloadOnParameterChange()
        {
            var stale = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages"), "*.razor", SearchOption.AllDirectories)
                .Where(file => File.ReadAllText(file) is var text && RoutedParameterRegex().IsMatch(text) && !text.Contains("@layout ", StringComparison.Ordinal)
                               && !Component(file).Contains("OnParametersSet", StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .Order()
                .ToList();

            Assert.That(stale, Is.Empty, "Pages qui gardent l'objet précédent quand l'adresse change : " + string.Join(", ", stale));
        }

        // <summary>Tab title: never hard-coded text ("Page introuvable - wilco" stayed in French in English).</summary>
        void PageTitle_WhenAPageSetsIt_ShouldComeFromAnExpression()
        {
            var hardCoded = Directory.GetFiles(Path.Combine(RepositoryRoot(), "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
                .SelectMany(file => TitleRegex().Matches(File.ReadAllText(file)).Select(m => (File: Path.GetFileName(file), Title: m.Groups[1].Value.Trim())))
                .Where(t => !t.Title.StartsWith('@'))
                .Select(t => $"{t.File} : {t.Title}")
                .ToList();

            Assert.That(hardCoded, Is.Empty, "Titres d'onglet en dur : " + string.Join(" ; ", hardCoded));
        }

        // <summary>Page of an operation reused for another: the VMs that arrived in the previous relocation are no longer offered.</summary>
        void JobPage_WhenAnotherJobOpens_ShouldForgetThePreviousArrivals()
        {
            var page = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Jobs", "JobPage.razor"));
            var reload = page[page.IndexOf("OnParametersSetAsync()", StringComparison.Ordinal)..];
            Assert.That(reload[..reload.IndexOf("await LoadAsync();", StringComparison.Ordinal)], Does.Contain("_Arrived = [];"));
        }

        // <summary>Client page reused for another client: the checks and the follow-up of the previous one do not stay displayed.</summary>
        void ClientSheet_WhenAnotherClientOpens_ShouldForgetThePreviousChecks() =>
            Assert.That(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Clients", "ClientDetail.razor")),
                Does.Contain("if (_ShownCode is not null && _ShownCode != Code)").And.Contain("(_Detail, _Checks, _Relaunch,"));

        // <summary>Refused page (missing role): the tab says "Access denied", not just the application name.</summary>
        void NoAccess_WhenShown_ShouldTitleTheTab() =>
            Assert.That(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Layout", "NoAccess.razor")),
                Does.Contain("<PageTitle>@T(\"Accès refusé - {app}\")</PageTitle>"));

        void NotFoundTitle_WhenEnglish_ShouldBeTranslated() =>
            Assert.That(global::Entities.Localization.Text.English.GetValueOrDefault("Page introuvable - {app}"), Is.EqualTo("Page not found - {app}"));
    }

    [GeneratedRegex("@page \"[^\"]*\\{")]
    private static partial Regex RoutedParameterRegex();

    [GeneratedRegex("<PageTitle>(.*?)</PageTitle>", RegexOptions.Singleline)]
    private static partial Regex TitleRegex();
}
