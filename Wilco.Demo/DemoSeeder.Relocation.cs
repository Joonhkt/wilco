using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;


namespace Wilco.Demo;

internal sealed partial class DemoSeeder
{
    /// <summary>Original VM of the demo: stopped on departure for this number of days, reminder due.</summary>
    private const int DemoRelocationDays = 8;

    /// <summary>
    ///     Demo: a finished move, from the first fake datacenter to the last one, whose original VM has been
    ///     stopped for 8 days: the inventory says "moved to …", the bell and the email send the reminder. Only once (no move
    ///     kept); false: datacenters not read yet.
    /// </summary>
    private async Task<bool> SeedRelocationAsync(CancellationToken ct)
    {
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            if (await db.Relocations.AnyAsync(ct))
                return true;
            var all = await datacenters.GetAllAsync(ct);
            var demo = options.Value.DemoDatacenters;
            var source = all.FirstOrDefault(d => d.Name == demo[0].Name);
            var destination = all.FirstOrDefault(d => d.Name == demo[^1].Name);
            if (source is null || destination is null || source.Id == destination.Id)
                return false;
            var guest = (await inventory.GetGuestsAsync(source, ct))
                .Where(g => g is { Type: GuestType.Qemu, IsTemplate: false, Status: "stopped", Lock: null })
                .OrderBy(g => g.VmId).FirstOrDefault();
            if (guest is null)
                return false;

            var finished = time.GetUtcNow().AddDays(-DemoRelocationDays);
            var reminderDays = (int)Math.Max(1, settings.GetInteger(Entities.Settings.OperationsSettings.RelocationReminderDays));
            var user = authentication.Value.DevUser;
            db.Relocations.Add(new RelocationRow
            {
                UserId = DevAuthenticationHandler.PrincipalId(user), UserEmail = user, SourceId = source.Id, SourceName = source.Name,
                VmId = guest.VmId, Name = guest.Name, Type = guest.Type, DestinationId = destination.Id, DestinationName = destination.Name,
                Mode = RelocationMode.Direct, State = RelocationState.Done, StartedAt = finished.AddMinutes(-12), FinishedAt = finished,
                ReminderAt = finished.AddDays(reminderDays), KeptOnSource = true, KeptBytes = guest.DiskTotal
            });
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Démo : déménagement terminé de {Guest} ({Source} → {Destination}), originale arrêtée depuis {Days} jours",
                guest.Name, source.Name, destination.Name, DemoRelocationDays);
            return true;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException)
        {
            logger.LogDebug("Démo : déménagement pas encore ajouté ({Message})", ex.Message);
            return false;
        }
    }
}
