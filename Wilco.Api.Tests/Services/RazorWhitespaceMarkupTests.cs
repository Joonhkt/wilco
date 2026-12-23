using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Blazor removes whitespace alone at the start or end of a code block (@if, @foreach): "&lt;text&gt; @T(…)&lt;/text&gt;" loses its
///     space (ISO: "65 %· 35,2 Mo/s"). The space is written in a C# expression (@(" " + T(…))), never removed.
/// </summary>
[TestFixture]
public sealed partial class RazorWhitespaceMarkupTests
{
    [Test]
    public void Markup_WhenATextBlockStartsWithABlankBeforeCodeOrItsEnd_ShouldWriteTheBlankInACSharpExpression()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var fautes = Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => BlancMange().Matches(File.ReadAllText(f)).Select(m => Path.GetRelativePath(web, f) + " : " + m.Value))
            .ToList();

        Assert.That(fautes, Is.Empty, "blanc retiré au rendu : écrire @(\" \" + T(…)) ou @(\" \")");
    }

    [GeneratedRegex(@"<text>[ \t]+(?=@|</text>)")]
    private static partial Regex BlancMange();
}
