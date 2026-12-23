using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Guard of the numbers written in SVG and CSS: in French, a double rendered as is gives "48,95", which the browser
///     refuses (maximum line missing from the Activity curve, Sparkline). Heuristic on the sources: in the SVG geometry attributes and the
///     <c>style</c> of .razor files, a Razor expression that contains a double (declared double/float/decimal in the file, or a number with a
///     decimal point) must go through an invariant culture helper (<c>CssLength.Number</c>, <c>CssLength.Percent</c>, <c>F(…)</c>,
///     <c>string.Create(CultureInfo.InvariantCulture, …)</c>…).
///     A whole double constant (<c>const double Width = 200</c>) is written without decimals: allowed.
/// </summary>
[TestFixture]
public sealed partial class SvgCssNumberCultureTests
{
    // Intended exceptions: "file|expression" → reason.
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["Pages/EtatWilco/EtatWilcoPage.razor|w"] = "cadre d'une pièce : paramètre int w (le double w est celui d'une étiquette, rendu par F)",
        ["Pages/EtatWilco/EtatWilcoPage.razor|x + w - 14"] = "même cadre : int x, int w",
    };

    [Test]
    public void RazorAttributes_WhenRenderingDoubles_ShouldUseInvariantCulture()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        var found = new List<string>();
        var checkedCount = 0;
        foreach (var file in Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var razor = File.ReadAllText(file);
            var code = razor + "\n" + ComponentCode(file);
            var doubles = DoubleNames(code);
            var relative = Path.GetRelativePath(web, file).Replace('\\', '/');
            foreach (Match attribute in NumericAttribute().Matches(razor))
            {
                foreach (var expression in Expressions(razor, attribute.Index + attribute.Length))
                {
                    checkedCount++;
                    if (IsCultureSensitive(expression, doubles) && !Allowed.ContainsKey($"{relative}|{expression}"))
                        found.Add($"{relative} : {attribute.Groups[1].Value}=\"@{expression}\"");
                }
            }
        }

        Assert.That(checkedCount, Is.GreaterThan(400), "Attributs introuvables : la lecture des sources a changé.");
        Assert.That(found.Distinct().ToList(), Is.Empty,
            "Double écrit dans un attribut SVG/CSS en culture courante (virgule en français) : passer par CssLength.Number ou une aide invariante.");
    }

    [TestCase("peakY", true)]
    [TestCase("device.Depth * 1.1 + 0.6", true)]
    [TestCase("CssLength.Number(peakY)", false)]
    [TestCase("x + 14", false)]
    [TestCase("Width", false)]
    [TestCase("string.Create(CultureInfo.InvariantCulture, $\"{peakY:0.#}\")", false)]
    [TestCase("$\"M0 {peakY}\"", true)]
    [TestCase("$\"M0 {F(peakY)}\"", false)]
    public void IsCultureSensitive_WhenExpressionGiven_ShouldFlagRawDoubles(string expression, bool expected)
    {
        var doubles = DoubleNames("private double? PeakY => 1.5; @if (PeakY is { } peakY) {} private const double Width = 200; int x = 1;");

        Assert.That(IsCultureSensitive(expression, doubles), Is.EqualTo(expected));
    }

    /// <summary>True if the expression renders a double without invariant culture.</summary>
    private static bool IsCultureSensitive(string expression, IReadOnlySet<string> doubles)
    {
        var e = expression.Trim();
        if (e.Contains("Invariant", StringComparison.Ordinal) || e.StartsWith('"'))
            return false;

        // Interpolated string: each hole is judged on its own.
        if (e.StartsWith("$\"", StringComparison.Ordinal))
            return Holes().Matches(e).Any(h => IsCultureSensitive(h.Groups[1].Value.Split(':')[0], doubles));

        // Call to a helper (F(…), CssLength.Number(…), LoadChart.Line(…)…): renders a text; Math.* renders a number.
        var call = HelperCall().Match(e);
        if (call.Success && !call.Groups[1].Value.StartsWith("Math.", StringComparison.Ordinal))
            return false;

        var withoutStrings = StringLiteral().Replace(e, "");
        return DecimalLiteral().IsMatch(withoutStrings)
               || Identifier().Matches(withoutStrings).Any(m => doubles.Contains(m.Groups[1].Value));
    }

    /// <summary>Names declared double/float/decimal (except whole constants), plus those derived from them (<c>X is { } y</c>,
    /// <c>var y = … 1.5 …</c>).</summary>
    private static HashSet<string> DoubleNames(string code)
    {
        var integralConstants = IntegralConstant().Matches(code).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var names = DoubleDeclaration().Matches(code).Select(m => m.Groups[1].Value).Where(n => !integralConstants.Contains(n)).ToHashSet(StringComparer.Ordinal);
        foreach (Match m in PatternBinding().Matches(code))
        {
            if (names.Contains(m.Groups[1].Value))
                names.Add(m.Groups[2].Value);
        }

        foreach (Match m in VarDeclaration().Matches(code))
        {
            var value = m.Groups[2].Value;
            if (!value.Contains('"', StringComparison.Ordinal) && !value.Contains("ToString(", StringComparison.Ordinal) && !IntegralCast().IsMatch(value)
                && (value.TrimStart().StartsWith("Math.", StringComparison.Ordinal) || DecimalLiteral().IsMatch(value)))
                names.Add(m.Groups[1].Value);
        }

        return names;
    }

    /// <summary>Razor expressions of an attribute value (<c>@nom</c>, <c>@nom.membre</c>, <c>@Aide(…)</c>, <c>@(…)</c>), up to the closing
    /// quote.</summary>
    private static List<string> Expressions(string text, int start)
    {
        var found = new List<string>();
        for (var i = start; i < text.Length && text[i] != '"'; i++)
        {
            if (text[i] != '@' || i + 1 >= text.Length)
                continue;
            if (text[i + 1] == '(')
            {
                var end = Closing(text, i + 1);
                found.Add(text[(i + 2)..end]);
                i = end;
                continue;
            }

            var simple = SimpleExpression().Match(text, i + 1);
            if (!simple.Success || simple.Index != i + 1)
                continue;
            var length = simple.Length;
            if (i + 1 + length < text.Length && text[i + 1 + length] == '(')
                length = Closing(text, i + 1 + length) + 1 - (i + 1);
            found.Add(text.Substring(i + 1, length));
            i += length;
        }

        return found;
    }

    /// <summary>Index of the closing parenthesis matching that of <paramref name="open" />, skipping strings.</summary>
    private static int Closing(string text, int open)
    {
        var depth = 0;
        for (var k = open; k < text.Length; k++)
        {
            switch (text[k])
            {
                case '(':
                    depth++;
                    break;
                case ')' when --depth == 0:
                    return k;
                case '"':
                    for (k++; k < text.Length && text[k] != '"'; k++)
                    {
                        if (text[k] == '\\')
                            k++;
                    }

                    break;
            }
        }

        return text.Length - 1;
    }

    [GeneratedRegex("""\b(x|y|x1|y1|x2|y2|cx|cy|r|rx|ry|width|height|points|d|viewBox|transform|stroke-width|stroke-dasharray|stroke-dashoffset|offset|font-size|opacity|style)="(?=[^"]*@)""")]
    private static partial Regex NumericAttribute();

    [GeneratedRegex(@"[A-Za-z_][\w.]*(\[[^\]]*\])?(\.\w+)*")]
    private static partial Regex SimpleExpression();

    [GeneratedRegex(@"^([A-Za-z_][\w.]*)\s*\(")]
    private static partial Regex HelperCall();

    [GeneratedRegex(@"\{([^{}]+)\}")]
    private static partial Regex Holes();

    [GeneratedRegex(@"""[^""]*""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"(?<![\w.])\d*\.\d+(?![\w])|\b\d+(\.\d+)?[dDfFmM]\b")]
    private static partial Regex DecimalLiteral();

    [GeneratedRegex(@"(?<![\w.""])([A-Za-z_]\w*)(?![\w(])")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\b(?:double|float|decimal)\??\s+([A-Za-z_]\w*)\b(?!\s*\()")]
    private static partial Regex DoubleDeclaration();

    [GeneratedRegex(@"\bconst\s+(?:double|float|decimal)\s+([A-Za-z_]\w*)\s*=\s*\d+\s*;")]
    private static partial Regex IntegralConstant();

    [GeneratedRegex(@"^\s*\((int|long)\)")]
    private static partial Regex IntegralCast();

    [GeneratedRegex(@"\b(\w+)\s+is\s+\{\s*\}\s+(\w+)")]
    private static partial Regex PatternBinding();

    [GeneratedRegex(@"\bvar\s+([A-Za-z_]\w*)\s*=\s*([^;]+)")]
    private static partial Regex VarDeclaration();
}
