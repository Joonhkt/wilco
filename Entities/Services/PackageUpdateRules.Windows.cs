using System.Globalization;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>A KB that did not install: its number, title, HRESULT code.</summary>
public sealed record WindowsUpdateFailure(string Kb, string Title, string HResult);

/// <summary>What "pkg-pending" additionally reads in a Windows VM: offered updates, winget, group policy, search error.</summary>
public sealed record WindowsPendingRead(IReadOnlyList<WindowsUpdateDto> Updates, bool? Winget, IReadOnlyList<WingetAppDto> WingetApps, string? Gpo, string? Error);

/// <summary>
///     Windows Update through the QEMU agent (Windows part): pure core, tested. Updates read by "pkg-pending" (categories by their
///     identifier, not their translated name), choice of each mode (drivers and upgrades excluded from "All" unless checked),
///     winget upgrade table, progress and failures KB by KB, known HRESULT codes, mode sent to the script.
/// </summary>
public static partial class PackageUpdateRules
{
    private static readonly HashSet<string> _Security = new(StringComparer.OrdinalIgnoreCase) { NodeSshRules.CategorySecurity, NodeSshRules.CategoryCritical };

    /// <summary>
    ///     Mode sent to the script for a Windows VM: "All" with drivers or upgrades checked becomes "plus" (all, and those), "Security
    ///     only" stays "security", "Only KB…" (from a vulnerability) becomes "pkg" with those KBs and them alone; the rest as on Linux.
    ///     <paramref name="include" />: the checked ones, or the KBs of the "one package" mode.
    /// </summary>
    public static (string Mode, IReadOnlyList<string> Extra) WindowsWire(PackageUpdateMode mode, IReadOnlyList<string> include)
    {
        ArgumentNullException.ThrowIfNull(include);
        var extra = include.Where(IsPackageName).Distinct(StringComparer.Ordinal).Take(NodeSshRules.PackagesMax).ToList();
        return mode switch
        {
            PackageUpdateMode.Security => ("security", []),
            PackageUpdateMode.Package => ("pkg", extra),
            _ when extra.Count > 0 => ("plus", extra),
            _ => ("all", [])
        };
    }

