using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     API startup: a put-back under HA left pending (VM page, Health: the API stopped between the
///     removal and the put-back) is done, through the veto like any write (refused without arming: the row stays, Health offers "Put back
///     under HA"). Those of a maintenance are left to the resumed job, which migrates then puts back.
/// </summary>
internal sealed class HaPutBackResume(IHaPutBackStore store, IGuestOperationsService guests, ILogger<HaPutBackResume> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        IReadOnlyList<HaPutBack> pending;
        try
        {
            pending = await store.ListAsync(null, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Remises sous HA en attente illisibles : {Message}", ex.Message);
            return;
        }

        foreach (var row in pending.Where(p => p.Origin == IHaPutBackStore.Repair))
        {
            try
            {
                await guests.PutBackPendingAsync(row.DatacenterId, row.VmId, AppUser.System, stoppingToken);
                logger.LogInformation("{Sid} ({Datacenter}) remise sous HA au démarrage", row.Options.Sid, row.DatacenterId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("{Sid} ({Datacenter}) toujours hors HA : {Message}", row.Options.Sid, row.DatacenterId, ex.Message);
            }
        }
    }
}
