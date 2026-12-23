using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>Uploaded or downloaded ISO file: letters, digits, dot, hyphen and underscore, .iso or .img extension.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,200}\.(?:iso|img)\z", RegexOptions.IgnoreCase)]
    internal static partial Regex IsoFileName();

    /// <summary>SHA-256 checksum: 64 hexadecimal characters.</summary>
    [GeneratedRegex(@"^[0-9a-f]{64}\z", RegexOptions.IgnoreCase)]
    internal static partial Regex IsoChecksum();

    /// <summary>Proxmox ISO volume ("local:iso/debian.iso"): storage, ":iso/", name without comma, semicolon, equals sign or slash.</summary>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9._-]{0,63}:iso/[^/\,;=\s][^/\,;=\p{Cc}]{0,250}\z")]
    internal static partial Regex IsoVolume();
}
