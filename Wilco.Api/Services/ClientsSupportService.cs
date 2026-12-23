using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Support dashboard: operations launched on clients and availability per day, read from the database (never from Semaphore).</summary>
public interface IClientsSupportService
{
    /// <summary>Operations of the last 14 days and availability per day of the active clients seen in full by the caller.</summary>
    Task<ClientsSupportDto> GetAsync(EffectiveAccessDto access, CancellationToken ct);
}

internal sealed class ClientsSupportService(
    IClientRegistry registry,
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    TimeProvider time) : IClientsSupportService
{
    // Columns of the "Operations" widget: two weeks.
    private const int RunDays = 14;

    public async Task<ClientsSupportDto> GetAsync(EffectiveAccessDto access, CancellationToken ct)
    {
        // Seen in full only: the partial view (a few VMs) shows neither the client's checks nor its availability.
        var clients = (await registry.GetAllAsync(ct))
            .Where(c => c.Active && ClientRules.CoversClient(access.Grants, Capabilities.ClientsView, c)).ToList();
        if (clients.Count == 0)
            return new ClientsSupportDto { Runs = ClientSupport.RunsByDay([], time.GetUtcNow(), time.LocalTimeZone, RunDays) };

        var codes = clients.Select(c => c.Code).ToList();
        var now = time.GetUtcNow();
        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        var days = (int)settings.GetInteger(ClientsOperatorSettings.AvailabilityDays);
        var first = today.AddDays(1 - days);
        var since = now.AddDays(-RunDays - 1);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var runs = await db.ClientRuns.AsNoTracking().Where(r => codes.Contains(r.ClientCode) && r.StartedAt >= since)
            .Select(r => new { r.StartedAt, r.Category }).ToListAsync(ct);
        var uptimes = await db.ClientServiceDays.AsNoTracking().Where(r => codes.Contains(r.ClientCode) && r.Day >= first)
            .Select(r => new { r.ClientCode, r.MonitorId, r.Day, r.Uptime }).ToListAsync(ct);
        var byClient = uptimes.GroupBy(u => u.ClientCode, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(u => new ClientUptimeDay(u.MonitorId, u.Day, u.Uptime)).ToList(), StringComparer.Ordinal);

        return new ClientsSupportDto
        {
            Runs = ClientSupport.RunsByDay(runs.Select(r => (r.StartedAt, r.Category)), now, time.LocalTimeZone, RunDays),
            Clients =
            [
                .. clients.Select(c => new ClientDaysDto(c.Code, c.Name, ClientSupport.ClientDays(byClient.GetValueOrDefault(c.Code) ?? [], today, days)))
                    .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            ]
        };
    }
}
