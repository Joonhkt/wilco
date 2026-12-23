using System.Text.RegularExpressions;
using Entities.Localization;

namespace Wilco.Api.Tests.Entities;

/// <summary>Choice lists, home page pills and export headers: no fixed text stays in French in the English interface.</summary>
public sealed partial class EnglishCoverageTests
{
    // Words identical in both languages: no dictionary entry.
    private static readonly string[] _SameInEnglish = ["VNet", "Module"];

    [GeneratedRegex(@"<(?:MultiSelect|SingleSelect)\b")]
    private static partial Regex SelectOpening();

    [GeneratedRegex(@"\b(?:Label|AllLabel|Placeholder|AriaLabel)=""([^""@][^""]*)""")]
    private static partial Regex FixedSelectText();

    // <summary>
    // A fixed text given to a choice list (Label, AllLabel, Placeholder, AriaLabel written without @T) is translated by the component: it must
    // therefore have its English translation, except for a word identical in both languages.
    // </summary>
    [Test]
    public void SelectLabels_ShouldBeTranslatedInEnglish()
    {
        var english = Text.English;
        var missing = new List<string>();
        foreach (var file in Files(RepositoryRoot(), "Wilco.Web", "*.razor"))
        {
            var markup = File.ReadAllText(file);
            foreach (var opening in SelectOpening().Matches(markup).Select(m => m.Index + m.Length))
            {
                var tag = TagFrom(markup, opening);
                foreach (var literal in FixedSelectText().Matches(tag).Select(m => m.Groups[1].Value))
                {
                    if (!english.ContainsKey(literal) && !_SameInEnglish.Contains(literal))
                        missing.Add($"{Path.GetRelativePath(RepositoryRoot(), file)} : {literal}");
                }
            }
        }

        Assert.That(missing, Is.Empty);
    }

    /// <summary>Attributes of a tag opened at <paramref name="from" />: up to the "&gt;" that is neither inside quotes nor a "=&gt;" arrow.</summary>
    private static string TagFrom(string markup, int from)
    {
        var quote = '\0';
        var i = from;
        for (; i < markup.Length; i++)
        {
            var c = markup[i];
            if (quote != '\0')
                quote = c == quote ? '\0' : quote;
            else if (c is '"' or '\'')
                quote = c;
            else if (c == '>' && markup[i - 1] != '=')
                break;
        }

        return markup[from..Math.Min(i, markup.Length)];
    }

    [GeneratedRegex(@"\b(?:Label|AllLabel|Placeholder|AriaLabel)=""@T\(""([^""]+)""\)""")]
    private static partial Regex TranslatedSelectText();

    // <summary>
    // The list components translate Label, AllLabel, Placeholder and AriaLabel: a page that already passes @T("x") would get them translated twice,
    // and the translation of the translation may be a different one ("Sens" → "Direction" → "Management"). The French text is passed as is.
    // </summary>
    [Test]
    public void SelectLabels_WhenAlreadyTranslatedByThePage_ShouldNotBeTranslatedAgain()
    {
        var english = Text.English;
        var doubled = new List<string>();
        foreach (var file in Files(RepositoryRoot(), "Wilco.Web", "*.razor"))
        {
            var markup = File.ReadAllText(file);
            foreach (var opening in SelectOpening().Matches(markup).Select(m => m.Index + m.Length))
            {
                foreach (var literal in TranslatedSelectText().Matches(TagFrom(markup, opening)).Select(m => m.Groups[1].Value))
                {
                    var once = english.TryGetValue(literal, out var first) ? first : Text.WithoutContext(literal);
                    if (english.TryGetValue(once, out var twice) && twice != once)
                        doubled.Add($"{Path.GetRelativePath(RepositoryRoot(), file)} : {literal} → {once} → {twice}");
                }
            }
        }

        Assert.That(doubled, Is.Empty);
    }

    [Test]
    public void SelectComponents_ShouldTranslateWhatThePagesGive()
    {
        var multi = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Select", "MultiSelect.razor"));
        var single = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Shared", "Components", "Select", "SingleSelect.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(multi, Does.Contain("T(Label)").And.Contain("T(AllLabel)").And.Contain("T(AriaLabel)"));
            Assert.That(single, Does.Contain("Translated(Placeholder)").And.Contain("Translated(Label)").And.Contain("T(AriaLabel)"));
        });
    }

    [Test]
    public void English_PbsSearchKinds_ShouldAllHaveATranslation()
    {
        var kinds = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Api", "Services", "PbsService.Operations.cs"));
        var used = Regex.Matches(kinds, "Kind = T\\(\"([^\"]+)\"\\)").Select(m => m.Groups[1].Value).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(used, Is.Not.Empty);
            Assert.That(used.Where(k => !Text.English.ContainsKey(k)), Is.Empty, "genre de résultat de la palette sans traduction");
        });
    }

    [Test]
    public void Export_WhenAHeaderIsAFixedFrenchText_ShouldPassThroughT()
    {
        var report = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Reports", "ReseauReport.razor"));
        var templates = File.ReadAllText(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages", "Tools", "AppTemplatesPage.razor"));

        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Not.Contain("new(\"Port UniFi\""), "en-tête CSV traduit");
            Assert.That(templates, Does.Not.Contain(" Kio"), "taille de fichier par DisplayFormat.Bytes");
        });
    }
}
