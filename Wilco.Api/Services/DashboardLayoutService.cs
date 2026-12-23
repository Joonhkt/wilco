using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;

namespace Wilco.Api.Services;

/// <summary>
///     Person whose dashboard is read or set: their sign-in identifier (in "view as", that of the viewed person) and
///     their roles (those of the request, already those of the viewed person in "view as").
/// </summary>
public sealed record DashboardViewer(string PersonId, Func<string, bool> IsInRole)
{
    /// <summary>Do they have a role of this set (<c>UserRoles.ReadInventory</c>…)?</summary>
    public bool InAny(string roleSet) => roleSet.Split(',').Any(IsInRole);
}

public interface IDashboardLayoutService
{
    /// <summary>Layout displayed: theirs, otherwise that of their role saved by an admin, otherwise the shipped one; filtered by their rights.</summary>
    Task<DashboardLayoutDto> GetAsync(string board, DashboardViewer viewer, CancellationToken ct);

    /// <summary>Saves their layout (validated; refused if a widget requires a right they do not have).</summary>
    Task<DashboardLayoutDto> SaveAsync(string board, DashboardLayoutRequest request, DashboardViewer viewer, AppUser user, CancellationToken ct);

    /// <summary>Forgets their layout: the default layout of their role applies again.</summary>
    Task<DashboardLayoutDto> ResetAsync(string board, DashboardViewer viewer, CancellationToken ct);

    /// <summary>Default layout of each role (admins).</summary>
    Task<IReadOnlyList<DashboardDefaultDto>> GetDefaultsAsync(string board, CancellationToken ct);

    /// <summary>Saves the default layout of a role; the widgets this role cannot see are removed from it. Audited.</summary>
    Task<DashboardDefaultDto> SaveDefaultAsync(string board, string role, DashboardLayoutRequest request, AppUser user, CancellationToken ct);

    /// <summary>Goes back to the layout shipped with the application for this role. Audited.</summary>
    Task<DashboardDefaultDto> ResetDefaultAsync(string board, string role, AppUser user, CancellationToken ct);
}

