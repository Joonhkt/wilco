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
///     Mandates of the API/MCP keys ("Time-limited mandate"): a key used by an automation does
///     some actions on a group of objects, for N days, without asking for approval again. Given with the 4-digit code (by e-mail and in the
///     person's bell, never in the window; this exact mandate, once) by a signed-in person (never by a key) whose arming covers the group;
///     never for an action that opens root, nor on a production armed by passkey: the
///     person of the key (My account), or a person who can decide on an arming request of the key (request page), like
///     "Allow". Each use audited; drops as soon as the key is revoked or reduced, the person who gave it loses an action or
///     the arming on the group, or at its end; reminder before the end.
/// </summary>
/// <param name="User">The signed-in person who gives it.</param>
/// <param name="Inputs">What was used to compute their rights (kept: their rights are read again at each use of the mandate).</param>
/// <param name="TokenId">Their own key (My account).</param>
/// <param name="DatacenterId">Datacenter of the key's arming request (request page).</param>
/// <param name="RequestId">Number of that request.</param>
public sealed record MandateGiver(AppUser User, AccessInputs? Inputs, long? TokenId = null, string? DatacenterId = null, long? RequestId = null);

/// <inheritdoc cref="MandateGiver" />
public interface IApiTokenMandates
{
    /// <summary>Mandates of one of my keys, and what "Give a mandate" proposes (404 for another's key).</summary>
    Task<ApiTokenMandateListDto> ListAsync(long tokenId, AppUser user, CancellationToken ct);

