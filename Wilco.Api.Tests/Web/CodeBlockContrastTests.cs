using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     A <c>&lt;pre&gt;</c> block keeps the colour of <c>theme.css</c> (<c>--code-text</c>, light, meant for the
///     dark background <c>--code-bg</c>); a stylesheet that gives it another background must also give it its colour, otherwise the text is
///     unreadable in light mode (Ceph network commands at 1.1:1).
/// </summary>
[TestFixture]
public sealed partial class CodeBlockContrastTests
{
    [Test]
    public void PreBlocks_WhenTheirSheetChangesTheBackground_ShouldAlsoSetTheTextColor()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var faults = new List<string>();
        foreach (var razor in Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories))
        {
            var sheet = razor + ".css";
            if (!File.Exists(sheet))
                continue;
            var css = File.ReadAllText(sheet);
            foreach (var cls in PreClass().Matches(File.ReadAllText(razor)).SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
            {
                var blocks = Regex.Matches(css, $@"\.{Regex.Escape(cls)}(?<child>\s+code)?\s*\{{(?<body>[^}}]*)\}}").ToList();
                var own = blocks.Where(b => !b.Groups["child"].Success).Select(b => b.Groups["body"].Value).ToList();
                if (!own.Any(b => b.Contains("background", StringComparison.Ordinal) && !b.Contains("--code-bg", StringComparison.Ordinal)))
                    continue;
                if (!blocks.Any(b => TextColor().IsMatch(b.Groups["body"].Value)))
                    faults.Add($"{Path.GetRelativePath(web, sheet)} .{cls}");
            }
        }

        Assert.That(faults, Is.Empty);
    }

    [GeneratedRegex("<pre class=\"([\\w\\- ]+)\"")]
    private static partial Regex PreClass();

    [GeneratedRegex(@"(^|[\s;{])color\s*:")]
    private static partial Regex TextColor();
}
