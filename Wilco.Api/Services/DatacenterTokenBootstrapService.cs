using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Validation;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Services;

/// <summary>"wilco creates the token" of the "New datacenter" assistant: root account, then user, role, rights and token.</summary>
public interface IDatacenterTokenBootstrap
{
    Task<TokenBootstrapResult> CreateAsync(TokenBootstrapRequest request, AppUser user, CancellationToken ct);
}

/// <summary>
///     Creates with a Proxmox account (root@pam) exactly what the assistant's commands create (<see cref="TokenCommands.PvePlan" />):
///     ticket (<c>POST access/ticket</c>, second factor included), user created if missing, wilco role created, or reused
///     only if it has exactly the privileges of the chosen access (otherwise nothing is written and a free name is offered), ACL, then the token (<c>privsep=0</c>), whose secret is read once. Existing user
///     reused only if it carries the wilco mark (<see cref="TokenCommands.PveUserComment" />), otherwise nothing is written and another
///     user is offered. Token already present: nothing is written, a free name is offered. Invariants: never a password to an unverified certificate ("Do not
///     verify" policy refused here and in the connector); password, code and ticket in memory for the duration of the call, never saved,
///     logged, audited or returned; every request goes through the <see cref="JetonInitialPaths" /> allowlist (connector), targeted at
///     this user and this token. Success and failure audited (no. 2176).
/// </summary>
internal sealed class DatacenterTokenBootstrapService(IProxmoxClientFactory clients, IAuditService audit, EndpointUrlRules urls) : IDatacenterTokenBootstrap
{
    public async Task<TokenBootstrapResult> CreateAsync(TokenBootstrapRequest request, AppUser user, CancellationToken ct)
    {
        var settings = request.Settings;
        var tokenId = settings.TokenId.Trim();
        var account = request.Account.Trim();
        var error = ProxmoxValidator.ApiUrl(settings.ApiUrl, urls.AllowsPlainHttp)
                    ?? ProxmoxValidator.TokenId(tokenId)
                    ?? TokenCommands.PveTokenError(TokenCommands.UserOf(tokenId), TokenCommands.TokenNameOf(tokenId))
                    ?? ProxmoxValidator.TlsFingerprint(settings.TlsFingerprint)
                    ?? ProxmoxValidator.TlsCaCertificate(settings.TlsCaCertificate)
                    ?? TokenBootstrapRules.Error(settings, account, request.Password, request.Otp)
                    ?? TokenBootstrapRules.RoleError(request);
        if (error is not null)
            throw ApiException.Validation(error);
        // The entered root password is never sent to the loopback, a link-local address or metadata.
        await urls.EnsureUrlsAllowedAsync([settings.ApiUrl], ct);

        var stopwatch = Stopwatch.StartNew();
        var context = new AuditContext
        {
            EntityName = string.IsNullOrWhiteSpace(settings.Name) ? settings.ApiUrl : settings.Name,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_TokenBootstrap), tokenId, ProxmoxValidator.NormalizeUrl(settings.ApiUrl), account)
        };
        try
        {
            var result = await RunAsync(request, tokenId, account, ct);
            if (result.Status is TokenBootstrapStatus.NeedOtp or TokenBootstrapStatus.CertificateToCheck)
                return result;
            await audit.LogAsync(user, AuditActions.DatacenterTokenBootstrap, AuditEntityTypes.Datacenter, settings.ApiUrl,
                result.Status == TokenBootstrapStatus.Created
                    ? context with { Duration = stopwatch.Elapsed }
                    : context.Failed(TokenBootstrapRules.Refusal(result), stopwatch.Elapsed));
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await audit.LogAsync(user, AuditActions.DatacenterTokenBootstrap, AuditEntityTypes.Datacenter, settings.ApiUrl, context.Failed(ex.Message, stopwatch.Elapsed));
            throw;
        }
    }

    private async Task<TokenBootstrapResult> RunAsync(TokenBootstrapRequest request, string tokenId, string account, CancellationToken ct)
    {
        var role = request.Role ?? TokenCommands.PveRole;
        var laboRole = request.LaboRole ?? TokenCommands.PveLaboRole;
        var plan = TokenCommands.PvePlan(TokenCommands.UserOf(tokenId), TokenCommands.TokenNameOf(tokenId), request.Access, null, role: role, laboRole: laboRole);
        var target = new JetonInitialCible(plan.UserId, plan.TokenName, plan.Grants.FirstOrDefault(g => g.Role == laboRole)?.Path["/pool/".Length..],
            request.Access, role, laboRole);
        // Main URL only, without a token: the ticket replaces authentication; entered TLS policy (never "Do not verify").
        var connection = ProxmoxConnection.From(request.Settings with { FallbackUrls = [], TokenId = "" }, "", null);
        var capture = new CertificateCapture();
        var login = clients.CreateForTokenBootstrap(connection, target, capture);
        ProxmoxSession? session;
        try
        {
            session = await LoginAsync(login, account, request.Password, request.Otp, ct);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus is null && TokenBootstrapRules.RefusedCertificate(ex.Tls, capture.Fingerprint, capture.PubliclyTrusted, connection))
        {
            // Handshake refused by the TLS policy: the request (and the password) was not sent.
            return new TokenBootstrapResult { Status = TokenBootstrapStatus.CertificateToCheck, TokenId = tokenId, ObservedFingerprint = capture.Fingerprint };
        }

        if (session is null)
            return new TokenBootstrapResult { Status = TokenBootstrapStatus.NeedOtp, TokenId = tokenId };

        var client = clients.CreateForTokenBootstrap(connection with { Session = session }, target);
        var major = TokenBootstrapRules.PveMajor(await client.GetAsync<JsonElement>("version", ct: ct));
        plan = TokenCommands.PvePlan(plan.UserId, plan.TokenName, request.Access, major, role: role, laboRole: laboRole);

        var users = await client.GetAsync<JsonElement>("access/users", new Dictionary<string, string?> { ["full"] = "1" }, ct);
        var existing = TokenBootstrapRules.FindUser(users, plan.UserId);
        if (existing is not null && !TokenCommands.PveUserCreatedByApp(existing.Comment))
        {
            // User belonging to someone else (or from before): its rights would pass to the token (privsep=0). Nothing is written, a free user is offered.
            var freeUser = TokenCommands.FreePveUser(plan.UserId, TokenBootstrapRules.UserIds(users));
            return new TokenBootstrapResult
            {
                Status = TokenBootstrapStatus.UserNotFromApp, TokenId = tokenId,
                SuggestedTokenId = freeUser is null ? null : TokenCommands.PveTokenIdOf(freeUser, plan.TokenName)
            };
        }

        var tokens = existing?.Tokens;
        if (tokens is not null && tokens.Contains(plan.TokenName))
        {
            var free = TokenCommands.FreeTokenName(plan.TokenName, tokens);
            return new TokenBootstrapResult
            {
                Status = TokenBootstrapStatus.TokenExists, TokenId = tokenId,
                SuggestedTokenId = free is null ? null : TokenCommands.PveTokenIdOf(plan.UserId, free)
            };
        }

        if (existing is not null)
        {
            // Token with privsep=0: it inherits everything its user holds. Reused only if it holds nothing (resumption after a failure)
            // or exactly the ACLs of the chosen access, outside any group; otherwise nothing is written, another user is offered.
            if (TokenBootstrapRules.OtherAccess(await client.GetAsync<JsonElement>("access/acl", ct: ct), plan, existing.Groups))
            {
                var freeUser = TokenCommands.FreePveUser(plan.UserId, TokenBootstrapRules.UserIds(users));
                return new TokenBootstrapResult
                {
                    Status = TokenBootstrapStatus.UserOtherAccess, TokenId = tokenId,
                    SuggestedTokenId = freeUser is null ? null : TokenCommands.PveTokenIdOf(freeUser, plan.TokenName)
                };
            }
        }

        // Role of this name with other privileges (extra ones: they would go to the token; missing ones: widening someone else's role): never reused
        // nor modified, nothing is written, a free name is offered. Read before any write.
        var roles = TokenBootstrapRules.Roles(await client.GetAsync<JsonElement>("access/roles", ct: ct));
        if (plan.Grants.FirstOrDefault(g => g.Privileges is { } wanted && roles.TryGetValue(g.Role, out var actual) && !TokenCommands.SamePrivileges(wanted, actual))
            is { } foreign)
        {
            return new TokenBootstrapResult
            {
                Status = TokenBootstrapStatus.RoleNotFromApp, TokenId = tokenId, ConflictingRole = foreign.Role,
                SuggestedRole = TokenCommands.FreeTokenName(foreign.Role, [.. roles.Keys])
            };
        }

        var steps = new List<string>();
        if (tokens is null)
        {
            await client.PostAsync("access/users", [new("userid", plan.UserId), new("comment", TokenCommands.PveUserComment)], ct);
            steps.Add(string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_UserCreated, plan.UserId));
        }
        else
            steps.Add(string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_UserKept, plan.UserId));

        foreach (var grant in plan.Grants)
        {
            if (grant.Privileges is { } privileges)
            {
                if (!roles.ContainsKey(grant.Role))
                {
                    await client.PostAsync("access/roles", [new("roleid", grant.Role), new("privs", privileges)], ct);
                    steps.Add(string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_RoleCreated, grant.Role));
                }
                else
                    steps.Add(string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_RoleKept, grant.Role));
            }

            await client.PutAsync("access/acl", [new("path", grant.Path), new("users", plan.UserId), new("roles", grant.Role), new("propagate", "1")], ct);
            steps.Add(string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_AclSet, grant.Role, grant.Path));
        }

        var created = await client.PostDataAsync<JsonElement>("access/users/" + Uri.EscapeDataString(plan.UserId) + "/token/" + Uri.EscapeDataString(plan.TokenName),
            [new("privsep", "0"), new("comment", AppIdentity.Name)], ct);
        var secret = TokenBootstrapRules.Secret(created) ?? throw ApiException.BadRequest(Messages.TokenBootstrap_NoSecret);
        return new TokenBootstrapResult { Status = TokenBootstrapStatus.Created, TokenId = tokenId, TokenSecret = secret, Steps = steps };
    }

    /// <summary>Account ticket; null if Proxmox asks for the second factor and no code is given. Account or code refused: clear error.</summary>
    private static async Task<ProxmoxSession?> LoginAsync(ProxmoxClient login, string account, string password, string? otp, CancellationToken ct)
    {
        JsonElement first;
        try
        {
            first = await login.PostDataAsync<JsonElement>("access/ticket", [new("username", account), new("password", password)], ct);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 401)
        {
            throw ApiException.Validation(Messages.TokenBootstrap_LoginRefused);
        }

        var session = TokenBootstrapRules.Session(first);
        if (session is null)
            throw ApiException.BadRequest(Messages.TokenBootstrap_LoginRefused);
        if (!TokenBootstrapRules.NeedsTfa(first))
            return session;
        if (string.IsNullOrWhiteSpace(otp))
            return null;
        try
        {
            var second = await login.PostDataAsync<JsonElement>("access/ticket",
                [new("username", account), new("password", "totp:" + otp.Trim()), new("tfa-challenge", session.Ticket)], ct);
            return TokenBootstrapRules.Session(second) is { } full && !TokenBootstrapRules.NeedsTfa(second) ? full : throw ApiException.Validation(Messages.TokenBootstrap_OtpRefused);
        }
        catch (ProxmoxApiException ex) when (ex.ProxmoxStatus == 401)
        {
            throw ApiException.Validation(Messages.TokenBootstrap_OtpRefused);
        }
    }
}

