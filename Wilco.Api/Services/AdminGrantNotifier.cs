using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Services;

/// <summary>
///     "New administrator": each admin role received (<see cref="AdminGrantRules.Gains" />), once the change is
///     saved (after another admin's confirmation, never before), is traced ("New administrator" audit, read by the admins'
///     bell) and sent according to Settings › Notifications (e-mail and Teams by default).
/// </summary>
internal interface IAdminGrantNotifier
{
    /// <summary>The rights in the database, as the rule sees them (read-only, to be done before saving the change).</summary>
    Task<AdminSnapshot> SnapshotAsync(WilcoDbContext db, CancellationToken ct);

    /// <summary>
    ///     Traces and sends each gain; <paramref name="by" />: who did the action (system account for a re-read), <paramref name="byText" />:
    ///     what the admins read of it. <b>Never throws</b>: the change, already saved, stays.
    /// </summary>
    Task NotifyAsync(IReadOnlyList<AdminGrant> gains, AppUser by, string byText);
}

internal sealed class AdminGrantNotifier(IRoleCatalog roles, IAuditService audit, INotificationEvents events, ILogger<AdminGrantNotifier> logger)
    : IAdminGrantNotifier
{
    public async Task<AdminSnapshot> SnapshotAsync(WilcoDbContext db, CancellationToken ct) => await ReadAsync(db, await roles.FunctionsAsync(ct), ct);

    /// <summary>Local accounts (excluding break-glass), directory people (disabled if their source is), groups and their links, assignments, functions of the roles.</summary>
    internal static async Task<AdminSnapshot> ReadAsync(WilcoDbContext db, IReadOnlyDictionary<string, IReadOnlyList<string>> functions, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Where(u => !u.BreakGlass).Select(u => new { u.Id, u.DisplayName, u.Login, u.Enabled }).ToListAsync(ct);
        var members = (await db.GroupMembers.AsNoTracking().ToListAsync(ct)).ToLookup(m => m.UserId, m => m.GroupId, StringComparer.Ordinal);
        var external = await db.ExternalPeople.AsNoTracking().Select(p => new { p.Id, p.DisplayName, p.Login, p.GroupKeys }).ToListAsync(ct);
        var reachable = (await ExternalPeopleService.OfActiveSources(db).Select(p => p.Id).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var assignments = await db.RoleAssignments.AsNoTracking().ToListAsync(ct);
        return new AdminSnapshot
        {
            Assignments = [.. assignments.Select(RightsService.ToDto)],
            People =
            [
                .. users.Select(u => new AdminSnapshotPerson(u.Id, RightsListRules.WithLogin(u.DisplayName, u.Login), u.Enabled, [.. members[u.Id]], [])),
                .. external.Select(p => new AdminSnapshotPerson(p.Id, RightsListRules.WithLogin(p.DisplayName, p.Login), reachable.Contains(p.Id), [], p.GroupKeys))
            ],
            GroupLinks = await db.Groups.AsNoTracking().ToDictionaryAsync(g => g.Id, g => g.EntraGroupId, StringComparer.Ordinal, ct),
            RoleFunctions = functions
        };
    }

    public async Task NotifyAsync(IReadOnlyList<AdminGrant> gains, AppUser by, string byText)
    {
        if (gains.Count == 0)
            return;
        try
        {
            var catalog = await roles.GetAsync(CancellationToken.None);
            foreach (var gain in gains)
            {
                var role = catalog.GetValueOrDefault(gain.Role)?.Name ?? gain.Role;
                var scope = AdminGrantRules.ScopeText(gain);
                await audit.LogAsync(by, AuditActions.AdminGranted, AuditEntityTypes.User, gain.PersonId, new AuditContext
                {
                    EntityName = gain.PersonName, Detail = AuditDetail.Of(nameof(Messages.AuditText_AdminGranted), role, scope, byText)
                });
                var occurrence = new NotificationOccurrence(NotificationCatalog.AdminGranted, "", gain.PersonId, null,
                    LocalText.Format(() => Messages.Notif_Engine_AdminGranted, gain.PersonName, role, scope, byText),
                    "/rights?account=" + Uri.EscapeDataString(gain.PersonId), LinkLabel: new LocalText(() => Messages.Notif_Link_SeePerson));
                logger.LogWarning("Nouvel administrateur : {Person} a reçu {Role} sur {Scope} ({By})", gain.PersonName, role, scope, byText);
                // RaiseAsync never throws; sent separately, the request that gave the role does not wait for the e-mail.
                _ = Task.Run(() => events.RaiseAsync(occurrence), CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Nouvel administrateur : {Count} gain(s) non tracé(s)", gains.Count);
        }
    }
}
