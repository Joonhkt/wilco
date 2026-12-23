using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     A <c>static readonly</c> field is computed once per process, in the language of the first user who opens the screen:
///     a translated list (T(…), Messages, label function) is frozen there for everyone until the restart.
/// </summary>
[TestFixture]
public sealed partial class StaticTranslatedListsTests
{
    /// <summary>Label functions without a language (times "08:00"): no translation to freeze.</summary>
    private static readonly string[] _Invariant = ["HourLabel("];

    [Test]
    public void StaticReadonly_WhenItHoldsTranslatedText_ShouldNotExist()
    {
        var web = Path.Combine(DemoCompose.Root, "Wilco.Web");
        var hits = Directory.EnumerateFiles(web, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => StaticReadonly().Matches(File.ReadAllText(f))
                .Select(m => m.Value)
                .Where(Translated)
                .Select(v => $"{Path.GetRelativePath(web, f)} : {v[..Math.Min(v.Length, 90)]}"))
            .ToList();

        Assert.That(hits, Is.Empty, "liste traduite figée dans la langue du premier utilisateur");
    }

    private static bool Translated(string statement)
    {
        if (statement.Contains("RenderFragment", StringComparison.Ordinal) || statement.Contains("PerLanguage<", StringComparison.Ordinal))
            return false;
        var cleaned = _Invariant.Aggregate(statement, (s, i) => s.Replace(i, "", StringComparison.Ordinal));
        return TranslatedCall().IsMatch(cleaned);
    }

    [GeneratedRegex(@"static readonly [^;]*;", RegexOptions.Singleline)]
    private static partial Regex StaticReadonly();

    [GeneratedRegex(@"\bT\(|\bMessages\.|\w+(Label|Text)\(")]
    private static partial Regex TranslatedCall();
}
