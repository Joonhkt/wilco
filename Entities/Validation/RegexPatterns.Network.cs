using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Color of a VLAN: #RRGGBB.</summary>
    [GeneratedRegex("^#[0-9A-Fa-f]{6}\\z")]
    internal static partial Regex HexColor();
}
