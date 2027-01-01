using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Wall screens (walls table): list, read, create, save, delete (never the main one), duplicate. Each change is audited.</summary>
public interface IWallService
{
    /// <summary>All walls: the main one first, then by name.</summary>
    Task<IReadOnlyList<WallDto>> ListAsync(CancellationToken ct);

    /// <summary>A wall by its name. 404 if it does not exist.</summary>
    Task<WallDto> GetAsync(string name, CancellationToken ct);

    /// <summary>The wall of a valid display link (the TV): the link is the right, the wall's author is not checked again.</summary>
    Task<WallDto> GetLinkedAsync(string name, CancellationToken ct);

    /// <summary>Creates a wall. 400 if invalid, 409 if the name is taken.</summary>
    Task<WallDto> CreateAsync(WallSaveRequest request, AppUser user, CancellationToken ct);

    /// <summary>Saves a wall (renaming included; the main one keeps its name). 400, 404, 409 (name taken, or wall modified since it was read:
    /// <see cref="WallSaveRequest.ExpectedUpdatedAt" />).</summary>
    Task<WallDto> SaveAsync(string name, WallSaveRequest request, AppUser user, CancellationToken ct);

    /// <summary>Puts a wall in the bin. 404 if it does not exist, 409 for the main one.</summary>
    Task DeleteAsync(string name, AppUser user, CancellationToken ct);

    /// <summary>Copy of a wall under the first free name <c>&lt;nom&gt;-copie[-n]</c>; the copy is never the main one.</summary>
    Task<WallDto> DuplicateAsync(string name, AppUser user, CancellationToken ct);
}

