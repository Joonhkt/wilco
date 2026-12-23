using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services.Connexion;

/// <summary>Schedules stopped by their author's departure (one line per former author).</summary>
/// <param name="Email">Address of the former author.</param>
/// <param name="Count">Number of stopped schedules, to take over in the Scheduler.</param>
public sealed record StoppedTasksDto(string Email, int Count);

/// <summary>
///     Scheduled tasks of a person who no longer has a Proxmox identity: they stop, nothing runs
///     under an account that no longer exists; Health reports it and they are taken over in the Scheduler (whoever takes over becomes their author).
/// </summary>
public interface IDepartedTasks
{
    /// <summary>Stops the person's schedules on this datacenter; returns their number.</summary>
    Task<int> StopAsync(string principal, string datacenterId, CancellationToken ct);

    /// <summary>Schedules stopped by a departure and not yet taken over, by former author.</summary>
    Task<IReadOnlyList<StoppedTasksDto>> StoppedAsync(CancellationToken ct);
}

internal sealed class DepartedTasks(IDbContextFactory<WilcoDbContext> contexts) : IDepartedTasks
{
    public async Task<int> StopAsync(string principal, string datacenterId, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Repeated schedules: paused, marked with the former author's address (taking them over in the Scheduler clears the mark).
        var actions = await db.ActionSchedules.Where(s => s.UserId == principal && s.DatacenterId == datacenterId && s.Active)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Active, false).SetProperty(x => x.NextRunAt, (DateTimeOffset?)null)
                .SetProperty(x => x.StoppedByDeparture, x => x.UserEmail), ct);
        // Scheduled maintenances (single run): refused with the reason, to be rescheduled.
        var maintenances = await db.ScheduledMaintenances.Where(s => s.UserId == principal && s.DatacenterId == datacenterId && s.State == ScheduledMaintenanceState.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, ScheduledMaintenanceState.Failed)
                .SetProperty(x => x.Message, "Arrêtée : son auteur n'a plus d'identité Proxmox (départ)."), ct);
        return actions + maintenances;
    }

    public async Task<IReadOnlyList<StoppedTasksDto>> StoppedAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Addresses read then counted in memory: EF Core does not translate grouping into a constructor DTO on PostgreSQL.
        var emails = await db.ActionSchedules.AsNoTracking().Where(s => s.StoppedByDeparture != null && !s.Active)
            .Select(s => s.StoppedByDeparture!).ToListAsync(ct);
        return [.. emails.GroupBy(email => email, StringComparer.Ordinal).Select(g => new StoppedTasksDto(g.Key, g.Count())).OrderBy(d => d.Email, StringComparer.Ordinal)];
    }
}
