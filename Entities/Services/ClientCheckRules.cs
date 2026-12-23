using System.Globalization;
using Entities.Models;

namespace Entities.Services;

/// <summary>
///     Pure core of a client's checks: family of a service from the name of its probe, thresholds (certificate, disks,
///     backups, services), comparison of the application versions, rows of "Check all" and summary for the home page.
/// </summary>
public static class ClientCheckRules
{
    // =========================================================================================== Services

    /// <summary>
    ///     Family of a service ("API=api;Base=mariadb,sql;Web=app,web"): the first one with a word that appears in the probe name,
    ///     case-insensitively; null if none.
    /// </summary>
    public static string? Family(string monitorName, string? families)
    {
        foreach (var family in (families ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = family.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts is not [{ Length: > 0 } name, var words])
                continue;
            if (words.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(w => monitorName.Contains(w, StringComparison.OrdinalIgnoreCase)))
                return name;
        }

        return null;
    }

    /// <summary>Services: one down → red; pending or without a measurement → orange; otherwise good (maintenance included); none → unknown.</summary>
    public static ClientCheckLevel ServicesLevel(IReadOnlyCollection<ClientServiceDto> services) =>
        services.Count == 0 ? ClientCheckLevel.Unknown
        : services.Any(s => s.Status == UptimeStatus.Down) ? ClientCheckLevel.Critical
        : services.Any(s => s.Status is UptimeStatus.Pending or UptimeStatus.Unknown) ? ClientCheckLevel.Warning
        : ClientCheckLevel.Ok;

    // =========================================================================================== Certificat

    /// <summary>
    ///     Certificate: expired or under the red threshold → red; under the orange threshold, judged invalid, or domain not pointing to the
    ///     client → orange; otherwise good. Unknown expiry → unknown (except when DNS does not match: orange).
    /// </summary>
    public static ClientCheckLevel CertificateLevel(int? daysLeft, bool? valid, bool? dnsMatches, int warningDays, int criticalDays)
    {
        var critical = Math.Min(criticalDays, warningDays);
        if (daysLeft is { } days && days <= critical)
            return ClientCheckLevel.Critical;
        if ((daysLeft is { } left && left <= warningDays) || valid == false || dnsMatches == false)
            return ClientCheckLevel.Warning;
        return daysLeft is null ? ClientCheckLevel.Unknown : ClientCheckLevel.Ok;
    }

    // =========================================================================================== Disks and backups

    /// <summary>Volume: above the red threshold → red, above the orange threshold → orange (red brought down to orange if it is lower).</summary>
    public static ClientCheckLevel DiskLevel(double fraction, int warningPercent, int criticalPercent)
    {
        var percent = fraction * 100;
        var critical = Math.Max(criticalPercent, warningPercent);
        return percent >= critical ? ClientCheckLevel.Critical : percent >= warningPercent ? ClientCheckLevel.Warning : ClientCheckLevel.Ok;
    }

    /// <summary>
    ///     Last backup of a VM: expected and missing → red; older than Health's threshold → orange; otherwise good; not
    ///     expected (stopped, "nobackup") → good.
    /// </summary>
    public static ClientCheckLevel BackupLevel(bool expected, DateTimeOffset? lastBackup, DateTimeOffset now, int maxAgeDays) =>
        !expected ? ClientCheckLevel.Ok
        : lastBackup is not { } at ? ClientCheckLevel.Critical
        : at < now.AddDays(-Math.Max(1, maxAgeDays)) ? ClientCheckLevel.Warning
        : ClientCheckLevel.Ok;

    /// <summary>
    ///     Last restore test: the most recent of the successful tasks given (those of the template, for this client), whole days
    ///     elapsed since; none → unknown (never tested); beyond <paramref name="warningDays" /> days → orange; otherwise good.
    /// </summary>
    public static ClientRestoreTestDto RestoreTest(IEnumerable<SemaphoreTaskDto> tasks, DateTimeOffset now, int warningDays)
    {
        var threshold = Math.Max(1, warningDays);
        var last = tasks.Where(t => t.Status == SemaphoreTaskStatus.Success).OrderByDescending(ClientRules.At).ThenByDescending(t => t.Id).FirstOrDefault();
        if (last is null)
            return new ClientRestoreTestDto { Level = ClientCheckLevel.Unknown, WarningDays = threshold };
        var at = ClientRules.At(last);
        var days = (int)Math.Max(0, Math.Floor((now - at).TotalDays));
        return new ClientRestoreTestDto
        {
            LastSuccess = at, Days = days, TaskId = last.Id, WarningDays = threshold,
            Level = days > threshold ? ClientCheckLevel.Warning : ClientCheckLevel.Ok
        };
    }

