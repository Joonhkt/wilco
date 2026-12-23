using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Pure core of a client's page: gauge of a VM's last backup, tone of a probe and of a long query, short texts
///     (availability, age, dates, number of alerts, first line of the contact) and initials of a person.
/// </summary>
public static class ClientOverview
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Minimum fill of the gauge for a recent backup: the bar stays visible on the same day.</summary>
    private const double MinBackupFraction = 0.04;

    // =========================================================================================== Sauvegardes

    /// <summary>
    ///     Gauge of a VM's last backup: its age relative to Health's threshold (<paramref name="maxAgeDays" />, the mark at the end
    ///     of the gauge), green while it is recent, orange beyond the threshold; "none" in red (full gauge) when it is missing.
    ///     Unreadable backups: "unknown", never "none"; VM stopped or tagged "nobackup": "not expected". Same rules
    ///     as the client's alerts (<see cref="ClientRules.Alerts" />).
    /// </summary>
    public static ClientBackupGauge Backup(ClientVmDto vm, bool backupsKnown, int maxAgeDays, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(vm);
        var maxAge = Math.Max(1, maxAgeDays);
        if (!backupsKnown)
            return new ClientBackupGauge(null, ClientTone.Muted, Messages.ClientOverview_Backup_Unknown, Messages.ClientOverview_Backup_UnknownTitle);
        if (!vm.BackupExpected)
        {
            return new ClientBackupGauge(null, ClientTone.Muted, Messages.ClientOverview_Backup_NotExpected,
                vm.LastBackup is { } last ? BackupTitle(last) : Messages.ClientOverview_Backup_NotExpectedTitle);
        }

        if (vm.LastBackup is not { } backup)
            return new ClientBackupGauge(1, ClientTone.Critical, Messages.ClientOverview_Backup_Missing, Messages.ClientOverview_Backup_MissingTitle);

        var days = Math.Max(0, (now - backup.At).TotalDays);
        var old = backup.At < now.AddDays(-maxAge);
        return new ClientBackupGauge(Math.Clamp(days / maxAge, MinBackupFraction, 1), old ? ClientTone.Warning : ClientTone.Ok,
            Age(ClientRules.AgeDays(backup.At, now)), BackupTitle(backup));
    }

    /// <summary>"today", "1 day", "9 days".</summary>
    public static string Age(int days) => days switch
    {
        <= 0 => Messages.ClientOverview_Age_Today,
        1 => Messages.ClientOverview_Age_OneDay,
        _ => string.Format(_Culture, Messages.ClientOverview_Age_Days, days)
    };

    /// <summary>Detail of a backup: "04/10/2026 02:00 · pbs · 24 GB" (size only if known).</summary>
    public static string BackupTitle(ClientBackupDto backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        var parts = new List<string> { backup.At.ToLocalTime().ToString("dd/MM/yyyy HH:mm", _Culture) };
        if (!string.IsNullOrWhiteSpace(backup.Storage))
            parts.Add(backup.Storage);
        if (backup.SizeBytes is { } size)
            parts.Add(DisplayFormat.Bytes(size));
        return string.Join(" · ", parts);
    }

    // =========================================================================================== Supervision

    /// <summary>Tone of an Uptime Kuma probe: up green, down red, pending orange, maintenance or unknown gray.</summary>
    public static ClientTone Monitor(UptimeStatus status) => status switch
    {
        UptimeStatus.Up => ClientTone.Ok,
        UptimeStatus.Down => ClientTone.Critical,
        UptimeStatus.Pending => ClientTone.Warning,
        _ => ClientTone.Muted
    };

    /// <summary>24 h availability: "100%", "99.90%", "—" if unknown.</summary>
    public static string Uptime(double? fraction) => fraction switch
    {
        null => "—",
        >= 1 => "100" + DisplayFormat.PercentSign,
        { } value => string.Create(_Culture, $"{Math.Clamp(value, 0, 1) * 100:0.00}{DisplayFormat.PercentSign}")
    };

    // =========================================================================================== Textes courts

    /// <summary>Number of alerts: "1 alert", "3 alerts".</summary>
    public static string Alerts(int count) =>
        Words.Format(count, Messages.ClientOverview_Alerts_One, Messages.ClientOverview_Alerts_Many);

    /// <summary>First non-empty line of the contact ("Claire Dubois · DSI"), the rest on hover; null without a contact.</summary>
    public static string? ContactLine(string? contact) =>
        (contact ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    /// <summary>Date of a task in the list: the time if it is from today ("14:34"), otherwise the day ("03/10"); local time.</summary>
    public static string ShortWhen(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        return local.Date == now.ToLocalTime().Date ? local.ToString("HH:mm", _Culture) : local.ToString("dd/MM", _Culture);
    }

    /// <summary>Color of a person's badge (0 to <paramref name="count" /> − 1), stable for a given name.</summary>
    public static int AvatarIndex(string? user, int count = 4)
    {
        if (count <= 1)
            return 0;
        var sum = 0;
        foreach (var c in (user ?? "").Trim().ToLowerInvariant())
            sum = unchecked(sum * 31 + c);
        return (int)((uint)sum % (uint)count);
    }
}
