using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>At startup: applies the PostgreSQL migrations, then the roles and rights of the separate accounts.</summary>
internal sealed class DatabaseInitializer(DatabaseAccounts accounts, ILogger<DatabaseInitializer> logger)
{
    /// <summary>A failure must prevent the API from serving.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        // With the owner account: migrations, then roles and rights of the separate accounts.
        await using (var db = accounts.CreateOwnerContext())
        {
            await db.Database.MigrateAsync(ct);
            await WarnReservedClientCodesAsync(db, ct);
        }

        await accounts.ApplyAsync(logger, ct);
    }

    /// <summary>
    ///     Upgrade check: a client whose code has become reserved has its page hidden by a page of the app. It is named
    ///     in the log at each startup, so that a new code gets chosen for it; nothing is renamed by default.
    /// </summary>
    private async Task WarnReservedClientCodesAsync(WilcoDbContext db, CancellationToken ct)
    {
        var codes = await db.Clients.AsNoTracking().Select(c => c.Code).ToListAsync(ct);
        if (Entities.Validation.ClientValidator.ReservedAmong(codes) is { Count: > 0 } reserved)
            logger.LogWarning("Clients au code réservé, fiche cachée par une page de l'application : {Codes}. Choisir un nouveau code pour chacun",
                string.Join(", ", reserved));
    }
}
