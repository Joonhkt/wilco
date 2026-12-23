using System.Globalization;
using Entities.Models;
using Entities.Resources;
using static Entities.Localization.Text;

namespace Entities.Services;

public enum UpcomingKind
{
    Backup,
    Maintenance
}

/// <summary>Row of the "Coming up" card: when, what, and who scheduled it (maintenance).</summary>
/// <param name="At">Launch time.</param>
/// <param name="Kind">Scheduled Proxmox backup or scheduled wilco maintenance.</param>
/// <param name="Text">"Backup "sauvegarde-nuit" · 12 VMs · to pbs-demo", "Maintenance of pve-demo2 · evacuate, update".</param>
/// <param name="By">"scheduled by user" (maintenance), otherwise null.</param>
public sealed record UpcomingEvent(DateTimeOffset At, UpcomingKind Kind, string Text, string? By);

/// <summary>
///     "Coming up" card of a datacenter page (pure core, tested): scheduled backups (next run given by Proxmox, otherwise computed
///     from the schedule) and scheduled wilco maintenances over the next days, the closest first.
/// </summary>
public static class UpcomingRules
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>Events of the next <paramref name="days" /> days: active backups and pending maintenances of this datacenter.</summary>
    public static IReadOnlyList<UpcomingEvent> Events(IEnumerable<BackupJobDto> jobs, IEnumerable<ScheduledMaintenanceDto> maintenances, string datacenterId,
        DateTimeOffset now, int days, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(maintenances);
        var span = Math.Max(1, days);
        var horizon = now.AddDays(span);
        var backups = jobs.Where(j => j.Enabled)
            .Select(j => (Job: j, At: j.NextRun is { } next && next > now ? next : ProxmoxCalendar.Next(j.Schedule, now, zone, span)))
            .Where(x => x.At is { } at && at <= horizon)
            .Select(x => new UpcomingEvent(x.At!.Value, UpcomingKind.Backup, BackupText(x.Job), null));
        var works = maintenances
            .Where(m => m.State == ScheduledMaintenanceState.Pending && string.Equals(m.DatacenterId, datacenterId, StringComparison.Ordinal) && m.RunAt <= horizon)
            .Select(m => new UpcomingEvent(m.RunAt, UpcomingKind.Maintenance, MaintenanceText(m.Title), By(m.RequestedBy)));
        return [.. backups.Concat(works).OrderBy(e => e.At).ThenBy(e => e.Text, StringComparer.Ordinal)];
    }

    /// <summary>"Backup "sauvegarde-nuit" · 12 VMs · to pbs-demo", "… · all VMs except 2 · …", "… · pool "prod" · …".</summary>
    public static string BackupText(BackupJobDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        string? scope = job.Selection switch
        {
            BackupSelection.All => job.Excluded.Count > 0 ? F(Messages.Upcoming_AllGuestsExcept, job.Excluded.Count) : Messages.Upcoming_AllGuests,
            BackupSelection.Pool when !string.IsNullOrWhiteSpace(job.Pool) => F(Messages.Upcoming_Pool, job.Pool),
            _ => job.VmIds.Count > 0 ? F(Messages.Upcoming_Guests, job.VmIds.Count) : null
        };
        var target = string.IsNullOrWhiteSpace(job.Storage) ? null : F(Messages.Upcoming_To, job.Storage);
        return string.Join(" · ", new[] { F(Messages.Upcoming_Backup, job.Id), scope, target }.OfType<string>());
    }

    /// <summary>Maintenance title ("Maintenance of pve-demo2: evacuate, restart") in the card format ("… · evacuate, restart").</summary>
    public static string MaintenanceText(string title)
    {
        var text = title ?? "";
        var colon = text.IndexOf(" : ", StringComparison.Ordinal);
        return colon < 0 ? text : string.Concat(text.AsSpan(0, colon), " · ", text.AsSpan(colon + 3));
    }

    /// <summary>"scheduled by user" (part of the address before @); null without an author.</summary>
    public static string? By(string? requestedBy)
    {
        var who = (requestedBy ?? "").Split('@')[0].Trim();
        return who.Length == 0 ? null : F(Messages.Upcoming_By, who);
    }

    /// <summary>When, in local time: "Tonight 21:00" (from 6 pm), "Today 14:00", otherwise "Sat. 18/10 03:00" (with the year if it is not the current one).</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var today = TimeZoneInfo.ConvertTime(now, zone);
        var time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (local.Date == today.Date)
            return F(local.Hour >= 18 ? Messages.Upcoming_Tonight : Messages.Upcoming_Today, time);
        var day = _Culture.DateTimeFormat.GetAbbreviatedDayName(local.DayOfWeek);
        day = day.Length == 0 ? day : char.ToUpper(day[0], _Culture) + day[1..];
        // Another year is stated ("Fri. 31/12/2027 03:00"): without it, a far-off schedule read as being this year.
        return local.Year == today.Year
            ? string.Create(CultureInfo.InvariantCulture, $"{day} {local:dd/MM} {time}")
            : string.Create(CultureInfo.InvariantCulture, $"{day} {local:dd/MM/yyyy} {time}");
    }

    /// <summary>Delay before the closest event: "in 52 min", "in 3 h", "in 2 d" (at least 1 min).</summary>
    public static string In(DateTimeOffset at, DateTimeOffset now)
    {
        var span = at - now;
        // Time passed by more than a minute and still "upcoming": postponed maintenance (new attempt), not "in 1 min".
        if (span < TimeSpan.FromMinutes(-1))
            return Messages.Upcoming_Retry;
        if (span < TimeSpan.FromHours(1))
            return F(Messages.Upcoming_InMinutes, Math.Max(1, (int)Math.Ceiling(span.TotalMinutes)));
        return span < TimeSpan.FromDays(1)
            ? F(Messages.Upcoming_InHours, (int)span.TotalHours)
            : F(Messages.Upcoming_InDays, (int)span.TotalDays);
    }
}
