using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.LinkedModules;

/// <summary>
///     Which place of a module serves a server that wilco knows: <c>kind</c> is the product, <c>record</c> its identifier there. A record without a row was
///     never given to a module: the client of the core goes on.
/// </summary>
internal sealed class ModulePlaces(IDbContextFactory<WilcoDbContext> contexts, ModuleLinks links, IAuditService audit)
{
    /// <summary>The place that serves this record. Null: never given to a module. Given to one that is gone: an error, never a way back to the client of the core.</summary>
    public async Task<string?> OfAsync(string kind, string record, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        if (await db.ModulePlaces.AsNoTracking().FirstOrDefaultAsync(p => p.Kind == kind && p.Record == record, ct) is not { } row)
            return null;
        if (await ServingAsync(row.Place, ct) != row.Module)
            throw new ApiException(ModuleErrorCodes.UnknownPlace, string.Format(CultureInfo.CurrentCulture, Messages.Error_Module_RecordLeft, WayBack(kind, record)),
                StatusCodes.Status404NotFound, context: row.Place);
        return row.Place;
    }

    /// <summary>True even if the module of this record is no longer there.</summary>
    public async Task<bool> IsGivenAsync(string kind, string record, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ModulePlaces.AnyAsync(p => p.Kind == kind && p.Record == record, ct);
    }

    /// <summary>What wilco knows behind a place.</summary>
    public async Task<IReadOnlyList<ModulePlaceRow>> BehindAsync(string place, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ModulePlaces.AsNoTracking().Where(p => p.Place == place).ToListAsync(ct);
    }

    /// <summary>
    ///     Gives a record to the module that serves this place, instead of the previous one; two records never share a place. The caller checked the right, and
    ///     audits.
    /// </summary>
    public async Task GiveAsync(string kind, string record, string place, CancellationToken ct)
    {
        var module = await ServingAsync(place, ct) ?? throw ModuleErrors.Of(new ModuleRefusedException(ModuleErrorCodes.UnknownPlace));
        await GiveAsync(kind, record, module, place, ct);
    }