internal sealed class WallService(IDbContextFactory<WilcoDbContext> contexts, IAuditService audit, TimeProvider time, IAccessContext access,
    IDatacenterRepository datacenters, ICurrentUserAccessor users) : IWallService
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<WallDto>> ListAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.Walls.AsNoTracking().OrderByDescending(w => w.IsMain).ThenBy(w => w.Name).ToListAsync(ct);
        var scope = access.Scope(Capabilities.Infrastructure);
        var visible = scope.IsEverything ? null : await VisibleNumbersAsync(scope, ct);
        return rows.Where(r => Sees(r, scope)).Select(r => WallScope.Restrict(ToDto(r), visible)).ToList();
    }

    /// <summary>Numbers of the datacenters the limited caller touches; null: no limit.</summary>
    private async Task<IReadOnlySet<int>> VisibleNumbersAsync(AccessScope scope, CancellationToken ct) =>
        (await datacenters.GetAllAsync(ct)).Where(d => scope.TouchesDatacenter(d.Id)).Select(d => d.Number).ToHashSet();

    public Task<WallDto> GetAsync(string name, CancellationToken ct) => ReadAsync(name, owned: true, ct);

    public Task<WallDto> GetLinkedAsync(string name, CancellationToken ct) => ReadAsync(name, owned: false, ct);

    private async Task<WallDto> ReadAsync(string name, bool owned, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var dto = ToDto(await FindAsync(db, name, ct, owned: owned));
        // A display link is the right: its wall is rendered whole, the link limits it to its datacenters (WallLinkService).
        if (!owned)
            return dto;
        var scope = access.Scope(Capabilities.Infrastructure);
        return scope.IsEverything ? dto : WallScope.Restrict(dto, await VisibleNumbersAsync(scope, ct));
    }

    public async Task<WallDto> CreateAsync(WallSaveRequest request, AppUser user, CancellationToken ct)
    {
        Validate(request, isMain: false);
        var row = new WallRow { Name = request.Name, Title = request.Title, CreatedById = user.Id };
        Apply(row, request, user);
        await using var db = await contexts.CreateDbContextAsync(ct);
        db.Walls.Add(row);
        await SaveUniqueAsync(db, row.Name, ct);
        await LogAsync(user, row, AuditDetail.Of(nameof(Messages.AuditText_Wall_Created), request.Blocks.Count, row.Name));
        return ToDto(row);
    }

    public async Task<WallDto> SaveAsync(string name, WallSaveRequest request, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, name, ct, tracked: true);
        // Save made on a stale read: refused, never a silent overwrite of another person's work.
        if (request.ExpectedUpdatedAt is { } expected && !WallRules.SameVersion(expected, row.UpdatedAt))
            throw ApiException.Conflict(Messages.Wall_Error_Stale);
        // Limited account: the wall it modified only contains what it sees; the blocks reserved to other datacenters stay.
        var scope = access.Scope(Capabilities.Infrastructure);
        var visible = scope.IsEverything ? null : await VisibleNumbersAsync(scope, ct);
        if (visible is not null)
            request = request with { Blocks = WallScope.Merge(ToDto(row).Blocks, request.Blocks, visible) };
        Validate(request, row.IsMain);
        var previous = row.Name;
        if (!row.IsMain)
            row.Name = request.Name;
        Apply(row, request, user);
        await SaveUniqueAsync(db, row.Name, ct);
        await LogAsync(user, row, previous == row.Name
            ? AuditDetail.Of(nameof(Messages.AuditText_Wall_Saved), request.Blocks.Count)
            : AuditDetail.Of(nameof(Messages.AuditText_Wall_Renamed), request.Blocks.Count, previous, row.Name));
        // Response bounded like a read: a limited account never receives the blocks it does not see.
        return WallScope.Restrict(ToDto(row), visible);
    }

    public async Task DeleteAsync(string name, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await FindAsync(db, name, ct, tracked: true);
        if (row.IsMain)
            throw ApiException.Conflict(Messages.Wall_Error_MainDelete);
        // Bin: the wall goes there, its display links are revoked with it (cascade); "Cancel" restores it.
        var links = await db.WallLinks.CountAsync(l => l.WallId == row.Id && l.RevokedAt == null, ct);
        TrashBin.Add(db, TrashKinds.Wall, row.Name, new WallTrashSnapshot { Wall = row, Links = links }, user, time.GetUtcNow());
        db.Walls.Remove(row);
        await db.SaveChangesAsync(ct);
        await LogAsync(user, row, AuditDetail.Of(nameof(Messages.AuditText_Wall_Deleted)));
    }

    public async Task<WallDto> DuplicateAsync(string name, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var source = await FindAsync(db, name, ct);
        var taken = (await db.Walls.AsNoTracking().Select(w => w.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var copy = new WallRow
        {
            Name = CopyName(source.Name, taken), Title = source.Title, RefreshSeconds = source.RefreshSeconds, ForceDark = source.ForceDark,
            BlocksJson = source.BlocksJson, GridColumns = source.GridColumns, PagesJson = source.PagesJson, UpdatedAt = time.GetUtcNow(), UpdatedBy = user.Email,
            CreatedById = user.Id
        };
        db.Walls.Add(copy);
        await SaveUniqueAsync(db, copy.Name, ct);
        await LogAsync(user, copy, AuditDetail.Of(nameof(Messages.AuditText_Wall_Duplicated), source.Name));
        // Response bounded like a read: a limited account never receives the blocks it does not see.
        var scope = access.Scope(Capabilities.Infrastructure);
        return scope.IsEverything ? ToDto(copy) : WallScope.Restrict(ToDto(copy), await VisibleNumbersAsync(scope, ct));
    }

    /// <summary>"Wall screen" audit line (code 9494): the wall by its name, its title and what changed.</summary>
    private Task LogAsync(AppUser user, WallRow row, AuditDetail detail) =>
        audit.LogAsync(user, AuditActions.WallEdit, AuditEntityTypes.Dashboard, $"wall/{row.Name}", new AuditContext { EntityName = row.Title, Detail = detail });

    private static void Validate(WallSaveRequest request, bool isMain)
    {
        if (WallRules.Validate(request, isMain) is { } error)
            throw ApiException.Validation(error);
    }

    private void Apply(WallRow row, WallSaveRequest request, AppUser user)
    {
        row.Title = request.Title.Trim();
        row.RefreshSeconds = request.RefreshSeconds;
        row.ForceDark = request.ForceDark;
        // Wall in columns: empty pages removed, X/Y recomputed from the columns (an earlier version still displays it).
        if (request.Pages is { } pages)
        {
            var (blocks, kept) = WallColumns.Prepare(request.Blocks, pages);
            row.BlocksJson = JsonSerializer.Serialize(blocks, _Json);
            row.PagesJson = JsonSerializer.Serialize(kept, _Json);
        }
        else
        {
            row.BlocksJson = JsonSerializer.Serialize(WallGrid.CompactPages(request.Blocks), _Json);
            row.PagesJson = null;
        }

        row.GridColumns = WallGrid.Columns;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
    }

    /// <summary>The wall by its name; one that a limited account does not see answers exactly like an unknown name (no oracle).</summary>
    private async Task<WallRow> FindAsync(WilcoDbContext db, string name, CancellationToken ct, bool tracked = false, bool owned = true)
    {
        var query = tracked ? db.Walls : db.Walls.AsNoTracking();
        var row = await query.FirstOrDefaultAsync(w => w.Name == name, ct);
        return row is not null && (!owned || Sees(row, access.Scope(Capabilities.Infrastructure))) ? row : throw ApiException.NotFound(F(Messages.Wall_Error_NotFound, name));
    }

    /// <summary>
    ///     First free name "-copie", "-copie-2"…; limited account: a random mark, without looking at the taken names (otherwise a
    ///     "-copie-2" gives away a hidden wall).
    /// </summary>
    private string CopyName(string source, HashSet<string> taken)
    {
        if (access.Scope(Capabilities.Infrastructure).IsEverything)
            return WallRules.CopyName(source, taken);
        string name;
        do
            name = WallRules.LimitedCopyName(source, Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3)));
        while (taken.Contains(name));
        return name;
    }

    private bool Sees(WallRow row, AccessScope scope) => WallScope.Sees(row.IsMain, row.CreatedById, users.Current.Id, !scope.IsEverything);

    /// <summary>
    ///     Saves; an already taken name (unique index, even in a race between two people) gives 409. Limited account: a refusal that does not say
    ///     that a wall has this name (the address /wall/&lt;nom&gt; is unique for everyone, the name of a wall it does not see is not confirmed to it).
    /// </summary>
    private async Task SaveUniqueAsync(WilcoDbContext db, string name, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            throw ApiException.Conflict(access.Scope(Capabilities.Infrastructure).IsEverything
                ? F(Messages.Wall_Error_NameTaken, name)
                : Messages.Wall_Error_NameUnavailable);
        }
    }

    // A wall of the old grid (12 columns) is rescaled to 16 at each read; it keeps its shape in the database until the next save.
    private static WallDto ToDto(WallRow row)
    {
        IReadOnlyList<WallBlockDto> blocks = JsonSerializer.Deserialize<List<WallBlockDto>>(row.BlocksJson, _Json) ?? [];
        var pages = row.PagesJson is null ? null : JsonSerializer.Deserialize<List<WallPageDto>>(row.PagesJson, _Json);
        return new WallDto(row.Id, row.Name, row.Title, row.IsMain, row.RefreshSeconds, row.ForceDark,
            row.GridColumns < WallGrid.Columns ? WallGrid.MigrateLegacy(blocks) : blocks, row.UpdatedAt, pages);
    }
}
