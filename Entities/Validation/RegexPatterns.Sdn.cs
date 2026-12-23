using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Name of an SDN zone or VNet (Proxmox rule): lowercase and digits, a leading letter, 2 to 8 characters.</summary>
    [GeneratedRegex("^[a-z][a-z0-9]{0,6}[a-z0-9]\\z")]
    internal static partial Regex SdnName();

    /// <summary>Bridge of a node (vmbr0, vmbr1.20…): Linux interface name, 15 characters at most.</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.-]{0,14}\\z")]
    internal static partial Regex SdnBridge();

    /// <summary>Alias of a VNet (Proxmox rule): letters, digits, spaces, "( ) - _ ."; never a line break.</summary>
    [GeneratedRegex(@"^[\w ().-]{0,256}\z")]
    internal static partial Regex SdnAlias();
}