    /// <summary>
    ///     "Only KB…" on a Windows VM ("Install KB5126655", "Fix" of a vulnerability): KB numbers and nothing else; a Linux package name
    ///     ("openssl") is refused there, Windows Update does not know it.
    /// </summary>
    public static bool IsKbList(IReadOnlyList<string> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);
        return packages.Count > 0 && packages.All(p => KbRegex().IsMatch(p));
    }

    /// <summary>"pkg-update" argument of a Windows VM (mode from <see cref="WindowsWire" />, or "winget"); null if it would be refused.</summary>
    public static string? WindowsArgument(int vmId, string mode, string runId, IReadOnlyList<string> extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        if (vmId is < 100 or > 999_999_999 || !RunIdRegex().IsMatch(runId ?? "") || mode is not ("all" or "security" or "plus" or "pkg" or "winget")
            || (mode is "plus" or "pkg") != (extra.Count > 0) || extra.Count > NodeSshRules.PackagesMax || !extra.All(IsPackageName))
            return null;
        var argument = string.Create(CultureInfo.InvariantCulture, $"{vmId}:{mode}:{runId}");
        return extra.Count == 0 ? argument : $"{argument}:{string.Join(',', extra)}";
    }

    /// <summary>
    ///     Windows lines of a VM's "pkg-pending": "wu=id|KB|title|categories|MB|type|msrc", "wuerr=", "wugpo=", "winget=" and the "wg="
    ///     table; null if the VM has none (Linux).
    /// </summary>
    public static WindowsPendingRead? ParseWindows(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (!lines.Any(l => l.StartsWith("tool=windows", StringComparison.Ordinal)))
            return null;
        var updates = new List<WindowsUpdateDto>();
        bool? winget = null;
        string? gpo = null, error = null;
        var table = new List<string>();
        foreach (var line in lines)
        {
            if (line.StartsWith("wu=", StringComparison.Ordinal) && line[3..].Split('|') is { Length: >= 7 } f)
            {
                var categories = f[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var kind = f[5] == "2" || categories.Contains(NodeSshRules.CategoryDrivers, StringComparer.OrdinalIgnoreCase) ? WindowsUpdateKind.Driver
                    : categories.Contains(NodeSshRules.CategoryUpgrades, StringComparer.OrdinalIgnoreCase) ? WindowsUpdateKind.Upgrade
                    : WindowsUpdateKind.Normal;
                var texts = Languages.All.ToDictionary(l => l, l => LanguageScope.Render(l, () => CategoryLabel(categories, kind)), StringComparer.Ordinal);
                updates.Add(new WindowsUpdateDto
                {
                    Id = f[0], Kb = f[1].Length > 0 ? f[1] : null, Title = f[2], Category = texts[Languages.French], CategoryTexts = texts,
                    SizeMb = int.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) ? size : 0, Kind = kind,
                    Security = categories.Any(_Security.Contains)
                });
            }
            else if (line.StartsWith("wuerr=", StringComparison.Ordinal))
                error = line[6..].Trim();
            else if (line.StartsWith("wugpo=", StringComparison.Ordinal))
                gpo = line[6..].Trim();
            else if (line.StartsWith("winget=", StringComparison.Ordinal))
                winget = line[7..].Trim() == "1";
            else if (line.StartsWith("wg=", StringComparison.Ordinal))
                table.Add(line[3..]);
        }

        // A search refused by a policy (WU_E_WU_DISABLED) counts as the policy itself.
        if (error is "0x8024002E" && gpo is null)
            gpo = "DisableWindowsUpdateAccess";
        return new WindowsPendingRead(updates, winget, ParseWinget(table), gpo, error);
    }

    /// <summary>Readable category of an update, from the identifier of its categories (the Windows language does not matter).</summary>
    public static string CategoryLabel(IReadOnlyCollection<string> categories, WindowsUpdateKind kind)
    {
        ArgumentNullException.ThrowIfNull(categories);
        if (kind == WindowsUpdateKind.Driver)
            return Messages.Packages_Win_Driver;
        if (kind == WindowsUpdateKind.Upgrade)
            return Messages.Packages_Win_Upgrade;
        bool Has(string id) => categories.Contains(id, StringComparer.OrdinalIgnoreCase);
        return Has(NodeSshRules.CategorySecurity) ? Messages.Packages_Win_Security
            : Has(NodeSshRules.CategoryCritical) ? Messages.Packages_Win_Critical
            : Has("e0789628-ce08-4437-be74-2495b842f43b") ? Messages.Packages_Win_Definitions
            : Has("b4832bd8-e735-4761-8daf-37f882276dab") ? Messages.Packages_Win_Tools
            : Messages.Packages_Win_Update;
    }

    /// <summary>
    ///     Category of an update in the viewer's language: the reading runs in the background, with nobody behind it; so it writes the
    ///     category in each language (<see cref="WindowsUpdateDto.CategoryTexts" />), like the Health items.
    ///     An earlier reading, without these texts, keeps its category as is.
    /// </summary>
    public static string CategoryText(WindowsUpdateDto update)
    {
        ArgumentNullException.ThrowIfNull(update);
        return update.CategoryTexts?.GetValueOrDefault(HealthTexts.Current) ?? update.Category;
    }

    /// <summary>
    ///     "winget upgrade" table (header translated according to Windows): the name, the version, the available one, from the position
    ///     of the header columns (the line above the dashes); summary lines are ignored.
    /// </summary>
    public static IReadOnlyList<WingetAppDto> ParseWinget(IReadOnlyList<string> table)
    {
        ArgumentNullException.ThrowIfNull(table);
        var dashes = table.ToList().FindIndex(l => l.TrimStart().StartsWith("---", StringComparison.Ordinal));
        if (dashes < 1)
            return [];
        var header = table[dashes - 1];
        var starts = ColumnRegex().Matches(header).Select(m => m.Index).ToList();
        if (starts.Count < 4)
            return [];
        var apps = new List<WingetAppDto>();
        foreach (var line in table.Skip(dashes + 1))
        {
            if (line.Length < starts[3] || line.Trim().Length == 0 || !char.IsLetterOrDigit(line.TrimStart().FirstOrDefault()))
                continue;
            string Cell(int i) => line[Math.Min(starts[i], line.Length)..Math.Min(i + 1 < starts.Count ? starts[i + 1] : line.Length, line.Length)].Trim();
            var name = Cell(0);
            var from = Cell(2);
            var to = Cell(3);
            if (name.Length > 0 && to.Length > 0 && char.IsDigit(to[0]))
                apps.Add(new WingetAppDto(name, from, to));
        }

        return apps;
    }

    /// <summary>
    ///     Updates a mode installs: "All" without drivers or upgrades (unless checked), "Security only" the Security and Critical
    ///     categories, "Only KB…" the named ones only (<paramref name="include" />).
    /// </summary>
    public static IReadOnlyList<WindowsUpdateDto> Selected(IReadOnlyList<WindowsUpdateDto> updates, PackageUpdateMode mode, IReadOnlyCollection<string> include)
    {
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(include);
        return
        [
            .. updates.Where(u => include.Contains(u.Id) || (u.Kb is { } kb && include.Contains(kb))
                                  || mode switch
                                  {
                                      PackageUpdateMode.Security => u.Security,
                                      PackageUpdateMode.Package => false,
                                      _ => u.Kind == WindowsUpdateKind.Normal
                                  })
        ];
    }

    /// <summary>Failed KBs in the output ("[4/4] KB5034439  title  FAILED  0x80070643").</summary>
    public static IReadOnlyList<WindowsUpdateFailure> WindowsFailures(IReadOnlyList<string> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        // Line written by the guest: bounded before the regex (lazy groups, polynomial backtracking on a very long line).
        return [.. output.Select(l => l.Length <= 500 ? KbLineRegex().Match(l) : Match.Empty).Where(m => m.Success && m.Groups["state"].Value == "FAILED")
            .Select(m => new WindowsUpdateFailure(m.Groups["kb"].Value, m.Groups["title"].Value.Trim(), m.Groups["hr"].Value))];
    }

    /// <summary>Name of a known Windows Update HRESULT code ("ERROR_INSTALL_FAILURE"), null otherwise.</summary>
    public static string? HResultName(string? code) => code?.ToUpperInvariant() switch
    {
        "0X80070643" => "ERROR_INSTALL_FAILURE",
        "0X8024002E" => "WU_E_WU_DISABLED",
        "0X80240022" => "WU_E_ALL_UPDATES_FAILED",
        "0X8024402C" => "WU_E_PT_WINHTTP_NAME_NOT_RESOLVED",
        "0X80244022" => "WU_E_PT_HTTP_STATUS_SERVICE_UNAVAIL",
        "0X800F0922" => "CBS_E_INSTALLERS_FAILED",
        "0X80070005" => "E_ACCESSDENIED",
        "0X80240017" => "WU_E_NOT_APPLICABLE",
        _ => null
    };

    /// <summary>Warning of a pass: the first failed KB, its code and name ("KB5034439 did not install: 0x80070643 (…)").</summary>
    public static string? WindowsWarning(IReadOnlyList<string> output)
    {
        var failures = WindowsFailures(output);
        if (failures.Count == 0)
            return null;
        var first = failures[0];
        var name = HResultName(first.HResult) is { } n ? $" ({n})" : "";
        var text = string.Format(CultureInfo.CurrentCulture, Messages.Packages_Win_KbFailed, first.Kb, first.HResult + name);
        if (first.HResult.Equals("0x80070643", StringComparison.OrdinalIgnoreCase) && first.Title.Contains("WinRE", StringComparison.OrdinalIgnoreCase))
            text += " " + Messages.Packages_Win_KbFailedWinRe;
        return failures.Count == 1 ? text : $"{text} {string.Format(CultureInfo.CurrentCulture, Messages.Packages_Win_KbFailedMore, failures.Count - 1)}";
    }

    [GeneratedRegex(@"^KB[0-9]{6,8}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KbRegex();

    [GeneratedRegex(@"(?<=^|\s)\S", RegexOptions.CultureInvariant)]
    private static partial Regex ColumnRegex();

    [GeneratedRegex(@"^\[(?<i>\d+)/(?<n>\d+)\]\s+(?<kb>\S+)\s{2,}(?<title>.+?)\s{2,}(?<state>installed|FAILED)\s{2,}(?<hr>0x[0-9A-Fa-f]{8})", RegexOptions.CultureInvariant)]
    private static partial Regex KbLineRegex();
}