    /// <summary>The worst verdict (red, orange, good, unknown); unknown if the list is empty.</summary>
    public static ClientCheckLevel Worst(IEnumerable<ClientCheckLevel> levels) =>
        levels.DefaultIfEmpty(ClientCheckLevel.Unknown).MaxBy(Severity);

    /// <summary>Severity for sorting: red, orange, unknown, good.</summary>
    public static int Severity(ClientCheckLevel level) => level switch
    {
        ClientCheckLevel.Critical => 3,
        ClientCheckLevel.Warning => 2,
        ClientCheckLevel.Unknown => 1,
        _ => 0
    };

    // =========================================================================================== Versions

    /// <summary>
    ///     Compares two versions of the application ("1.3.1" &gt; "1.2.4", "1.10.0" &gt; "1.9.9"): numeric parts compared
    ///     as numbers, the others as text; a prerelease ("1.2.0-rc1") comes before its final version ("1.2.0"); a build
    ///     suffix ("+abc") is ignored; a missing version is the lowest.
    /// </summary>
    public static int CompareVersions(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return string.IsNullOrWhiteSpace(left) ? string.IsNullOrWhiteSpace(right) ? 0 : -1 : 1;
        var (coreA, preA) = Split(left);
        var (coreB, preB) = Split(right);
        var core = ComparePartwise(coreA, coreB);
        if (core != 0 || (preA.Length == 0 && preB.Length == 0))
            return core;
        if (preA.Length == 0 || preB.Length == 0)
            return preA.Length == 0 ? 1 : -1;
        return ComparePartwise(preA, preB, missing: null);
    }

