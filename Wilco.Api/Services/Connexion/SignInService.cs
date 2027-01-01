using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using static Entities.Localization.Text;

namespace Wilco.Api.Services.Connexion;

/// <summary>
///     Sign-in through an OpenID provider (authorization code, PKCE, exchanged here: the secret never leaves the API) and through the directory;
///     tests of the assistant and of "Set up Active Directory". The recognized person is registered (Permissions page) with their groups.
/// </summary>
public interface ISignInService
{
    Task<SsoStartDto> StartAsync(SsoStartRequest request, CancellationToken ct);

    /// <summary>Return from the provider: person recognized, or refusal (401) / provider unreachable (503).</summary>
    Task<ExternalSignInDto> CompleteAsync(SsoCompleteRequest request, string? ip, CancellationToken ct);

    /// <summary>
    ///     Directory account: person recognized, null if refused; directory unreachable: 503. A name carried by a local account, active or not, is
    ///     refused without asking the directory: the password of a local account never leaves the server.
    /// </summary>
    Task<ExternalSignInDto?> DirectoryLoginAsync(DirectoryLoginRequest request, CancellationToken ct);

    Task<SignInTestResultDto> TestProviderAsync(SignInProviderTestRequest request, AppUser user, CancellationToken ct);
    Task<DirectoryTestResultDto> TestDirectoryAsync(DirectorySettingsRequest request, AppUser user, CancellationToken ct);
}

