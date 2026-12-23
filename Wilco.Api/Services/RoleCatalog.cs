using Entities.Constants;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Role as the permission computation reads it: name and ticked functions (Admin infra: always all).</summary>
public sealed record RoleDefinition(string Id, string Name, IReadOnlyList<string> Functions, bool BuiltIn);

/// <summary>
///     Database roles, kept in memory (read again after each change made in the Permissions page, and at the latest after the duration of the
///     "Effective permissions cache" parameter). Missing built-in roles are created on the first read (and at startup).
/// </summary>
public interface IRoleCatalog
{
    Task<IReadOnlyDictionary<string, RoleDefinition>> GetAsync(CancellationToken ct);

    /// <summary>Functions of each role, for <see cref="AccessRules.Grants(IEnumerable{Entities.Models.AssignmentDto}, IReadOnlyDictionary{string, IReadOnlyList{string}})" />.</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FunctionsAsync(CancellationToken ct);

    void Invalidate();
}

internal sealed class RoleCatalog(IDbContextFactory<WilcoDbContext> contexts, ISettingsService settings, TimeProvider time, ILogger<RoleCatalog> logger)
    : IRoleCatalog
{
    private const string Key = "roles";
    private readonly AsyncTtlCache<IReadOnlyDictionary<string, RoleDefinition>> _Cache = new(time);

    public Task<IReadOnlyDictionary<string, RoleDefinition>> GetAsync(CancellationToken ct) =>
        _Cache.GetOrAddAsync(Key, TimeSpan.FromSeconds(Math.Max(1, settings.GetInteger(RightsSettings.AccessCacheSeconds))), LoadAsync, ct);

    public async Task<IReadOnlyDictionary<string, IReadOnlyList<string>>> FunctionsAsync(CancellationToken ct) =>
        (await GetAsync(ct)).ToDictionary(r => r.Key, r => r.Value.Functions, StringComparer.Ordinal);

    public void Invalidate() => _Cache.Invalidate(Key);

    private async Task<IReadOnlyDictionary<string, RoleDefinition>> LoadAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Roles.AsNoTracking().ToListAsync(ct);
        // In French, the language of the database, whatever that of the person whose request creates them.
        var missing = FunctionCatalog.BuiltInRoles.Where(b => rows.All(r => r.Id != b.Id)).Select(b => FunctionCatalog.BuiltInOrigin(b.Id) ?? b).ToList();
        if (missing.Count > 0)
            rows.AddRange(await AddBuiltInAsync(db, missing, ct));

        return rows.ToDictionary(r => r.Id,
            r => new RoleDefinition(r.Id, r.Name, r.Id == Profiles.AdminInfra ? Capabilities.All : [.. r.Functions.Where(FunctionCatalog.IsKnown)], r.BuiltIn),
            StringComparer.Ordinal);
    }

    /// <summary>
    ///     Missing built-in roles (first commissioning, or new built-in role of a version): created with their original functions.
    ///     A name already taken by a custom role receives the suffix "(intégré)".
    /// </summary>
    private async Task<IReadOnlyList<RoleRow>> AddBuiltInAsync(WilcoDbContext db, IReadOnlyList<BuiltInRole> missing, CancellationToken ct)
    {
        var names = await db.Roles.Select(r => r.Name).ToListAsync(ct);
        var added = missing.Select(b => new RoleRow
        {
            Id = b.Id,
            Name = names.Contains(b.Name, StringComparer.CurrentCultureIgnoreCase) ? F(Messages.Roles_BuiltInNameTaken, b.Name) : b.Name,
            Description = b.Description,
            Functions = [.. b.Functions],
            BuiltIn = true,
            CreatedAt = time.GetUtcNow(),
            CreatedBy = "system"
        }).ToList();
        db.Roles.AddRange(added);
        try
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Rôles intégrés créés : {Roles}", string.Join(", ", added.Select(r => r.Id)));
            return added;
        }
        catch (DbUpdateException ex)
        {
            // Created at the same time by another read (startup): we read again those that now exist.
            logger.LogDebug(ex, "Rôles intégrés déjà créés par une autre lecture");
            db.ChangeTracker.Clear();
            var ids = missing.Select(m => m.Id).ToList();
            return await db.Roles.AsNoTracking().Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        }
    }
}

/// <summary>At startup: built-in roles created if missing (without waiting for the first permission read).</summary>
internal sealed class RolesSeeder(IRoleCatalog roles, ILogger<RolesSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await roles.GetAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The database will come back: the first permission read will create them.
            logger.LogWarning(ex, "Rôles intégrés non vérifiés au démarrage");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
