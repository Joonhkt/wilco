using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>SSH account of a firewall (Unix account: letters, digits, dot, hyphen, underscore).</summary>
    [GeneratedRegex("^[a-z_][a-z0-9._-]{0,31}\\z", RegexOptions.IgnoreCase)]
    internal static partial Regex SshUser();

    /// <summary>Site of a UniFi controller: its internal reference ("default", "k3x9lz2m") or its name.</summary>
    [GeneratedRegex(@"^[\p{L}0-9 ._-]{1,64}\z")]
    internal static partial Regex UnifiSite();
}
