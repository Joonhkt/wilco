using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Interface: a Razor block stuck to a word ("Update@if (…) { … }") is read as an e-mail address and shows as is
///     on screen. The block goes on its own line, or after a tag.
/// </summary>
[TestFixture]
public sealed partial class RazorTextTests
{
    [Test]
    public void RazorMarkup_ShouldNeverGlueABlockToAWord()
    {
        var root = RepositoryRoot();
        var glued = Directory.GetFiles(Path.Combine(root, "Wilco.Web"), "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(l => Glued().IsMatch(l.Text))
            .Select(l => $"{Path.GetRelativePath(root, l.File)}:{l.Line} : {l.Text.Trim()}")
            .ToList();

        Assert.That(glued, Is.Empty, "bloc Razor collé à un mot : affiché en clair ; le mettre sur sa ligne");
    }

    [GeneratedRegex(@"[\p{L}\p{N}]@(if|foreach|for|switch|while)\s*\(")]
    private static partial Regex Glued();
}
