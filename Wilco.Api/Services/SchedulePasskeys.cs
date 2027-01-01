using System.Text.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;

namespace Wilco.Api.Services;

/// <summary>What production arming by passkey changes for the schedules already approved.</summary>
public interface ISchedulePasskeys
{
    /// <summary>Approved schedules and planned maintenances of the productions: how many go on, and which ones have to be signed.</summary>
    Task<PasskeySchedulesDto> PreviewAsync(CancellationToken ct);
}

/// <summary>
///     The core opens by itself the runs approved before the passkey; a connector outside the stack asks for a signature. Schedules made by a key keep the rule
///     of the keys: not counted.
/// </summary>
internal sealed class SchedulePasskeys(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IPasskeyService passkeys,
    ScheduleSeals seals) : ISchedulePasskeys
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<PasskeySchedulesDto> PreviewAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var production = (await db.Endpoints.Where(e => e.Protection == DatacenterProtection.Production).Select(e => e.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var approved = new List<(string Name, ScheduleArmedBy By, IReadOnlyList<string> Servers)>();
        foreach (var row in await db.ActionSchedules.AsNoTracking().Where(s => s.Active).OrderBy(s => s.Name).ToListAsync(ct))
        {
            string?[] servers = [row.DatacenterId, row.TargetKind == PlanTargetKind.Pbs ? row.TargetId : null];
            Add(row.Name, row.AccessJson, seals.Read(row), [.. servers.OfType<string>().Where(production.Contains)]);
        }

        foreach (var row in await db.ScheduledMaintenances.AsNoTracking().Where(m => m.State == ScheduledMaintenanceState.Pending).OrderBy(m => m.Title).ToListAsync(ct))
            Add(row.Title, row.AccessJson, seals.Read(row), production.Contains(row.DatacenterId) ? [row.DatacenterId] : []);

        var remote = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in approved.SelectMany(a => a.Servers).Distinct(StringComparer.Ordinal))
            if (await datacenters.GetAsync(id, ct) is { } datacenter ? !passkeys.IsJudgedHere(datacenter)
                : await pbsServers.GetAsync(id, ct) is { } pbs && !passkeys.IsJudgedHere(pbs))
                remote.Add(id);
        var toSign = approved.Where(a => a.By == ScheduleArmedBy.Code && a.Servers.Any(remote.Contains)).Select(a => a.Name).ToList();
        return new PasskeySchedulesDto(approved.Count - toSign.Count, toSign,
            await db.ModulePlaces.AnyAsync(p => p.Kind == ModuleServers.Pbs || p.Kind == ModuleServers.Docker || p.Kind == ModuleServers.HaProxy, ct));

        void Add(string name, string accessJson, ScheduleArmedBy? by, IReadOnlyList<string> servers)
        {
            if (by is { } how && servers.Count > 0 && JsonSerializer.Deserialize<AccessInputs>(accessJson, _Json)?.KeyId is null)
                approved.Add((name, how, servers));
        }
    }
}