    /// <summary>What "Give a mandate" proposes from an arming request of the key, to a person who can decide on it (403 otherwise).</summary>
    Task<ApiTokenMandateListDto> RequestOptionsAsync(string datacenterId, long requestId, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Step 1 verified (actions, group, duration; never more than the key, never more than me, my arming covers the group): the code is sent
    ///     by e-mail and in my bell; the response never carries it. None on a production armed by passkey: only a signed scope arms there.
    /// </summary>
    Task<ApiTokenMandateChallengeDto> ChallengeAsync(MandateGiver giver, ApiTokenMandateCreate request, CancellationToken ct);

    /// <summary>Step 2: same checks, then the copied code; a wrong code gives nothing (refusal audited).</summary>
    Task<ApiTokenMandateDto> CreateAsync(MandateGiver giver, ApiTokenMandateCreate request, CancellationToken ct);

    /// <summary>Removes a mandate, right away, without a code.</summary>
    Task WithdrawAsync(long tokenId, long id, AppUser user, CancellationToken ct);

    /// <summary>
    ///     Arming of an action of a key on production (veto, MCP tool, job): number of the current mandate of this key that covers this action on
    ///     this VM (or this datacenter for an action without a VM), checked again (key, person, group), counted and audited; null otherwise.
    /// </summary>
    Task<long?> UseAsync(AppUser user, DatacenterRecord datacenter, string gesture, int? vmId, CancellationToken ct);

    /// <summary>Like <see cref="UseAsync" />, without counting or auditing the use: would a mandate cover this action? (decide before acting).</summary>
    Task<bool> CoversAsync(AppUser user, DatacenterRecord datacenter, string gesture, int? vmId, CancellationToken ct);

    /// <summary>Checks again the current mandates of a key (revoked, rights changed): those that no longer hold drop, audited, reported.</summary>
    Task RecheckAsync(long tokenId, CancellationToken ct);

    /// <summary>Background pass: drop of the mandates that no longer hold, reminder of those ending soon. Returns the number of messages.</summary>
    Task<int> SweepAsync(CancellationToken ct);
}

internal sealed class ApiTokenMandateService(
    IDbContextFactory<WilcoDbContext> contexts,
    IAccessResolver resolver,
    IAccessContext access,
    IDatacenterRepository datacenters,
    IServiceProvider services,
    IArmingService arming,
    IAuditService audit,
    INotificationService notifications,
    ISettingsService settings,
    TimeProvider time,
    ILogger<ApiTokenMandateService> logger) : IApiTokenMandates
{
    // Duplicate check and addition done one at a time: two simultaneous sends never give two mandates.
    private static readonly SemaphoreSlim _CreateGate = new(1, 1);

    public async Task<ApiTokenMandateListDto> ListAsync(long tokenId, AppUser user, CancellationToken ct)
    {
        var token = await OwnTokenAsync(tokenId, user, false, ct);
        await RecheckAsync(tokenId, ct);
        List<ApiTokenMandateRow> rows;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            rows = await db.ApiTokenMandates.AsNoTracking().Where(m => m.TokenId == tokenId).OrderByDescending(m => m.Id).ToListAsync(ct);

        var now = time.GetUtcNow();
        return await OptionsAsync(token, ct) with
        {
            // Removed and ended for more than a month: no longer shown (the audit keeps them).
            Mandates = [.. rows.Where(r => (r.RevokedAt ?? r.EndsAt) > now.AddDays(-30)).Select(r => ToDto(r, now))],
            Uses = await UsesAsync(tokenId, ct)
        };
    }

    public async Task<ApiTokenMandateListDto> RequestOptionsAsync(string datacenterId, long requestId, AppUser user, CancellationToken ct) =>
        await OptionsAsync(await TokenAsync(new MandateGiver(user, null, DatacenterId: datacenterId, RequestId: requestId), false, ct), ct);

    /// <summary>Actions (those the key cannot do greyed out), groups of the key (those of its person for an "everywhere" key), durations.</summary>
    private async Task<ApiTokenMandateListDto> OptionsAsync(ApiTokenRow token, CancellationToken ct)
    {
        var (owner, key) = await GrantsAsync(token, ct);
        var groups = await resolver.ObjectGroupsAsync(ct);
        var candidates = AccessRules.PerimeterOf(token.Perimeter) is { } perimeter
            ? perimeter.Where(groups.ContainsKey)
            : groups.Keys.Where(id => AccessRules.PerimeterAllowed(owner, id, groups));
        // Only those that step 2 will accept: the arming of the person giving covers the whole group.
        var offered = ApiTokenMandateRules.OfferedGroups(access.Current?.Grants ?? [], groups, candidates);
        return new ApiTokenMandateListDto
        {
            TokenId = token.Id,
            TokenName = token.Name,
            Gestures = ApiTokenMandateRules.Offered(key),
            Groups = [.. offered.Select(id => new ApiTokenMandateGroupDto(id, groups[id].Name)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)],
            DefaultDays = ApiTokenMandateRules.Days(null, DefaultDays, MaxDays),
            MaxDays = ApiTokenMandateRules.MaxDays(MaxDays)
        };
    }

    /// <summary>Last uses and drops of the key's mandates (audit log), most recent first; link to the line (its call chain).</summary>
    private async Task<IReadOnlyList<ApiTokenMandateUseDto>> UsesAsync(long tokenId, CancellationToken ct)
    {
        if (services.GetService<IDbContextFactory<AuditDbContext>>() is not { } audits)
            return [];
        var entity = AuditEntity(tokenId);
        await using var db = await audits.CreateDbContextAsync(ct);
        var rows = await db.AuditLog.AsNoTracking()
            .Where(a => a.EntityType == AuditEntityTypes.Security && a.EntityId == entity
                                                                   && (a.Action == AuditActions.ApiTokenMandateUse || a.Action == AuditActions.ApiTokenMandateFall))
            .OrderByDescending(a => a.Timestamp).Take(10)
            .Select(a => new { a.Timestamp, a.Action, a.Details, a.DetailParts, a.CorrelationId, a.OperationNumber })
            .ToListAsync(ct);
        return
        [
            .. rows.Select(a => new ApiTokenMandateUseDto(a.Timestamp, AuditDetail.Display(a.Details, a.DetailParts) ?? "", a.Action == AuditActions.ApiTokenMandateUse,
                a.CorrelationId is { Length: > 0 } correlation ? "/audit?correlation=" + Uri.EscapeDataString(correlation) : "/audit?target=" + Uri.EscapeDataString(entity)))
        ];
    }

    /// <summary>Target of the audit lines of a key's uses and drops ("api-token:12"): the "Last uses" card reads them.</summary>
    internal static string AuditEntity(long tokenId) => ApiTokenMandateRules.AuditTarget(tokenId);

    public async Task<ApiTokenMandateChallengeDto> ChallengeAsync(MandateGiver giver, ApiTokenMandateCreate request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(giver);
        var user = giver.User;
        var prepared = await PrepareAsync(giver, request, ct);
        var endsAt = time.GetUtcNow().AddDays(prepared.Days);
        var sentence = ApiTokenMandateRules.Sentence(prepared.Token.Name, prepared.Gestures, prepared.GroupName, endsAt);
        var challenge = arming.Challenge(user.Id, prepared.Datacenters, Purpose(giver, prepared));
        if (challenge is { Required: true, Code: { } code, ExpiresAt: { } expires })
        {
            // Out of the window ("Mail and bell"): by e-mail (masked in the log) and in the bell of the signed-in person only.
            var seconds = (int)Math.Max(1, (expires - time.GetUtcNow()).TotalSeconds);
            services.GetService<BellNotices>()?.AddArmingCode(user.Id, code, sentence, seconds);
            await notifications.SendToUserAsync(user.Email,
                () => new NotificationText(Messages.Mandate_Code_MailSubject, F(Messages.Mandate_Code_MailBody, code, sentence, seconds)), null, user, hidden: code);
        }

        return new ApiTokenMandateChallengeDto
        {
            Challenge = challenge with { Code = null },
            Sentence = sentence,
            EndsAt = endsAt,
            Days = prepared.Days
        };
    }

    public async Task<ApiTokenMandateDto> CreateAsync(MandateGiver giver, ApiTokenMandateCreate request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(giver);
        var user = giver.User;
        var prepared = await PrepareAsync(giver, request, ct);
        var tokenId = prepared.Token.Id;
        var code = new ArmRequest { ChallengeId = request.ChallengeId, Code = request.Code };
        // The same code applies to each production datacenter of the group; a wrong code is audited, nothing is given.
        // The code only applies to the request stated in its e-mail (actions, group, duration): any other one is refused.
        var purpose = Purpose(giver, prepared);
        foreach (var datacenter in prepared.Datacenters)
            await arming.VerifyCodeAuditedAsync(audit, user, datacenter, code, AuditEntityTypes.Datacenter, purpose: purpose);
        if (request.Code is { Length: > 0 } used)
            services.GetService<BellNotices>()?.RemoveCode(user.Id, Entities.Validation.ArmingCode.Normalize(used));

        var now = time.GetUtcNow();
        var row = new ApiTokenMandateRow
        {
            TokenId = tokenId, Gestures = TokenArmingRules.Join(prepared.Gestures), GroupId = prepared.GroupId, GroupName = prepared.GroupName,
            GiverId = user.Id, GiverLogin = user.Email,
            Signed = prepared.Datacenters.Any(d => d.Protection == DatacenterProtection.Production), StartsAt = now, EndsAt = now.AddDays(prepared.Days),
            GiverAccessJson = JsonSerializer.Serialize(giver.Inputs ?? new AccessInputs(user.Id, user.Email, user.Roles, []))
        };
        await _CreateGate.WaitAsync(ct);
        try
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            // The same mandate still active is never given a second time.
            if (await db.ApiTokenMandates.AnyAsync(m => m.TokenId == tokenId && m.RevokedAt == null && m.Fall == null && m.EndsAt > now
                                                        && m.Gestures == row.Gestures && m.GroupId == row.GroupId, ct))
                throw ApiException.Conflict(Messages.Mandate_Error_Duplicate);
            db.ApiTokenMandates.Add(row);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            _CreateGate.Release();
        }

        // Mandate written: the audit and the message follow it even if the call is cancelled in the meantime.
        var labels = string.Join(", ", ApiTokenMandateRules.Labels(prepared.Gestures));
        var end = row.EndsAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
        await audit.LogAsync(user, AuditActions.ApiTokenMandateGive, AuditEntityTypes.User, user.Id, new AuditContext
        {
            EntityName = prepared.Token.Name,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Mandate_Given), row.Id, prepared.Token.Name, labels, row.GroupName, end)
        });
        await NotifyAsync(row, prepared.Token.Name, prepared.Token.OwnerId, user, () => new NotificationText(F(Messages.Notif_Mandate_GivenSubject, prepared.Token.Name),
            F(Messages.Notif_Mandate_GivenBody, string.Join(", ", ApiTokenMandateRules.Labels(prepared.Gestures)), row.GroupName,
                row.EndsAt.ToLocalTime().ToString("d", CultureInfo.CurrentCulture))));
        return ToDto(row, now);
    }

    public async Task WithdrawAsync(long tokenId, long id, AppUser user, CancellationToken ct)
    {
        var token = await OwnTokenAsync(tokenId, user, false, ct);
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        var row = await db.ApiTokenMandates.FirstOrDefaultAsync(m => m.Id == id && m.TokenId == tokenId && m.RevokedAt == null && m.Fall == null, ct)
                  ?? throw ApiException.NotFound(Messages.Mandate_Error_NotFound);
        row.RevokedAt = now;
        row.RevokedBy = user.Email;
        await db.SaveChangesAsync(ct);
        await CutOpenedAsync(token);
        await audit.LogAsync(user, AuditActions.ApiTokenMandateWithdraw, AuditEntityTypes.User, user.Id, new AuditContext
        {
            EntityName = token.Name, Detail = AuditDetail.Of(nameof(Messages.AuditText_Mandate_Withdrawn), row.Id, token.Name)
        });
    }

    /// <summary>
    ///     What the mandate had already opened (tool in progress, job started under it) ends with it: the next write goes through the veto again,
    ///     where another mandate or a current approval of the key still counts.
    /// </summary>
    private async Task CutOpenedAsync(ApiTokenRow token)
    {
        foreach (var datacenter in await datacenters.GetAllAsync(CancellationToken.None))
            arming.Disarm(AppUser.ArmingIdOf(token.OwnerId, token.Id), datacenter);
    }

    public async Task<bool> CoversAsync(AppUser user, DatacenterRecord datacenter, string gesture, int? vmId, CancellationToken ct) =>
        await MatchAsync(user, datacenter, gesture, vmId, ct) is not null;

    public async Task<long?> UseAsync(AppUser user, DatacenterRecord datacenter, string gesture, int? vmId, CancellationToken ct)
    {
        if (await MatchAsync(user, datacenter, gesture, vmId, ct) is not { } match)
            return null;
        var (row, token, guest, tokenId, now) = match;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            await db.ApiTokenMandates.Where(m => m.Id == row.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Uses, m => m.Uses + 1).SetProperty(m => m.LastUsedAt, now), CancellationToken.None);
        var target = guest?.Name ?? (vmId?.ToString(CultureInfo.InvariantCulture) ?? datacenter.Name);
        await audit.LogAsync(user, AuditActions.ApiTokenMandateUse, AuditEntityTypes.Security, AuditEntity(tokenId), new AuditContext
        {
            EntityName = token.Name, Datacenter = datacenter, OperationNumber = OperationScope.Current,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Mandate_Used), TokenArmingRules.FindGesture(gesture)?.Label ?? gesture, target, token.Name, row.Id)
        });
        logger.LogInformation("Geste {Gesture} sur {Datacenter} de la clé n° {Token} armé par le mandat n° {Mandate}", gesture, datacenter.Name, tokenId, row.Id);
        return row.Id;
    }

    /// <summary>Current mandate of the key that covers this action, checked again (a mandate that no longer holds drops); nothing is counted.</summary>
    private async Task<(ApiTokenMandateRow Row, ApiTokenRow Token, GuestSummary? Guest, long TokenId, DateTimeOffset Now)?> MatchAsync(AppUser user,
        DatacenterRecord datacenter, string gesture, int? vmId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(datacenter);
        // Production armed by passkey: only a signed scope arms there, never a mandate (even given before it was turned on). Action that opens root:
        // never, even in a mandate given when it was still offered.
        if (user.TokenId is not { } tokenId || datacenter.Kind != EndpointKind.Pve || PasskeyArmed(datacenter) || TokenArmingRules.OpensRoot(gesture))
            return null;
        var now = time.GetUtcNow();
        List<ApiTokenMandateRow> rows;
        ApiTokenRow? token;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            rows = await db.ApiTokenMandates.AsNoTracking()
                .Where(m => m.TokenId == tokenId && m.RevokedAt == null && m.Fall == null && m.StartsAt <= now && m.EndsAt > now)
                .ToListAsync(ct);
            rows = [.. rows.Where(m => TokenArmingRules.SplitText(m.Gestures).Contains(gesture, StringComparer.Ordinal))];
            if (rows.Count == 0)
                return null;
            token = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tokenId, ct);
        }

        if (token is null)
            return null;
        var groups = await resolver.ObjectGroupsAsync(ct);
        var guest = vmId is { } id ? await GuestAsync(datacenter, id, ct) : null;
        foreach (var row in rows)
        {
            var groupGrants = ApiTokenMandateRules.GroupGrants(groups, row.GroupId);
            if (!ApiTokenMandateRules.Covers(TokenArmingRules.SplitText(row.Gestures), groupGrants, gesture, datacenter.Id, vmId, guest?.Pool))
                continue;
            // Checked again at each use: key, rights and arming of the person today, not those of the day of the mandate.
            if (await FallsAsync(row, token, groupGrants, now, ct))
                continue;
            return (row, token, guest, tokenId, now);
        }

        return null;
    }

    public async Task RecheckAsync(long tokenId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<ApiTokenMandateRow> rows;
        ApiTokenRow? token;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            rows = await db.ApiTokenMandates.AsNoTracking().Where(m => m.TokenId == tokenId && m.RevokedAt == null && m.Fall == null && m.EndsAt > now)
                .ToListAsync(ct);
            if (rows.Count == 0)
                return;
            token = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tokenId, ct);
        }

        var groups = await resolver.ObjectGroupsAsync(ct);
        foreach (var row in rows)
            await FallsAsync(row, token, ApiTokenMandateRules.GroupGrants(groups, row.GroupId), now, ct);
    }

    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<long> tokens;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            tokens = await db.ApiTokenMandates.Where(m => m.RevokedAt == null && m.Fall == null && m.EndsAt > now).Select(m => m.TokenId).Distinct().ToListAsync(ct);
        foreach (var tokenId in tokens)
            await RecheckAsync(tokenId, ct);

        var reminder = TimeSpan.FromDays(Math.Max(1, settings.GetInteger(ApiTokenSettings.MandateReminderDays)));
        List<ApiTokenMandateRow> ending;
        Dictionary<long, (string Name, string OwnerId)> names;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            ending = await db.ApiTokenMandates.AsNoTracking()
                .Where(m => m.RevokedAt == null && m.Fall == null && m.RemindedAt == null && m.EndsAt > now && m.EndsAt <= now + reminder)
                .ToListAsync(ct);
            var ids = ending.Select(m => m.TokenId).Distinct().ToList();
            names = (await db.ApiTokens.Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.Name, t.OwnerId }).ToListAsync(ct))
                .ToDictionary(t => t.Id, t => (t.Name, t.OwnerId));
        }

        var sent = 0;
        foreach (var row in ending)
        {
            // Only once: marked first, another pass does not send it again.
            await using (var db = await contexts.CreateDbContextAsync(ct))
                if (await db.ApiTokenMandates.Where(m => m.Id == row.Id && m.RemindedAt == null)
                        .ExecuteUpdateAsync(set => set.SetProperty(m => m.RemindedAt, now), ct) == 0)
                    continue;
            var (name, ownerId) = names.TryGetValue(row.TokenId, out var found) ? found : ("?", null);
            await NotifyAsync(row, name, ownerId, AppUser.System, () => new NotificationText(
                F(Messages.Notif_Mandate_EndingSubject, name, ApiTokenMandateRules.DaysLeft(row.EndsAt, time.GetUtcNow())),
                F(Messages.Notif_Mandate_EndingBody, string.Join(", ", ApiTokenMandateRules.Labels(TokenArmingRules.SplitText(row.Gestures))), row.GroupName, row.Uses)),
                renew: true);
            sent++;
        }

        return sent;
    }

    /// <summary>
    ///     Does the mandate still hold? Otherwise it drops (only once: conditional write), audited by the system and reported to the person
    ///     who gave it (bell, e-mail according to their choices). True if it dropped.
    /// </summary>
    private async Task<bool> FallsAsync(ApiTokenMandateRow row, ApiTokenRow? token, IReadOnlyList<AccessGrant> groupGrants, DateTimeOffset now, CancellationToken ct)
    {
        // End of life on use (frozen rights: shorter), that of the key's authentication.
        var active = token is not null && ApiTokenRules.IsLive(token.OwnerId, token.CreatedAt, token.ExpiresAt, token.RevokedAt,
            settings.GetInteger(ApiTokenSettings.MaxDaysFrozenRights), now);
        (IReadOnlyList<AccessGrant> Owner, IReadOnlyList<AccessGrant> Key) grants = active ? await GrantsAsync(token!, ct) : ([], []);
        var giver = active ? await GiverGrantsAsync(row, grants.Owner, ct) : [];
        if (ApiTokenMandateRules.Fall(active, groupGrants, giver, grants.Key, TokenArmingRules.SplitText(row.Gestures), out var what) is not { } fall)
            return false;

        await using (var db = await contexts.CreateDbContextAsync(ct))
            if (await db.ApiTokenMandates.Where(m => m.Id == row.Id && m.Fall == null && m.RevokedAt == null)
                    .ExecuteUpdateAsync(set => set.SetProperty(m => m.Fall, fall).SetProperty(m => m.FallWhat, what).SetProperty(m => m.RevokedAt, now)
                        .SetProperty(m => m.RevokedBy, AppUser.System.Email), CancellationToken.None) == 0)
                return true;

        if (token is not null)
            await CutOpenedAsync(token);
        var name = token?.Name ?? "?";
        await audit.LogAsync(AppUser.System, AuditActions.ApiTokenMandateFall, AuditEntityTypes.Security, AuditEntity(row.TokenId), new AuditContext
        {
            EntityName = name, Success = false,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_Mandate_Fallen), row.Id, name, ApiTokenMandateRules.FallDetail(fall, what, row.GroupName))
        });
        await NotifyAsync(row, name, token?.OwnerId, AppUser.System,
            () => new NotificationText(F(Messages.Notif_Mandate_FallenSubject, name), ApiTokenMandateRules.FallText(fall, what, row.GroupName)));
        logger.LogInformation("Mandat n° {Mandate} de la clé n° {Token} tombé : {Fall}", row.Id, row.TokenId, fall);
        return true;
    }

    /// <summary>Message to the person who gave the mandate: bell and e-mail (according to their choices), link to the key ("Renew" reopens the filled window).</summary>
    private async Task NotifyAsync(ApiTokenMandateRow row, string tokenName, string? ownerId, AppUser author, Func<NotificationText> compose, bool renew = false)
    {
        try
        {
            // The key's My account: only for its person; another person renews at the next request of the key.
            var link = string.Equals(row.GiverId, ownerId, StringComparison.Ordinal) ? AppLinks.ApiTokenMandate(row.TokenId, renew ? row.Id : null) : null;
            await notifications.SendToUserAsync(row.GiverLogin, compose, new NotificationLink("api-token", row.TokenId.ToString(CultureInfo.InvariantCulture), link,
                Messages.Notif_Link_SeeKey), author);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Mandat n° {Mandate} de la clé {Token} : message non envoyé", row.Id, tokenName);
        }
    }

    /// <summary>Step 1 verified: my active key, known actions, a group that touches a datacenter; the key, I and my arming cover it.</summary>
    /// <summary>Production armed by passkey ("Production arming by passkey"): only a signed scope arms there, no mandate applies there.</summary>
    private bool PasskeyArmed(DatacenterRecord datacenter) =>
        datacenter.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    private async Task<Prepared> PrepareAsync(MandateGiver giver, ApiTokenMandateCreate request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var user = giver.User;
        // A key never gives itself a mandate, nor to another one (the controller already refuses any call by key).
        if (user.TokenId is not null)
            throw ApiException.Forbidden(Messages.Error_ApiToken_ViaToken);
        var token = await TokenAsync(giver, true, ct);
        var gestures = request.Gestures.Distinct(StringComparer.Ordinal).ToList();
        if (gestures.Count == 0)
            throw ApiException.Validation(Messages.Mandate_Error_NoGesture);
        if (!ApiTokenMandateRules.DaysAllowed(request.Days, MaxDays))
            throw ApiException.Validation(F(Messages.Mandate_Error_Days, ApiTokenMandateRules.MaxDays(MaxDays)));
        if (gestures.FirstOrDefault(g => TokenArmingRules.FindGesture(g) is null || TokenArmingRules.Capability(g) is null) is { } unknown)
            throw ApiException.Validation(F(Messages.Mandate_Error_UnknownGesture, unknown));
        if (gestures.FirstOrDefault(TokenArmingRules.OpensRoot) is { } root)
            throw ApiException.Validation(F(Messages.Mandate_Error_RootGesture, Label(root)));

        var groups = await resolver.ObjectGroupsAsync(ct);
        if (!groups.TryGetValue(request.GroupId ?? "", out var group))
            throw ApiException.Validation(Messages.Mandate_Error_GroupUnknown);
        var groupGrants = ApiTokenMandateRules.GroupGrants(groups, group.Id);
        var records = new List<DatacenterRecord>();
        foreach (var id in ApiTokenMandateRules.Datacenters(groupGrants))
            if (await datacenters.GetAsync(id, ct) is { } record)
                records.Add(record);
        if (records.Count == 0)
            throw ApiException.Validation(Messages.Mandate_Error_NoDatacenter);
        if (records.FirstOrDefault(PasskeyArmed) is { } passkey)
            throw ApiException.Forbidden(F(Messages.Mandate_Error_Passkey, passkey.Name));

        // Never more than me (my session rights), never more than the key, and my arming covers the group.
        var (_, key) = await GrantsAsync(token, ct);
        var session = access.Current?.Grants ?? [];
        if (!ApiTokenMandateRules.Offerable(session, groups, group.Id))
            throw ApiException.Validation(F(Messages.Mandate_Error_NotCovered, group.Name));
        if (ApiTokenMandateRules.FirstUncovered(session, gestures, groupGrants) is { } mine)
            throw ApiException.Validation(F(Messages.Mandate_Error_YouCannot, Label(mine), group.Name));
        if (ApiTokenMandateRules.FirstUncovered(key, gestures, groupGrants) is { } keys)
            throw ApiException.Validation(F(Messages.Mandate_Error_KeyCannot, Label(keys), group.Name));

        return new Prepared(token, gestures, group.Id, group.Name, ApiTokenMandateRules.Days(request.Days, DefaultDays, MaxDays), records);
    }

    /// <summary>
    ///     The key to give to: my key (My account), or that of an arming request I can decide on (like "Allow": otherwise 403);
    ///     <paramref name="active" />: neither revoked nor expired.
    /// </summary>
    private async Task<ApiTokenRow> TokenAsync(MandateGiver giver, bool active, CancellationToken ct)
    {
        if (giver.RequestId is not { } requestId || giver.DatacenterId is not { } datacenterId)
            return await OwnTokenAsync(giver.TokenId ?? 0, giver.User, active, ct);
        if (giver.User.TokenId is not null)
            throw ApiException.Forbidden(Messages.Error_ApiToken_ViaToken);
        var request = await services.GetRequiredService<ITokenArmingService>().GetAsync(datacenterId, requestId, giver.User, TokenArmingTarget.Datacenter, ct);
        if (request is not { CanDecide: true })
            throw ApiException.Forbidden(F(Messages.Mandate_Error_NotCovered, request.DatacenterName));
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        return Live(await db.ApiTokens.AsNoTracking()
                   .FirstOrDefaultAsync(t => t.Id == request.TokenId && (!active || (t.RevokedAt == null && t.ExpiresAt > now)), ct),
                   active, now) ?? throw ApiException.NotFound(Messages.Mandate_Error_KeyInactive);
    }

    /// <summary>Today's rights of the person who gave the mandate (read again as at their request); those of the key's person for a mandate without a trace.</summary>
    private async Task<IReadOnlyList<AccessGrant>> GiverGrantsAsync(ApiTokenMandateRow row, IReadOnlyList<AccessGrant> owner, CancellationToken ct)
    {
        if (row.GiverAccessJson is not { Length: > 0 } json || JsonSerializer.Deserialize<AccessInputs>(json) is not { } inputs)
            return owner;
        return (await resolver.ResolveAsync(inputs, ct)).Grants;
    }

    private async Task<ApiTokenRow> OwnTokenAsync(long tokenId, AppUser user, bool active, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        return Live(await db.ApiTokens.AsNoTracking()
                   .FirstOrDefaultAsync(t => t.Id == tokenId && t.OwnerId == user.Id && (!active || (t.RevokedAt == null && t.ExpiresAt > now)), ct),
                   active, now) ?? throw ApiException.NotFound(Messages.Mandate_Error_KeyInactive);
    }

    /// <summary>Key read; for an active action, null if it no longer authenticates (end of life on use, shorter for frozen rights).</summary>
    private ApiTokenRow? Live(ApiTokenRow? token, bool active, DateTimeOffset now) =>
        token is null || !active || ApiTokenRules.IsLive(token.OwnerId, token.CreatedAt, token.ExpiresAt, token.RevokedAt,
            settings.GetInteger(ApiTokenSettings.MaxDaysFrozenRights), now)
            ? token
            : null;

    /// <summary>Rights of the key's person (computed again as at each of their calls) and those of the key (its current limit).</summary>
    private async Task<(IReadOnlyList<AccessGrant> Owner, IReadOnlyList<AccessGrant> Key)> GrantsAsync(ApiTokenRow token, CancellationToken ct)
    {
        var account = token.OwnerId.StartsWith(RightsService.UserPrincipalPrefix, StringComparison.Ordinal);
        IReadOnlyList<string> roles = account ? [] : [.. TokenArmingRules.SplitText(token.Roles).Distinct(StringComparer.Ordinal)];
        var owner = await resolver.ResolveAsync(new AccessInputs(token.OwnerId, token.OwnerLogin, roles, TokenArmingRules.SplitText(token.Groups)), ct);
        var key = KeyLimit.Of(token.Scope, token.Perimeter) is { } limit ? await resolver.ForKeyAsync(owner, limit, ct) : owner;
        return (owner.Grants, key.Grants);
    }

    /// <summary>Targeted VM (name, pool); null if the inventory cannot be read (the pool is then missing: only a VM or the datacenter of the group covers it).</summary>
    private async Task<GuestSummary?> GuestAsync(DatacenterRecord datacenter, int vmId, CancellationToken ct)
    {
        try
        {
            // Read on use only (not at startup): the inventory depends on the Proxmox client, whose veto reads these mandates.
            var inventory = services.GetRequiredService<IInventoryService>();
            return (await inventory.GetGuestsAsync(datacenter, ct)).FirstOrDefault(g => g.VmId == vmId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Mandats sur {Datacenter} : inventaire illisible", datacenter.Name);
            return null;
        }
    }

    private ApiTokenMandateDto ToDto(ApiTokenMandateRow row, DateTimeOffset now)
    {
        var gestures = TokenArmingRules.SplitText(row.Gestures);
        var state = ApiTokenMandateRules.State(row.EndsAt, row.RevokedAt, row.Fall, now, (int)settings.GetInteger(ApiTokenSettings.MandateReminderDays));
        return new ApiTokenMandateDto
        {
            Id = row.Id, TokenId = row.TokenId, Gestures = gestures, GestureLabels = ApiTokenMandateRules.Labels(gestures), GroupId = row.GroupId,
            GroupName = row.GroupName, GivenBy = row.GiverLogin, StartsAt = row.StartsAt, EndsAt = row.EndsAt, State = state,
            FallText = row.Fall is { } fall ? ApiTokenMandateRules.FallText(fall, row.FallWhat, row.GroupName) : null,
            StoppedAt = row.RevokedAt,
            DaysLeft = state is ApiTokenMandateState.Active or ApiTokenMandateState.EndingSoon ? ApiTokenMandateRules.DaysLeft(row.EndsAt, now) : null,
            Uses = row.Uses, LastUsedAt = row.LastUsedAt
        };
    }

    private long DefaultDays => settings.GetInteger(ApiTokenSettings.MandateDays);

    private static string Purpose(MandateGiver giver, Prepared prepared) =>
        ApiTokenMandateRules.Purpose(prepared.Token.Id, giver.RequestId, prepared.Gestures, prepared.GroupId, prepared.Datacenters.Select(d => d.Id),
            prepared.Days);
    private long MaxDays => settings.GetInteger(ApiTokenSettings.MandateMaxDays);

    private static string Label(string gesture) => TokenArmingRules.FindGesture(gesture)?.Label ?? gesture;

    private static string F(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private sealed record Prepared(ApiTokenRow Token, IReadOnlyList<string> Gestures, string GroupId, string GroupName, int Days,
        IReadOnlyList<DatacenterRecord> Datacenters);
}

/// <summary>Background pass of the mandates (every hour): drop of those that no longer hold, reminder before the end.</summary>
internal sealed class ApiTokenMandateWatch(IApiTokenMandates mandates, TimeProvider time, ILogger<ApiTokenMandateWatch> logger) : BackgroundService
{
    // Technical cadence, not a setting: a mandate is counted in days, the reminder in days, a drop is also seen at each use.
    private static readonly TimeSpan _Every = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_Every, time);
        do
        {
            try
            {
                await mandates.SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Mandats des clés : passage impossible, nouvel essai dans une heure");
            }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
