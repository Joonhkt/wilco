using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>Scheduled backup job of the datacenter (GET /cluster/backup), reduced to what tells which VMs it covers and where it writes.</summary>
/// <param name="Id">Identifier of the job.</param>
/// <param name="Enabled">False if "enabled=0" (missing: active).</param>
/// <param name="Storage">Destination storage.</param>
/// <param name="All">"all=1": all VMs, except <paramref name="Excluded" />.</param>
/// <param name="VmIds">"vmid" list of the job.</param>
/// <param name="Excluded">"exclude" list (with <paramref name="All" />).</param>
/// <param name="Pool">Pool backed up (selection by pool).</param>
/// <param name="Node">Node the job is limited to (null: all).</param>
public sealed record BackupJobInfo(string Id, bool Enabled, string? Storage, bool All, IReadOnlyList<int> VmIds, IReadOnlyList<int> Excluded, string? Pool, string? Node);

/// <summary>Configuration of a PVE storage of type PBS: where it writes and with which user.</summary>
public sealed record PbsStorageTarget(string Storage, string? Server, string? Datastore, string? Namespace, string? Username);

/// <summary>
///     Scheduled backup jobs (pure core, tested): the one that covers a VM gives the preselected storage of a manual
///     backup, and the PBS user of its storage tells whether another storage pointing to the same datastore will be refused by PBS.
/// </summary>
public static partial class BackupJobRules
{
    /// <summary>Version of a scheduled backup as read, its next run left out: another one as soon as a setting changes.</summary>
    public static string Digest(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(job with { NextRun = null })))[..16];
    }

    /// <summary>
    ///     Proxmox itself sends a mail after each run (duplicate of the wilco mail): "mailto" filled in and mode "auto"
    ///     (missing) or "legacy-sendmail"; with "notification-system", Proxmox ignores "mailto".
    /// </summary>
    public static bool SendsProxmoxMail(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.MailTo is { Length: > 0 } && job.NotificationMode is null or "" or "auto" or "legacy-sendmail";
    }

    /// <summary>
    ///     Selection in the window of a scheduled backup: that of the job being edited; a new one starts on "Selected" (no VM,
    ///     like Proxmox), never on "All" set without a choice (a job made in a hurry would back up every VM).
    /// </summary>
    public static BackupSelection InitialSelection(BackupJobDto? editing) => editing?.Selection ?? BackupSelection.VmIds;

    /// <summary>
    ///     VMs excluded ("All") or selected ("Selected") in a backup, "Name (VMID) · node" one per line; nothing for a pool
    ///     or a backup without exclusions.
    /// </summary>
    public static IReadOnlyList<string> VmLines(BackupJobDto job, IEnumerable<GuestSummary> guests) =>
        BackupJobPickRules.Lines(job.Selection switch { BackupSelection.All => job.Excluded, BackupSelection.VmIds => job.VmIds, _ => [] }, guests);

    /// <summary>"100,101" or "100 101" → [100, 101]; unreadable parts are ignored.</summary>
    public static IReadOnlyList<int> ParseIds(string? list) =>
        string.IsNullOrWhiteSpace(list)
            ? []
            : list.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : (int?)null)
                .OfType<int>()
                .ToList();

    /// <summary>First part of the list that is not a number ("1o9" in "105, 1o9"): <see cref="ParseIds" /> would ignore it; null if everything can be read.</summary>
    public static string? UnreadableId(string? list) =>
        (list ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault(s => !int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out _));

    /// <summary>
    ///     True if the job, active, backs up this VM on this node (list, all except excluded, or pool). A job without a storage protects it
    ///     too: Proxmox writes it to the node's default storage (same rule as <see cref="BackupCoverageRules" />).
    /// </summary>
    public static bool Covers(BackupJobInfo job, int vmId, string node, string? pool)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!job.Enabled)
            return false;
        if (!string.IsNullOrWhiteSpace(job.Node) && !string.Equals(job.Node, node, StringComparison.Ordinal))
            return false;
        if (job.All)
            return !job.Excluded.Contains(vmId);
        if (!string.IsNullOrWhiteSpace(job.Pool))
            return string.Equals(job.Pool, pool, StringComparison.Ordinal);
        return job.VmIds.Contains(vmId);
    }

    /// <summary>
    ///     First scheduled job (by identifier) that covers the VM, those that name their storage first (it preselects the one of a
    ///     manual backup); null if there is none.
    /// </summary>
    public static BackupJobInfo? Covering(IEnumerable<BackupJobInfo> jobs, int vmId, string node, string? pool) =>
        jobs.OrderBy(j => string.IsNullOrWhiteSpace(j.Storage) ? 1 : 0).ThenBy(j => j.Id, StringComparer.Ordinal).FirstOrDefault(j => Covers(j, vmId, node, pool));

    /// <summary>
    ///     Likely PBS refusal ("backup owner check failed"): <paramref name="chosen" /> writes to the same datastore and the same namespace
    ///     as the storage of the scheduled job, but with a user that PBS will not accept, since the VM's group belongs to
    ///     the user of the job. Null if nothing allows saying so.
    /// </summary>
    public static string? OwnerWarning(PbsStorageTarget chosen, PbsStorageTarget job)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        ArgumentNullException.ThrowIfNull(job);
        if (chosen.Storage == job.Storage || chosen.Username is not { Length: > 0 } writer || job.Username is not { Length: > 0 } owner)
            return null;
        var sameTarget = string.Equals(Host(chosen.Server), Host(job.Server), StringComparison.OrdinalIgnoreCase)
                         && string.Equals(chosen.Datastore?.Trim(), job.Datastore?.Trim(), StringComparison.Ordinal)
                         && PbsContentRules.Namespace(chosen.Namespace) == PbsContentRules.Namespace(job.Namespace);
        return sameTarget && !PbsContentRules.OwnerAccepts(owner, writer)
            ? string.Format(CultureInfo.CurrentCulture, Messages.Backup_OwnerWarning, writer, owner, job.Storage)
            : null;
    }

    /// <summary>
    ///     Proxmox schedule in words: "01:00" → "chaque nuit à 1 h", "sat 03:00" → "le samedi à 3 h", "mon..fri 02:30" → "du lundi
    ///     au vendredi à 2 h 30" (in English "at 02:30"), "daily", "weekly", "*-*-1/2 02:00" → "tous les 2 jours à 2 h", "*-*-01 03:00" →
    ///     "le 1er de chaque mois à 3 h", "*-01-01 04:00" → "le 1er janvier à 4 h"; a richer calendar ("hourly", minute steps) stays as is.
    /// </summary>
    public static string Schedule(string? schedule)
    {
        if (string.IsNullOrWhiteSpace(schedule))
            return "";
        var text = schedule.Trim();
        if (DatedSchedule(text) is { } dated)
            return dated;
        var match = ScheduleEvent().Match(ProxmoxCalendar.Short(text) switch { "daily" => "00:00", "weekly" => "mon 00:00", var s => s });
        var days = match.Groups["days"].Value;
        if (!match.Success || (days.Length == 0 && !match.Groups["hour"].Success) || (days.Contains("..", StringComparison.Ordinal) && days.Contains(',', StringComparison.Ordinal)))
            return text;
        var hour = match.Groups["hour"].Success ? int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture) : 0;
        var minute = match.Groups["minute"].Success ? int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture) : 0;
        if (hour > 23 || minute > 59)
            return text;
        // In English, the time is written as everywhere else in the app ("at 01:00"), never "at 1 h".
        var at = Hour(hour, minute);
        if (days.Length == 0)
            return string.Format(CultureInfo.CurrentCulture, hour < 7 ? Messages.Backup_Schedule_Night : hour < 18 ? Messages.Backup_Schedule_Day : Messages.Backup_Schedule_Evening, at);
        var names = days.Split(["..", ","], StringSplitOptions.None).Select(DayName).ToList();
        if (names.Any(n => n is null))
            return text;
        return names.Count == 1
            ? string.Format(CultureInfo.CurrentCulture, Messages.Backup_Schedule_OneDay, names[0], at)
            : days.Contains("..", StringComparison.Ordinal)
                ? string.Format(CultureInfo.CurrentCulture, Messages.Backup_Schedule_Range, names[0], names[1], at)
                : string.Format(CultureInfo.CurrentCulture, Messages.Backup_Schedule_Days, string.Join(", ", names), at);
    }

    /// <summary>
    ///     Date-based calendar ("*-*-1/2 02:00", "*-*-01 03:00", "*-01-01 04:00") in words; null if it is not one or if a value is out of
    ///     range (the caller then keeps the text as is).
    /// </summary>
    private static string? DatedSchedule(string text)
    {
        var match = DatedEvent().Match(text);
        if (!match.Success)
            return null;
        var hour = int.Parse(match.Groups["hour"].Value, CultureInfo.InvariantCulture);
        var minute = int.Parse(match.Groups["minute"].Value, CultureInfo.InvariantCulture);
        var day = match.Groups["day"].Value == "*" ? 0 : int.Parse(match.Groups["day"].Value, CultureInfo.InvariantCulture);
        var month = match.Groups["month"].Value == "*" ? 0 : int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture);
        var step = match.Groups["step"].Success ? int.Parse(match.Groups["step"].Value, CultureInfo.InvariantCulture) : 0;
        if (hour > 23 || minute > 59 || day > 31 || month > 12 || (match.Groups["day"].Value != "*" && day < 1) || (match.Groups["month"].Value != "*" && month < 1))
            return null;
        var at = Hour(hour, minute);
        if (match.Groups["step"].Success)
            return month == 0 && day <= 1 && step >= 2
                ? string.Format(CultureInfo.CurrentCulture, Messages.Backup_Schedule_EveryDays, step, at)
                : null;
        if (day == 0)
            return null;
        var dayText = day == 1 && !Text.IsEnglish ? "1er" : day.ToString(CultureInfo.InvariantCulture);
        return month == 0
            ? string.Format(CultureInfo.CurrentCulture, Messages.Backup_Schedule_Monthly, dayText, at)
            : string.Format(CultureInfo.CurrentCulture, Messages.Backup_Schedule_Yearly, dayText, CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(month), at);
    }

    /// <summary>Time in words: "2 h 30" (in English as elsewhere in the app, "02:30").</summary>
    private static string Hour(int hour, int minute) =>
        Text.IsEnglish ? string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", hour, minute)
        : minute == 0
            ? string.Format(CultureInfo.InvariantCulture, "{0} h", hour)
            : string.Format(CultureInfo.InvariantCulture, "{0} h {1:00}", hour, minute);

    /// <summary>Proxmox day ("mon") spelled out ("lundi"); unknown: null.</summary>
    private static string? DayName(string day)
    {
        var index = Array.IndexOf(_Days, day);
        return index < 0 ? null : CultureInfo.CurrentCulture.DateTimeFormat.GetDayName((DayOfWeek)index);
    }

    private static readonly string[] _Days = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"];

    [GeneratedRegex(@"^(?:(?<days>[a-z]{3}(?:(?:\.\.|,)[a-z]{3})*)\s*)?(?:(?<hour>\d{1,2}):(?<minute>\d{2}))?$")]
    private static partial Regex ScheduleEvent();

    [GeneratedRegex(@"^\*-(?<month>\*|\d{1,2})-(?:(?<day>\*|\d{1,2})(?:/(?<step>\d{1,2}))?)\s+(?<hour>\d{1,2}):(?<minute>\d{2})$")]
    private static partial Regex DatedEvent();

    private static string Host(string? server) => (server ?? "").Trim();
}
