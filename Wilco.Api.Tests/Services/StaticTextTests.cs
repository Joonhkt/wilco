using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Two-language interface: a static field of a component is computed only once, in the language of the first visitor.
///     A translated text (T, Messages, tool catalog) is never frozen in it: instance field or property (otherwise the Tool
///     and State filters of the Tasks page stayed in French in English).
/// </summary>
[TestFixture]
public sealed partial class StaticTextTests
{
    [Test]
    public void RazorComponents_ShouldNeverFreezeTranslatedTextInAStaticField()
    {
        var root = RepositoryRoot();
        var frozen = Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f =>
            {
                var source = File.ReadAllText(f);
                return StaticField().Matches(source)
                    .Where(m => Translated().IsMatch(m.Groups["init"].Value))
                    .Select(m => $"{Path.GetRelativePath(root, f)}:{source.AsSpan(0, m.Index).Count('\n') + 1}");
            })
            .ToList();

        Assert.That(frozen, Is.Empty, "texte traduit dans un champ statique : figé dans la langue du premier visiteur ; en faire un champ d'instance");
    }

    [GeneratedRegex(@"static\s+readonly\s+[\w<>\[\](),\s.?]+?\s+_\w+\s*=\s*(?<init>[^;]*);")]
    private static partial Regex StaticField();

    [GeneratedRegex(@"\bT\(|Messages\.|ToolCatalog\.|StateText\(")]
    private static partial Regex Translated();
}
