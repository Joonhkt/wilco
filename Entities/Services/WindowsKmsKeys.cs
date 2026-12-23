using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Microsoft's public KMS client setup keys (GVLK), as published on learn.microsoft.com
///     ("Key Management Services (KMS) client activation and product keys"). They are not secret and activate nothing on their own
///     (a KMS server is needed); they serve to choose the edition without input. The "Core" (no desktop) and "Desktop Experience"
///     editions share the same key.
/// </summary>
public static partial class WindowsKmsKeys
{
    // Editions of the assistant: 1 Standard without desktop, 2 Standard with desktop, 3 Datacenter without desktop, 4 Datacenter with desktop.
    private static readonly Dictionary<(string Year, bool Datacenter), string> _Keys = new()
    {
        [("2025", false)] = "TVRH6-WHNXV-R9WG3-9XRFY-MY832",
        [("2025", true)] = "D764K-2NDRG-47T6Q-P8T8W-YP6DF",
        [("2022", false)] = "VDYBN-27WPP-V4HQT-9VMD4-VMK7H",
        [("2022", true)] = "WX4NM-KYWYW-QJJR4-XV3QB-6VM33",
        [("2019", false)] = "N69G4-B89J2-4G8F4-WWYCC-J464C",
        [("2019", true)] = "WMDGN-G9PQG-XVVXX-R3X43-63DFG",
        [("2016", false)] = "WC2BQ-8NRM3-FDDYY-2BFGV-KHKQY",
        [("2016", true)] = "CB7KF-BWN84-R7R2Y-793K2-8XDDG"
    };

    /// <summary>Evaluation ISO (the file name carries "EVAL", not the storage name): Windows installs without a key.</summary>
    public static bool IsEvaluation(string iso) => FileName(iso).Contains("EVAL", StringComparison.OrdinalIgnoreCase);

    // The file name alone: "nas-srv2019:iso/…" gives neither its year, nor "srv", nor "EVAL" to the ISO name.
    private static string FileName(string iso) => iso[(iso.LastIndexOfAny(['/', ':']) + 1)..];

    /// <summary>Datacenter for editions 3 and 4, Standard otherwise.</summary>
    public static bool IsDatacenter(int edition) => edition is 3 or 4;

    /// <summary>Windows Server ISO ("Server", "WinSrv"): the KMS keys of this table are only valid for them.</summary>
    public static bool IsServer(string iso) => ServerRegex().IsMatch(iso);

    /// <summary>
    ///     Public KMS key of the chosen edition according to the year read in the name of a Server ISO; null if the ISO is not a Server ISO
    ///     (Windows 10 LTSC 2019…), if the year or the edition is unknown: a key of another edition blocks the installation on screen.
    /// </summary>
    public static string? For(string iso, int edition)
    {
        iso = FileName(iso);
        if (edition is < 1 or > 4 || !IsServer(iso) || YearRegex().Match(iso) is not { Success: true } year)
            return null;
        return _Keys.GetValueOrDefault((year.Value, IsDatacenter(edition)));
    }

    /// <summary>Key to write into the answer file: the typed one as is; otherwise nothing for an evaluation ISO, otherwise the public KMS key (null if unknown).</summary>
    public static string? Effective(string iso, int edition, string? typed) =>
        !string.IsNullOrWhiteSpace(typed) ? typed.Trim() : IsEvaluation(iso) ? null : For(iso, edition);

    // Year alone (not inside a build number or a date "220225").
    [GeneratedRegex(@"(?<!\d)20(16|19|22|25)(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"server|srv", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ServerRegex();
}