internal sealed class SignInService(
    ISignInSecrets secrets,
    OidcClient oidc,
    GraphClient graph,
    IDirectoryClient directory,
    ExternalPeopleService people,
    IAuditService audit,
    ISettingsService settings,
    IMemoryCache cache,
    IDbContextFactory<WilcoDbContext> contexts,
    IOptions<AuthenticationModeOptions> authentication,
    ILogger<SignInService> logger,
    Wilco.Api.Services.EndpointUrlRules urls,
    IProxmoxIdentityTrigger? identities = null,
    Wilco.Api.Services.PublicAddress.IPublicAddress? publicAddress = null) : ISignInService
{
    private sealed record Pending(string ProviderId, string Nonce, string Verifier, string RedirectUri)
    {
        private int _Taken;

        /// <summary>True only the first time, even for two returns that arrive together.</summary>
        public bool Take() => Interlocked.Exchange(ref _Taken, 1) == 0;
    }

    public async Task<SsoStartDto> StartAsync(SsoStartRequest request, CancellationToken ct)
    {
        var provider = await secrets.ProviderAsync(request.ProviderId, ct) ?? throw ApiException.NotFound(Messages.Connexion_Error_ProviderNotFound);
        // The provider receives the address registered there (the old one for an old installation), on the public address if there is one
        // (the one registered at Microsoft); coming from another host, the browser is first redirected there (state cookies on the right host).
        var (relancer, demandee) = RegleConnexionEntra.RetourEnvoye(request.RedirectUri, publicAddress?.Url, request.Restarted);
        if (relancer is not null)
            return new SsoStartDto("", "", SignInRules.StoredReturnPath(provider.ReturnPath), relancer);
        if (SignInRules.RedirectFor(demandee, provider.ReturnPath) is not { } redirectUri)
            throw ApiException.Validation(Messages.Connexion_Error_RedirectUri);
        var configuration = await DiscoverOrFailAsync(provider, ct);

        var state = Random(32);
        var pending = new Pending(provider.Id, Random(24), Random(48), redirectUri);
        cache.Set(StateKey(state), pending, TimeSpan.FromMinutes(Math.Max(1, settings.GetInteger(ConnexionSettings.PendingSignInMinutes))));
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(pending.Verifier)));
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = provider.ClientId,
            ["redirect_uri"] = redirectUri,
            ["scope"] = provider.Scopes,
            ["state"] = state,
            ["nonce"] = pending.Nonce,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
            ["response_mode"] = "query"
        };
        if (provider.Kind is SignInProviderKind.Entra or SignInProviderKind.Google)
            query["prompt"] = "select_account";
        var separator = configuration.AuthorizationEndpoint.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var url = configuration.AuthorizationEndpoint + separator + string.Join('&', query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
        return new SsoStartDto(url, state, SignInRules.StoredReturnPath(provider.ReturnPath));
    }

    public async Task<ExternalSignInDto> CompleteAsync(SsoCompleteRequest request, string? ip, CancellationToken ct)
    {
        var key = StateKey(request.State);
        // Single use: a replayed return (same code, same state) does not get through.
        if (!cache.TryGetValue(key, out Pending? pending) || pending is null || string.IsNullOrEmpty(request.Code) || !pending.Take())
            throw ApiException.Unauthorized(Messages.Connexion_Error_Expired);
        cache.Remove(key);
        var provider = await secrets.ProviderAsync(pending.ProviderId, ct) ?? throw ApiException.Unauthorized(Messages.Connexion_Error_ProviderNotFound);
        var configuration = await DiscoverOrFailAsync(provider, ct);

        IReadOnlyList<Claim> claims;
        OidcTokens tokens;
        try
        {
            tokens = await oidc.RedeemCodeAsync(provider, configuration, request.Code, pending.RedirectUri, pending.Verifier, ct);
            claims = await oidc.ValidateWithRefreshAsync(provider, configuration, tokens.IdToken ?? throw new SecurityTokenValidationException("pas de jeton d'identité"),
                pending.Nonce, ct);
        }
        catch (OidcTokenException ex)
        {
            logger.LogWarning("Connexion par {Provider} refusée au point token : {Error} {Code}", provider.Id, ex.Error, SignInRules.EntraErrorCode(ex.Description));
            await AuditAsync(new AppUser("oidc:" + provider.Id, provider.SourceLabel, [], ip, null), provider.SourceLabel, false, AuditDetail.Of(nameof(Messages.AuditText_SignIn_Refused), provider.SourceLabel, ex.Error));
            throw ApiException.Unauthorized(Messages.Connexion_Error_Refused);
        }
        catch (SecurityTokenException ex)
        {
            logger.LogWarning("Jeton d'identité de {Provider} refusé : {Error}", provider.Id, ex.Message);
            throw ApiException.Unauthorized(Messages.Connexion_Error_Refused);
        }
        catch (OidcUnavailableException)
        {
            throw ApiException.Unavailable(string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Error_Unavailable, provider.SourceLabel));
        }

        var identity = await IdentityAsync(provider, configuration, claims, tokens, ip, ct);
        await secrets.RecordProviderSignInAsync(provider.Id, ct);
        var first = await people.RecordAsync(identity, ct);
        if (first)
            await people.NotifyIfPendingAsync(identity, ct);
        identities?.TriggerIfStale(identity.Login, identity.PrincipalId);
        await AuditAsync(new AppUser(identity.PrincipalId, identity.Login, [], ip, null), identity.Login, true,
            AuditDetail.Of(nameof(Messages.AuditText_SignIn_Succeeded), provider.SourceLabel)
            + (ip is null ? null : AuditDetail.Of(nameof(Messages.AuditText_SignIn_From), ip))
            + (first ? AuditDetail.Of(nameof(Messages.AuditText_SignIn_First)) : null));
        return ToDto(identity, first);
    }

    public async Task<ExternalSignInDto?> DirectoryLoginAsync(DirectoryLoginRequest request, CancellationToken ct)
    {
        var config = await secrets.DirectoryAsync(ct);
        if (config is null || await IsLocalNameAsync(request.Login, ct))
            return null;
        DirectoryPerson? person;
        try
        {
            person = await directory.AuthenticateAsync(config, request.Login, request.Password, ct);
        }
        catch (DirectoryUnavailableException ex)
        {
            logger.LogWarning("Annuaire injoignable pour une connexion : {Error}", ex.Message);
            throw ApiException.Unavailable(ex.Message);
        }

        if (person is null)
            return null;
        var identity = new ExternalIdentity(person.PrincipalId, SignInRules.DirectorySource, SignInRules.SourceLabel(null, null), person.Login, person.DisplayName,
            person.Email, person.Groups);
        var first = await people.RecordAsync(identity, ct);
        if (first)
            await people.NotifyIfPendingAsync(identity, ct);
        identities?.TriggerIfStale(identity.Login, identity.PrincipalId);
        return ToDto(identity, first);
    }

    public async Task<SignInTestResultDto> TestProviderAsync(SignInProviderTestRequest request, AppUser user, CancellationToken ct)
    {
        var provider = await secrets.DraftAsync(request.ProviderId, request.Provider, ct);
        var result = await RunTestAsync(provider, ct);
        await secrets.RecordProviderTestAsync(provider, request.ProviderId, result.Ok, result.GraphGranted, ct);
        await audit.LogAsync(user, AuditActions.SignInTest, AuditEntityTypes.Setting, request.ProviderId ?? "nouveau", new AuditContext
        {
            EntityName = provider.ButtonName, Success = result.Ok,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_SignIn_ProviderTest), provider.Kind, provider.ButtonName,
                AuditDetail.Join(AuditDetail.Of(nameof(Messages.Words_Semicolon)),
                    result.Checks.Select(c => AuditDetail.Of(c.Ok ? nameof(Messages.AuditText_SignIn_CheckOk) : nameof(Messages.AuditText_SignIn_CheckNo), c.Label))))
        });
        return result;
    }

    public async Task<DirectoryTestResultDto> TestDirectoryAsync(DirectorySettingsRequest request, AppUser user, CancellationToken ct)
    {
        var config = await secrets.DirectoryDraftAsync(request, ct);
        // The entered read account is never sent to the loopback, a link-local address or metadata.
        foreach (var server in config.Servers)
            await urls.EnsureHostAllowedAsync(server.Host, ct);
        if (CaCertificatePem.Normalize(request.TrustCertificatePem) is { } extra)
            config = config with { TrustedCertificates = string.Join('\n', config.TrustedCertificates ?? "", extra) };
        var result = await directory.TestAsync(config, ct);
        await secrets.RecordDirectoryTestAsync(result.Ok, result.PeopleCount, result.GroupCount, ct);
        await audit.LogAsync(user, AuditActions.SignInTest, AuditEntityTypes.Setting, SignInRules.DirectorySource, new AuditContext
        {
            EntityName = request.Server, Success = result.Ok, Detail = AuditDetail.Of(nameof(Messages.AuditText_SignIn_DirectoryTest), request.Server, result.Message)
        });
        return result;
    }

    // ------------------------------------------------------------------------------------------- Outils

    /// <summary>Name of a local account (active or disabled) or of an account of the server configuration, whatever the form typed.</summary>
    private async Task<bool> IsLocalNameAsync(string login, CancellationToken ct)
    {
        var name = SignInRules.LocalNameOf(login);
        if (AccountRules.ParseReservedLogins(authentication.Value.ReservedLogins).Contains(name))
            return true;
        await using var db = await contexts.CreateDbContextAsync(ct);
        // Compared here: a local login may itself have an accent, an "@"… Few local accounts, and only at a directory sign-in.
        return (await db.Users.AsNoTracking().Select(u => u.Login).ToListAsync(ct)).Any(l => SignInRules.LocalNameOf(l) == name);
    }

    /// <summary>
    ///     Is the expected redirect address (public address) registered on the application? Probe of the Microsoft authorization page, without
    ///     session or token; null without a public address or if Microsoft is unreachable (the test does not depend on it).
    /// </summary>
    private async Task<(SignInCheckDto Check, string? Summary)?> RedirectCheckAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, CancellationToken ct)
    {
        if (RegleConnexionEntra.AdressesRetour(publicAddress?.Url) is not [_, ..] attendues || string.IsNullOrEmpty(configuration.AuthorizationEndpoint))
            return null;
        var attendue = attendues[0][..^SignInRules.ReturnPath.Length] + SignInRules.StoredReturnPath(provider.ReturnPath);
        EntraPage page;
        try
        {
            page = await graph.PageAsync(RegleConnexionEntra.AdresseSonde(configuration.AuthorizationEndpoint, provider.ClientId, attendue), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or OidcUnavailableException)
        {
            logger.LogWarning("Sonde de l'adresse de retour de {Provider} injoignable : {Error}", provider.Id, ex.Message);
            return null;
        }

        return RegleConnexionEntra.LireSonde(page.Statut, page.Destination, page.Texte, attendue) switch
        {
            SondeRetour.Inscrite => (new SignInCheckDto(Messages.Connexion_Test_Redirect, true, F(Messages.Connexion_Test_RedirectOk, attendue)), null),
            SondeRetour.NonInscrite => (new SignInCheckDto(Messages.Connexion_Test_Redirect, false, F(Messages.Connexion_Test_RedirectMissing, attendue)),
                F(Messages.Connexion_Test_RedirectMissingSummary, attendue)),
            _ => (new SignInCheckDto(Messages.Connexion_Test_Redirect, true, Messages.Connexion_Test_RedirectUnknown, true), null),
        };
    }

    private async Task<SignInTestResultDto> RunTestAsync(OidcProvider provider, CancellationToken ct)
    {
        var entra = provider.Kind == SignInProviderKind.Entra;
        var checks = new List<SignInCheckDto>();
        OpenIdConnectConfiguration configuration;
        try
        {
            configuration = await oidc.DiscoverAsync(provider.Authority, ct);
            checks.Add(new SignInCheckDto(entra ? Messages.Connexion_Test_Tenant : Messages.Connexion_Test_Issuer, true,
                string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Test_Found, entra ? provider.Tenant : provider.Authority)));
        }
        catch (OidcUnavailableException)
        {
            checks.Add(new SignInCheckDto(entra ? Messages.Connexion_Test_Tenant : Messages.Connexion_Test_Issuer, false, Messages.Connexion_Test_NotFound));
            return new SignInTestResultDto
            {
                Summary = entra ? Messages.Connexion_Test_TenantMissing : Messages.Connexion_Test_IssuerMissing, Checks = checks, AddressMissing = true
            };
        }

        string? summary = null;
        var secretOk = false;
        try
        {
            await oidc.ClientTokenAsync(provider, configuration, entra ? "https://graph.microsoft.com/.default" : "openid", ct);
            secretOk = true;
            checks.Add(new SignInCheckDto(Messages.Connexion_Test_Secret, true, Messages.Connexion_Test_SecretAccepted));
        }
        catch (OidcTokenException ex) when (SignInRules.SecretSeenAtSignIn(ex.Error, ex.Description, ex.Status == System.Net.HttpStatusCode.Unauthorized))
        {
            // The provider does not allow the application token: the secret is only verified at the first sign-in.
            secretOk = true;
            checks.Add(new SignInCheckDto(Messages.Connexion_Test_Secret, true, Messages.Connexion_Test_SecretAtLogin, true));
        }
        catch (OidcTokenException ex)
        {
            var code = SignInRules.EntraErrorCode(ex.Description);
            var unknownApp = code is "AADSTS700016";
            checks.Add(new SignInCheckDto(Messages.Connexion_Test_Secret, false,
                (unknownApp ? Messages.Connexion_Test_AppUnknown : string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Test_SecretRefused, provider.SourceLabel))
                + (code is null ? "" : " " + code)));
            summary = unknownApp ? Messages.Connexion_Test_AppUnknownSummary : entra ? Messages.Connexion_Test_SecretRefusedEntra : Messages.Connexion_Test_SecretRefusedOther;
        }
        catch (OidcUnavailableException)
        {
            checks.Add(new SignInCheckDto(Messages.Connexion_Test_Secret, false, Messages.Connexion_Test_TokenUnreachable));
            summary = Messages.Connexion_Test_TokenUnreachable;
        }

        if (entra && await RedirectCheckAsync(provider, configuration, ct) is { } redirect)
        {
            checks.Add(redirect.Check);
            summary ??= redirect.Summary;
        }

        var graphGranted = false;
        if (entra && secretOk)
        {
            int? groups = null;
            try
            {
                graphGranted = await graph.CanReadUsersAsync(provider, configuration, ct);
                groups = await graph.GroupCountAsync(provider, configuration, ct);
            }
            catch (Exception ex) when (ex is OidcTokenException or OidcUnavailableException or HttpRequestException)
            {
                logger.LogWarning("Microsoft Graph illisible pendant le test de {Provider} : {Error}", provider.Id, ex.Message);
            }

            checks.Add(new SignInCheckDto(Messages.Connexion_Test_Groups, groups is not null,
                groups is { } count ? string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Test_GroupsRead, count) : Messages.Connexion_Test_GroupsNotRead, groups is null));
            checks.Add(new SignInCheckDto(Messages.Connexion_Test_Graph, graphGranted, graphGranted ? Messages.Connexion_Test_GraphGranted : Messages.Connexion_Test_GraphMissing,
                !graphGranted));
        }
        else if (secretOk)
            checks.Add(new SignInCheckDto(Messages.Connexion_Test_Groups, true, Messages.Connexion_Test_GroupsAtLogin, true));

        var ok = checks.All(c => c.Ok || c.Warning);
        return new SignInTestResultDto
        {
            Ok = ok,
            Summary = ok ? string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Test_Works, provider.SourceLabel, provider.ButtonName) : summary ?? Messages.Connexion_Test_Failed,
            Checks = checks,
            GraphGranted = graphGranted,
            GraphConsentUrl = entra && !graphGranted
                ? SignInRules.GraphConsentUrl(provider.ClientId)
                : null
        };
    }

    /// <summary>Who the person is: identifier, name, address, groups (identity token, otherwise access token, otherwise userinfo; Graph for Entra ID).</summary>
    private async Task<ExternalIdentity> IdentityAsync(OidcProvider provider, OpenIdConnectConfiguration configuration, IReadOnlyList<Claim> claims,
        OidcTokens tokens, string? ip, CancellationToken ct)
    {
        string? Claim(params string[] types) => types.Select(t => claims.FirstOrDefault(c => c.Type == t)?.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var subject = Claim("sub") ?? throw ApiException.Unauthorized(Messages.Connexion_Error_Refused);
        var objectId = Claim("oid");
        var email = Claim("email");
        var login = Claim("preferred_username", "email", "upn", "unique_name") ?? subject;
        var name = Claim("name") ?? login;
        var principal = SignInRules.OpenIdPrincipal(provider.Kind, provider.Id, subject, objectId);

        var groups = new List<(string Key, string Name)>();
        // More than ~200 groups: the token carries a marker instead of the list, Graph gives it (kept in memory per person).
        var overage = provider.Kind == SignInProviderKind.Entra && GroupOverage.IsOverage(claims);
        if (provider.Kind == SignInProviderKind.Entra && objectId is not null)
        {
            // Graph granted: group names (nested ones included), even beyond 200 groups (token without the list).
            try
            {
                var read = overage ? await graph.UserGroupsCachedAsync(provider, objectId, ct) : await graph.UserGroupsAsync(provider, objectId, ct);
                groups.AddRange(read.Select(g => (SignInRules.GroupKey(provider.Kind, provider.Id, g.Id), g.Name)));
            }
            catch (Exception ex) when (ex is GraphPermissionException or OidcTokenException or OidcUnavailableException or HttpRequestException or System.Text.Json.JsonException
                                           || ex is OperationCanceledException && !ct.IsCancellationRequested)
            {
                if (overage)
                    logger.LogWarning("Jeton de {Principal} en dépassement de groupes et lecture Graph impossible ({Error}) : aucun droit venant des groupes", principal, ex.Message);
                else
                    logger.LogInformation("Groupes de {Principal} lus dans le jeton (Graph : {Error})", principal, ex.Message);
            }
        }

        if (overage && groups.Count == 0)
        {
            // Never more rights: without reading Graph, the person has no right coming from a group.
            await AuditAsync(new AppUser(principal, login, [], ip, null), login, false, AuditDetail.Of(nameof(Messages.AuditText_SignIn_GroupsUnread), provider.SourceLabel));
        }
        else if (groups.Count == 0 && provider.GroupsClaim is { } claim)
        {
            var values = claims.Where(c => c.Type == claim).Select(c => c.Value).ToList();
            if (values.Count == 0)
                values = OidcClient.ReadUnverified(tokens.AccessToken).Where(c => c.Type == claim).Select(c => c.Value).ToList();
            if (values.Count == 0)
                values = (await oidc.UserInfoAsync(configuration, tokens.AccessToken, ct)).Where(c => c.Type == claim).Select(c => c.Value).ToList();
            groups.AddRange(values.Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => (SignInRules.GroupKey(provider.Kind, provider.Id, v), SignInRules.GroupName(v))));
        }

        return new ExternalIdentity(principal, provider.Id, provider.SourceLabel, login, name, email, groups);
    }

    private async Task<OpenIdConnectConfiguration> DiscoverOrFailAsync(OidcProvider provider, CancellationToken ct)
    {
        try
        {
            return await oidc.DiscoverAsync(provider.Authority, ct);
        }
        catch (OidcUnavailableException)
        {
            throw ApiException.Unavailable(string.Format(CultureInfo.CurrentCulture, Messages.Connexion_Error_Unavailable, provider.SourceLabel));
        }
    }

    private Task AuditAsync(AppUser who, string name, bool success, AuditDetail details) =>
        audit.LogAsync(who, AuditActions.LocalLogin, AuditEntityTypes.User, who.Id, new AuditContext { EntityName = name, Success = success, Detail = details });

    private static ExternalSignInDto ToDto(ExternalIdentity identity, bool first) => new()
    {
        PrincipalId = identity.PrincipalId,
        Login = identity.Login,
        DisplayName = identity.DisplayName,
        Email = identity.Email,
        Source = identity.Source,
        SourceLabel = identity.SourceLabel,
        GroupNames = identity.Groups.Select(g => g.Name).ToList(),
        FirstLogin = first
    };

    private static string StateKey(string state) => "sso-state:" + state;

    private static string Random(int bytes) => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(bytes));
}
