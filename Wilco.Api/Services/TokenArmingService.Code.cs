using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;

namespace Wilco.Api.Services;

/// <summary>
///     Arming of an MCP key by a code typed in Claude Code: only the person owning the key gives it, and only if
///     their own arming covers the request (the "Allow" rule for them, without the limit of the key); the approval is that of "Allow"
///     (this key, these actions, these targets, the set duration), audited under the number of the request. Never the code in the audit. Never on
///     a production armed by passkey: there the person signs the request on its page.
/// </summary>
internal sealed partial class TokenArmingService
{
    /// <summary>
    ///     Pending request of this key that a code can grant: the key's person can arm (roles) and their Arming function, computed
    ///     without the limit of the key, covers each target of the request, whose VMs are still the same; null otherwise and on a production armed by
    ///     passkey (the link alone then applies).
    /// </summary>
    internal async Task<TokenArmingRequestDto?> CodeRequestAsync(long id, AppUser user, CancellationToken ct)
    {
        if (user.TokenId is not { } tokenId)
            return null;
        var now = time.GetUtcNow();
        TokenArmingRequestRow? row;
        ApiTokenRow? token;
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            row = await db.TokenArmingRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id && r.TokenId == tokenId, ct);
            token = await db.ApiTokens.AsNoTracking().FirstOrDefaultAsync(t => t.Id == tokenId && t.RevokedAt == null && t.ExpiresAt > now, ct);
        }

        if (row is not { State: TokenArmingState.Pending } || row.ExpiresAt <= now || token is null || !Live(token, now) || !ArmsWith(row, user.Roles))
            return null;
        var datacenter = await DatacenterAsync(row.DatacenterId, ct);
        if (PasskeyArmed(datacenter))
            return null;
        var account = token.OwnerId.StartsWith(RightsService.UserPrincipalPrefix, StringComparison.Ordinal);
        var roles = account ? [] : TokenArmingRules.SplitText(token.Roles).Distinct(StringComparer.Ordinal).ToList();
        var grants = (await resolver.ResolveAsync(new AccessInputs(token.OwnerId, token.OwnerLogin, roles, TokenArmingRules.SplitText(token.Groups)), ct)).Grants;
        var guests = await GuestsAsync(datacenter, ct);
        return !Changed(row, guests) && await CoversAsync(row, datacenter, guests, grants, ct) ? ToDto(row, datacenter, now, false) : null;
    }

    /// <summary>Right code: the request is granted as by "Allow" (a single answer), audited "by code in Claude Code".</summary>
    internal async Task<bool> GrantByCodeAsync(long id, AppUser user, CancellationToken ct)
    {
        if (await CodeRequestAsync(id, user, ct) is not { } request)
            return false;
        var datacenter = await DatacenterAsync(request.DatacenterId, ct);
        var row = await RowAsync(datacenter, id, ct);
        var now = time.GetUtcNow();
        var minutes = TokenArmingRules.GrantMinutes(row.Minutes, settings.GetInteger(ApiTokenSettings.ArmingGrantMinutes));
        DateTimeOffset? until = now.AddMinutes(minutes);
        await using (var db = await contexts.CreateDbContextAsync(ct))
        {
            var changed = await db.TokenArmingRequests.Where(r => r.Id == row.Id && r.State == TokenArmingState.Pending && r.ExpiresAt > now)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.State, TokenArmingState.Granted).SetProperty(r => r.DecidedAt, now)
                    .SetProperty(r => r.DecidedBy, user.Email).SetProperty(r => r.GrantedUntil, until).SetProperty(r => r.Minutes, minutes), ct);
            if (changed == 0)
                return false;
        }

        // Approval written: the audit follows it even if the call is cancelled in the meantime.
        await audit.LogAsync(user, AuditActions.TokenArmingGrant, AuditEntityTypes.Datacenter, datacenter.Id, new AuditContext
        {
            EntityName = datacenter.Name,
            Datacenter = datacenter,
            OperationNumber = row.OperationNumber,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_TokenArm_GrantedByCode), row.TokenName, minutes, Summary(row), row.Id)
        });
        logger.LogInformation("Demande d'armement n° {Request} de la clé {Token} sur {Datacenter} accordée par code dans le client MCP", row.Id, row.TokenName,
            datacenter.Name);
        return true;
    }

    /// <summary>Wrong code (attempts left) or too many wrong codes: nothing is granted, the refusal is audited under the number of the request, never the code.</summary>
    internal async Task CodeRefusedAsync(long id, AppUser user, int left, CancellationToken ct)
    {
        TokenArmingRequestRow? row;
        await using (var db = await contexts.CreateDbContextAsync(ct))
            row = await db.TokenArmingRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (row is null)
            return;
        var datacenter = await datacenters.GetAsync(row.DatacenterId, ct) ?? await pbsServers.GetAsync(row.DatacenterId, ct);
        var reason = left > 0 ? Messages.Mcp_ArmingCode_Wrong : Messages.Mcp_ArmingCode_TooMany;
        await audit.LogAsync(user, AuditActions.TokenArmingGrant, AuditEntityTypes.Datacenter, row.DatacenterId, new AuditContext
            {
                EntityName = row.DatacenterName,
                Datacenter = datacenter,
                OperationNumber = row.OperationNumber,
                Detail = left > 0
                    ? AuditDetail.Of(nameof(Messages.AuditText_TokenArm_BadCode), row.TokenName, left, row.Id)
                    : AuditDetail.Of(nameof(Messages.AuditText_TokenArm_CodeTooMany), row.TokenName, row.Id)
            }
            .Failed(string.Format(System.Globalization.CultureInfo.CurrentCulture, reason, left), TimeSpan.Zero));
    }
}
