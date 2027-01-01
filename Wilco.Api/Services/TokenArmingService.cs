using System.Globalization;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services;

/// <summary>
///     Arming requested by an API token, validated by a link. The agent asks (actions, VMs, duration); the
///     request goes out as a notification with the "See the request" link; only a person whose arming covers each VM of the request (the
///     whole datacenter for an action without a VM) sees it, grants it or refuses it (an operator of another pool does not see
///     it); the token that made it reads it back; without an answer, it lapses at its expiry. The approval holds for this token, these actions,
///     these VMs and this duration (<see cref="TokenArmingGrants" />, read by the arming veto). Request, approval, refusal and expiry are audited
///     under the same operation number.
/// </summary>
public interface ITokenArmingService
{
    /// <summary>New request of a token for a production datacenter, pending until its expiry.</summary>
    Task<TokenArmingRequestDto> CreateAsync(string datacenterId, TokenArmingRequestCreate request, AppUser user, CancellationToken ct);

    /// <summary>
    ///     The request and its state (request page, or the agent waiting for the answer). Here as for a decision, <c>route</c> is the target
    ///     of the called routes (datacenter, PBS, client): a request of another kind does not exist there (404).
    /// </summary>
    Task<TokenArmingRequestDto> GetAsync(string datacenterId, long id, AppUser user, TokenArmingTarget route, CancellationToken ct);

    /// <summary>
    ///     Grants or refuses a pending request (409 if it is already handled or expired). One click; on a production armed by passkey, without
    ///     <paramref name="signature" />, the answer holds the challenge to sign (<see cref="TokenArmingRequestDto.Challenge" />) and nothing is granted.
    /// </summary>
    Task<TokenArmingRequestDto> DecideAsync(string datacenterId, long id, bool grant, AppUser user, TokenArmingTarget route, CancellationToken ct,
        PasskeyResponseRequest? signature = null);

    /// <summary>
    ///     Answer through the button of the Teams card: the link must be that of this request, this answer and the signed-in person,
    ///     before the expiry; otherwise refusal audited (403). Then the same rule as <see cref="DecideAsync" />.
    /// </summary>
    Task<TokenArmingRequestDto> DecideByLinkAsync(string datacenterId, long id, bool grant, string link, AppUser user, TokenArmingTarget route,
        CancellationToken ct, PasskeyResponseRequest? signature = null);

    /// <summary>Makes the expired pending requests lapse (one audit entry each); returns their number.</summary>
    Task<int> ExpireDueAsync(CancellationToken ct);

    /// <summary>Datacenter of a request on this client (client routes); 404 if it is not a request on this client.</summary>
    Task<string> ClientRequestDatacenterAsync(string code, long id, CancellationToken ct);
}