/// <summary>Dashboard layouts (table dashboard_layouts): per person, and by default for each role.</summary>
internal sealed class DashboardLayoutService(
    IDbContextFactory<WilcoDbContext> contexts,
    ISettingsService settings,
    IAuditService audit,
    TimeProvider time,
    ILogger<DashboardLayoutService> logger) : IDashboardLayoutService
{
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    public async Task<DashboardLayoutDto> GetAsync(string board, DashboardViewer viewer, CancellationToken ct)
    {
        EnsureBoard(board);
        var role = DashboardLayouts.RoleOf(viewer.IsInRole);
        await using var db = await contexts.CreateDbContextAsync(ct);
        // An unreadable row (written by hand) is ignored: move on to the next layout, never to an empty dashboard.
        var personal = await FindAsync(db, DashboardOwnerKind.Person, viewer.PersonId, board, ct);
        var personalWidgets = personal is null ? null : Read(personal);
        var roleDefault = personalWidgets is null && role is not null ? await FindAsync(db, DashboardOwnerKind.Role, role, board, ct) : null;
        var roleWidgets = roleDefault is null ? null : Read(roleDefault);

        var (row, source, widgets) = personalWidgets is not null ? (personal, DashboardLayoutSource.Personal, personalWidgets)
            : roleWidgets is not null ? (roleDefault, DashboardLayoutSource.RoleDefault, roleWidgets)
            : ((DashboardLayoutRow?)null, DashboardLayoutSource.BuiltIn, DashboardLayouts.BuiltIn(board, role));
        var (kept, hidden) = DashboardLayouts.Allowed(widgets, viewer.InAny);
        return new DashboardLayoutDto
        {
            Board = board, Widgets = kept, Source = source, Role = role, UpdatedAt = row?.UpdatedAt, UpdatedBy = row?.UpdatedBy, Hidden = hidden
        };
    }

    public async Task<DashboardLayoutDto> SaveAsync(string board, DashboardLayoutRequest request, DashboardViewer viewer, AppUser user, CancellationToken ct)
    {
        EnsureBoard(board);
        var widgets = Validated(request);
        if (widgets.FirstOrDefault(w => !DashboardCatalog.Allowed(DashboardCatalog.Find(w.Type)!, viewer.InAny)) is { } forbidden)
            throw ApiException.Forbidden(string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_WidgetForbidden, DashboardCatalog.Find(forbidden.Type)!.Title));

        await UpsertAsync(DashboardOwnerKind.Person, viewer.PersonId, board, widgets, user, ct);
        logger.LogInformation("Mise en page {Board} enregistrée pour {Person} : {Count} widget(s)", board, user.Email, widgets.Count);
        return await GetAsync(board, viewer, ct);
    }

    public async Task<DashboardLayoutDto> ResetAsync(string board, DashboardViewer viewer, CancellationToken ct)
    {
        EnsureBoard(board);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await db.DashboardLayouts.Where(r => r.OwnerKind == DashboardOwnerKind.Person && r.OwnerId == viewer.PersonId && r.Board == board)
                .ExecuteDeleteAsync(ct);
        }

        return await GetAsync(board, viewer, ct);
    }

    public async Task<IReadOnlyList<DashboardDefaultDto>> GetDefaultsAsync(string board, CancellationToken ct)
    {
        EnsureBoard(board);
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.DashboardLayouts.AsNoTracking().Where(r => r.OwnerKind == DashboardOwnerKind.Role && r.Board == board).ToListAsync(ct);
        return DashboardLayouts.Roles.Select(role => ToDefault(board, role, rows.FirstOrDefault(r => r.OwnerId == role), 0)).ToList();
    }

    public async Task<DashboardDefaultDto> SaveDefaultAsync(string board, string role, DashboardLayoutRequest request, AppUser user, CancellationToken ct)
    {
        EnsureBoard(board);
        EnsureRole(role);
        var (kept, dropped) = DashboardLayouts.Allowed(Validated(request), set => set.Split(',').Contains(role, StringComparer.Ordinal));
        var row = await UpsertAsync(DashboardOwnerKind.Role, role, board, kept, user, ct);
        await audit.LogAsync(user, AuditActions.DashboardDefault, AuditEntityTypes.Dashboard, $"{board}/{role}", new AuditContext
        {
            EntityName = DashboardLayouts.RoleLabel(role),
            Detail = dropped > 0
                ? AuditDetail.Of(nameof(Messages.AuditText_Dashboard_SavedDropped), kept.Count, ObjectList.Block(kept.Select(w => w.Type)), dropped)
                : AuditDetail.Of(nameof(Messages.AuditText_Dashboard_Saved), kept.Count, ObjectList.Block(kept.Select(w => w.Type)))
        });
        return ToDefault(board, role, row, dropped);
    }

    public async Task<DashboardDefaultDto> ResetDefaultAsync(string board, string role, AppUser user, CancellationToken ct)
    {
        EnsureBoard(board);
        EnsureRole(role);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            await db.DashboardLayouts.Where(r => r.OwnerKind == DashboardOwnerKind.Role && r.OwnerId == role && r.Board == board).ExecuteDeleteAsync(ct);
        }

        await audit.LogAsync(user, AuditActions.DashboardDefault, AuditEntityTypes.Dashboard, $"{board}/{role}",
            new AuditContext { EntityName = DashboardLayouts.RoleLabel(role), Detail = AuditDetail.Of(nameof(Messages.AuditText_Dashboard_Reset)) });
        return ToDefault(board, role, null, 0);
    }

    private IReadOnlyList<WidgetPlacement> Validated(DashboardLayoutRequest request)
    {
        var max = (int)settings.GetInteger(DashboardSettings.MaxWidgets);
        if (DashboardLayouts.Validate(request?.Widgets, max) is { } error)
            throw ApiException.Validation(error);
        // Normalized copy: only known fields are kept, settings that are empty or equal to the default are removed.
        return request!.Widgets.Select(w =>
        {
            var type = DashboardCatalog.Find(w.Type)!;
            var kept = (w.Settings ?? new Dictionary<string, string>())
                .Where(s => s.Value.Length > 0 && s.Value != type.Setting(s.Key)!.Default)
                .ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal);
            return new WidgetPlacement { Id = w.Id, Type = w.Type, Size = w.Size, Settings = kept };
        }).ToList();
    }

    private async Task<DashboardLayoutRow> UpsertAsync(DashboardOwnerKind kind, string ownerId, string board, IReadOnlyList<WidgetPlacement> widgets,
        AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.DashboardLayouts.FirstOrDefaultAsync(r => r.OwnerKind == kind && r.OwnerId == ownerId && r.Board == board, ct);
        if (row is null)
        {
            row = new DashboardLayoutRow { OwnerKind = kind, OwnerId = ownerId, Board = board };
            db.DashboardLayouts.Add(row);
        }

        row.WidgetsJson = JsonSerializer.Serialize(widgets, _Json);
        row.UpdatedAt = time.GetUtcNow();
        row.UpdatedBy = user.Email;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            // Two simultaneous saves (two tabs): the second replaces the first.
            await using var retry = await contexts.CreateDbContextAsync(ct);
            await retry.DashboardLayouts.Where(r => r.OwnerKind == kind && r.OwnerId == ownerId && r.Board == board)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.WidgetsJson, row.WidgetsJson).SetProperty(r => r.UpdatedAt, row.UpdatedAt)
                    .SetProperty(r => r.UpdatedBy, row.UpdatedBy), ct);
        }

        return row;
    }

    private static Task<DashboardLayoutRow?> FindAsync(WilcoDbContext db, DashboardOwnerKind kind, string ownerId, string board, CancellationToken ct) =>
        db.DashboardLayouts.AsNoTracking().FirstOrDefaultAsync(r => r.OwnerKind == kind && r.OwnerId == ownerId && r.Board == board, ct);

    /// <summary>Saved widgets; null if the row is damaged (written by hand): the default layout then takes over.</summary>
    private List<WidgetPlacement>? Read(DashboardLayoutRow row)
    {
        try
        {
            var widgets = JsonSerializer.Deserialize<List<WidgetPlacement>>(row.WidgetsJson, _Json);
            if (widgets is not null && widgets.All(w => w is not null))
                return widgets;
            logger.LogWarning("Mise en page {Board} de {Owner} illisible, ignorée : liste ou widget nul", row.Board, row.OwnerId);
        }
        catch (JsonException ex)
        {
            logger.LogWarning("Mise en page {Board} de {Owner} illisible, ignorée : {Message}", row.Board, row.OwnerId, ex.Message);
        }

        return null;
    }

    private DashboardDefaultDto ToDefault(string board, string role, DashboardLayoutRow? row, int dropped) => new()
    {
        Role = role, Label = DashboardLayouts.RoleLabel(role), Widgets = (row is null ? null : Read(row)) ?? DashboardLayouts.BuiltIn(board, role),
        Saved = row is not null, UpdatedAt = row?.UpdatedAt, UpdatedBy = row?.UpdatedBy, Dropped = dropped
    };

    private static void EnsureBoard(string board)
    {
        if (!DashboardCatalog.Boards.Contains(board, StringComparer.Ordinal))
            throw ApiException.NotFound(string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_UnknownBoard, board));
    }

    private static void EnsureRole(string role)
    {
        if (!DashboardLayouts.Roles.Contains(role, StringComparer.Ordinal))
            throw ApiException.Validation(string.Format(CultureInfo.CurrentCulture, Messages.Dashboard_Error_UnknownRole, role,
                string.Join(", ", DashboardLayouts.Roles)));
    }
}
