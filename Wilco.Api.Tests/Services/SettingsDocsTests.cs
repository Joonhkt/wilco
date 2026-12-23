using System.Globalization;
using Entities.Models;
using Entities.Settings;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     docs/parametres.md keeps the settings catalog up to date with the code: each setting has its line there (label, key, default,
///     bounds, description from the catalog), under the title of its group.
/// </summary>
[TestFixture]
public sealed class SettingsDocsTests
{
    // Every setting of the catalog has its line in docs/parametres.md (the "pending" list is empty).
    private static readonly HashSet<string> AwaitingHelp = new(StringComparer.Ordinal);

    private string[] _Lines = [];

    [OneTimeSetUp]
    public void ReadDocs()
    {
        for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "docs", "parametres.md");
            if (File.Exists(path) && File.Exists(Path.Combine(dir.FullName, "Wilco.slnx")))
            {
                _Lines = File.ReadAllLines(path);
                return;
            }
        }

        Assert.Fail("docs/parametres.md introuvable au-dessus du dossier des tests.");
    }

    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Parametres_ShouldNotDescribeASettingThatNoLongerExists", Parametres_ShouldNotDescribeASettingThatNoLongerExists),
            ("Parametres_ShouldDescribeEverySettingOfTheCatalogUnderItsGroup", Parametres_ShouldDescribeEverySettingOfTheCatalogUnderItsGroup));

        void Parametres_ShouldNotDescribeASettingThatNoLongerExists()
        {
            var keys = SettingsCatalog.All.Select(d => d.Key).ToHashSet(StringComparer.Ordinal);
            var stale = _Lines.Where(l => l.StartsWith("| ", StringComparison.Ordinal))
                .Select(l => l.Split(" | `", 2) is [_, var rest] ? rest[..Math.Max(0, rest.IndexOf('`', StringComparison.Ordinal))] : null)
                .Where(key => key is { Length: > 0 } && key.Contains('.', StringComparison.Ordinal) && !keys.Contains(key))
                .ToList();

            Assert.That(stale, Is.Empty, "docs/parametres.md : ligne d'un paramètre retiré du catalogue");
        }

        void Parametres_ShouldDescribeEverySettingOfTheCatalogUnderItsGroup()
        {
            var missing = SettingsCatalog.All.Where(d => !IsUnderItsGroup(d) && !AwaitingHelp.Contains(d.Key)).Select(d => $"{d.Key} → {Row(d)}").ToList();

            Assert.That(missing, Is.Empty,
                "docs/parametres.md, « Tous les paramètres » : une ligne par paramètre sous « ### <groupe> » (libellé, `clé`, défaut, bornes, description du catalogue)");
        }
    }

    private bool IsUnderItsGroup(SettingDefinition definition)
    {
        var index = Array.IndexOf(_Lines, Row(definition));
        if (index < 0)
            return false;
        var heading = _Lines.Take(index).LastOrDefault(l => l.StartsWith("### ", StringComparison.Ordinal));
        return heading == "### " + definition.Group;
    }

    /// <summary>Expected table line: "| label | `key` | default | bounds | description (restart required) | ".</summary>
    internal static string Row(SettingDefinition d) =>
        $"| {d.Label} | `{d.Key}` | {Default(d)} | {Bounds(d)} | {d.Description}{(d.RequiresRestart ? " **Redémarrage requis.**" : "")} |";

    private static string Default(SettingDefinition d) => d.Type switch
    {
        SettingType.Boolean => SettingRules.AsBoolean(d.Default) ? "Activé" : "Désactivé",
        SettingType.Choice => d.Choices!.First(c => c.Value == d.Default).Label,
        SettingType.MultiChoice => string.Join(", ", SettingRules.MultiLabels(d.Choices, d.Default)),
        SettingType.Text => d.Default.Length == 0 ? "(vide)" : $"`{d.Default}`",
        _ => WithUnit(d.Default, d.Unit)
    };

    private static string Bounds(SettingDefinition d) => d.Type switch
    {
        SettingType.Integer or SettingType.Decimal => (d.Min, d.Max) switch
        {
            ({ } min, { } max) => $"{Number(min)} à {Number(max)}",
            ({ } min, null) => $"{Number(min)} au moins",
            (null, { } max) => $"{Number(max)} au plus",
            _ => "—"
        },
        SettingType.Text => $"{Number(d.Max ?? SettingRules.DefaultTextMax)} caractères au plus",
        _ => "—"
    };

    private static string WithUnit(string value, string? unit) => string.IsNullOrEmpty(unit) ? value : $"{value} {unit}";

    private static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
