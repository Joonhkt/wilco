using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Front-end style sheets: the component sheets (<c>.razor.css</c>) are concatenated into a single file. A merge
///     leftover (">>>" left at the bottom of the VM page) or an extra brace there cancels the first rule of the next sheet:
///     the Inventory had lost the spacing of its blocks.
/// </summary>
[TestFixture]
public sealed partial class StylesheetSyntaxTests
{
    [Test]
    public void Stylesheets_WhenBundled_ShouldHoldNoMergeLeftoverNorUnbalancedBrace()
    {
        var problems = new List<string>();
        foreach (var file in Stylesheets())
        {
            var css = CommentRule().Replace(File.ReadAllText(file), "");
            var name = Path.GetRelativePath(RepositoryRoot(), file);
            if (LeftoverRule().IsMatch(css))
                problems.Add($"{name} : reste de fusion");
            if (css.Count(c => c == '{') != css.Count(c => c == '}'))
                problems.Add($"{name} : accolades déséquilibrées");
        }

        Assert.That(problems, Is.Empty);
    }

    private static IEnumerable<string> Stylesheets()
    {
        var front = Path.Combine(RepositoryRoot(), "Wilco.Web");
        return Directory.EnumerateFiles(front, "*.css", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}lib{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CommentRule();

    [GeneratedRegex(@"^\s*(<{3,}|={7}|>{3,})", RegexOptions.Multiline)]
    private static partial Regex LeftoverRule();
}
