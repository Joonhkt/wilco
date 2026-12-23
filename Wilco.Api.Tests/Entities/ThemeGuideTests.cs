using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Models;
using Entities.Services;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     <c>themes/</c> folder: the themes as .zip files, importable as is, and the short guide used to have
///     an AI make a theme with few tokens. The guide does not lie: its tokens exist, its example passes the .zip check.
/// </summary>
[TestFixture]
public sealed partial class ThemeGuideTests
{
    private const long Max = 5 * 1024 * 1024;
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Guide_WhenTokensListed_ShouldOnlyNameKnownTokens", Guide_WhenTokensListed_ShouldOnlyNameKnownTokens),
            ("Guide_WhenExampleExtracted_ShouldPassTheZipCheck", Guide_WhenExampleExtracted_ShouldPassTheZipCheck),
            ("Guide_WhenMeasured_ShouldStayShortForAnAi", Guide_WhenMeasured_ShouldStayShortForAnAi));

        void Guide_WhenTokensListed_ShouldOnlyNameKnownTokens()
        {
            var table = string.Join('\n', Guide().Split('\n').Where(l => l.StartsWith("| ", StringComparison.Ordinal) && !l.StartsWith("| Role", StringComparison.Ordinal)));
            var named = TokenRegex().Matches(table).Select(m => m.Groups[1].Value).Where(t => t != "none").Distinct().ToList();
            var missing = ThemeTokens.All.Where(t => !named.Contains(t)).ToList();

            Assert.Multiple(() =>
            {
                Assert.That(named.Where(t => !ThemeTokens.All.Contains(t)), Is.Empty, "jeton du guide inconnu de ThemeTokens");
                // "warning…, danger…, info…": the background / text trio is said once.
                Assert.That(missing, Is.SubsetOf(new[] { "warning-bg", "warning-text", "danger-bg", "danger-text", "info-bg", "info-text" }), "jeton absent du guide");
            });
        }

        void Guide_WhenExampleExtracted_ShouldPassTheZipCheck()
        {
            var json = ExampleRegex().Match(Guide()).Groups[1].Value;
            var zip = ThemePackage.Zip(JsonSerializer.Deserialize<ThemeManifest>(json, _Json)!,
                new Dictionary<string, ThemeFileDto>());

            var reading = ThemePackage.Read(zip, Max);

            Assert.That(reading.Error, Is.Null, "l'exemple minimal du guide doit s'importer tel quel");
        }

        void Guide_WhenMeasured_ShouldStayShortForAnAi() =>
            Assert.That(Guide().Replace("\r", "", StringComparison.Ordinal).Length, Is.LessThan(6600), "guide court : il sert à économiser des jetons (6 000 avant les 19 jetons de style)");
    }

    private static string Guide() => ReadSource(Path.Combine(Folder(), "GUIDE-IA.md"));

    private static string Folder() => Path.Combine(RepositoryRoot(), "themes");

    [GeneratedRegex("```json\\s*(.*?)```", RegexOptions.Singleline)]
    private static partial Regex ExampleRegex();

    [GeneratedRegex("`([a-z][a-z0-9-]*)`")]
    private static partial Regex TokenRegex();
}
