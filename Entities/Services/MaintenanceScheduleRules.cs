using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Schedule a maintenance or an evacuation: accepted time, due date, time label, link to reopen
///     the wizard. Shared by the API (which revalidates) and the interface.
/// </summary>
public static class MaintenanceScheduleRules
{
    private static CultureInfo _Culture => CultureInfo.CurrentCulture;

    /// <summary>
    ///     "Run when clear" of a temporary refusal: only for a new maintenance; a scheduled maintenance reopened to be
    ///     edited keeps its time ("Later"), never both modes at once.
    /// </summary>
    public static bool WhenClear(bool transientRefusal, bool editingSchedule) => transientRefusal && !editingSchedule;

    /// <summary>Refusal of a time: past, or more than <paramref name="maxDays" /> days away; null if it is fine.</summary>
    public static string? Validate(DateTimeOffset runAt, DateTimeOffset now, int maxDays)
    {
        if (runAt <= now)
            return Messages.Maintenance_Schedule_Past;
        return runAt > now.AddDays(Math.Max(1, maxDays))
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Schedule_TooFar, Math.Max(1, maxDays))
            : null;
    }

    /// <summary>VMs that the choices of the request name by their number (shut down, left, moved anyway, CD removed, snapshots deleted…), each once.</summary>
    public static IReadOnlySet<int> ChosenVmIds(MaintenanceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ((int[])
        [
            .. request.ShutdownVmIds, .. request.EjectCdVmIds, .. request.StoppedStayVmIds, .. request.RunningStayVmIds, .. request.MoveAnywayVmIds,
            .. request.DeleteSnapshotVmIds, .. request.ReturnStayVmIds, .. request.ReturnAnywayVmIds, .. request.LocalDiskShutdownVmIds, .. request.LocalDiskMoves.Keys, .. request.SnapshotsSeen?.Keys ?? []
        ]).ToHashSet();
    }

    /// <summary>Pending schedules whose time has come, the oldest first.</summary>
    public static IReadOnlyList<ScheduledMaintenanceDto> Due(IEnumerable<ScheduledMaintenanceDto> scheduled, DateTimeOffset now) =>
        [.. scheduled.Where(s => s.State == ScheduledMaintenanceState.Pending && s.RunAt <= now).OrderBy(s => s.RunAt)];

    /// <summary>
    ///     Button of the launch window: "Schedule on 18/10 at 01:00", "Schedule" while the input is incomplete or refused
    ///     (<paramref name="invalid" />: time past, too far; never "Schedule on 11/11" for yesterday). The year is stated when it
    ///     is not that of <paramref name="today" /> ("on 02/01/2027").
    /// </summary>
    public static string ScheduleLabel(DateOnly? day, TimeOnly? time, bool invalid = false, DateOnly? today = null) =>
        day is { } d && time is { } t && !invalid
            ? string.Format(CultureInfo.CurrentCulture, Messages.Maintenance_Schedule_Button,
                d.ToString(today is { } now && now.Year != d.Year ? "dd/MM/yyyy" : "dd/MM", _Culture), t.ToString("HH:mm", _Culture))
            : Messages.Maintenance_Schedule_ButtonShort;

    /// <summary>Time in plain words, in local time: "Thu 16/10 · 22:00".</summary>
    public static string When(DateTimeOffset runAt) => runAt.ToLocalTime().ToString("ddd dd/MM · HH:mm", _Culture);

    /// <summary>Time proposed for "Later": the next coming full <paramref name="hour" /> (01:00 tonight, or tomorrow if it has passed).</summary>
    public static DateTimeOffset NextAt(DateTimeOffset now, int hour)
    {
        var at = new DateTimeOffset(now.Year, now.Month, now.Day, Math.Clamp(hour, 0, 23), 0, 0, now.Offset);
        return at > now ? at : at.AddDays(1);
    }

    /// <summary>
    ///     Entered day and hour (server local time) as an instant; null if the input is incomplete or if the time does not exist (02:30 on the
    ///     day of the switch to summer time, otherwise recorded as 03:30).
    /// </summary>
    public static DateTimeOffset? At(DateOnly? day, TimeOnly? time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (day is not { } d || time is not { } t)
            return null;
        var local = d.ToDateTime(t, DateTimeKind.Unspecified);
        return zone.IsInvalidTime(local) ? null : new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    /// <summary>Refusal of an entered time that does not exist in <paramref name="zone" /> (switch to summer time); null otherwise.</summary>
    public static string? NoSuchHour(DateOnly? day, TimeOnly? time, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return day is { } d && time is { } t && zone.IsInvalidTime(d.ToDateTime(t, DateTimeKind.Unspecified)) ? Messages.Maintenance_Schedule_NoSuchHour : null;
    }

    /// <summary>Link that reopens the wizard on this schedule, to edit it (Tasks › Scheduled).</summary>
    public static string EditPath(ScheduledMaintenanceDto scheduled)
    {
        ArgumentNullException.ThrowIfNull(scheduled);
        // Inclusion, not equality: "Bring back" without "Leave maintenance" reopens in its tool; "Evacuate" (even reduced to HA)
        // reopens in the maintenance wizard, which takes over the operations of the schedule.
        var operations = scheduled.Maintenance.Operations;
        var tool = operations != MaintenanceOperations.None && (operations & ~MaintenancePlanner.ReturnOnly) == 0 ? ToolIds.ReturnGuests : ToolIds.Maintenance;
        return $"/tools?tool={tool}&dc={AppLinks.Dc(scheduled.DatacenterId)}&choice={Uri.EscapeDataString(scheduled.Node)}"
               + $"&schedule={scheduled.Id.ToString(CultureInfo.InvariantCulture)}";
    }
}