    private static int ComparePartwise(string[] a, string[] b, string? missing = "0")
    {
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            if (missing is null && (i >= a.Length || i >= b.Length))
                return i >= a.Length ? -1 : 1;
            var x = i < a.Length ? a[i] : missing!;
            var y = i < b.Length ? b[i] : missing!;
            var order = long.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out var nx) && long.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out var ny)
                ? nx.CompareTo(ny)
                : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
            if (order != 0)
                return order;
        }

        return 0;
    }

    /// <summary>The highest of the versions given (null if none).</summary>
    public static string? Latest(IEnumerable<string?> versions) =>
        versions.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).Aggregate((string?)null, (best, v) => CompareVersions(v, best) > 0 ? v : best);

    /// <summary>Version: older than the latest → orange (update offered); up to date → good; either one unknown → unknown.</summary>
    public static ClientVersionDto Version(string? installed, string? latest)
    {
        if (string.IsNullOrWhiteSpace(installed) || string.IsNullOrWhiteSpace(latest))
            return new ClientVersionDto { Installed = installed, Latest = latest, Level = ClientCheckLevel.Unknown };
        var behind = CompareVersions(installed, latest) < 0;
        return new ClientVersionDto { Installed = installed, Latest = latest, UpdateAvailable = behind, Level = behind ? ClientCheckLevel.Warning : ClientCheckLevel.Ok };
    }

    /// <summary>Main part ("1.2.0") and prerelease ("rc1") of a version, without the build suffix.</summary>
    private static (string[] Core, string[] Pre) Split(string version)
    {
        var text = version.Trim().TrimStart('v', 'V');
        var plus = text.IndexOf('+', StringComparison.Ordinal);
        if (plus >= 0)
            text = text[..plus];
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var core = dash >= 0 ? text[..dash] : text;
        var pre = dash >= 0 ? text[(dash + 1)..] : "";
        return (core.Split(['.', '_'], StringSplitOptions.RemoveEmptyEntries), pre.Split(['.', '-', '_'], StringSplitOptions.RemoveEmptyEntries));
    }

    // =========================================================================================== Check everything, home page

    /// <summary>Rows of "Check all", in display order: VPN, services, certificate, backups, disks, configuration, firewall, version.</summary>
    public static IReadOnlyList<ClientCheckLineDto> Lines(ClientChecksDto checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return
        [
            new(ClientCheckKind.Vpn, checks.Vpn.Level), new(ClientCheckKind.Services, checks.Services.Level),
            new(ClientCheckKind.Certificate, checks.Certificate.Level), new(ClientCheckKind.Backups, checks.Backups.Level),
            new(ClientCheckKind.Disks, checks.Disks.Level), new(ClientCheckKind.Configuration, checks.Configuration.Level),
            new(ClientCheckKind.Firewall, checks.Firewall.Level), new(ClientCheckKind.Version, checks.Version.Level)
        ];
    }

    /// <summary>
    ///     Summary for the home page: VPN and certificate apart (their own columns), then the other checks to watch or failed, excluding
    ///     services and backups (already counted by the probes and alerts of the home page).
    /// </summary>
    public static ClientCheckSummaryDto Summary(ClientChecksDto checks, DateTime? localNow = null)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return new ClientCheckSummaryDto
        {
            InWindow = InWindow(checks, localNow),
            Vpn = checks.Vpn.Level, VpnState = checks.Vpn.State, VpnCheckedAt = checks.Vpn.CheckedAt, VpnTaskId = checks.Vpn.TaskId,
            VpnSince = checks.Problems.FirstOrDefault(p => p.Key == "vpn")?.Since,
            Certificate = checks.Certificate.Level,
            CertificateDays = checks.Certificate.DaysLeft, ReadAt = checks.ReadAt, InstalledVersion = checks.Version.Installed, FullDisks = FullDisks(checks.Disks),
            Others =
            [
                .. Lines(checks).Where(l => l.Kind is ClientCheckKind.Disks or ClientCheckKind.Configuration or ClientCheckKind.Firewall or ClientCheckKind.Version
                                            && l.Level is ClientCheckLevel.Warning or ClientCheckLevel.Critical)
            ]
        };
    }

    /// <summary>The client is in its maintenance window at this local time; null without a time, or if the window is missing or unreadable.</summary>
    public static bool? InWindow(ClientChecksDto checks, DateTime? localNow)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return localNow is { } now && MaintenanceWindow.Parse(checks.Maintenance.Window) is { } slots ? MaintenanceWindow.IsOpen(slots, now) : null;
    }

    /// <summary>
    ///     Nearly full volumes, one alert each: orange from the orange threshold of the checks (85%), red from the red threshold (95%), fullest
    ///     first. This is the level already computed by the checks: same number as Health and the status ring.
    /// </summary>
    public static IReadOnlyList<ClientAlertDto> FullDisks(ClientDisksDto disks)
    {
        ArgumentNullException.ThrowIfNull(disks);
        return
        [
            .. disks.Disks.Where(d => d.Level is ClientCheckLevel.Warning or ClientCheckLevel.Critical).OrderByDescending(d => d.Fraction)
                .ThenBy(d => d.VmName, StringComparer.Ordinal).ThenBy(d => d.Mount, StringComparer.Ordinal)
                .Select(d => new ClientAlertDto
                {
                    Kind = ClientAlertKind.DiskFull, VmId = d.VmId, Subject = d.VmName, Message = d.Mount, Percent = (int)Math.Round(d.Fraction * 100),
                    Critical = d.Level == ClientCheckLevel.Critical
                })
        ];
    }

    /// <summary>VPN down for the home page: tunnel missing or remote IP silent (red).</summary>
    public static bool VpnDown(ClientCheckSummaryDto? summary) => summary?.Vpn == ClientCheckLevel.Critical;

    /// <summary>Certificate to renew for the home page: under the orange threshold (or expired).</summary>
    public static bool CertificateExpiring(ClientCheckSummaryDto? summary, int warningDays) =>
        summary?.CertificateDays is { } days && days <= warningDays;
}
