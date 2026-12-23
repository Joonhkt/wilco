using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>Person arriving in linked groups (sign-in or reread of the Entra groups), before their groups are saved.</summary>
/// <param name="Before">The database permissions before the save.</param>
/// <param name="PersonId">Their identifier (Entra object, "ldap:…", "oidc:…").</param>
/// <param name="PersonName">Their display name.</param>
/// <param name="Login">Their login identifier (the "requester" of the request).</param>
/// <param name="OldKeys">Their groups kept until now (empty on first sign-in).</param>
/// <param name="Groups">Their groups now (key, name).</param>
/// <param name="SignIn">True at their sign-in (they request access themselves) or on an admin's "Refresh", false for the background reread.</param>
internal sealed record AccessArrival(AdminSnapshot Before, string PersonId, string PersonName, string Login, IReadOnlyCollection<string> OldKeys,
    IReadOnlyList<(string Key, string Name)> Groups, bool SignIn);

/// <summary>What an access request keeps (<see cref="AdminRevocationRow.Payload" />): the group held back, and whether the person has left it since.</summary>
internal sealed record AccessArrivalPayload
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string? GroupId { get; init; }
    public bool Left { get; init; }
}

/// <summary>
///     Access requests: a linked group that would make admin a person arriving through OpenID or the directory is held back; the
///     request waits for another admin (Permissions page, email link, "Accept" of the notification), like an admin given on the Permissions page.
/// </summary>
internal interface IAccessRequests
{
    /// <summary>
    ///     The groups not to give now (keys); for each one, a request to the other admins (traced, email with personal link,
    ///     "Admin access request" notification with "Accept" and "Refuse"), unless one is already waiting or it was refused.
    /// </summary>
    Task<IReadOnlySet<string>> HoldAdminArrivalsAsync(AccessArrival arrival, CancellationToken ct);

    /// <summary>
    ///     Person seen outside a group (sign-in without it, Graph reread): their requests for this group are marked "out" (a refusal no longer
    ///     blocks a later return; a waiting request will no longer add the group). <paramref name="personId" />: a single person.
    /// </summary>
    Task MarkLeftAsync(string? personId, Func<string, string, bool> left, CancellationToken ct);
}