    /// <summary>The same, for a place that <paramref name="module" /> has just added: it may not declare it yet.</summary>
    public async Task GiveAsync(string kind, string record, string module, string place, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO module_places (kind, record, module, place) VALUES ({kind}, {record}, {module}, {place})
            ON CONFLICT (kind, record) DO UPDATE SET module = EXCLUDED.module, place = EXCLUDED.place
            """, ct);
    }

    /// <summary>May a person link this record to this place? No living module has the record, and the place serves no other one.</summary>
    public async Task<bool> IsFreeAsync(string kind, string record, string module, string place, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await LeftAsync(db, kind, record, module, place, ct) is not null;
    }

    /// <summary>
    ///     Links a record that wilco reached itself to a place that its module has already. False: not free any more, and nothing changed; of two links at once,
    ///     only one is made. The caller checked the right, and audits.
    /// </summary>
    public async Task<bool> LinkAsync(string kind, string record, string module, string place, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await LeftAsync(db, kind, record, module, place, ct) is not { } left)
            return false;
        foreach (var row in left)
            await db.ModulePlaces.Where(p => p.Kind == row.Kind && p.Record == row.Record && p.Module == row.Module && p.Place == row.Place).ExecuteDeleteAsync(ct);
        if (await db.Database.ExecuteSqlAsync($"""
                INSERT INTO module_places (kind, record, module, place) VALUES ({kind}, {record}, {module}, {place}) ON CONFLICT DO NOTHING
                """, ct) == 0)
            return false;
        await transaction.CommitAsync(ct);
        return true;
    }

    // What is left in the way of a new link and serves nothing: the link of this record to a module that is gone, and that of a Docker host that was
    // forgotten. Null: something still serves.
    private async Task<IReadOnlyList<ModulePlaceRow>?> LeftAsync(WilcoDbContext db, string kind, string record, string module, string place, CancellationToken ct)
    {
        if ((await links.Hub.AllAsync(ct)).Any(v => v.Module.Origin.DockerPlace == place))
            return null;
        var rows = await db.ModulePlaces.AsNoTracking().Where(p => (p.Kind == kind && p.Record == record) || (p.Module == module && p.Place == place)).ToListAsync(ct);
        foreach (var row in rows)
        {
            var isLeft = row.Kind == kind && row.Record == record
                ? await ServingAsync(row.Place, ct) != row.Module
                : row.Kind == ModuleServers.Docker && !(await HostsAsync(db, ct)).Contains(row.Record);
            if (!isLeft)
                return null;
        }

        return rows;
    }

    private static async Task<IReadOnlySet<string>> HostsAsync(WilcoDbContext db, CancellationToken ct) =>
        (await db.DockerHosts.AsNoTracking().Select(h => new { h.DatacenterId, h.VmId }).ToListAsync(ct))
        .Select(h => FormattableString.Invariant($"{h.DatacenterId}/{h.VmId}")).ToHashSet(StringComparer.Ordinal);

    /// <summary>For a record that is deleted. False: no module had it.</summary>
    public async Task<bool> ForgetAsync(string kind, string record, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.ModulePlaces.Where(p => p.Kind == kind && p.Record == record).ExecuteDeleteAsync(ct) > 0;
    }

    /// <summary>
    ///     The places of a module that no server of wilco uses, for the products whose servers wilco declares: one that could not be taken back stays in sight.
    ///     The Docker host on which wilco installs its modules has no form.
    /// </summary>
    public async Task<IReadOnlySet<string>> UnusedAsync(ModuleView view, CancellationToken ct)
    {
        var product = view.Module.Declared.Product;
        if (product is not (ModuleServers.Docker or ModuleServers.Pbs or ModuleServers.HaProxy or ModuleServers.Traefik))
            return new HashSet<string>();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var used = await db.ModulePlaces.AsNoTracking().Where(p => p.Module == view.Module.Id).ToListAsync(ct);
        if (product == ModuleServers.Docker)
        {
            // A host that was forgotten keeps its link, to come back to the same module.
            var hosts = await HostsAsync(db, ct);
            used.RemoveAll(p => !hosts.Contains(p.Record));
        }

        var installs = (await links.Hub.AllAsync(ct)).Select(v => v.Module.Origin.DockerPlace);
        return view.Protections.Keys.Except(used.Select(p => p.Place)).Except(installs.OfType<string>()).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>A module was replaced: the new one serves the same records.</summary>
    public async Task HandOverAsync(string old, string now, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.ModulePlaces.Where(p => p.Module == old).ExecuteUpdateAsync(s => s.SetProperty(p => p.Module, now), ct);
    }

    /// <summary>The core reaches this record by itself again. Only by <see cref="TakeBackCommand" />, wilco stopped: no order leaves meanwhile.</summary>
    public async Task<bool> TakeBackAsync(string kind, string record, CancellationToken ct)
    {
        if (!await ForgetAsync(kind, record, ct))
            return false;
        await audit.LogAsync(AppUser.System, AuditActions.Update, AuditEntityTypes.Security, record,
            new AuditContext { EntityName = record, Success = true, Detail = AuditDetail.Of(nameof(Messages.AuditText_Module_TakenBack), kind, record) });
        return true;
    }

    /// <summary>On the server of wilco, once the module has given its secrets back.</summary>
    internal static string WayBack(string kind, string record) => $"docker compose run --rm api modules take-back {kind} {record}";

    /// <summary>All of it, to paste: wilco has to be stopped meanwhile.</summary>
    public static string WayBackCommands(string kind, string record) => $"docker compose stop api\n{WayBack(kind, record)}\ndocker compose up -d";

    // The linked module of this place.
    private async Task<string?> ServingAsync(string place, CancellationToken ct) =>
        (await links.Hub.AllAsync(ct)).FirstOrDefault(v => v.Module.IsLinked && v.Protections.ContainsKey(place))?.Module.Id;
}
