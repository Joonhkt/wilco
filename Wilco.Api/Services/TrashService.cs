using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Bin (a deleted object, a wall for instance, goes to the bin and remains restorable; beyond the configured duration, it
///     is erased): list, restore, erase, empty, purge. Each person only sees the items whose object they can delete.
/// </summary>
public interface ITrashService
{
    /// <summary>The items the person can see, from the most recent to the oldest.</summary>
    Task<IReadOnlyList<TrashItemDto>> ListAsync(AppUser user, CancellationToken ct);

    /// <summary>Puts the object back (under another name if its own is taken) and removes it from the bin. 403, 404, 409 if its dependency is
    /// gone.</summary>
    Task<TrashRestoreResultDto> RestoreAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>Erases an item for good. 403, 404.</summary>
    Task EraseAsync(long id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Erases for good everything the person sees, up to the item <paramref name="through" /> (last one of the list they were shown; null: all): an
    ///     object put in the bin since stays. Returns the number of items erased.
    /// </summary>
    Task<int> EmptyAsync(AppUser user, CancellationToken ct, long? through = null);

    /// <summary>Erases the items deleted longer ago than "Bin: duration" (background task, once a day); audited.</summary>
    Task<int> PurgeExpiredAsync(CancellationToken ct);
}

/// <summary>Puts an object in the bin: the row is added to the same context as the deletion, so written by the same SaveChanges.</summary>
internal static class TrashBin
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    internal static TrashItemRow Add<T>(WilcoDbContext db, string kind, string name, T snapshot, AppUser user, DateTimeOffset now, string? datacenterId = null,
        string? detail = null)
    {
        var row = new TrashItemRow
        {
            Kind = kind, Name = TextRules.Cut(name, 200), Detail = detail is null ? null : TextRules.Cut(detail, 200), DatacenterId = datacenterId,
            Snapshot = JsonSerializer.Serialize(snapshot, Json), DeletedAt = now, DeletedBy = TextRules.Cut(user.Email, 256), DeletedById = TextRules.Cut(user.Id, 256)
        };
        db.TrashItems.Add(row);
        return row;
    }
}

/// <summary>Snapshot of a wall: the row, and the number of display links revoked with it.</summary>
internal sealed class WallTrashSnapshot
{
    public required WallRow Wall { get; init; }
    public int Links { get; init; }
}

/// <summary>Snapshot of a firewall profile: the row and its applications to VMs (to find "to update" again).</summary>
internal sealed class FirewallProfileTrashSnapshot
{
    public required FirewallProfileRow Profile { get; init; }
    public List<FirewallProfileApplicationRow> Applications { get; init; } = [];
}

/// <summary>Snapshot of a theme: the row (archive included) and the number of accounts that had chosen it.</summary>
internal sealed class ThemeTrashSnapshot
{
    public required ThemeRow Theme { get; init; }
    public int Users { get; init; }
}

internal sealed class TrashService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    IAuditService audit,
    IAccessContext access,
    TimeProvider time,
    ILogger<TrashService> logger) : ITrashService
{
    public async Task<IReadOnlyList<TrashItemDto>> ListAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.TrashItems.AsNoTracking().OrderByDescending(t => t.DeletedAt).ThenByDescending(t => t.Id)
            .Select(t => new TrashItemRow
            {
                Id = t.Id, Kind = t.Kind, Name = t.Name, Detail = t.Detail, DatacenterId = t.DatacenterId, DeletedAt = t.DeletedAt,
                DeletedBy = t.DeletedBy,
                // The snapshot is only read for a wall: its creator tells whom it is shown to.
                Snapshot = t.Kind == TrashKinds.Wall ? t.Snapshot : ""
            })
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        var days = Retention();
        return rows.Where(r => Allowed(r, user)).Select(r => new TrashItemDto
        {
            Id = r.Id, Kind = r.Kind, Name = r.Name, Detail = r.Detail, DeletedBy = r.DeletedBy, DeletedAt = r.DeletedAt,
            DaysLeft = TrashRules.DaysLeft(r.DeletedAt, now, days)
        }).ToList();
    }

    public async Task<TrashRestoreResultDto> RestoreAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var item = await FindAllowedAsync(db, id, user, ct);
        var notes = new List<string>();
        string name;
        // Two simultaneous restores of the same item: the first takes the bin row (lock), the second finds it gone
        // and gets "already restored" instead of a uniqueness violation when inserting the object.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.TrashItems.Where(t => t.Id == id).ExecuteDeleteAsync(ct) == 0)
            throw ApiException.NotFound(Messages.Trash_Error_AlreadyGone);
        db.Entry(item).State = EntityState.Detached;
        try
        {
            name = item.Kind switch
            {
                TrashKinds.Wall => await RestoreWallAsync(db, item, user, notes, ct),
                TrashKinds.FirewallProfile => await RestoreProfileAsync(db, item, user, notes, ct),
                TrashKinds.ActionSchedule => await RestoreScheduleAsync(db, item, notes, ct),
                TrashKinds.Theme => await RestoreThemeAsync(db, item, notes, ct),
                TrashKinds.Probe => await RestoreProbeAsync(db, item, notes, ct),
                _ => throw ApiException.Conflict(Messages.Trash_Error_Unreadable)
            };
        }
        catch (JsonException)
        {
            throw ApiException.Conflict(Messages.Trash_Error_Unreadable);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await audit.LogAsync(user, AuditActions.TrashRestore, AuditEntityTypes.Setting, $"trash/{item.Kind}/{name}",
            new AuditContext { EntityName = Label(item.Kind, item.Name), Detail = AuditDetail.Of(nameof(Messages.AuditText_Trash_Restored), name) });
        return new TrashRestoreResultDto { Kind = item.Kind, Name = name, Notes = notes };
    }

    public async Task EraseAsync(long id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var item = await FindAllowedAsync(db, id, user, ct);
        db.TrashItems.Remove(item);
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(user, AuditActions.TrashErase, AuditEntityTypes.Setting, $"trash/{item.Kind}/{item.Name}",
            new AuditContext { EntityName = Label(item.Kind, item.Name), Detail = AuditDetail.Of(nameof(Messages.AuditText_Trash_Erased)) });
    }

    public async Task<int> EmptyAsync(AppUser user, CancellationToken ct, long? through = null)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.TrashItems.Where(t => through == null || t.Id <= through).Select(t => new { t.Id, t.Kind, t.DatacenterId, Snapshot = t.Kind == TrashKinds.Wall ? t.Snapshot : "" }).ToListAsync(ct);
        var ids = rows.Where(r => Allowed(r.Kind, r.DatacenterId, user) && SeesWall(r.Kind, r.Snapshot, user.Id, LimitedToSomeObjects)).Select(r => r.Id).ToList();
        if (ids.Count == 0)
            return 0;
        var erased = await db.TrashItems.Where(t => ids.Contains(t.Id)).ExecuteDeleteAsync(ct);
        await audit.LogAsync(user, AuditActions.TrashEmpty, AuditEntityTypes.Setting, "trash",
            new AuditContext { Detail = AuditDetail.Of(nameof(Messages.AuditText_Trash_Emptied), erased) });
        return erased;
    }

    public async Task<int> PurgeExpiredAsync(CancellationToken ct)
    {
        var days = Retention();
        var cutoff = TrashRules.ExpiryCutoff(time.GetUtcNow(), days);
        var context = new AuditContext { Detail = AuditDetail.Of(nameof(Messages.AuditText_Trash_Purged), 0, days) };
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var erased = await db.TrashItems.Where(t => t.DeletedAt < cutoff).ExecuteDeleteAsync(ct);
            if (erased > 0)
                await audit.LogAsync(AppUser.System, AuditActions.TrashPurge, AuditEntityTypes.Setting, "trash",
                    context with { Detail = AuditDetail.Of(nameof(Messages.AuditText_Trash_Purged), erased, days) });
            return erased;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Purge de la corbeille impossible");
            await audit.LogAsync(AppUser.System, AuditActions.TrashPurge, AuditEntityTypes.Setting, "trash", context.Failed(ex.Message));
            return 0;
        }
    }

    // --- Restores, one per type ---

    private async Task<string> RestoreWallAsync(WilcoDbContext db, TrashItemRow item, AppUser user, List<string> notes, CancellationToken ct)
    {
        var snapshot = Read<WallTrashSnapshot>(item);
        var row = snapshot.Wall;
        var taken = (await db.Walls.Select(w => w.Name).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var name = TrashRules.RestoredSlug(row.Name, taken, WallRules.MaxNameLength);
        Renamed(notes, row.Name, name);
        if (snapshot.Links > 0)
            notes.Add(Messages.Trash_Note_WallLinks);
        row.Id = 0;
        row.Name = name;
        row.IsMain = false;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        db.Walls.Add(row);
        return name;
    }

    private async Task<string> RestoreProfileAsync(WilcoDbContext db, TrashItemRow item, AppUser user, List<string> notes, CancellationToken ct)
    {
        var snapshot = Read<FirewallProfileTrashSnapshot>(item);
        var row = snapshot.Profile;
        var profiles = await db.FirewallProfiles.Select(p => new { p.Key, p.Name }).ToListAsync(ct);
        var name = TrashRules.RestoredLabel(row.Name, profiles.Select(p => p.Name), FirewallProfileRules.MaxNameLength);
        Renamed(notes, row.Name, name);
        var keyTaken = profiles.Any(p => p.Key == row.Key);
        if (keyTaken)
        {
            // The mark of the rules placed in Proxmox carries the old key: a profile under another key does not find them again.
            row.Key = FirewallProfileRules.Slug(name, profiles.Select(p => p.Key).ToList());
            if (snapshot.Applications.Count > 0)
                notes.Add(Messages.Trash_Note_ProfileUnlinked);
        }
        else
        {
            var ids = snapshot.Applications.Select(a => a.Id).ToList();
            var existing = (await db.FirewallProfileApplications.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
            db.FirewallProfileApplications.AddRange(snapshot.Applications.Where(a => !existing.Contains(a.Id)));
        }

        row.Name = name;
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        db.FirewallProfiles.Add(row);
        return name;
    }

    private async Task<string> RestoreScheduleAsync(WilcoDbContext db, TrashItemRow item, List<string> notes, CancellationToken ct)
    {
        var row = Read<ActionScheduleRow>(item);
        if (!await db.Endpoints.AnyAsync(e => e.Id == row.DatacenterId, ct))
            throw ApiException.Conflict(Messages.Trash_Error_DatacenterGone);
        // Comes back disabled: enabling it takes on the identity and rights of whoever enables it (ActionPlannerService.SetActiveAsync).
        // An old refusal does not make it one that wilco stopped: it was running until a person deleted it.
        if (row.Active)
            row.ForgetRefusal();
        row.Id = 0;
        row.Active = false;
        row.NextRunAt = null;
        row.PbsArmed = false;
        row.Arming = null;
        // Targets chosen before the bin: a VM born since under the same number is not targeted (binned by an old version: its
        // last modification counts).
        row.TargetsSetAt ??= row.UpdatedAt;
        row.UpdatedAt = time.GetUtcNow();
        notes.Add(Messages.Trash_Note_ScheduleDisabled);
        db.ActionSchedules.Add(row);
        return row.Name;
    }

    private static async Task<string> RestoreThemeAsync(WilcoDbContext db, TrashItemRow item, List<string> notes, CancellationToken ct)
    {
        var snapshot = Read<ThemeTrashSnapshot>(item);
        var row = snapshot.Theme;
        if (BuiltInThemes.IsBuiltIn(row.Id) || await db.Themes.AnyAsync(t => t.Id == row.Id, ct))
            throw ApiException.Conflict(Messages.Trash_Error_ThemeExists);
        if (snapshot.Users > 0)
            notes.Add(Messages.Trash_Note_ThemeChoices);
        db.Themes.Add(row);
        return row.Name;
    }

    private static async Task<string> RestoreProbeAsync(WilcoDbContext db, TrashItemRow item, List<string> notes, CancellationToken ct)
    {
        var row = Read<ProbeRow>(item);
        if (!await db.Clients.AnyAsync(c => c.Code == row.ClientCode, ct))
            throw ApiException.Conflict(Messages.Trash_Error_ClientGone);
        var taken = await db.Probes.Where(p => p.ClientCode == row.ClientCode).Select(p => p.Name).ToListAsync(ct);
        var name = TrashRules.RestoredLabel(row.Name, taken, 100);
        Renamed(notes, row.Name, name);
        // Paused: the probe configuration only picks it up again when it is resumed (Probes › Resume).
        row.Id = 0;
        row.Name = name;
        row.Paused = true;
        notes.Add(Messages.Trash_Note_ProbePaused);
        db.Probes.Add(row);
        return name;
    }

    // --- Rights and tools ---

    private async Task<TrashItemRow> FindAllowedAsync(WilcoDbContext db, long id, AppUser user, CancellationToken ct)
    {
        var item = await db.TrashItems.FirstOrDefaultAsync(t => t.Id == id, ct) ?? throw ApiException.NotFound(Messages.Trash_Error_NotFound);
        if (!Allowed(item, user))
            throw ApiException.Forbidden(Messages.Trash_Error_Forbidden);
        return item;
    }

    private bool Allowed(TrashItemRow row, AppUser user) =>
        Allowed(row.Kind, row.DatacenterId, user) && SeesWall(row.Kind, row.Snapshot, user.Id, LimitedToSomeObjects);

    /// <summary>Account that does not read the whole infrastructure: like the Walls page, it only sees the walls it created.</summary>
    private bool LimitedToSomeObjects => !access.Scope(Capabilities.Infrastructure).IsEverything;

    /// <summary>
    ///     A wall in the bin follows the rule of the Walls page (<see cref="WallScope.Sees" />): a limited account only sees, restores or erases
    ///     its own; the other types have no owner.
    /// </summary>
    internal static bool SeesWall(string kind, string snapshot, string callerId, bool limited)
    {
        if (kind != TrashKinds.Wall || !limited)
            return true;
        try
        {
            return JsonSerializer.Deserialize<WallTrashSnapshot>(snapshot, TrashBin.Json)?.Wall is { } wall && WallScope.Sees(wall.IsMain, wall.CreatedById, callerId, true);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    ///     The right to delete the object (<see cref="TrashRules.FunctionOf" />): firewall profile, the function on everything; schedule, the
    ///     function on ITS datacenter, as for deleting it.
    /// </summary>
    private bool Allowed(string kind, string? datacenterId, AppUser user) =>
        TrashRules.CanHandle(kind, user.Roles) && TrashRules.FunctionOf(kind) switch
        {
            { Everything: true } f => access.Allows(f.Function, ScopeType.All),
            { } f => datacenterId is null || access.Allows(f.Function, ScopeType.Datacenter, datacenterId, datacenterId),
            null => true
        };

    private int Retention() => (int)settings.GetInteger(TrashSettings.RetentionDays);

    private static T Read<T>(TrashItemRow item) =>
        JsonSerializer.Deserialize<T>(item.Snapshot, TrashBin.Json) ?? throw ApiException.Conflict(Messages.Trash_Error_Unreadable);

    private static void Renamed(List<string> notes, string before, string after)
    {
        if (!string.Equals(before, after, StringComparison.Ordinal))
            notes.Add(F(Messages.Trash_Note_Renamed, after));
    }

    internal static string Label(string kind, string name) => F("{0} « {1} »", KindLabel(kind), name);

    internal static string KindLabel(string kind) => kind switch
    {
        TrashKinds.Wall => Messages.Trash_Kind_Wall,
        TrashKinds.FirewallProfile => Messages.Trash_Kind_FirewallProfile,
        TrashKinds.ActionSchedule => Messages.Trash_Kind_ActionSchedule,
        TrashKinds.Theme => Messages.Trash_Kind_Theme,
        TrashKinds.Probe => Messages.Trash_Kind_Probe,
        _ => kind
    };
}