internal sealed partial class TokenArmingService(
    IDbContextFactory<WilcoDbContext> contexts,
    IDatacenterRepository datacenters,
    IPbsServerRepository pbsServers,
    IClientRegistry clients,
    IInventoryService inventory,
    IAccessContext access,
    IAccessResolver resolver,
    ISettingsService settings,
    IAuditService audit,
    INotificationEvents events,
    IPasskeyService passkeys,
    TimeProvider time,
    ILogger<TokenArmingService> logger) : ITokenArmingService, IDisposable
{
    private static readonly string[] _ArmRoles = UserRoles.ArmDatacenter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static readonly string[] _PbsRoles = UserRoles.OperatePbs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static readonly string[] _ClientRoles = UserRoles.ArmClients.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Roles that arm this target on screen (datacenter, PBS, client).</summary>
    private static string[] RolesFor(TokenArmingTarget kind) => kind switch
    {
        TokenArmingTarget.Pbs => _PbsRoles,
        TokenArmingTarget.Client => _ClientRoles,
        _ => _ArmRoles
    };

    // Wakes up the expiry watch (TokenArmingExpiry) on each new request.
    private readonly SemaphoreSlim _Changed = new(0);

    // Key of the answer links of the Teams card: specific to the process, a restart voids the current links (the page remains).
    private static readonly byte[] _LinkKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

    public Task<TokenArmingRequestDto> CreateAsync(string datacenterId, TokenArmingRequestCreate request, AppUser user, CancellationToken ct) =>
        CreateCoreAsync(datacenterId, request, user, false, ct);

    /// <summary>
    ///     Request made by a tool of the MCP server: its own actions admitted (<see cref="TokenArmingGesture.McpOnly" />), and an
    ///     action on the datacenter (create, receive) that designates its VM by its name. Same checks, same notification, same audit.
    /// </summary>
    internal Task<TokenArmingRequestDto> CreateForToolAsync(string datacenterId, TokenArmingRequestCreate request, AppUser user, CancellationToken ct,
        TokenArmingTarget kind = TokenArmingTarget.Datacenter, string? targetId = null) =>
        CreateCoreAsync(datacenterId, request, user, true, ct, kind, targetId);

    /// <summary>
    ///     Request of this token on this datacenter that covers this action of an MCP tool (<see cref="TokenArmingRules.CoversTool" />): a current
    ///     approval first, otherwise a request still pending (the agent calls the tool again before the click: no second notification); null otherwise.
    ///     Only a request on this exact command or call (<paramref name="content" />), whose approval has not been used yet, on a VM that still has
    ///     the name shown to whoever approved (number taken over by another VM).
    /// </summary>
    internal async Task<TokenArmingRequestDto?> FindForToolAsync(DatacenterRecord datacenter, string gesture, int? vmId, string? name, string? target,
        AppUser user, CancellationToken ct, TokenArmingTarget kind = TokenArmingTarget.Datacenter, string? targetId = null, string? content = null)
    {
        if (user.TokenId is not { } tokenId)
            return null;
        var now = time.GetUtcNow();
        List<TokenArmingRequestRow> rows;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            rows = await db.TokenArmingRequests.AsNoTracking()
                .Where(r => r.TokenId == tokenId && r.DatacenterId == datacenter.Id && r.TargetKind == kind && r.TargetId == targetId
                            && r.Content == content && r.UsedAt == null
                            && ((r.State == TokenArmingState.Granted && r.GrantedUntil > now) || (r.State == TokenArmingState.Pending && r.ExpiresAt > now)))
                .OrderByDescending(r => r.Id)
                .ToListAsync(ct);
        }

        rows =
        [
            .. rows.Where(r => TokenArmingRules.CoversTool(TokenArmingRules.SplitText(r.Gestures), TokenArmingRules.SplitIds(r.VmIds),
                TokenArmingRules.SplitText(r.VmNames), r.TargetNode, gesture, vmId, name, target)).OrderBy(r => r.State == TokenArmingState.Granted ? 0 : 1)
        ];
        if (rows.Count > 0 && vmId is { } id)
        {
            var guest = NameOf((await inventory.FindGuestAsync(datacenter.Id, id, ct)).Guest);
            rows.RemoveAll(r => TokenArmingRules.SplitText(r.VmNames).ElementAtOrDefault(TokenArmingRules.SplitIds(r.VmIds).ToList().IndexOf(id)) != guest);
        }

        return rows.Count == 0 ? null : ToDto(rows[0], datacenter, now, false);
    }

    /// <summary>
    ///     Uses the approval of a command or of a call, just before running it: true only once, even with two simultaneous calls; false if it was already
    ///     used or has ended.
    /// </summary>
    internal async Task<bool> UseOnceAsync(long id, AppUser user, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.TokenArmingRequests
            .Where(r => r.Id == id && r.TokenId == user.TokenId && r.State == TokenArmingState.Granted && r.GrantedUntil > now && r.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.UsedAt, now), ct) == 1;
    }

    /// <summary>"Production arming by passkey" holds there: an approval is signed, a code grants nothing.</summary>
    private bool PasskeyArmed(DatacenterRecord datacenter) =>
        datacenter.Protection == DatacenterProtection.Production && settings.GetBoolean(ZoneSettings.ProductionPasskey);

    /// <summary>Is another VM behind a number of the request, or none? An inventory that cannot be read says nothing.</summary>
    private static bool Changed(TokenArmingRequestRow row, IReadOnlyDictionary<int, GuestSummary>? guests)
    {
        var names = TokenArmingRules.SplitText(row.VmNames);
        return guests is not null && TokenArmingRules.SplitIds(row.VmIds).Where((id, i) => !guests.TryGetValue(id, out var guest) || NameOf(guest) != names.ElementAtOrDefault(i)).Any();
    }

    /// <summary>Name noted in a request; empty (partial read): its number, never a shift of the names shown to whoever grants.</summary>
    private static string NameOf(GuestSummary guest) => string.IsNullOrWhiteSpace(guest.Name) ? guest.VmId.ToString(CultureInfo.InvariantCulture) : guest.Name.Trim();

    private async Task<TokenArmingRequestDto> CreateCoreAsync(string datacenterId, TokenArmingRequestCreate request, AppUser user, bool tool,
        CancellationToken ct, TokenArmingTarget kind = TokenArmingTarget.Datacenter, string? targetId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        request = TokenArmingValidator.Normalized(request);
        if (user.TokenId is not { } tokenId)
            throw ApiException.Forbidden(Messages.Error_TokenArming_TokenOnly);
        var maxMinutes = settings.GetInteger(ApiTokenSettings.ArmingGrantMinutes);
        if (TokenArmingValidator.Create(request, maxMinutes, tool) is { } error)
            throw ApiException.Validation(error);

        var datacenter = await DatacenterAsync(datacenterId, ct, kind);
        if (datacenter.Protection != DatacenterProtection.Production)
            throw ApiException.Validation(F(Messages.Error_TokenArming_TestDatacenter, datacenter.Name));
        // PBS or client: the target itself, never a VM (its actions name the targeted object: datastore, operation).
        var target = await TargetAsync(kind, targetId, datacenter, ct);
        if (kind != TokenArmingTarget.Datacenter && request.VmIds.Count > 0)
            throw ApiException.Validation(Messages.Error_TokenArming_NotFound);

        await using var db = await contexts.CreateDbContextAsync(ct);
        var token = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tokenId, ct)
                    ?? throw ApiException.Forbidden(Messages.Error_ApiToken_Invalid);

        // Each VM is read again: its name for the page, and nothing outside the token's read scope (answered as unknown).
        var vmIds = request.VmIds.Distinct().ToList();
        // Action on the datacenter (MCP tool: create, receive): the VM does not exist yet, its name alone designates it.
        // Action on a named element of a VM (Docker container): its name after that of the VM, the page shows it in parentheses.
        var names = new List<string>(vmIds.Count + request.Names.Count);
        var scope = access.Scope(Capabilities.Infrastructure);
        foreach (var vmId in vmIds)
        {
            var guest = await inventory.FindGuestAsync(datacenter.Id, vmId, ct);
            if (!scope.CoversGuest(datacenter.Id, vmId, guest.Guest.Pool))
                throw ApiException.NotFound(F(Messages.Error_Guest_NotFound, vmId, datacenter.Name));
            names.Add(NameOf(guest.Guest));
        }

        names.AddRange(request.Names.Select(n => n.Trim()));

        var gestures = request.Gestures.Distinct(StringComparer.Ordinal).ToList();
        var now = time.GetUtcNow();
        var row = new TokenArmingRequestRow
        {
            TokenId = token.Id,
            TokenName = token.Name,
            OwnerId = token.OwnerId,
            OwnerLogin = token.OwnerLogin,
            OwnerName = token.OwnerName,
            DatacenterId = datacenter.Id,
            DatacenterName = datacenter.Name,
            TargetKind = kind,
            TargetId = kind == TokenArmingTarget.Client ? target!.Value.Code : null,
            TargetName = target?.Name,
            Gestures = TokenArmingRules.Join(gestures),
            VmIds = TokenArmingRules.Join(vmIds),
            VmNames = string.Join(',', names),
            TargetNode = TextRules.NullIfBlank(request.TargetNode),
            Content = request.Content,
            Minutes = TokenArmingRules.GrantMinutes(request.Minutes, maxMinutes),
            IpAddress = user.IpAddress,
            State = TokenArmingState.Pending,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(Math.Max(1, settings.GetInteger(ApiTokenSettings.ArmingRequestMinutes)))
        };
        db.TokenArmingRequests.Add(row);
        await db.SaveChangesAsync(ct);

        var summary = AuditSummary(row);
        row.OperationNumber = await audit.LogAsync(user, AuditActions.TokenArmingRequest, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name,
            Datacenter = datacenter,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_TokenArm_Request), row.TokenName, summary, row.Minutes, row.IpAddress ?? "?", row.Id)
        });
        if (row.OperationNumber is not null)
            await db.SaveChangesAsync(ct);

        // Sent in the background: the agent has its answer right away, even if a channel or a webhook is slow (RaiseAsync never throws).
        var occurrence = new NotificationOccurrence(NotificationCatalog.TokenArming, datacenter.Name, row.Id.ToString(CultureInfo.InvariantCulture), null,
            LocalText.Format(() => Messages.Notif_Engine_TokenArming, row.TokenName, row.TargetName ?? datacenter.Name,
                new LocalText(() => Summary(row, full: false)), row.Minutes),
            Link(row), LinkLabel: new LocalText(() => Messages.Notif_Link_SeeRequest),
            Choices: [Choice(row, true), Choice(row, false)]);
        _ = Task.Run(() => events.RaiseAsync(occurrence), CancellationToken.None);
        if (_Changed.CurrentCount == 0)
            _Changed.Release();
        return await ToDtoAsync(row, datacenter, user, now, await GuestsAsync(datacenter, ct), ct);
    }

    public async Task<TokenArmingRequestDto> GetAsync(string datacenterId, long id, AppUser user, TokenArmingTarget route, CancellationToken ct)
    {
        var datacenter = await DatacenterAsync(datacenterId, ct, route);
        var row = await RowAsync(datacenter, id, route, ct);
        var guests = await GuestsAsync(datacenter, ct);
        // Apart from the token that made it, only those who can decide it see it; for the others, it does not exist (VMs of another pool kept silent).
        if (user.TokenId != row.TokenId && !await DecidesAsync(user, row, datacenter, guests, ct))
            throw ApiException.NotFound(Messages.Error_TokenArming_NotFound);
        var now = time.GetUtcNow();
        if (row.State == TokenArmingState.Pending && now >= row.ExpiresAt)
        {
            await ExpireAsync(row, ct);
            row = await RowAsync(datacenter, id, ct);
        }

        return await ToDtoAsync(row, datacenter, user, now, guests, ct);
    }

    public async Task<TokenArmingRequestDto> DecideAsync(string datacenterId, long id, bool grant, AppUser user, TokenArmingTarget route, CancellationToken ct,
        PasskeyResponseRequest? signature = null)
    {
        if (user.TokenId is not null)
            throw ApiException.Forbidden(Messages.Error_ApiToken_NoArming);
        var datacenter = await DatacenterAsync(datacenterId, ct, route);
        var row = await RowAsync(datacenter, id, route, ct);
        var guests = await GuestsAsync(datacenter, ct);
        // Granting as refusing: only if the arming of whoever answers covers the request (403 refusal without VM name, traced by the
        // refusal audit middleware). An operator of a single pool no longer refuses a request on a VM of another pool.
        if (!await DecidesAsync(user, row, datacenter, guests, ct))
            throw ApiException.Forbidden(Messages.Error_TokenArming_NotDecider);
        var now = time.GetUtcNow();
        if (row.State == TokenArmingState.Pending && now >= row.ExpiresAt)
            await ExpireAsync(row, ct);
        if (grant && Changed(row, guests))
            throw ApiException.Conflict(Messages.Error_TokenArming_Changed);
        // Production armed by passkey: the person signs this request and what it shows, the click alone grants nothing.
        if (grant && PasskeyArmed(datacenter))
        {
            if (row.State != TokenArmingState.Pending || now >= row.ExpiresAt)
                throw ApiException.Conflict(Messages.Error_TokenArming_Closed);
            if (signature is null)
            {
                var challenge = await passkeys.ApprovalChallengeAsync(user, datacenter.Id, row.Id, Summary(row), ct);
                return await ToDtoAsync(row, datacenter, user, now, guests, ct) with { Challenge = challenge };
            }

            await passkeys.CheckApprovalAsync(user, datacenter.Id, row.Id, Summary(row), signature, ct);
        }

        // Duration read again at approval: a maximum lowered in the meantime in Settings applies at once.
        var minutes = TokenArmingRules.GrantMinutes(row.Minutes, settings.GetInteger(ApiTokenSettings.ArmingGrantMinutes));
        DateTimeOffset? until = grant ? now.AddMinutes(minutes) : null;
        var state = grant ? TokenArmingState.Granted : TokenArmingState.Refused;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            // A single answer, even with two simultaneous clicks: only a request still pending and not expired changes.
            var changed = await db.TokenArmingRequests.Where(r => r.Id == row.Id && r.State == TokenArmingState.Pending && r.ExpiresAt > now)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.State, state).SetProperty(r => r.DecidedAt, now).SetProperty(r => r.DecidedBy, user.Email)
                    .SetProperty(r => r.GrantedUntil, until).SetProperty(r => r.Minutes, minutes), ct);
            if (changed == 0)
                throw ApiException.Conflict(Messages.Error_TokenArming_Closed);
        }

        var summary = AuditSummary(row);
        await audit.LogAsync(user, grant ? AuditActions.TokenArmingGrant : AuditActions.TokenArmingRefuse, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext
            {
                EntityName = datacenter.Name,
                Datacenter = datacenter,
                OperationNumber = row.OperationNumber,
                Detail = grant
                    ? AuditDetail.Of(nameof(Messages.AuditText_TokenArm_Granted), row.TokenName, minutes, summary, row.Id)
                    : AuditDetail.Of(nameof(Messages.AuditText_TokenArm_Refused), row.TokenName, summary, row.Id)
            });
        logger.LogInformation("Demande d'armement n° {Request} du jeton {Token} sur {Datacenter} {Decision} par {User}", row.Id, row.TokenName,
            datacenter.Name, grant ? "accordée" : "refusée", user.Email);
        return await ToDtoAsync(await RowAsync(datacenter, id, ct), datacenter, user, now, guests, ct);
    }

    public async Task<TokenArmingRequestDto> DecideByLinkAsync(string datacenterId, long id, bool grant, string link, AppUser user, TokenArmingTarget route,
        CancellationToken ct, PasskeyResponseRequest? signature = null)
    {
        var datacenter = await DatacenterAsync(datacenterId, ct, route);
        var row = await RowAsync(datacenter, id, route, ct);
        if (user.TokenId is null && ArmingLinkRules.Verify(_LinkKey, link, row.Id, datacenter.Id, grant, user.Id, time.GetUtcNow()))
            return await DecideAsync(datacenterId, id, grant, user, route, ct, signature);
        // Link of another person, of another answer, expired or altered: nothing is decided, the refusal is audited under the number of the request.
        await audit.LogAsync(user, grant ? AuditActions.TokenArmingGrant : AuditActions.TokenArmingRefuse, AuditEntityTypes.Datacenter, datacenter.Id,
            new AuditContext { EntityName = datacenter.Name, Datacenter = datacenter, OperationNumber = row.OperationNumber, Detail = AuditDetail.Of(nameof(Messages.AuditText_TokenArm_BadLink), row.TokenName, row.Id) }
                .Failed(Messages.Error_TokenArming_BadLink, TimeSpan.Zero));
        throw ApiException.Forbidden(Messages.Error_TokenArming_BadLink);
    }

    /// <summary>"Allow" or "Refuse" button of the Teams card: the request page, the chosen answer and the signed link for the token owner.</summary>
    private static NotificationChoice Choice(TokenArmingRequestRow row, bool grant) =>
        new(new LocalText(() => grant ? Messages.Notif_Choice_Grant : Messages.Notif_Choice_Refuse),
            Link(row) + (grant ? "?answer=allow&link=" : "?answer=deny&link=")
                      + Uri.EscapeDataString(ArmingLinkRules.Sign(_LinkKey, row.Id, row.DatacenterId, grant, row.OwnerId, row.ExpiresAt)));

    public async Task<string> ClientRequestDatacenterAsync(string code, long id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.TokenArmingRequests.AsNoTracking().Where(r => r.Id == id && r.TargetKind == TokenArmingTarget.Client && r.TargetId == code)
                   .Select(r => r.DatacenterId).FirstOrDefaultAsync(ct)
               ?? throw ApiException.NotFound(Messages.Error_TokenArming_NotFound);
    }

    /// <summary>
    ///     What was asked or approved before this start is over, as the arming of a person, which is in memory: the version that wrote it may not have noted
    ///     which call it was for (<see cref="TokenArmingRequestRow.Content" />), and it would then open every write of its actions.
    /// </summary>
    internal async Task EndLeftOverAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.TokenArmingRequests.Where(r => r.State == TokenArmingState.Granted && r.GrantedUntil > now)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.GrantedUntil, now), ct);
        await db.TokenArmingRequests.Where(r => r.State == TokenArmingState.Pending && r.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ExpiresAt, now), ct);
    }

    public async Task<int> ExpireDueAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        List<TokenArmingRequestRow> due;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            due = await db.TokenArmingRequests.AsNoTracking().Where(r => r.State == TokenArmingState.Pending && r.ExpiresAt <= now).ToListAsync(ct);
        var expired = 0;
        foreach (var row in due)
        {
            // A request that fails (audit, database) never delays the others; it is taken up again on the next pass.
            try
            {
                if (await ExpireAsync(row, ct))
                    expired++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Demande d'armement {Id} : échéance non écrite ({Message}), reprise au passage suivant", row.Id, ex.Message);
            }
        }

        return expired;
    }

    /// <summary>Expiry of the next pending request, null if there is none.</summary>
    internal async Task<DateTimeOffset?> NextExpiryAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.TokenArmingRequests.AsNoTracking().Where(r => r.State == TokenArmingState.Pending)
            .OrderBy(r => r.ExpiresAt).Select(r => (DateTimeOffset?)r.ExpiresAt).FirstOrDefaultAsync(ct);
    }

    /// <summary>Waits for a new request, or the given delay.</summary>
    internal Task WaitForChangeAsync(TimeSpan delay, CancellationToken ct) => _Changed.WaitAsync(delay, ct);

    public void Dispose() => _Changed.Dispose();

    /// <summary>The request lapses (only once: under the same condition as the approval) and the expiry is audited under its number.</summary>
    private async Task<bool> ExpireAsync(TokenArmingRequestRow row, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var changed = await db.TokenArmingRequests.Where(r => r.Id == row.Id && r.State == TokenArmingState.Pending && r.ExpiresAt <= now)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.State, TokenArmingState.Expired).SetProperty(r => r.DecidedAt, now), ct);
            if (changed == 0)
                return false;
        }

        try
        {
            var datacenter = await datacenters.GetAsync(row.DatacenterId, CancellationToken.None);
            await audit.LogAsync(AppUser.System, AuditActions.TokenArmingExpire, AuditEntityTypes.Datacenter, row.DatacenterId, new AuditContext
            {
                EntityName = row.DatacenterName,
                Datacenter = datacenter,
                OperationNumber = row.OperationNumber,
                Detail = AuditDetail.Of(nameof(Messages.AuditText_TokenArm_Expired), row.TokenName, (int)Math.Round((row.ExpiresAt - row.CreatedAt).TotalMinutes), row.Id)
            });
        }
        catch
        {
            // Expiry not audited: the request becomes "pending" again (already expired, it is never granted), expired again and audited
            // on the next pass; the "expired" trace is never lost.
            await using var db = await contexts.CreateDbContextAsync(CancellationToken.None);
            await db.TokenArmingRequests.Where(r => r.Id == row.Id && r.State == TokenArmingState.Expired && r.DecidedAt == now)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.State, TokenArmingState.Pending).SetProperty(r => r.DecidedAt, (DateTimeOffset?)null),
                    CancellationToken.None);
            throw;
        }

        return true;
    }

    /// <summary>Datacenter, or PBS server (same table, distinct identifiers): what the request arms.</summary>
    private async Task<DatacenterRecord> DatacenterAsync(string datacenterId, CancellationToken ct, TokenArmingTarget route = TokenArmingTarget.Datacenter) =>
        await datacenters.GetAsync(datacenterId, ct) ?? await pbsServers.GetAsync(datacenterId, ct)
        ?? throw ApiException.NotFound(F(route == TokenArmingTarget.Pbs ? Messages.Error_Pbs_NotFound : Messages.Error_Datacenter_NotFound, datacenterId));

    /// <summary>
    ///     Target of a PBS or client request: the PBS server is the armed record itself; the client must be on this datacenter. Nothing
    ///     (null) for a datacenter. An unknown client or PBS: 404, as on screen.
    /// </summary>
    private async Task<(string Name, string Code)?> TargetAsync(TokenArmingTarget kind, string? targetId, DatacenterRecord armed, CancellationToken ct) =>
        kind switch
        {
            TokenArmingTarget.Datacenter when armed.Kind != EndpointKind.Pbs => null,
            TokenArmingTarget.Pbs when armed.Kind == EndpointKind.Pbs => (armed.Name, armed.Id),
            TokenArmingTarget.Client when targetId is { Length: > 0 } && await clients.FindAsync(targetId, ct) is { } client
                                          && string.Equals(client.DatacenterId, armed.Id, StringComparison.Ordinal) => (client.Name, client.Code),
            _ => throw ApiException.NotFound(Messages.Error_TokenArming_NotFound)
        };

    private async Task<TokenArmingRequestRow> RowAsync(DatacenterRecord datacenter, long id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.TokenArmingRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.DatacenterId == datacenter.Id, ct)
               ?? throw ApiException.NotFound(Messages.Error_TokenArming_NotFound);
    }

    /// <summary>The request, if it is of the kind of the called routes: a PBS or client request does not exist under those of a datacenter.</summary>
    private async Task<TokenArmingRequestRow> RowAsync(DatacenterRecord datacenter, long id, TokenArmingTarget route, CancellationToken ct) =>
        await RowAsync(datacenter, id, ct) is { } row && row.TargetKind == route ? row : throw ApiException.NotFound(Messages.Error_TokenArming_NotFound);

    /// <summary>
    ///     Can see, grant and refuse: a person (never a token) who can arm in this datacenter, and whose arming covers the
    ///     request (GrantDenied: the "Allow" rule).
    /// </summary>
    private async Task<bool> DecidesAsync(AppUser user, TokenArmingRequestRow row, DatacenterRecord datacenter, IReadOnlyDictionary<int, GuestSummary>? guests,
        CancellationToken ct) =>
        user.TokenId is null
        && user.Roles.Any(role => RolesFor(row.TargetKind).Contains(role, StringComparer.Ordinal))
        && row.TargetKind switch
        {
            // PBS server: "Operate the PBS" on this server, the rule of its "Arm" button.
            TokenArmingTarget.Pbs => access.Scope(Capabilities.PbsOperate).CoversPbs(datacenter.Id),
            // Client: "Operate the clients" on the whole client, the rule of its "Arm" button.
            TokenArmingTarget.Client => await ClientCoveredAsync(row, access.Current?.Grants ?? [], ct),
            _ => access.Scope(Capabilities.Arming).TouchesDatacenter(datacenter.Id) && GrantDenied(row, datacenter, guests) is null
        };

    /// <summary>The client of the request, covered by these permissions to arm it ("Operate the clients" on the whole client).</summary>
    private async Task<bool> ClientCoveredAsync(TokenArmingRequestRow row, IReadOnlyList<AccessGrant> grants, CancellationToken ct) =>
        row.TargetId is { Length: > 0 } code && await clients.FindAsync(code, ct) is { } client
                                              && string.Equals(client.DatacenterId, row.DatacenterId, StringComparison.Ordinal)
                                              && ClientRules.CoversClient(grants, Capabilities.ClientsOperate, client);

    /// <summary>
    ///     Do these permissions cover the request as "Allow" requires (without the roles): arming of the datacenter on each VM, PBS on this
    ///     server, whole client. For the code typed in Claude Code: the permissions of the key's person, without the limit of the key.
    /// </summary>
    internal async Task<bool> CoversAsync(TokenArmingRequestRow row, DatacenterRecord datacenter, IReadOnlyDictionary<int, GuestSummary>? guests,
        IReadOnlyList<AccessGrant> grants, CancellationToken ct) => row.TargetKind switch
    {
        TokenArmingTarget.Pbs => AccessScope.Of(grants, Capabilities.PbsOperate).CoversPbs(datacenter.Id),
        TokenArmingTarget.Client => await ClientCoveredAsync(row, grants, ct),
        _ => GrantDenied(row, datacenter, guests, AccessScope.Of(grants, Capabilities.Arming)) is null
    };

    /// <summary>Roles that arm the target of this request on screen.</summary>
    internal static bool ArmsWith(TokenArmingRequestRow row, IEnumerable<string> roles) =>
        roles.Any(role => RolesFor(row.TargetKind).Contains(role, StringComparer.Ordinal));

    /// <summary>
    ///     Reason that prevents granting (null: approval possible): the Arming function of whoever decides must cover each VM of the request, or
    ///     the whole datacenter for an action without a VM (create, receive). An operator of pool "acme" does not arm a token on a VM of another pool.
    /// </summary>
    private string? GrantDenied(TokenArmingRequestRow row, DatacenterRecord datacenter, IReadOnlyDictionary<int, GuestSummary>? guests) =>
        GrantDenied(row, datacenter, guests, access.Scope(Capabilities.Arming));

    /// <summary>Same rule for a given scope: that of whoever answers, or that of the key's owner (code typed in Claude Code).</summary>
    internal static string? GrantDenied(TokenArmingRequestRow row, DatacenterRecord datacenter, IReadOnlyDictionary<int, GuestSummary>? guests, AccessScope scope)
    {
        var label = FunctionCatalog.Find(Capabilities.Arming)?.Label ?? Capabilities.Arming;
        var ids = TokenArmingRules.SplitIds(row.VmIds);
        string? denied;
        if (ids.Count == 0)
            denied = scope.CoversDatacenter(datacenter.Id)
                ? null
                : F(Messages.Roles_Scope_Datacenter, datacenter.Name);
        else
        {
            // VM absent from the inventory (deleted, unreadable inventory): covered only by an arming of the datacenter or of this VMID.
            var missing = ids.Where(vmId => !scope.CoversGuest(datacenter.Id, vmId, guests?.GetValueOrDefault(vmId)?.Pool))
                .Select(vmId => guests?.GetValueOrDefault(vmId)?.Name ?? vmId.ToString(CultureInfo.InvariantCulture)).ToList();
            denied = missing.Count == 0
                ? null
                : F(missing.Count == 1 ? Messages.Roles_Scope_Guest : Messages.Roles_Scope_Guests,
                    string.Join(", ", missing));
        }

        return denied is null ? null : F(Messages.Roles_Error_FunctionDenied, label, denied);
    }

    /// <summary>VMs of the datacenter by VMID (pool and name); null if the inventory cannot be read.</summary>
    private async Task<IReadOnlyDictionary<int, GuestSummary>?> GuestsAsync(DatacenterRecord datacenter, CancellationToken ct)
    {
        if (datacenter.Kind == EndpointKind.Pbs)
            return null;
        try
        {
            return (await inventory.GetGuestsAsync(datacenter, ct)).GroupBy(g => g.VmId).ToDictionary(g => g.Key, g => g.First());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Demandes d'armement sur {Datacenter} : inventaire illisible", datacenter.Name);
            return null;
        }
    }

    /// <summary>What the audit keeps of a request: the whole content, or its fingerprint alone when it is too long for a line (the request keeps it).</summary>
    private static string AuditSummary(TokenArmingRequestRow row) => Summary(row, row.Content is not { Length: > 2000 });

    /// <summary>What the request asks; its content whole, or by its fingerprint alone (<paramref name="full" /> false: notification on a shared channel).</summary>
    private static string Summary(TokenArmingRequestRow row, bool full = true)
    {
        var sentence = TokenArmingRules.Describe(TokenArmingRules.SplitText(row.Gestures), TokenArmingRules.SplitIds(row.VmIds),
            TokenArmingRules.SplitText(row.VmNames), row.TargetNode);
        return row.Content is { } content
            ? TokenArmingRules.DescribeContent(sentence, content, full, TokenArmingRules.SplitText(row.Gestures).Contains(TokenArmingRules.Command, StringComparer.Ordinal))
            : sentence;
    }

    /// <summary>Request page in the interface (notification link): that of a datacenter, a PBS server or a client.</summary>
    internal static string Link(string datacenterId, long id) => AppLinks.ArmingRequest(datacenterId, id);

    internal static string Link(TokenArmingRequestRow row) => row.TargetKind switch
    {
        TokenArmingTarget.Pbs => AppLinks.PbsArmingRequest(row.DatacenterId, row.Id),
        TokenArmingTarget.Client => AppLinks.ClientArmingRequest(row.TargetId ?? "", row.Id),
        _ => Link(row.DatacenterId, row.Id)
    };

    /// <summary>Same end of life as at its sign-in: shorter for frozen permissions.</summary>
    private bool Live(ApiTokenRow token, DateTimeOffset now) =>
        ApiTokenRules.IsLive(token.OwnerId, token.CreatedAt, token.ExpiresAt, token.RevokedAt, settings.GetInteger(ApiTokenSettings.MaxDaysFrozenRights), now);

    /// <summary>
    ///     Permissions of the token (those of its owner, computed as on each of its calls) for the requested actions, on all VMs of the
    ///     request; none for a revoked or expired token; null if the inventory cannot be read.
    /// </summary>
    private async Task<IReadOnlyList<string>?> TokenRightsAsync(TokenArmingRequestRow row, DatacenterRecord datacenter,
        IReadOnlyDictionary<int, GuestSummary>? guests, DateTimeOffset now, CancellationToken ct)
    {
        ApiTokenRow? token;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            token = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == row.TokenId && t.RevokedAt == null && t.ExpiresAt > now, ct);
        if (token is null || !Live(token, now))
            return [];
        if (guests is null)
            return null;

        // Account of the Permissions page: its permissions come from the database alone, never from the token roles (like WilcoClaimsTransformation).
        var account = token.OwnerId.StartsWith(RightsService.UserPrincipalPrefix, StringComparison.Ordinal);
        var roles = account ? [] : TokenArmingRules.SplitText(token.Roles).Distinct(StringComparer.Ordinal).ToList();
        // Limit of the key included (permissions, object groups): an approval never goes beyond what the key can do.
        var grants = (await resolver.ResolveAsync(new Auth.AccessInputs(token.OwnerId, token.OwnerLogin, roles, TokenArmingRules.SplitText(token.Groups),
            Auth.KeyLimit.Of(token.Scope, token.Perimeter)), ct)).Grants;
        var ids = TokenArmingRules.SplitIds(row.VmIds);
        var client = row.TargetKind == TokenArmingTarget.Client && row.TargetId is { Length: > 0 } code ? await clients.FindAsync(code, ct) : null;
        return
        [
            .. TokenArmingRules.SplitText(row.Gestures).Select(TokenArmingRules.Capability).OfType<string>().Distinct(StringComparer.Ordinal)
                .Where(capability => AccessScope.Of(grants, capability) is var scope
                                     && row.TargetKind switch
                                     {
                                         TokenArmingTarget.Pbs => scope.CoversPbs(datacenter.Id),
                                         TokenArmingTarget.Client => client is not null && ClientRules.CoversClient(grants, capability, client),
                                         _ => ids.Count == 0
                                             ? scope.CoversDatacenter(datacenter.Id)
                                             : ids.All(id => scope.CoversGuest(datacenter.Id, id, guests.GetValueOrDefault(id)?.Pool))
                                     })
                .Select(capability => FunctionCatalog.Find(capability)?.Label ?? capability)
        ];
    }

    private async Task<TokenArmingRequestDto> ToDtoAsync(TokenArmingRequestRow row, DatacenterRecord datacenter, AppUser user, DateTimeOffset now,
        IReadOnlyDictionary<int, GuestSummary>? guests, CancellationToken ct)
    {
        var dto = ToDto(row, datacenter, now, await DecidesAsync(user, row, datacenter, guests, ct)) with { Rights = await TokenRightsAsync(row, datacenter, guests, now, ct) };
        // Mandate: any person in session who can decide the request of a datacenter, like "Allow"; never for an action that opens root.
        var mandate = dto is { CanDecide: true, State: TokenArmingState.Pending, TargetKind: TokenArmingTarget.Datacenter } && user.TokenId is null
                      && !dto.Gestures.All(TokenArmingRules.OpensRoot);
        return dto with { CanGiveMandate = mandate };
    }

    private static TokenArmingRequestDto ToDto(TokenArmingRequestRow row, DatacenterRecord datacenter, DateTimeOffset now, bool canDecide)
    {
        var ids = TokenArmingRules.SplitIds(row.VmIds);
        var names = TokenArmingRules.SplitText(row.VmNames);
        // Approval of a command or of a call already used: ended at that moment.
        var until = row.UsedAt ?? row.GrantedUntil;
        return new TokenArmingRequestDto
        {
            Id = row.Id,
            DatacenterId = datacenter.Id,
            DatacenterName = datacenter.Name,
            Protection = datacenter.Protection,
            TargetKind = row.TargetKind,
            TargetId = row.TargetId,
            TargetName = row.TargetName,
            TokenName = row.TokenName,
            OwnerLogin = row.OwnerLogin,
            OwnerName = row.OwnerName,
            Gestures = TokenArmingRules.SplitText(row.Gestures),
            Objects = [.. ids.Select((id, i) => new TokenArmingObjectDto(id, i < names.Count ? names[i] : id.ToString(CultureInfo.InvariantCulture)))],
            TargetNode = row.TargetNode,
            Summary = Summary(row),
            Minutes = row.Minutes,
            IpAddress = row.IpAddress,
            State = TokenArmingRules.State(row.State, row.ExpiresAt, until, now),
            CreatedAt = row.CreatedAt,
            ExpiresAt = row.ExpiresAt,
            DecidedAt = row.DecidedAt,
            DecidedBy = row.DecidedBy,
            GrantedUntil = until,
            OperationNumber = row.OperationNumber,
            CanDecide = canDecide,
            TokenId = row.TokenId
        };
    }
}

/// <summary>
///     Expiry of the arming requests of tokens: at startup then at the expiry of the next pending request (woken up by each
///     new request), an unanswered request lapses and the expiry is audited. The page and the agent also see it lapse on read.
/// </summary>
internal sealed class TokenArmingExpiry(TokenArmingService service, ISettingsService settings, TimeProvider time, ILogger<TokenArmingExpiry> logger)
    : BackgroundService
{
    // Before the first request is answered.
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await service.EndLeftOverAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                await service.ExpireDueAsync(stoppingToken);
                delay = await service.NextExpiryAsync(stoppingToken) is { } next
                    ? TimeSpan.FromTicks(Math.Max(0, (next - time.GetUtcNow()).Ticks))
                    : Timeout.InfiniteTimeSpan;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Database unavailable (startup, cut): new attempt after the wait delay of a request, or at the next request.
                logger.LogWarning(ex, "Échéance des demandes d'armement des jetons : lecture impossible, nouvel essai plus tard");
                delay = TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ApiTokenSettings.ArmingRequestMinutes)));
            }

            try
            {
                await service.WaitForChangeAsync(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
