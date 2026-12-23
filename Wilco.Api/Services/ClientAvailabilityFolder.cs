using System.Collections.Concurrent;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Availability of a client kept per month: days that are too old are added to the average of their month then deleted. A
///     lock per client makes the whole atomic between two simultaneous readings (otherwise both would read the same days and count them
///     twice, the transaction alone not preventing it under read committed).
/// </summary>
internal static class ClientAvailabilityFolder
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _Locks = new(StringComparer.Ordinal);

    public static async Task FoldAndPurgeAsync(IDbContextFactory<WilcoDbContext> contexts, string clientCode, DateOnly first, DateOnly firstMonth, CancellationToken ct)
    {
        var gate = _Locks.GetOrAdd(clientCode, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var purged = await db.ClientServiceDays.Where(r => r.ClientCode == clientCode && r.Day < first)
                .Select(r => new ClientUptimeDay(r.MonitorId, r.Day, r.Uptime)).ToListAsync(ct);
            foreach (var month in ClientAvailability.Fold(purged).Where(m => m.Month >= firstMonth))
            {
                var row = await db.ClientServiceMonths.FindAsync([clientCode, month.MonitorId, month.Month], ct);
                if (row is null)
                    db.ClientServiceMonths.Add(new ClientServiceMonthRow { ClientCode = clientCode, MonitorId = month.MonitorId, Month = month.Month, Sum = month.Sum, Count = month.Count });
                else
                    (row.Sum, row.Count) = (row.Sum + month.Sum, row.Count + month.Count);
            }

            await db.SaveChangesAsync(ct);
            await db.ClientServiceDays.Where(r => r.ClientCode == clientCode && r.Day < first).ExecuteDeleteAsync(ct);
            await db.ClientServiceMonths.Where(r => r.ClientCode == clientCode && r.Month < firstMonth).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);
        }
        finally
        {
            gate.Release();
        }
    }
}
