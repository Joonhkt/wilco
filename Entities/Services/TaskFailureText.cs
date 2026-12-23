using System.Globalization;
using System.Text.RegularExpressions;
using static Entities.Localization.Text;

namespace Entities.Services;

/// <summary>
///     Short cause, in French, of a failed task for the Tasks row (pure core, tested): "Interrompue", "Commande en échec
///     (code 100)", "VM verrouillée", "Délai dépassé", "Introuvable". An unknown or generic text ("job errors") gives "Échec":
///     the raw Proxmox output stays in the tooltip (<see cref="Tip" />).
/// </summary>
public static partial class TaskFailureText
{
    [GeneratedRegex(@"failed:\s*exit code\s+(?<code>\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExitCodePattern();

    [GeneratedRegex(@"\bno such\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NoSuchPattern();

    /// <summary>The short word displayed on the row: a known cause, otherwise "Failed".</summary>
    public static string Label(string? status)
    {
        var text = status?.Trim();
        if (string.IsNullOrEmpty(text))
            return T("Échec");
        if (text.Contains("received interrupt", StringComparison.OrdinalIgnoreCase))
            return T("Interrompue");
        if (ExitCodePattern().Match(text) is { Success: true } code)
            return string.Format(CultureInfo.CurrentCulture, T("Commande en échec (code {0})"), code.Groups["code"].Value);
        if (text.Contains("is locked", StringComparison.OrdinalIgnoreCase))
            return T("VM verrouillée");
        if (text.Contains("timeout", StringComparison.OrdinalIgnoreCase) || text.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            return T("Délai dépassé");
        if (NoSuchPattern().IsMatch(text))
            return T("Introuvable");
        return TaskDisplay.KnownCause(text) is { Length: > 0 } known ? char.ToUpper(known[0], CultureInfo.CurrentCulture) + known[1..] : T("Échec");
    }

    /// <summary>Tooltip: the date then the raw Proxmox output ("05/11 09:12 : command … failed").</summary>
    public static string Tip(string date, string? status)
    {
        ArgumentNullException.ThrowIfNull(date);
        var raw = status?.Trim();
        return string.IsNullOrEmpty(raw) ? date : $"{date} : {raw}";
    }
}
