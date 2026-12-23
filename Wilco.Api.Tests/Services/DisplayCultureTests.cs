using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     English: dates and numbers displayed in the person's culture, never hard-coded in fr-FR; no French word in a
///     date format ("dd/MM 'à' HH:mm"). Allow list: the definition of languages and the processing of French words (sorting, search,
///     case of names), plus the CSV export, made for Excel in French.
/// </summary>
[TestFixture]
public sealed partial class DisplayCultureTests
{
    private static readonly string[] _FrenchAllowed =
    [
        "Entities/Localization/Languages.cs",
        "Entities/Services/CommandCatalog.cs",
        "Entities/Services/CsvExport.cs",
        "Entities/Services/LaboFleet.cs",
        "Entities/Services/PaletteCatalog.cs",
        "Entities/Services/PersonInitials.cs",
        "Entities/Services/PersonNames.cs"
    ];

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("DisplayFormat_WhenEnglish_ShouldUseEnglishSeparatorsAndUnits", DisplayFormat_WhenEnglish_ShouldUseEnglishSeparatorsAndUnits),
            ("English_WhenTranslated_ShouldKeepThePlaceholdersAndTheBold", English_WhenTranslated_ShouldKeepThePlaceholdersAndTheBold),
            ("DisplayCode_ShouldNeverHardcodeTheFrenchCulture", DisplayCode_ShouldNeverHardcodeTheFrenchCulture),
            ("DateFormats_ShouldNeverHoldAFrenchWord", DateFormats_ShouldNeverHoldAFrenchWord),
            ("DisplayCode_ShouldNeverBuildAPluralWithASuffix", DisplayCode_ShouldNeverBuildAPluralWithASuffix),
            ("RichText_WhenTextHasBoldMarkers_ShouldEscapeItAndBoldTheMarkedWords", RichText_WhenTextHasBoldMarkers_ShouldEscapeItAndBoldTheMarkedWords));

        void DisplayFormat_WhenEnglish_ShouldUseEnglishSeparatorsAndUnits()
        {
            var culture = CultureInfo.CurrentCulture;
            var ui = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Languages.EnglishCulture;
                Assert.Multiple(() =>
                {
                    Assert.That(DisplayFormat.Bytes(1536), Is.EqualTo("1.5 KB"));
                    Assert.That(DisplayFormat.Percent(0.283), Is.EqualTo("28.3%"));
                    Assert.That(DisplayFormat.Uptime(90_000), Is.EqualTo("1d 1h"));
                    Assert.That(DisplayFormat.Uptime(86_400), Is.EqualTo("1d"));
                    Assert.That(DisplayFormat.Uptime(7_200), Is.EqualTo("2h"));
                    Assert.That(DisplayFormat.Uptime(183_840), Is.EqualTo("2d 3h04"));
                    Assert.That(DisplayFormat.DayAt(new DateTimeOffset(2026, 10, 3, 14, 20, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 3)))),
                        Is.EqualTo("03/10 at 14:20"));
                    Assert.That(Words.N(0, "task", "tasks"), Is.EqualTo("0 tasks"));
                });
                CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Languages.FrenchCulture;
                Assert.Multiple(() =>
                {
                    Assert.That(DisplayFormat.Bytes(1536), Is.EqualTo("1,5 Ko"));
                    Assert.That(Words.N(0, "tâche", "tâches"), Is.EqualTo("0 tâche"));
                });
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
                CultureInfo.CurrentUICulture = ui;
            }
        }

        void English_WhenTranslated_ShouldKeepThePlaceholdersAndTheBold()
        {
            var broken = Text.English
                .Where(e => Placeholders(Text.WithoutContext(e.Key)) != Placeholders(e.Value)
                            || Text.WithoutContext(e.Key).Split("**").Length != e.Value.Split("**").Length)
                .Select(e => $"{e.Key} → {e.Value}").ToList();

            Assert.That(broken, Is.Empty, "traduction sans les mêmes valeurs {0} ou le même gras « **…** » que le français");
        }

        void DisplayCode_ShouldNeverHardcodeTheFrenchCulture()
        {
            var found = Lines().Where(l => l.Text.Contains("\"fr-FR\"", StringComparison.Ordinal) && !_FrenchAllowed.Contains(l.File))
                .Select(l => $"{l.File}:{l.Line} : {l.Text.Trim()}").ToList();

            Assert.That(found, Is.Empty, "culture française en dur : CultureInfo.CurrentCulture (langue de la personne)");
        }

        void DateFormats_ShouldNeverHoldAFrenchWord()
        {
            var found = Lines().Where(l => FrenchInFormat().IsMatch(l.Text)).Select(l => $"{l.File}:{l.Line} : {l.Text.Trim()}").ToList();

            Assert.That(found, Is.Empty, "mot français dans un format de date : T(\"{0:dd/MM} à {0:HH:mm}\", …) ou DisplayFormat.DayAt");
        }

        void DisplayCode_ShouldNeverBuildAPluralWithASuffix()
        {
            var found = Lines().Where(l => HandMadePlural().IsMatch(l.Text)).Select(l => $"{l.File}:{l.Line} : {l.Text.Trim()}").ToList();

            Assert.That(found, Is.Empty, "pluriel bricolé (« paquet{1} », « > 1 ? \"s\" : \"\" ») : Words.N(n, T(\"paquet\"), T(\"paquets\")), intraduisible sinon");
        }

        void RichText_WhenTextHasBoldMarkers_ShouldEscapeItAndBoldTheMarkedWords() =>
            Assert.That(RichText.Html("Pour **2 personnes** de plus : <b>"), Is.EqualTo("Pour <strong>2 personnes</strong> de plus : &lt;b&gt;"));
    }

    private static string Placeholders(string text) =>
        string.Join(",", PlaceholderIndex().Matches(text).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal));

    private static IEnumerable<(string File, int Line, string Text)> Lines()
    {
        var root = RepositoryRoot();
        return new[] { "Entities", "Wilco.Web", "Wilco.Api" }
            .SelectMany(project => Directory.GetFiles(Path.Combine(root, project), "*.*", SearchOption.AllDirectories))
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (Path.GetRelativePath(root, f).Replace('\\', '/'), i + 1, line)));
    }

    [GeneratedRegex(@"\{\d+")]
    private static partial Regex PlaceholderIndex();

    // Plural suffix stuck to the word: "> 1 ? "s" : "" ", "? "x" : "" ".
    [GeneratedRegex(@"\?\s*""(s|x|es)""\s*:\s*""""")]
    private static partial Regex HandMadePlural();

    // A date format (d, M, H, m) that carries a French word between apostrophes: 'à', 'le', 'du', 'au', 'h'.
    [GeneratedRegex(@"""[^""]*[dMHm][^""]*'(à|le|du|au|h)'[^""]*""")]
    private static partial Regex FrenchInFormat();
}
