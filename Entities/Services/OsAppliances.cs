using System.Globalization;
using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>A system recognized outside os-release: end-of-support product, name shown, version shown and branch.</summary>
public sealed record OsAppliance(string Product, string Name, string Version, string Cycle);

/// <summary>
///     pfSense, OPNsense, TrueNAS SCALE and TrueNAS CORE recognized from what the QEMU agent says about the system (get-osinfo: name,
///     version, FreeBSD or Linux kernel): "pfSense 2.7", "OPNsense 24.7", "TrueNAS SCALE 24.10", "TrueNAS CORE 13.0". Pure core,
///     tested. End-of-support dates are never here: OPNsense and TrueNAS SCALE come from endoflife.date, pfSense and TrueNAS CORE
///     from the local table (<see cref="OsSupportTable" />).
/// </summary>
public static partial class OsAppliances
{
    // Numbers of nine digits at most: a longer one, written by the VM, is not a version.
    [GeneratedRegex(@"RELENG_(?<a>\d{1,9})_(?<b>\d{1,9})(?!\d)|pfSense(?:\s+(?:CE|Plus))?[\s-]+v?(?<c>\d{1,9})\.(?<d>\d{1,9})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PfSenseVersion();

    [GeneratedRegex(@"OPNsense[\s-]+v?(?<a>\d{1,9})\.(?<b>\d{1,9})(?!\d)|stable/(?<c>\d{1,9})\.(?<d>\d{1,9})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpnSenseVersion();

    [GeneratedRegex(@"TrueNAS[\s-]+(?:SCALE[\s-]+)?v?(?<a>\d{1,9})\.(?<b>\d{1,9})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScaleVersion();

    [GeneratedRegex(@"TrueNAS[\s-]+(?:CORE[\s-]+)?v?(?<a>\d{1,9})\.(?<b>\d{1,9})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CoreVersion();

    /// <summary>The system according to the agent's texts (name, full name, kernel); null: it is none of these four, or its version is not read.</summary>
    public static OsAppliance? Detect(params string?[] texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var text = string.Join(' ', texts.Where(t => !string.IsNullOrWhiteSpace(t)));
        if (text.Length == 0)
            return null;
        if (text.Contains("OPNsense", StringComparison.OrdinalIgnoreCase))
            return Make(OpnSenseVersion().Match(text), "opnsense", "OPNsense");
        if (text.Contains("pfSense", StringComparison.OrdinalIgnoreCase) || text.Contains("RELENG_", StringComparison.Ordinal))
            return Make(PfSenseVersion().Match(text), "pfsense", "pfSense");
        if (!text.Contains("TrueNAS", StringComparison.OrdinalIgnoreCase))
            return null;
        // SCALE is a Linux (kernel "…+truenas"), CORE a FreeBSD; without the word SCALE, a version 22 or higher is SCALE, 13 or lower CORE.
        if (text.Contains("SCALE", StringComparison.OrdinalIgnoreCase) || text.Contains("Linux", StringComparison.OrdinalIgnoreCase))
            return Make(ScaleVersion().Match(text), "truenas", "TrueNAS SCALE");
        var unlabelled = CoreVersion().Match(text);
        return unlabelled.Success && int.Parse(unlabelled.Groups["a"].Value, CultureInfo.InvariantCulture) >= 22
            ? Make(unlabelled, "truenas", "TrueNAS SCALE")
            : Make(unlabelled, "truenas-core", "TrueNAS CORE");
    }

    private static OsAppliance? Make(Match match, string product, string name)
    {
        if (!match.Success)
            return null;
        string Group(string x, string y) => match.Groups[x].Success ? match.Groups[x].Value : match.Groups[y].Value;
        var major = Group("a", "c");
        var minor = Group("b", "d");
        var version = string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}");
        return new OsAppliance(product, name, version, version);
    }
}
