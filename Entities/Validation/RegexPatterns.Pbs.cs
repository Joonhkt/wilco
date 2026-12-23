using System.Text.RegularExpressions;

namespace Entities.Validation;

internal static partial class RegexPatterns
{
    /// <summary>PBS datastore name, or namespace component (Proxmox "safe" identifier).</summary>
    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._-]{0,63}\\z")]
    internal static partial Regex PbsSafeId();

    /// <summary>Identifier of a backup group (VMID, host name).</summary>
    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._-]{0,127}\\z")]
    internal static partial Regex PbsBackupId();

    /// <summary>PBS schedule (calendar event: "daily", "sat 03:00", "*:0/30", "mon..fri 02:00").</summary>
    [GeneratedRegex("^[A-Za-z0-9 :,.*/~-]{1,128}\\z")]
    internal static partial Regex PbsSchedule();

    /// <summary>Identity of a remote: "utilisateur@domaine" or its token "utilisateur@domaine!jeton".</summary>
    [GeneratedRegex("^[A-Za-z0-9._-]+@[A-Za-z0-9._-]+(![A-Za-z0-9._-]+)?\\z")]
    internal static partial Regex PbsAuthId();

    /// <summary>SHA-256 fingerprint of a certificate: 32 bytes in hexadecimal separated by ":".</summary>
    [GeneratedRegex("^([0-9A-Fa-f]{2}:){31}[0-9A-Fa-f]{2}\\z")]
    internal static partial Regex PbsFingerprint();

    /// <summary>Absolute path of a datastore folder: safe components separated by "/".</summary>
    [GeneratedRegex("^(/[A-Za-z0-9_][A-Za-z0-9._-]{0,63}){1,16}\\z")]
    internal static partial Regex PbsPath();

    /// <summary>PBS rate ("10 MiB", "10MiB", "1048576"): number and unit.</summary>
    [GeneratedRegex("^\\s*([0-9]+(?:\\.[0-9]+)?)\\s*([KMGT]i?B|B)?\\s*\\z", RegexOptions.IgnoreCase)]
    internal static partial Regex PbsRate();
}
