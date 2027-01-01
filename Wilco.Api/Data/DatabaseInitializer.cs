using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Wilco.Api.Data;

/// <summary>At startup: applies the PostgreSQL migrations, then the roles and rights of the separate accounts.</summary>
internal sealed class DatabaseInitializer(DatabaseAccounts accounts, ILogger<DatabaseInitializer> logger)
{
    /// <summary>This startup added the arming of schedules: those already there are to be sorted, once (<see cref="Services.ScheduleUpgrade" />).</summary>
    public bool HasAddedScheduleArming { get; private set; }

    /// <summary>A failure must prevent the API from serving.</summary>
    public async Task InitializeAsync(CancellationToken ct)
    {
        // With the owner account: migrations, then roles and rights of the separate accounts.
        await using (var db = accounts.CreateOwnerContext())
        {
            await RefuseUnknownProtectionsAsync(db, ct);
            HasAddedScheduleArming = (await db.Database.GetPendingMigrationsAsync(ct)).Any(m => m.EndsWith("_ScheduleArming", StringComparison.Ordinal));
            await db.Database.MigrateAsync(ct);
            await WarnReservedClientCodesAsync(db, ct);
        }

        await accounts.ApplyAsync(logger, ct);
    }

    /// <summary>Suffix of the migrations that carry a protection: a version that does not know one would lose it, or fail on its tables.</summary>
    internal const string RequiredSuffix = "_Required";

    /// <summary>
    ///     Database already used by a newer version: refused before any write if one of its protections is unknown here, with what to do; the other
    ///     unknown migrations only add, they are named in the log.
    /// </summary>
    private async Task RefuseUnknownProtectionsAsync(WilcoDbContext db, CancellationToken ct)
    {
        var known = db.Database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var unknown = (await db.Database.GetAppliedMigrationsAsync(ct)).Where(m => !known.Contains(m)).ToList();
        if (unknown.Count == 0)
            return;
        var required = unknown.Where(m => m.EndsWith(RequiredSuffix, StringComparison.Ordinal)).ToList();
        if (required.Count == 0)
        {
            logger.LogWarning("Base déjà utilisée par une version plus récente, migrations inconnues ici, sans effet sur les protections : {Migrations}", string.Join(", ", unknown));
            return;
        }

        // The name starts with its date (yyyyMMddHHmmss): the version to take is that day's or a later one.
        var last = required.Max(StringComparer.Ordinal)!;
        var date = DateTime.TryParseExact(last.Split('_')[0], "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? $" (publiée après le {day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)})"
            : "";
        throw new InvalidOperationException(
            $"La base a servi à une version plus récente, dont celle-ci ne connaît pas une protection : {string.Join(", ", required)}. " +
            $"Rien n'a été changé dans la base. Reprendre la version utilisée en dernier ou une plus récente{date}, ou restaurer la sauvegarde faite avant la mise à jour.");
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
