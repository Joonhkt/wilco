using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     A single rounding per theme: no hard-coded <c>border-radius</c> in the interface style sheets, everything goes through the
///     <c>--radius-N</c> / <c>--radius-pill</c> variables of proxmox.css (derived from <c>--radius</c>, set by the theme). Still allowed:
///     0, 50% (circle), inherit, strokes of 1 to 3 px and decorative shapes of 100 px and more.
/// </summary>
[TestFixture]
public sealed partial class RadiusRatchetTests
{
    [Test]
    public void AllRules()
    {
        Scenarios.Run(
            ("Css_WhenAnyBorderRadius_ShouldUseTheThemeRadiusVariables", Css_WhenAnyBorderRadius_ShouldUseTheThemeRadiusVariables),
            ("Css_WhenARadiusVariableIsUsed_ShouldBeDefinedInProxmoxCss", Css_WhenARadiusVariableIsUsed_ShouldBeDefinedInProxmoxCss),
            ("Css_WhenASwitchTrackOrKnob_ShouldFollowTheThemeRadius", Css_WhenASwitchTrackOrKnob_ShouldFollowTheThemeRadius));

        void Css_WhenAnyBorderRadius_ShouldUseTheThemeRadiusVariables()
        {
            var offenders = new List<string>();
            foreach (var file in StyleSheets())
            {
                var css = CommentRegex().Replace(File.ReadAllText(file), "");
                foreach (Match declaration in RadiusRegex().Matches(css))
                {
                    var value = VarRegex().Replace(declaration.Groups[1].Value, "");
                    foreach (Match number in LengthRegex().Matches(value))
                    {
                        var px = double.Parse(number.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * (number.Groups[2].Value == "px" ? 1 : 16);
                        if (px is >= 4 and < 100)
                            offenders.Add($"{Path.GetRelativePath(RepositoryRoot(), file)} : {declaration.Value.Trim()}");
                    }
                }
            }

            Assert.That(offenders, Is.Empty, "arrondi en dur : utiliser var(--radius-N) ou var(--radius-pill)");
        }

        void Css_WhenARadiusVariableIsUsed_ShouldBeDefinedInProxmoxCss()
        {
            var all = string.Concat(StyleSheets().Select(File.ReadAllText));
            var defined = DefinitionRegex().Matches(ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "wwwroot", "css", "proxmox.css")))
                .Select(m => m.Groups[1].Value).ToHashSet();
            var missing = UsedRegex().Matches(all).Select(m => m.Groups[1].Value).Where(v => !defined.Contains(v)).Distinct().Order().ToList();

            Assert.That(missing, Is.Empty, "--radius-N utilisé sans être défini dans proxmox.css");
        }
    }

    // Switches, back and expand buttons: they follow the theme's rounding (square in the wilco skin, which has no roundness).
    private static void Css_WhenASwitchTrackOrKnob_ShouldFollowTheThemeRadius()
    {
        var offenders = new List<string>();
        foreach (var file in StyleSheets())
        {
            var css = CommentRegex().Replace(File.ReadAllText(file), "");
            foreach (Match rule in RuleRegex().Matches(css))
            {
                if (!SwitchSelectorRegex().IsMatch(rule.Groups[1].Value))
                    continue;
                foreach (Match declaration in RadiusRegex().Matches(rule.Groups[2].Value))
                    if (RoundRegex().IsMatch(declaration.Groups[1].Value))
                        offenders.Add($"{Path.GetRelativePath(RepositoryRoot(), file)} : {rule.Groups[1].Value.Trim()} {{ {declaration.Value.Trim()} }}");
            }
        }

        Assert.That(offenders, Is.Empty, "interrupteur ou bouton retour rond en dur : prendre une variable --radius-* (carrés avec l'arrondi 0 d'un thème)");
    }

    private static IEnumerable<string> StyleSheets()
    {
        var web = Path.Combine(RepositoryRoot(), "Wilco.Web");
        return Directory.EnumerateFiles(web, "*.css", SearchOption.AllDirectories).Where(f =>
        {
            var relative = Path.GetRelativePath(web, f).Replace('\\', '/');
            return !relative.StartsWith("obj/", StringComparison.Ordinal) && !relative.StartsWith("bin/", StringComparison.Ordinal)
                   && !relative.StartsWith("wwwroot/lib/", StringComparison.Ordinal);
        });
    }

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"border(?:-(?:top|bottom)-(?:left|right))?-radius\s*:\s*([^;}\n]+)")]
    private static partial Regex RadiusRegex();

    [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}")]
    private static partial Regex RuleRegex();

    [GeneratedRegex(@"-switch(?:-knob|-thumb|-track)?(?![\w-])|\.(?:pac|itile)-knob|\.form-switch|\.sheet-back(?![\w-])|\.vm-embed-expand(?![\w-])")]
    private static partial Regex SwitchSelectorRegex();

    [GeneratedRegex(@"(?:^|\s)(?:50%|9{3,}px|100px)")]
    private static partial Regex RoundRegex();

    [GeneratedRegex(@"var\([^)]*\)")]
    private static partial Regex VarRegex();

    [GeneratedRegex(@"(?<![\w.#-])(\d+(?:\.\d+)?)(px|rem)\b")]
    private static partial Regex LengthRegex();

    [GeneratedRegex(@"(--radius-\d+)\s*:")]
    private static partial Regex DefinitionRegex();

    [GeneratedRegex(@"var\((--radius-\d+)\)")]
    private static partial Regex UsedRegex();
}