internal sealed partial class RightsService : IAccessRequests
{
    public async Task<IReadOnlySet<string>> HoldAdminArrivalsAsync(AccessArrival arrival, CancellationToken ct)
    {
        var held = AccessRequestRules.HeldKeys(arrival.Before, arrival.PersonId, arrival.PersonName, arrival.OldKeys, [.. arrival.Groups.Select(g => g.Key)]);
        if (held.Count == 0)
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        await using var db = await contexts.CreateDbContextAsync(ct);
        await ExpireDueRevocationsAsync(db, ct);
        var previous = (await db.AdminRevocations.AsNoTracking().Where(r => r.Gesture == AdminGesture.GroupArrival && r.PrincipalId == arrival.PersonId).ToListAsync(ct))
            .Select(r => (r.Status, Payload: Payload<AccessArrivalPayload>(r))).ToList();
        var requester = new AppUser(arrival.PersonId, string.IsNullOrWhiteSpace(arrival.Login) ? arrival.PersonName : arrival.Login, [], null, null);
        var gainer = new AdminSnapshotPerson(arrival.PersonId, arrival.PersonName, true, [], [.. arrival.Groups.Select(g => g.Key)]);
        foreach (var key in held)
        {
            var mine = previous.Where(p => string.Equals(p.Payload.Key, key, StringComparison.OrdinalIgnoreCase)).Select(p => (p.Status, p.Payload.Left));
            if (!AccessRequestRules.ShouldRequest(mine, arrival.SignIn))
                continue;
            var name = arrival.Groups.First(g => string.Equals(g.Key, key, StringComparison.OrdinalIgnoreCase)).Name;
            var (groupId, assignment) = AdminAssignmentOf(arrival.Before, key);
            var pending = Pending(AdminGesture.GroupArrival, PrincipalType.User, arrival.PersonId, arrival.PersonName,
                new AccessArrivalPayload { Key = key, Name = TextRules.Cut(name, 200), GroupId = groupId }) with
            {
                AssignmentId = assignment?.Id ?? 0, Profile = assignment?.Profile ?? Profiles.AdminInfra, ScopeType = ScopeType.All
            };
            try
            {
                await RequestAdminRevocationAsync(db, pending, [], [gainer], requester, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The group stays held back: without a request, nobody becomes admin (the next sign-in makes it again).
                logger.LogWarning(ex, "Demande d'accès de {Person} (groupe {Group}) non créée", arrival.PersonId, key);
            }
        }

        return held.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public async Task MarkLeftAsync(string? personId, Func<string, string, bool> left, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var rows = await db.AdminRevocations.Where(r => r.Gesture == AdminGesture.GroupArrival && (personId == null || r.PrincipalId == personId)).ToListAsync(ct);
        var changed = false;
        foreach (var row in rows)
        {
            var payload = Payload<AccessArrivalPayload>(row);
            if (payload.Left || !left(row.PrincipalId, payload.Key))
                continue;
            row.Payload = JsonSerializer.Serialize(payload with { Left = true }, _PayloadJson);
            changed = true;
        }

        if (changed)
            await db.SaveChangesAsync(ct);
    }

    /// <summary>The wilco group linked to this key, and its assignment that makes admin (Permissions and accounts on everything).</summary>
    private static (string? GroupId, AssignmentDto? Assignment) AdminAssignmentOf(AdminSnapshot state, string key)
    {
        var groups = state.GroupLinks.Where(l => string.Equals(l.Value, key, StringComparison.OrdinalIgnoreCase)).Select(l => l.Key).ToHashSet(StringComparer.Ordinal);
        var assignment = state.Assignments.FirstOrDefault(a => a.PrincipalType == PrincipalType.Group && groups.Contains(a.PrincipalId) && a.ScopeType == ScopeType.All
                                                              && AdminGrantRules.IsAdminRole(a.Profile, state.RoleFunctions));
        return (assignment?.PrincipalId ?? groups.FirstOrDefault(), assignment);
    }

    /// <summary>
    ///     Access request accepted: the group held back is given to the person (nothing if they left it, no longer exist or already have it); "New
    ///     administrator" goes out with who accepted it.
    /// </summary>
    private async Task<bool> AcceptArrivalAsync(WilcoDbContext db, AdminRevocationRow request, AppUser user, AdminApproval approval, CancellationToken ct)
    {
        var arrival = Payload<AccessArrivalPayload>(request);
        var person = await db.ExternalPeople.FirstOrDefaultAsync(p => p.Id == request.PrincipalId, ct);
        if (arrival.Left || person is null || person.GroupKeys.Contains(arrival.Key, StringComparer.OrdinalIgnoreCase))
            return false;
        var before = await SnapshotAsync(db, ct);
        person.GroupKeys = [.. person.GroupKeys, arrival.Key];
        person.GroupNames = [.. person.GroupNames, arrival.Name];
        await db.SaveChangesAsync(ct);
        access.Invalidate();
        await NotifyGainsAsync(new Gate(null, AdminGrantRules.Gains(before, before.WithGroupKeys(person.Id, person.DisplayName, person.GroupKeys))), user, approval);
        return true;
    }

    /// <summary>
    ///     "Admin access request" notification (Security, email and Teams by default; admins' bell): who, through which group, which role (the request
    ///     does not expire), with "Accept" and "Refuse" that open the Permissions page on the request (sign-in, an admin other than the person).
    /// </summary>
    private void RaiseAccessRequest(AdminRevocationRow request, string roleName)
    {
        if (events is null)
            return;
        var arrival = Payload<AccessArrivalPayload>(request);
        var occurrence = new NotificationOccurrence(NotificationCatalog.AccessRequest, "", request.Id, null,
            LocalText.Format(() => Messages.Notif_Engine_AccessRequest, request.PrincipalName, arrival.Name, roleName),
            AccessRequestRules.LinkPath(request.Id), LinkLabel: new LocalText(() => Messages.Notif_Link_SeeRequest),
            Choices:
            [
                new NotificationChoice(new LocalText(() => Messages.Notif_Choice_Accept), AccessRequestRules.LinkPath(request.Id, true)),
                new NotificationChoice(new LocalText(() => Messages.Notif_Choice_Refuse), AccessRequestRules.LinkPath(request.Id, false))
            ]);
        // RaiseAsync never throws; sent separately, the person's sign-in does not wait for the email.
        _ = Task.Run(() => events.RaiseAsync(occurrence), CancellationToken.None);
    }

    /// <summary>Audit actions of a request: access request (nos. 92·87 to 92·90) or admin action (92·54 to 92·57).</summary>
    private static (string Request, string Confirm, string Refuse, string Expire) ActionsOf(AdminGesture gesture) => gesture == AdminGesture.GroupArrival
        ? (AuditActions.AccessRequest, AuditActions.AccessRequestAccept, AuditActions.AccessRequestRefuse, AuditActions.AccessRequestExpire)
        : (AuditActions.RightRevokeRequest, AuditActions.RightRevokeConfirm, AuditActions.RightRevokeRefuse, AuditActions.RightRevokeExpire);
}
