using System.Text.RegularExpressions;

namespace Wilco.Api.Tests.Entities;

/// <summary>
///     PowerShell does not distinguish variable case: "$s=$null" erased "$S", the Windows Update session, and every update
///     ended with "Impossible d'appeler une méthode dans une expression Null". Two names never differ
///     only by case within the same script sent into a VM.
/// </summary>
[TestFixture]
public sealed partial class WindowsScriptVariablesTests
{
    private static readonly (string Name, string Script)[] Scripts =
    [
        (nameof(NodeScriptParts.WindowsPending), NodeScriptParts.WindowsPending),
        (nameof(NodeScriptParts.WindowsRun), NodeScriptParts.WindowsRun),
        (nameof(NodeScriptParts.WindowsLaunch), NodeScriptParts.WindowsLaunch),
        (nameof(NodeScriptParts.WindowsStatus), NodeScriptParts.WindowsStatus),
        (nameof(NodeScriptParts.WindowsHelpers), NodeScriptParts.WindowsHelpers)
    ];

    [Test]
    public void WindowsScripts_ShouldNeverUseTwoVariablesThatDifferOnlyByCase()
    {
        var clashes = Scripts.SelectMany(s => VariableRegex().Matches(s.Script).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)
                .GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                .Select(g => $"{s.Name} : {string.Join(" / ", g.Select(v => "$" + v))}"))
            .ToList();

        Assert.That(clashes, Is.Empty, "une variable PowerShell en écrase une autre de même nom à la casse près");
    }

    [GeneratedRegex(@"\$([A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex VariableRegex();
}
