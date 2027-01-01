using System.Text.RegularExpressions;

using Wilco.Api.Tests.FakePve;

namespace Wilco.Api.Tests.Web;

/// <summary>
///     Two neighbours (same parent) with the same @key break the page at the first change: "More than one sibling … has the same key value".
///     Every .razor file is read; the only neighbours that may share a key are never shown together.
/// </summary>
[TestFixture]
public sealed partial class RazorSiblingKeysTests
{
    private static readonly HashSet<string> _Void = ["input", "br", "img", "hr", "link", "meta", "col", "source", "area", "base", "embed", "track", "wbr"];

    /// <summary>Never on the page at the same time: branches of one if or switch, or two lists that share no element.</summary>
    private static readonly string[] _Exclusive =
    [
        "IntegrationAssistant.razor: key (ConnectorAssistant, NotificationAssistant)",
        "PbsDetail.razor: o.Server.Id (PbsJobsTab, PbsDatastoresTab)",
        "BulkJobProgress.razor: step.Index (div, div)"
    ];

    [Test]
    public void Key_WhenTwoNeighboursShareIt_ShouldBeRefused()
    {
        var files = Directory.EnumerateFiles(DemoCompose.Root, "*.razor", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "obj" or "bin")).ToList();
        var found = files.SelectMany(f => Shared(File.ReadAllText(f)).Select(s => $"{Path.GetFileName(f)}: {s}")).Order().ToList();

        Assert.Multiple(() =>
        {
            Assert.That(files, Has.Count.GreaterThan(300));
            Assert.That(found, Is.EquivalentTo(_Exclusive));
        });
    }

    [TestCase("<div @key=\"A\"></div>\n@if (x)\n{\n    <Tab @key=\"@A\" Text=\"@(x > 1 ? \"<b>\" : \"\")\"/>\n}", 1)]
    [TestCase("<section>\n    <div @key=\"(A, B)\"><br></div>\n    <p @key=\"@((A, B))\"></p>\n</section>", 1)]
    [TestCase("<div @key=\"A\"></div>\n<section><Tab @key=\"A\"/></section>", 0)]
    [TestCase("<div @key=\"A\"></div>\n<Tab @key=\"B\"/>\n@* <Tab @key=\"A\"/> *@", 0)]
    [TestCase("<div @key=\"A\"></div>\n@code {\n    RenderFragment F => @<div @key=\"A\"></div>;\n}", 0)]
    public void Shared_WhenReadingAPage_ShouldOnlySeeNeighbours(string page, int expected) => Assert.That(Shared(page).Count(), Is.EqualTo(expected));

    /// <summary>Keys written on several elements of the same parent.</summary>
    private static IEnumerable<string> Shared(string page)
    {
        var text = Comments().Replace(page.ReplaceLineEndings("\n"), "");
        if (Code().Match(text) is { Success: true } code)
            text = text[..code.Index];
        var parents = new List<(int Id, string Name)> { (-1, "") };
        var keys = new List<(int Parent, string Name, string Key)>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '<')
                continue;
            if (Closing().Match(text, i) is { Success: true } closing)
            {
                var at = parents.FindLastIndex(p => p.Name == closing.Groups[1].Value);
                if (at > 0)
                    parents.RemoveRange(at, parents.Count - at);
            }
            else if (Opening().Match(text, i) is { Success: true } opening && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                var (name, end) = (opening.Groups[1].Value, TagEnd(text, i + opening.Length));
                var tag = text[i..end];
                if (Key().Match(tag) is { Success: true } key)
                    keys.Add((parents[^1].Id, name, Expression(key.Groups[1].Value)));
                if (!tag.EndsWith("/>", StringComparison.Ordinal) && !_Void.Contains(name))
                    parents.Add((i, name));
                i = end - 1;
            }
        }

        return keys.GroupBy(k => (k.Parent, k.Key)).Where(g => g.Count() > 1).Select(g => $"{g.Key.Key} ({string.Join(", ", g.Select(k => k.Name))})");
    }

    /// <summary>End of the opening tag: a ">" inside an attribute, or inside the C# of an attribute, does not close it.</summary>
    private static int TagEnd(string text, int at)
    {
        var (quote, depth) = ('\0', 0);
        for (; at < text.Length; at++)
        {
            var c = text[at];
            if (quote == '\0')
            {
                if (c == '>')
                    return at + 1;
                if (c is '"' or '\'')
                    (quote, depth) = (c, 0);
            }
            else if (c == '(')
                depth++;
            else if (c == ')')
                depth--;
            else if (c == quote && depth <= 0)
                quote = '\0';
        }

        return text.Length;
    }

    private static string Expression(string key)
    {
        var text = key.TrimStart('@').Trim();
        while (Wrapped().Match(text) is { Success: true } wrapped)
            text = wrapped.Groups[1].Value.Trim();
        return text;
    }

    [GeneratedRegex(@"@\*.*?\*@|<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comments();

    [GeneratedRegex(@"^@code\b", RegexOptions.Multiline)]
    private static partial Regex Code();

    [GeneratedRegex(@"\G</([A-Za-z][\w.:-]*)\s*>")]
    private static partial Regex Closing();

    [GeneratedRegex(@"\G<([A-Za-z][\w.:-]*)(?=[\s/>])")]
    private static partial Regex Opening();

    [GeneratedRegex(@"\s@key=""((?:[^""(]|\((?>[^()]+|(?<open>\()|(?<-open>\)))*(?(open)(?!))\))*)""")]
    private static partial Regex Key();

    // One pair of brackets around the whole expression, without a bracket that closes before the end.
    [GeneratedRegex(@"^\(((?>[^()]+|(?<open>\()|(?<-open>\)))*(?(open)(?!)))\)$")]
    private static partial Regex Wrapped();
}