/// <summary>Pure rules of "wilco creates the token" (tested).</summary>
internal static class TokenBootstrapRules
{
    public const int MaxPasswordLength = 256;

    /// <summary>Allowed role names: those of the commands or an offered free name ("Wilco-2"), never just any role.</summary>
    public static string? RoleError(TokenBootstrapRequest request) =>
        TokenCommands.IsAppRole(request.Role ?? TokenCommands.PveRole, TokenCommands.PveRole)
        && TokenCommands.IsAppRole(request.LaboRole ?? TokenCommands.PveLaboRole, TokenCommands.PveLaboRole)
            ? null
            : TokenCommands.RoleNameError;

    /// <summary>Reason for a refusal without writing (audit, no. 2176).</summary>
    public static string Refusal(TokenBootstrapResult result) => result.Status switch
    {
        TokenBootstrapStatus.UserNotFromApp => string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_UserNotFromApp, TokenCommands.UserOf(result.TokenId)),
        TokenBootstrapStatus.RoleNotFromApp => string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_RoleNotFromApp, result.ConflictingRole),
        TokenBootstrapStatus.UserOtherAccess => string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_UserOtherAccess, TokenCommands.UserOf(result.TokenId)),
        _ => string.Format(CultureInfo.CurrentCulture, Messages.TokenBootstrap_TokenExists, result.TokenId)
    };

    /// <summary>Input refused before anything is sent: unverified certificate, malformed account, empty password, malformed code.</summary>
    public static string? Error(DatacenterUpsertRequest settings, string account, string password, string? otp) =>
        !settings.VerifyTls ? Messages.TokenBootstrap_UntrustedTls
        : !AccountPattern(account) ? Messages.TokenBootstrap_Account
        : TokenUserRefused(TokenCommands.UserOf(settings.TokenId.Trim()), account) ? Messages.TokenBootstrap_TokenUser
        : string.IsNullOrEmpty(password) || password.Length > MaxPasswordLength ? Messages.TokenBootstrap_Password
        : otp is { Length: > 0 } code && (code.Trim().Length is < 6 or > 8 || !code.Trim().All(char.IsAsciiDigit)) ? Messages.TokenBootstrap_Otp
        : null;

    /// <summary>
    ///     Token of root or of the account that signs in: refused (<c>privsep=0</c> token = all the rights of its user, whatever
    ///     the chosen access; "Read-only" would give an administrator token).
    /// </summary>
    private static bool TokenUserRefused(string tokenUser, string account) =>
        string.Equals(tokenUser, "root@pam", StringComparison.OrdinalIgnoreCase) || string.Equals(tokenUser, account, StringComparison.OrdinalIgnoreCase);

    private static bool AccountPattern(string account) =>
        account.Length is > 0 and <= 64 && account.Count(c => c == '@') == 1 && account[0] != '@' && account[^1] != '@'
        && account.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '@');

    /// <summary>
    ///     Failure caused by the certificate: a certificate was presented, and the entered policy does not accept it (different pinned
    ///     fingerprint, or standard verification without a recognized authority). A pinned CA that refuses is also a certificate refusal. Only if the
    ///     handshake failed (<paramref name="handshakeFailed" />): a cut after it may have let the password through.
    /// </summary>
    public static bool RefusedCertificate(bool handshakeFailed, string? observed, bool publiclyTrusted, ProxmoxConnection connection) =>
        handshakeFailed && observed is not null
        && (connection.TlsCaCertificate is not null
            || (connection.TlsFingerprint is { } pinned ? !string.Equals(observed, pinned, StringComparison.OrdinalIgnoreCase) : !publiclyTrusted));

    public static ProxmoxSession? Session(JsonElement data) =>
        JsonRead.Str(data, "ticket") is { Length: > 0 } ticket && JsonRead.Str(data, "CSRFPreventionToken") is { Length: > 0 } csrf ? new ProxmoxSession(ticket, csrf) : null;

    public static bool NeedsTfa(JsonElement data) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty("NeedTFA", out var need) && need.ValueKind is JsonValueKind.Number or JsonValueKind.True
        && (need.ValueKind == JsonValueKind.True || need.GetInt32() != 0);

    /// <summary>Major version of PVE ("9.0.10" → 9), null if unreadable.</summary>
    public static int? PveMajor(JsonElement version) =>
        JsonRead.Str(version, "version") is { } text && int.TryParse(text.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;

    /// <summary>User read in <c>access/users?full=1</c>: its comment, the names of its tokens and its groups.</summary>
    public sealed record ExistingUser(string? Comment, IReadOnlyCollection<string> Tokens, IReadOnlyCollection<string> Groups);

    /// <summary>The user (<c>access/users?full=1</c>), null if it does not exist.</summary>
    public static ExistingUser? FindUser(JsonElement users, string userId)
    {
        if (users.ValueKind != JsonValueKind.Array)
            return null;
        foreach (var item in users.EnumerateArray())
        {
            if (JsonRead.Str(item, "userid") != userId)
                continue;
            IReadOnlyCollection<string> tokens = item.TryGetProperty("tokens", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(t => JsonRead.Str(t, "tokenid") ?? "").Where(t => t.Length > 0).ToHashSet(StringComparer.Ordinal)
                : [];
            // Groups: "a,b" string or array depending on the Proxmox version.
            IReadOnlyCollection<string> groups = !item.TryGetProperty("groups", out var g) ? []
                : g.ValueKind == JsonValueKind.Array ? [.. g.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "").Where(x => x.Length > 0)]
                : g.ValueKind == JsonValueKind.String ? (g.GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [];
            return new ExistingUser(JsonRead.Str(item, "comment"), tokens, groups);
        }

        return null;
    }

    /// <summary>
    ///     The user holds rights other than the chosen access (<c>access/acl</c>): member of a group, or ACLs (path, role) that are not
    ///     exactly those of the plan. No ACL: reused (resumption after a failure). Unreadable ACLs: never reused blindly.
    /// </summary>
    public static bool OtherAccess(JsonElement acl, PveTokenPlan plan, IReadOnlyCollection<string> groups)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(groups);
        if (groups.Count > 0 || acl.ValueKind != JsonValueKind.Array)
            return true;
        var held = acl.EnumerateArray().Where(e => JsonRead.Str(e, "type") == "user" && JsonRead.Str(e, "ugid") == plan.UserId)
            .Select(e => (JsonRead.Str(e, "path") ?? "", JsonRead.Str(e, "roleid") ?? "")).ToHashSet();
        return held.Count > 0 && !held.SetEquals(plan.Grants.Select(g => (g.Path, g.Role)));
    }

    /// <summary>Identifiers of all users (to offer a free name).</summary>
    public static IReadOnlyCollection<string> UserIds(JsonElement users) =>
        users.ValueKind != JsonValueKind.Array
            ? []
            : users.EnumerateArray().Select(u => JsonRead.Str(u, "userid") ?? "").Where(u => u.Length > 0).ToHashSet(StringComparer.Ordinal);

    /// <summary>Roles and their privileges (<c>access/roles</c>).</summary>
    public static IReadOnlyDictionary<string, string> Roles(JsonElement roles) =>
        roles.ValueKind != JsonValueKind.Array
            ? new Dictionary<string, string>()
            : roles.EnumerateArray().Where(r => JsonRead.Str(r, "roleid") is { Length: > 0 })
                .GroupBy(r => JsonRead.Str(r, "roleid")!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => JsonRead.Str(g.First(), "privs") ?? "", StringComparer.Ordinal);

    public static string? Secret(JsonElement created) => JsonRead.Str(created, "value") is { Length: > 0 } secret ? secret : null;
}
