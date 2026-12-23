using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Name of a kernel CPU governor (performance, schedutil, powersave…): it is passed as an argument of the maintenance script.</summary>
    [GeneratedRegex("^[a-z][a-z0-9_]{0,31}\\z")]
    internal static partial Regex GovernorName();
}
