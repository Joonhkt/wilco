using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services.Connexion;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>Actions that take away or give the admin: request to the other admins, decision, email link, replay and expiry.</summary>
internal sealed partial class RightsService
{
    /// <summary>
    ///     Request for an action that takes away the admin (removal of an admin role, account deleted…): kept (only one pending per action and per
    ///     target), traced, and sent by email to the other admins who have an address, each with their single-use link; in a break-glass
    ///     session, the break-glass email goes out too. <paramref name="pending" />: the action, its target and what must be replayed on confirmation.
    /// </summary>
    private async Task<(AdminRevocationDto Request, bool Existing)> RequestAdminRevocationAsync(WilcoDbContext db, PendingGesture pending,
        IReadOnlyList<AdminSnapshotPerson> losers, IReadOnlyList<AdminSnapshotPerson> gainers, AppUser user, CancellationToken ct)
    {
        await ExpireDueRevocationsAsync(db, ct);
        if (await db.AdminRevocations.AsNoTracking().FirstOrDefaultAsync(r => r.Status == AdminRevocationStatus.Pending && r.Gesture == pending.Gesture
                                                                                && r.PrincipalId == pending.PrincipalId && r.AssignmentId == pending.AssignmentId
                                                                                && r.Profile == pending.Profile && r.ScopeType == pending.ScopeType
                                                                                && r.ScopeId == pending.ScopeId, ct) is { } existing)
            return (await ToDtoAsync(existing, user, ct), true);

        var now = time.GetUtcNow();
        var request = new AdminRevocationRow
        {
            Id = Guid.NewGuid().ToString("N"),
            AssignmentId = pending.AssignmentId,
            Gesture = pending.Gesture,
            Payload = WithPeople(pending, losers, gainers),
            LoserNames = NamesOf(losers),
            GainerNames = NamesOf(gainers),
            PrincipalType = pending.PrincipalType,
            PrincipalId = pending.PrincipalId,
            PrincipalName = pending.PrincipalName,
            Profile = pending.Profile,
            ScopeType = pending.ScopeType,
            ScopeId = pending.ScopeId,
            ScopeLabel = pending.ScopeLabel,
            RequestedById = user.Id,
            RequestedByName = user.Email,
            FromBreakGlass = await BreakGlassService.IsBreakGlassAsync(db, user.Id, ct),
            RequestedAt = now,
            ExpiresAt = now.AddHours(Math.Max(1, settings.GetInteger(RightsSettings.AdminRevocationHours))),
            Status = AdminRevocationStatus.Pending
        };
        // One link per admin notified by email (only the hash kept); without messaging, the request is handled on the Permissions page. Password
        // reset: the targeted person receives no link (they do not confirm for themselves).
        var reset = request.Gesture == AdminGesture.PasswordReset;
        var target = reset ? UserPrincipalPrefix + request.PrincipalId : null;
        var admins = (await alerts.AdminsAsync(ct)).Where(a => a.PrincipalId != user.Id && a.PrincipalId != target && !string.IsNullOrWhiteSpace(a.Email)).ToList();
        var tokens = await alerts.MailReadyAsync(ct) ? admins.ToDictionary(a => a.PrincipalId, _ => AdminRevocationRules.NewToken()) : [];
        db.AdminRevocations.Add(request);
        db.AdminRevocationLinks.AddRange(tokens.Select(t => new AdminRevocationLinkRow
        {
            RequestId = request.Id, AdminId = t.Key, TokenHash = AdminRevocationRules.Hash(t.Value)
        }));
        await db.SaveChangesAsync(ct);

        await BellChangedAsync();
        var dto = await ToDtoAsync(request, user, ct);
        var entityType = EntityTypeOf(request);
        // Admin only given (role, group, extended role, account created or reactivated): the request says to whom; a removal of Blocked too.
        var gain = request.LoserNames is null && request.GainerNames is not null;
        var revoke = request.Gesture == AdminGesture.RoleRevoke && !gain;
        var what = revoke ? AuditDetail.Verbatim(dto.RoleName)
            : reset ? SummaryDetail(request, dto.RoleName) + AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Rev_ResetNote))
            : SummaryDetail(request, dto.RoleName)
              + (request.LoserNames is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Rev_AdminRemoved), request.LoserNames))
              + (request.GainerNames is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Rev_AdminGiven), request.GainerNames));
        await audit.LogAsync(user, ActionsOf(request.Gesture).Request, entityType, request.PrincipalId, new AuditContext
        {
            EntityName = request.PrincipalName,
            Detail = what + AuditDetail.Of(nameof(Messages.Words_Semicolon))
                     + AuditDetail.Of(nameof(Messages.AuditText_Rev_RequestLocal), request.ExpiresAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), tokens.Count)
                     + (request.FromBreakGlass ? AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.Audit_BreakGlassMark)) : null)
        });
        await alerts.MailAsync(admins.Where(a => tokens.ContainsKey(a.PrincipalId)), _ => ConfirmationMail(request, dto, user.Email),
            a => new NotificationLink(entityType, request.PrincipalId, AdminRevocationRules.LinkPath(tokens[a.PrincipalId]), Messages.Rights_Revocation_Link), user,
            ct, a => tokens[a.PrincipalId]);
        if (request.FromBreakGlass)
            await MailBreakGlassGestureAsync(user, AuditActions.RightRevokeRequest, request.PrincipalName, revoke ? dto.RoleName : dto.Summary, ct);
        if (request.Gesture == AdminGesture.GroupArrival)
            RaiseAccessRequest(request, dto.RoleName);
        return (dto, false);
    }

    /// <summary>
    ///     What the action changes to the admin: who would lose it (<see cref="AdminLossRules" />), who would receive it (<see cref="AdminGainRules" />),
    ///     whether it waits for another admin, and the audit note of an admin given at once (no other admin, or break-glass session). Nothing for
    ///     a process of the application (demo, system account) or for an action already confirmed by another admin.
    /// </summary>
    private async Task<AdminCheck> AdminCheckAsync(WilcoDbContext db, AppUser user, AdminApproval? approval, Func<AdminSnapshot, AdminSnapshot> gesture,
        CancellationToken ct)
    {
        if (user.Id == AppUser.System.Id)
            return new AdminCheck([], [], false, null);
        var before = await SnapshotAsync(db, ct);
        return await AdminCheckAsync(db, user, approval, before, gesture(before), ct);
    }

    private static async Task<AdminCheck> AdminCheckAsync(WilcoDbContext db, AppUser user, AdminApproval? approval, AdminSnapshot before, AdminSnapshot after,
        CancellationToken ct)
    {
        if (user.Id == AppUser.System.Id)
            return new AdminCheck([], [], false, null);
        var losers = AdminLossRules.Losers(before, after);
        var gainers = AdminGainRules.Gainers(before, after);
        if (approval is not null)
        {
            // Confirmed action: replayed on today's state, it must take away or give the admin to the people read by the confirming admin, not
            // to others added since the request (role given, member added while the role or group did not give the admin yet).
            if (AdminApprovalRules.Changed(approval.People.AdminLoserIds, approval.People.AdminGainerIds, losers.Select(p => p.Id), gainers.Select(p => p.Id))
                ?? AdminApprovalRules.Changed(approval.LoserNames, approval.GainerNames, NamesOf(losers), NamesOf(gainers)))
                throw ApiException.InvalidState(string.Format(CultureInfo.CurrentCulture, Messages.Rights_Revocation_Error_Changed,
                    string.Join(Words.Semicolon, new[] { NamesOf(losers), NamesOf(gainers) }.Where(n => n is not null))));
            return new AdminCheck([], [], false, null);
        }

        var rescue = gainers.Count > 0 && await BreakGlassService.IsBreakGlassAsync(db, user.Id, ct);
        var wait = losers.Count > 0 || AdminGainRules.MustConfirm(before, gainers, AccountRules.LocalId(user.Id) ?? user.Id, rescue);
        var names = string.Join(", ", gainers.Select(g => g.Name).Order(StringComparer.CurrentCultureIgnoreCase));
        AuditDetail? note = wait || gainers.Count == 0 ? null
            : AuditDetail.Of(rescue ? nameof(Messages.Rights_Audit_AdminGiven) : nameof(Messages.Rights_Audit_AdminGivenAlone), names);
        return new AdminCheck(losers, gainers, wait, note);
    }

    private sealed record AdminCheck(IReadOnlyList<AdminSnapshotPerson> Losers, IReadOnlyList<AdminSnapshotPerson> Gainers, bool Wait, AuditDetail? GainDetail)
    {
        /// <summary>What is added to the audit of the action, after "; ".</summary>
        public AuditDetail? GainNote => GainDetail is null ? null : "; " + GainDetail;
    }

    /// <summary>
    ///     Guard of every path that touches permissions: does the action take the admin away from someone, or give it to someone who does not have it?
    ///     Yes: nothing is done, a request goes to the other admins (same request as the removal of the role) and the call answers 202 "Request
    ///     sent". Admin given at once (no other admin, break-glass session): the note to add to the audit of the action.
    /// </summary>
    private async Task<Gate> GateAsync(WilcoDbContext db, AppUser user, AdminApproval? approval, Func<AdminSnapshot, AdminSnapshot> gesture,
        PendingGesture pending, CancellationToken ct)
    {
        var before = await SnapshotAsync(db, ct);
        var after = gesture(before);
        var check = await AdminCheckAsync(db, user, approval, before, after, ct);
        // Admin roles received ("New administrator"): computed also for a confirmed action or a process of the application, sent
        // after the save (NotifyGainsAsync), never for an action waiting for another admin.
        if (!check.Wait)
            return new Gate(check.GainNote, AdminGrantRules.Gains(before, after));
        var (request, existing) = await RequestAdminRevocationAsync(db, pending, check.Losers, check.Gainers, user, ct);
        throw ApiException.AdminConfirmationPending(existing
            ? F(Messages.Rights_Gesture_AlreadyPending, request.PrincipalName)
            : check.Losers.Count > 0
            ? F(Messages.Rights_Gesture_Pending, request.LoserNames)
            : F(Messages.Rights_Gain_Pending, request.GainerNames), request.Id);
    }

    /// <summary>What the guard lets through: the audit note of an admin given at once, and the admin roles received.</summary>
    private sealed record Gate(AuditDetail? Note, IReadOnlyList<AdminGrant> Gains);

    /// <summary>"New administrator": each admin role received through the saved action; who did it (and who confirmed it).</summary>
    private Task NotifyGainsAsync(Gate gate, AppUser user, AdminApproval? approval) =>
        adminGrants is null || gate.Gains.Count == 0
            ? Task.CompletedTask
            : adminGrants.NotifyAsync(gate.Gains, user, approval is null
                ? user.Email
                : F(Messages.Notif_AdminGranted_ByApproval, approval.RequestedBy, approval.ConfirmedBy));

    /// <summary>The database permissions, as the rule sees them: local accounts (excluding break-glass), directory people, groups, roles.</summary>
    private async Task<AdminSnapshot> SnapshotAsync(WilcoDbContext db, CancellationToken ct) =>
        await AdminGrantNotifier.ReadAsync(db, await roles.FunctionsAsync(ct), ct);

    /// <summary>The pending action: its target (account, group, or role in <see cref="PrincipalId" />) and what must be replayed (JSON).</summary>
    private sealed record PendingGesture(AdminGesture Gesture, PrincipalType PrincipalType, string PrincipalId, string PrincipalName, string? Payload)
    {
        public long AssignmentId { get; init; }
        public string Profile { get; init; } = "";
        public ScopeType ScopeType { get; init; }
        public string? ScopeId { get; init; }
        public string? ScopeLabel { get; init; }
    }

    private static PendingGesture Pending(AdminGesture gesture, PrincipalType type, string id, string name, object? payload) =>
        new(gesture, type, id, name, payload is null ? null : JsonSerializer.Serialize(payload, payload.GetType(), _PayloadJson));

    private static readonly JsonSerializerOptions _PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>Who loses and who receives the admin, by identifier: kept next to what must be replayed (same JSON object, ignored by the replay).</summary>
    private sealed record RequestedPeople
    {
        public IReadOnlyList<string>? AdminLoserIds { get; init; }
        public IReadOnlyList<string>? AdminGainerIds { get; init; }
    }

    private static string? WithPeople(PendingGesture pending, IReadOnlyList<AdminSnapshotPerson> losers, IReadOnlyList<AdminSnapshotPerson> gainers)
    {
        // Account to create: its identifier is only drawn when it is created, its name stays the reference.
        if (pending.Gesture == AdminGesture.UserCreate)
            return pending.Payload;
        var json = pending.Payload is { } payload ? JsonNode.Parse(payload)!.AsObject() : [];
        var people = new RequestedPeople { AdminLoserIds = [.. losers.Select(p => p.Id)], AdminGainerIds = [.. gainers.Select(p => p.Id)] };
        foreach (var (name, value) in JsonSerializer.SerializeToNode(people, _PayloadJson)!.AsObject())
            json[name] = value?.DeepClone();
        return json.ToJsonString(_PayloadJson);
    }

    /// <summary>Action confirmed by another admin: replayed in the name of the one confirming, the audit says who requested it.</summary>
    /// <param name="RequestedBy">Who requested the action.</param>
    /// <param name="ConfirmedBy">The other admin, who confirms it.</param>
    /// <param name="LoserNames">Who was losing the admin at request time (what the confirming admin read).</param>
    /// <param name="GainerNames">Who was receiving the admin at request time.</param>
    /// <param name="People">The same people by identifier (empty for a request made before they were kept).</param>
    private sealed record AdminApproval(string RequestedBy, string ConfirmedBy, string? LoserNames, string? GainerNames, RequestedPeople People)
    {
        /// <summary>Who requested, who confirmed (without the ";" that separates it from the rest).</summary>
        public AuditDetail Detail => AuditDetail.Of(nameof(Messages.Rights_Audit_Approval), RequestedBy, ConfirmedBy);

        public AuditDetail Note => "; " + Detail;
    }

    private static string EntityTypeOf(AdminRevocationRow row) => row.Gesture == AdminGesture.RoleUpdate ? AuditEntityTypes.Role
        : row.PrincipalType == PrincipalType.User ? AuditEntityTypes.User : AuditEntityTypes.Group;

    /// <summary>
    ///     Confirmation email of an admin action, read in the language of the person receiving it: to be called in the recipient's language
    ///     (action summary, break-glass mention and expiry are read here).
    /// </summary>
    internal static NotificationText ConfirmationMail(AdminRevocationRow request, AdminRevocationDto dto, string requestedBy)
    {
        var reset = request.Gesture == AdminGesture.PasswordReset;
        var gain = request.LoserNames is null && request.GainerNames is not null;
        var revoke = request.Gesture == AdminGesture.RoleRevoke && !gain;
        var breakGlass = request.FromBreakGlass ? Messages.Rights_Revocation_Mail_BreakGlass : "";
        var expires = DisplayFormat.DateTimeMinutes(request.ExpiresAt);
        var summary = Summary(request, dto.RoleName);
        return new NotificationText(
            F(reset ? Messages.Rights_PasswordReset_Mail_Subject
                    : gain ? Messages.Rights_Gain_Mail_Subject : Messages.Rights_Revocation_Mail_Subject,
                revoke || reset ? request.PrincipalName : gain ? dto.GainerNames : dto.LoserNames),
            !reset && request.LoserNames is not null && request.GainerNames is not null
                ? F(Messages.Rights_Gesture_Mail_BodyBoth, requestedBy, LowerFirst(summary), breakGlass, dto.LoserNames, dto.GainerNames, expires)
                : revoke
                ? F(Messages.Rights_Revocation_Mail_Body, requestedBy, dto.RoleName, request.PrincipalName, breakGlass, expires)
                : reset
                ? F(Messages.Rights_PasswordReset_Mail_Body, requestedBy, request.PrincipalName, breakGlass, expires)
                : gain
                ? F(request.Gesture == AdminGesture.GroupArrival ? Messages.Rights_Access_Mail_Body : Messages.Rights_Gain_Mail_Body, requestedBy, LowerFirst(summary), breakGlass,
                    dto.GainerNames, expires)
                : F(Messages.Rights_Gesture_Mail_Body, requestedBy, LowerFirst(summary), breakGlass, dto.LoserNames, expires));
    }

    private static string LowerFirst(string text) => text.Length == 0 ? text : char.ToLower(text[0], CultureInfo.CurrentCulture) + text[1..];

    /// <summary>Names kept in a request (sorted, 1000 characters at most); nobody: null.</summary>
    private static string? NamesOf(IReadOnlyList<AdminSnapshotPerson> people) =>
        people.Count == 0 ? null : TextRules.Cut(string.Join(", ", people.Select(p => p.Name).Order(StringComparer.CurrentCultureIgnoreCase)), 1000);

    public async Task<IReadOnlyList<AdminRevocationDto>> GetAdminRevocationsAsync(AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await ExpireDueRevocationsAsync(db, ct);
        var rows = await db.AdminRevocations.AsNoTracking().Where(r => r.Status == AdminRevocationStatus.Pending).OrderBy(r => r.RequestedAt).ToListAsync(ct);
        var result = new List<AdminRevocationDto>();
        foreach (var row in rows)
            result.Add(await ToDtoAsync(row, user, ct));
        return result;
    }

    public Task<AdminRevocationDto> DecideAdminRevocationAsync(string id, bool confirm, AppUser user, ArmRequest? code, CancellationToken ct) =>
        DecideAsync(id, null, confirm, user, code, ct);

    public async Task<ArmingChallengeDto> AccessRequestCodeAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await ExpireDueRevocationsAsync(db, ct);
        var request = await db.AdminRevocations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.Gesture == AdminGesture.GroupArrival, ct)
                      ?? throw ApiException.NotFound(Messages.Rights_Revocation_Error_NotFound);
        if (AdminRevocationRules.Refusal(request.Status, request.RequestedById, user.Id) is { } refusal)
            throw ApiException.InvalidState(refusal);
        return accessCodes?.Start(id, user.Id) ?? new ArmingChallengeDto { Required = false };
    }

    public async Task<AdminRevocationDto> CancelAdminRevocationAsync(string id, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await ExpireDueRevocationsAsync(db, ct);
        var request = await db.AdminRevocations.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound(Messages.Rights_Revocation_Error_NotFound);
        var entityType = EntityTypeOf(request);
        var refuseAction = ActionsOf(request.Gesture).Refuse;
        if (AdminRevocationRules.CancelRefusal(request.Status, request.RequestedById, user.Id) is { } refusal)
            throw await RefusedAsync(user, refuseAction, entityType, request.PrincipalId, request.PrincipalName, refusal);

        var now = time.GetUtcNow();
        if (await db.AdminRevocations.Where(r => r.Id == id && r.Status == AdminRevocationStatus.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, AdminRevocationStatus.Cancelled).SetProperty(r => r.DecidedById, user.Id)
                    .SetProperty(r => r.DecidedByName, user.Email).SetProperty(r => r.DecidedAt, now), ct) == 0)
            throw await RefusedAsync(user, refuseAction, entityType, request.PrincipalId, request.PrincipalName, Messages.Rights_Revocation_Error_Decided);
        (request.Status, request.DecidedById, request.DecidedByName, request.DecidedAt) = (AdminRevocationStatus.Cancelled, user.Id, user.Email, now);
        await BellChangedAsync();
        var dto = await ToDtoAsync(request, user, ct);
        await audit.LogAsync(user, refuseAction, entityType, request.PrincipalId, new AuditContext
        {
            EntityName = request.PrincipalName,
            Detail = (request.Gesture == AdminGesture.RoleRevoke ? AuditDetail.Verbatim(dto.RoleName) : SummaryDetail(request, dto.RoleName)) + AuditDetail.Of(nameof(Messages.Words_Semicolon))
                     + AuditDetail.Of(nameof(Messages.AuditText_Rev_Cancelled))
        });
        return dto;
    }

    /// <summary>
    ///     Account or group deleted: its pending requests are refused automatically (nothing left to do), each traced once,
    ///     and their links only lead to "Request cancelled".
    /// </summary>
    private async Task CloseRevocationsOfAsync(WilcoDbContext db, PrincipalType type, string id, AppUser user, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        // Role edited (target: the role) and account to create (target: its identifier) do not concern this account.
        var open = await db.AdminRevocations.AsNoTracking().Where(r => r.Status == AdminRevocationStatus.Pending && r.PrincipalType == type && r.PrincipalId == id
                                                                       && r.Gesture != AdminGesture.RoleUpdate && r.Gesture != AdminGesture.UserCreate).ToListAsync(ct);
        foreach (var row in open)
        {
            if (await db.AdminRevocations.Where(r => r.Id == row.Id && r.Status == AdminRevocationStatus.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, AdminRevocationStatus.Refused).SetProperty(r => r.DecidedById, AppUser.System.Id)
                        .SetProperty(r => r.DecidedByName, (string?)null).SetProperty(r => r.DecidedAt, now), CancellationToken.None) == 0)
                continue;
            var role = (await roles.GetAsync(ct)).GetValueOrDefault(row.Profile);
            var what = row.Gesture == AdminGesture.RoleRevoke ? AuditDetail.Verbatim(role?.Name ?? row.Profile) : SummaryDetail(row, role?.Name);
            await audit.LogAsync(user, ActionsOf(row.Gesture).Refuse, EntityTypeOf(row), row.PrincipalId, new AuditContext
            {
                EntityName = row.PrincipalName,
                Detail = what + AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Rev_AutoRefused), row.RequestedByName,
                    AuditDetail.Of(type == PrincipalType.User ? nameof(Messages.AuditText_Rev_Account) : nameof(Messages.AuditText_Rev_Group)))
            });
        }
    }

    public async Task<AdminRevocationDto> GetAdminRevocationLinkAsync(string token, AppUser user, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await ExpireDueRevocationsAsync(db, ct);
        var hash = AdminRevocationRules.Hash(token);
        var link = await db.AdminRevocationLinks.AsNoTracking().FirstOrDefaultAsync(l => l.TokenHash == hash, ct);
        // Link of another admin: neither the request nor its existence are told.
        if (link is null || !string.Equals(link.AdminId, user.Id, StringComparison.Ordinal))
            throw ApiException.NotFound(Messages.Rights_Revocation_Error_Link);
        var row = await db.AdminRevocations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == link.RequestId, ct)
                  ?? throw ApiException.NotFound(Messages.Rights_Revocation_Error_NotFound);
        if (AccessRequestRules.LinkExpired(row.Gesture == AdminGesture.GroupArrival, row.Status == AdminRevocationStatus.Pending, row.ExpiresAt, time.GetUtcNow()))
            throw ApiException.InvalidState(Messages.Rights_AccessRequest_LinkExpired);
        return await ToDtoAsync(row, user, ct);
    }

    public async Task<AdminRevocationDto> DecideAdminRevocationLinkAsync(string token, bool confirm, AppUser user, ArmRequest? code, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var hash = AdminRevocationRules.Hash(token);
        var link = await db.AdminRevocationLinks.AsNoTracking().FirstOrDefaultAsync(l => l.TokenHash == hash, ct);
        if (AdminRevocationRules.LinkRefusal(link?.AdminId, link?.UsedAt is not null, user.Id) is { } refusal)
        {
            await audit.LogAsync(user, confirm ? AuditActions.RightRevokeConfirm : AuditActions.RightRevokeRefuse, AuditEntityTypes.User,
                link?.RequestId ?? "lien", new AuditContext { Success = false, Detail = AuditDetail.Of(nameof(Messages.AuditText_Rev_LinkRefused), refusal) });
            throw ApiException.InvalidState(refusal);
        }

        return await DecideAsync(link!.RequestId, link, confirm, user, code, ct);
    }

    /// <summary>
    ///     Decision of another admin: the request (and the link used) is taken only once, even if two admins click at the same time;
    ///     confirmed, the action is done in the name of the one confirming (traced as usual, with who requested it and who confirmed it). An action
    ///     that then fails (safeguard, account renamed in the meantime) leaves the request pending.
    /// </summary>
    private async Task<AdminRevocationDto> DecideAsync(string id, AdminRevocationLinkRow? link, bool confirm, AppUser user, ArmRequest? code, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await ExpireDueRevocationsAsync(db, ct);
        var request = await db.AdminRevocations.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw ApiException.NotFound(Messages.Rights_Revocation_Error_NotFound);
        var action = confirm ? ActionsOf(request.Gesture).Confirm : ActionsOf(request.Gesture).Refuse;
        var entityType = EntityTypeOf(request);
        if (AdminRevocationRules.Refusal(request.Status, request.RequestedById, user.Id) is { } refusal)
            throw await RefusedAsync(user, action, entityType, request.PrincipalId, request.PrincipalName, refusal);
        // Giving the admin (access request) asks for the code to copy, from the list, the bell, the notification as from the email link.
        if (confirm && request.Gesture == AdminGesture.GroupArrival)
            accessCodes?.Verify(id, user.Id, code);

        // Duplicate erased by the DroitUnique migration: the identical permission kept (same holder, role and scope),
        // otherwise the confirmed removal took nothing away and the older of the twins remained.
        var assignment = request.Gesture == AdminGesture.RoleRevoke
            ? await db.RoleAssignments.FirstOrDefaultAsync(a => a.Id == request.AssignmentId, ct)
                ?? await db.RoleAssignments.FirstOrDefaultAsync(a => a.PrincipalType == request.PrincipalType && a.PrincipalId == request.PrincipalId
                    && a.Profile == request.Profile && a.ScopeType == request.ScopeType && a.ScopeId == request.ScopeId, ct)
            : null;
        if (confirm && assignment is not null)
            await EnsureKeepsOwnAdminAsync(db, user, a => a.Id == assignment.Id, null, action, entityType, request.PrincipalId, request.PrincipalName, ct);
        // Ceiling of "Manage permissions": confirming is doing the action; only if they could have done it themselves.
        if (confirm && assignment is not null)
            await EnsureWithinAsync(user, await ReachAsync(db, ToDto(assignment), ct), true, action, entityType, request.PrincipalId, request.PrincipalName);
        if (confirm && request.Gesture == AdminGesture.GroupArrival && CallerGrants is not null)
            await EnsureWithinAsync(user, await ArrivalReachAsync(db, Payload<AccessArrivalPayload>(request).Key, ct), false, action, entityType,
                request.PrincipalId, request.PrincipalName);

        var now = time.GetUtcNow();
        // Access request ("only the email should expire"): only the email link expires, the request waits in the bell and Permissions.
        var arrival = request.Gesture == AdminGesture.GroupArrival;
        if (link is not null && AccessRequestRules.LinkExpired(arrival, request.Status == AdminRevocationStatus.Pending, request.ExpiresAt, now))
            throw await RefusedAsync(user, action, entityType, request.PrincipalId, request.PrincipalName, Messages.Rights_AccessRequest_LinkExpired);
        if (link is not null && await db.AdminRevocationLinks.Where(l => l.Id == link.Id && l.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, now), ct) == 0)
            throw await RefusedAsync(user, action, entityType, request.PrincipalId, request.PrincipalName, Messages.Rights_Revocation_Error_LinkUsed);
        var status = confirm ? AdminRevocationStatus.Confirmed : AdminRevocationStatus.Refused;
        if (await db.AdminRevocations.Where(r => r.Id == id && r.Status == AdminRevocationStatus.Pending && (arrival || r.ExpiresAt > now))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status).SetProperty(r => r.DecidedById, user.Id).SetProperty(r => r.DecidedByName, user.Email)
                    .SetProperty(r => r.DecidedAt, now), ct) == 0)
            throw await RefusedAsync(user, action, entityType, request.PrincipalId, request.PrincipalName, Messages.Rights_Revocation_Error_Decided);
        (request.Status, request.DecidedById, request.DecidedByName, request.DecidedAt) = (status, user.Id, user.Email, now);
        await BellChangedAsync();

        var done = true;
        string? password = null;
        if (confirm)
        {
            try
            {
                // Page closed on the way: the confirmed action goes to completion, it is never left "confirmed" without having been done.
                (done, password) = await ReplayAsync(db, request, assignment, user, CancellationToken.None);
            }
            catch (Exception)
            {
                await RevertDecisionAsync(db, id, link);
                throw;
            }
        }

        var dto = await ToDtoAsync(request, user, ct);
        await audit.LogAsync(user, action, entityType, request.PrincipalId, new AuditContext
        {
            EntityName = request.PrincipalName,
            Detail = (request.Gesture == AdminGesture.RoleRevoke ? AuditDetail.Verbatim(dto.RoleName) : SummaryDetail(request, dto.RoleName)) + AuditDetail.Of(nameof(Messages.Words_Semicolon))
                     + AuditDetail.Of(nameof(Messages.AuditText_Rev_RequestedBy), request.RequestedByName)
                     + (link is null ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Rev_ByLink)))
                     + (done ? null : AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Rev_AlreadyDone)))
        });
        // Password of an admin that could not be sent by email: returned here, only once, to the confirming admin.
        return dto with { TemporaryPassword = password };
    }

    /// <summary>Replay refused or broken: the request goes back to pending and the email link becomes usable again.</summary>
    private async Task RevertDecisionAsync(WilcoDbContext db, string id, AdminRevocationLinkRow? link)
    {
        await db.AdminRevocations.Where(r => r.Id == id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, AdminRevocationStatus.Pending)
            .SetProperty(r => r.DecidedById, (string?)null).SetProperty(r => r.DecidedByName, (string?)null).SetProperty(r => r.DecidedAt, (DateTimeOffset?)null),
            CancellationToken.None);
        if (link is not null)
            await db.AdminRevocationLinks.Where(l => l.Id == link.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.UsedAt, (DateTimeOffset?)null), CancellationToken.None);
        // The bell read again on a best-effort basis: its failure never replaces the replay error, which the person must read.
        try
        {
            await BellChangedAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demande {Id} remise en attente : cloche non relue", id);
        }
    }

    /// <summary>
    ///     The confirmed action, done in the name of <paramref name="user" /> through the same path as at request time (same safeguards, same audit);
    ///     false if its target disappeared in the meantime (nothing to do). Password reset: the temporary one, if it did not go by email.
    /// </summary>
    private async Task<(bool Done, string? Password)> ReplayAsync(WilcoDbContext db, AdminRevocationRow request, RoleAssignmentRow? assignment, AppUser user, CancellationToken ct)
    {
        var approval = new AdminApproval(request.RequestedByName, user.Email, request.LoserNames, request.GainerNames, Payload<RequestedPeople>(request));
        switch (request.Gesture)
        {
            case AdminGesture.RoleRevoke:
                if (assignment is null)
                    return (false, null);
                db.RoleAssignments.Remove(assignment);
                await db.SaveChangesAsync(ct);
                await DropPasskeyScopesAsync(db, assignment.PrincipalType, assignment.PrincipalId, ct);
                await AuditRevokedAsync(assignment, request.PrincipalName, user, approval.Detail, ct);
                return (true, null);
            case AdminGesture.UserDelete when await db.Users.AnyAsync(u => u.Id == request.PrincipalId, ct):
                await DeleteUserAsync(request.PrincipalId, user, approval, ct);
                return (true, null);
            case AdminGesture.UserDisable when await db.Users.AnyAsync(u => u.Id == request.PrincipalId && u.Enabled, ct):
                await UpdateUserAsync(request.PrincipalId, Payload<UserUpsertRequest>(request), user, approval, ct);
                return (true, null);
            case AdminGesture.UserEnable when await db.Users.AnyAsync(u => u.Id == request.PrincipalId && !u.Enabled, ct):
                await UpdateUserAsync(request.PrincipalId, Payload<UserUpsertRequest>(request), user, approval, ct);
                return (true, null);
            case AdminGesture.UserCreate when !await db.Users.AnyAsync(u => u.Login == request.PrincipalId, ct):
                // The temporary password of the new account: returned to the confirming admin, never to the requester.
                return (true, (await CreateUserAsync(Payload<UserUpsertRequest>(request), user, approval, ct)).Password);
            case AdminGesture.GroupMembers when await db.Groups.AnyAsync(g => g.Id == request.PrincipalId, ct):
                // An account deleted in the meantime is no longer to be put back in the group.
                var members = Payload<GroupMembersRequest>(request);
                var known = await db.Users.Where(u => members.UserIds.Contains(u.Id)).Select(u => u.Id).ToListAsync(ct);
                await SetMembersAsync(request.PrincipalId, members with { UserIds = [.. members.UserIds.Where(known.Contains)] }, user, approval, ct);
                return (true, null);
            case AdminGesture.GroupDelete or AdminGesture.GroupUnlink when await db.Groups.AnyAsync(g => g.Id == request.PrincipalId, ct):
                await DeleteGroupAsync(request.PrincipalId, user, approval, ct);
                return (true, null);
            case AdminGesture.GroupLink when await db.Groups.AnyAsync(g => g.Id == request.PrincipalId, ct):
                await UpdateGroupAsync(request.PrincipalId, Payload<GroupUpsertRequest>(request), user, approval, ct);
                return (true, null);
            case AdminGesture.RoleUpdate when await db.Roles.AnyAsync(r => r.Id == request.PrincipalId, ct):
                var role = Payload<RoleUpsertRequest>(request);
                var row = await FindRoleAsync(db, request.PrincipalId, ct);
                await SaveRoleAsync(db, row, role.Name, role.Description, Normalize(role.Functions), user, ct, approval);
                return (true, null);
            case AdminGesture.PasswordReset when await db.Users.AnyAsync(u => u.Id == request.PrincipalId, ct):
                var reset = await ResetPasswordAsync(request.PrincipalId, user, approval, ct);
                return (true, reset.SentByMail ? null : reset.Password);
            case AdminGesture.RoleGrant:
                await GrantAsync(Payload<AssignmentRequest>(request), user, approval, ct);
                return (true, null);
            case AdminGesture.GroupArrival:
                return (await AcceptArrivalAsync(db, request, user, approval, ct), null);
            default:
                return (false, null);
        }
    }

    private static T Payload<T>(AdminRevocationRow request) where T : new() =>
        request.Payload is { } json ? JsonSerializer.Deserialize<T>(json, _PayloadJson) ?? new T() : new T();

    /// <summary>
    ///     Overdue requests moved to "expired" (the role stays), each traced once; never an access request: it waits for an
    ///     admin to accept or refuse it, only the link of its email expires.
    /// </summary>
    private async Task ExpireDueRevocationsAsync(WilcoDbContext db, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = await db.AdminRevocations.AsNoTracking().Where(r => r.Status == AdminRevocationStatus.Pending && r.ExpiresAt <= now && r.Gesture != AdminGesture.GroupArrival)
            .ToListAsync(ct);
        foreach (var row in due)
        {
            if (await db.AdminRevocations.Where(r => r.Id == row.Id && r.Status == AdminRevocationStatus.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, AdminRevocationStatus.Expired).SetProperty(r => r.DecidedAt, now), ct) == 0)
                continue;
            var role = (await roles.GetAsync(ct)).GetValueOrDefault(row.Profile);
            var what = row.Gesture == AdminGesture.RoleRevoke ? AuditDetail.Verbatim(role?.Name ?? row.Profile) : SummaryDetail(row, role?.Name);
            await audit.LogAsync(AppUser.System, ActionsOf(row.Gesture).Expire, EntityTypeOf(row), row.PrincipalId, new AuditContext
            {
                EntityName = row.PrincipalName, Detail = what + AuditDetail.Of(nameof(Messages.Words_Semicolon)) + AuditDetail.Of(nameof(Messages.AuditText_Rev_Expired), row.RequestedByName)
            });
            await RaiseExpiredAsync(row, role?.Name);
        }
    }

    /// <summary>Permissions an accepted access request gives: those of the groups linked to this directory group.</summary>
    private async Task<IReadOnlyList<AccessGrant>> ArrivalReachAsync(WilcoDbContext db, string key, CancellationToken ct)
    {
        var groups = (await db.Groups.AsNoTracking().Where(g => g.EntraGroupId != null).Select(g => new { g.Id, g.EntraGroupId }).ToListAsync(ct))
            .Where(g => string.Equals(g.EntraGroupId, key, StringComparison.OrdinalIgnoreCase)).Select(g => g.Id);
        var reach = new List<AccessGrant>();
        foreach (var id in groups)
            reach.AddRange(await PrincipalReachAsync(db, PrincipalType.Group, id, ct));
        return reach;
    }

    /// <summary>Moves overdue requests to "expired" (once each); called on each round of the notification engine, without waiting for an admin to open the page.</summary>
    public async Task ExpireDueAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await ExpireDueRevocationsAsync(db, ct);
    }

    /// <summary>"Rights request expired" notification (Security): once, to the admin who had made it; everyone's bell is read again.</summary>
    private async Task RaiseExpiredAsync(AdminRevocationRow row, string? roleName)
    {
        await BellChangedAsync();
        if (events is null)
            return;
        var summary = Summary(row, roleName ?? row.Profile);
        events.Post(new NotificationOccurrence(NotificationCatalog.RightsRequestExpired, "", row.Id, null,
            LocalText.Format(() => Messages.Notif_Engine_RightsRequestExpired, summary), "/rights"));
    }

    private async Task<AdminRevocationDto> ToDtoAsync(AdminRevocationRow row, AppUser user, CancellationToken ct)
    {
        var roleName = (await roles.GetAsync(ct)).GetValueOrDefault(row.Profile)?.Name ?? row.Profile;
        return new AdminRevocationDto
        {
            Id = row.Id,
            AssignmentId = row.AssignmentId,
            Gesture = row.Gesture,
            Summary = Summary(row, roleName),
            LoserNames = row.LoserNames ?? (row.GainerNames is null ? row.PrincipalName : ""),
            GainerNames = row.GainerNames ?? "",
            PrincipalType = row.PrincipalType,
            PrincipalId = row.PrincipalId,
            PrincipalName = row.PrincipalName,
            Profile = row.Profile,
            RoleName = roleName,
            GroupName = row.Gesture == AdminGesture.GroupArrival ? Payload<AccessArrivalPayload>(row).Name : "",
            RequestedById = row.RequestedById,
            RequestedByName = row.RequestedByName,
            RequestedAt = row.RequestedAt,
            ExpiresAt = row.ExpiresAt,
            Status = row.Status,
            DecidedByName = row.DecidedByName,
            DecidedAt = row.DecidedAt,
            Mine = string.Equals(row.RequestedById, user.Id, StringComparison.Ordinal),
            TargetGone = row.Status == AdminRevocationStatus.Refused && row.DecidedById == AppUser.System.Id
        };
    }

    /// <summary>The action in plain words, in the language of the person reading.</summary>
    private static string Summary(AdminRevocationRow row, string? roleName)
    {
        var (key, args) = SummaryParts(row, roleName);
        return F(Messages.ResourceManager.GetString(key, CultureInfo.CurrentUICulture) ?? key, args);
    }

    /// <summary>The action for the log: its key and values, read in the language of whoever opens the log ("Give Admin infra to X" does not stay in French).</summary>
    private static AuditDetail SummaryDetail(AdminRevocationRow row, string? roleName)
    {
        var (key, args) = SummaryParts(row, roleName);
        return AuditDetail.Of(key, args);
    }

    private static (string Key, object[] Args) SummaryParts(AdminRevocationRow row, string? roleName)
    {
        var key = row.Gesture switch
        {
            AdminGesture.UserDelete => nameof(Messages.Rights_Gesture_UserDelete),
            AdminGesture.UserDisable => nameof(Messages.Rights_Gesture_UserDisable),
            AdminGesture.UserEnable => nameof(Messages.Rights_Gesture_UserEnable),
            AdminGesture.UserCreate => nameof(Messages.Rights_Gesture_UserCreate),
            AdminGesture.GroupMembers => nameof(Messages.Rights_Gesture_GroupMembers),
            AdminGesture.GroupDelete => nameof(Messages.Rights_Gesture_GroupDelete),
            AdminGesture.GroupUnlink => nameof(Messages.Rights_Gesture_GroupUnlink),
            AdminGesture.GroupLink => nameof(Messages.Rights_Gesture_GroupLink),
            AdminGesture.RoleUpdate => nameof(Messages.Rights_Gesture_RoleUpdate),
            AdminGesture.RoleGrant => nameof(Messages.Rights_Gesture_RoleGrant),
            AdminGesture.PasswordReset => nameof(Messages.Rights_Gesture_PasswordReset),
            AdminGesture.GroupArrival => nameof(Messages.Rights_Gesture_GroupArrival),
            _ => nameof(Messages.Rights_Gesture_RoleRevoke)
        };
        return (key, row.Gesture switch
        {
            AdminGesture.RoleRevoke or AdminGesture.RoleGrant => [roleName ?? row.Profile, row.PrincipalName],
            AdminGesture.GroupArrival => [row.PrincipalName, Payload<AccessArrivalPayload>(row).Name, roleName ?? row.Profile],
            _ => [row.PrincipalName]
        });
    }
}
