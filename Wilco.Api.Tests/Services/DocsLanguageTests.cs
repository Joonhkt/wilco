using Entities.Constants;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Help in English: docs/en first, fallback to French, same sections and same links.</summary>
[TestFixture]
public sealed class DocsLanguageTests
{
    private static readonly string _Root = Path.Combine("srv", "docs");
    private static readonly string _English = Path.Combine(_Root, "en", "sante.md");
    private static readonly string _French = Path.Combine(_Root, "sante.md");

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parse_WhenEnglishTitles_ShouldFindTheSpacesAndCommonPages", Parse_WhenEnglishTitles_ShouldFindTheSpacesAndCommonPages),
            ("Parse_WhenEnglishGettingStarted_ShouldReadTheSteps", Parse_WhenEnglishGettingStarted_ShouldReadTheSteps),
            ("PathOf_WhenEnglishAndTranslated_ShouldReadTheEnglishPage", PathOf_WhenEnglishAndTranslated_ShouldReadTheEnglishPage),
            ("PathOf_WhenEnglishAndNotTranslated_ShouldFallBackToFrench", PathOf_WhenEnglishAndNotTranslated_ShouldFallBackToFrench),
            ("PathOf_WhenFrench_ShouldIgnoreTheEnglishPage", PathOf_WhenFrench_ShouldIgnoreTheEnglishPage),
            ("PathOf_WhenNoPage_ShouldBeNull", PathOf_WhenNoPage_ShouldBeNull),
            ("CacheKey_WhenLanguagesDiffer_ShouldDiffer", CacheKey_WhenLanguagesDiffer_ShouldDiffer),
            ("""Rewrite_WhenEnglishPageLinksTheParentFolder_ShouldServeTheSameAddress ("../images/sante.png", "/help/images/sante.png")""", () => Rewrite_WhenEnglishPageLinksTheParentFolder_ShouldServeTheSameAddress("../images/sante.png", "/help/images/sante.png")),
            ("""Rewrite_WhenEnglishPageLinksTheParentFolder_ShouldServeTheSameAddress ("../numeros.md#lire", "/help/numeros#lire")""", () => Rewrite_WhenEnglishPageLinksTheParentFolder_ShouldServeTheSameAddress("../numeros.md#lire", "/help/numeros#lire")),
            ("""Rewrite_WhenEnglishPageLinksTheParentFolder_ShouldServeTheSameAddress ("sante.md#seuils", "/help/sante#seuils")""", () => Rewrite_WhenEnglishPageLinksTheParentFolder_ShouldServeTheSameAddress("sante.md#seuils", "/help/sante#seuils")));

        void Parse_WhenEnglishTitles_ShouldFindTheSpacesAndCommonPages()
        {
            var sections = DocsSections.Parse("""
                ## Infrastructure
                - [Infrastructure](espace-infrastructure.md)
                ## Lab
                - [Lab](espace-labo.md)
                ## Clients
                - [Clients](espace-clients.md)
                ## Common
                - [Navigation](navigation.md)
                """);

            Assert.Multiple(() =>
            {
                Assert.That(DocsSections.HelpOf(sections, Spaces.Labo)?.Home, Is.EqualTo("espace-labo"));
                Assert.That(DocsSections.CommonOf(sections)?.Home, Is.EqualTo("navigation"));
            });
        }

        void Parse_WhenEnglishGettingStarted_ShouldReadTheSteps()
        {
            var steps = DocsStart.Parse("""
                ## Getting started

                1. **Find a VM** in the [inventory](inventaire.md).
                """);

            Assert.That(steps.Select(s => s.Slug), Is.EqualTo(new[] { "inventaire" }));
        }

        void PathOf_WhenEnglishAndTranslated_ShouldReadTheEnglishPage() =>
            Assert.That(DocsLanguage.PathOf(_Root, "sante.md", true, p => p == _English || p == _French), Is.EqualTo(_English));

        void PathOf_WhenEnglishAndNotTranslated_ShouldFallBackToFrench() =>
            Assert.That(DocsLanguage.PathOf(_Root, "sante.md", true, p => p == _French), Is.EqualTo(_French));

        void PathOf_WhenFrench_ShouldIgnoreTheEnglishPage() =>
            Assert.That(DocsLanguage.PathOf(_Root, "sante.md", false, p => p == _English || p == _French), Is.EqualTo(_French));

        void PathOf_WhenNoPage_ShouldBeNull() =>
            Assert.That(DocsLanguage.PathOf(_Root, "sante.md", true, _ => false), Is.Null);

        void CacheKey_WhenLanguagesDiffer_ShouldDiffer() =>
            Assert.That(DocsLanguage.CacheKey("sante", true), Is.Not.EqualTo(DocsLanguage.CacheKey("sante", false)));

        void Rewrite_WhenEnglishPageLinksTheParentFolder_ShouldServeTheSameAddress(string url, string expected) =>
            Assert.That(DocsLinks.Rewrite(url, "navigation"), Is.EqualTo(expected));
    }
}
