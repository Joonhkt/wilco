using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Wilco.Components;

namespace Wilco.Services.Auth;

/// <summary>
///     Local mode, sign-in through an OpenID provider: the button sends the browser to the provider (address given by
///     the API, which keeps the secret, the state, the nonce and the PKCE), the return is handed to the API, which recognizes the person. The
///     state is also tied
///     to the browser by an encrypted cookie (Data Protection): a return opened in another browser is refused. A person without rights
///     lands on the "waiting for rights" page, which reloads by itself.
/// </summary>
internal static class SsoAuthentication
{
    public const string StartPrefix = "/signin/with/";
    public const string PendingPath = "/signin/pending";

    // Old addresses (previous versions): permanent redirects for one version (bookmarks, copied links).
    private const string LegacyStartPrefix = "/connexion/avec/";
    private const string LegacyPendingPath = "/connexion/en-attente";
    private const string StateCookie = "wilco.sso";

    // Start already redirected to the public address (never a loop if the proxy does not forward the host).
    private const string RestartedParameter = "public";

    /// <summary>Names of the groups seen at sign-in ("waiting for rights" page), separated by a tab character.</summary>
    internal const string GroupsClaim = Entities.Constants.Product.Id + ":groups";

    public static void MapSsoAuthentication(this WebApplication app)
    {
        app.MapGet(StartPrefix + "{providerId}", async (HttpContext context, string providerId, [FromQuery] string? returnUrl, LocalAccountClient accounts,
            IDataProtectionProvider protection) =>
        {
            var redirectUri = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}{SignInRules.ReturnPath}";
            var restarted = context.Request.Query.ContainsKey(RestartedParameter);
            var start = await accounts.StartSsoAsync(providerId, redirectUri, context.RequestAborted, restarted);
            if (start is null)
                return Results.Redirect($"{LocalAuthentication.LoginPath}?error=unavailable");
            // Came from another host than the public address (the one registered with the provider): same start on the public address, once.
            if (start.RestartOn is { } root)
                return Results.Redirect(root.TrimEnd('/') + context.Request.PathBase + StartPrefix + Uri.EscapeDataString(providerId)
                                        + context.Request.QueryString.Add(RestartedParameter, "1"));

            var payload = JsonSerializer.Serialize(new PendingSignIn(start.State, LocalAuthentication.SafeReturnUrl(returnUrl)));
            // State cookie on the return path registered with this provider (the old one for those of previous versions).
            context.Response.Cookies.Append(StateCookie, Protector(protection).Protect(payload), new CookieOptions
            {
                HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = context.Request.IsHttps, MaxAge = TimeSpan.FromMinutes(60),
                Path = SignInRules.StoredReturnPath(start.ReturnPath)
            });
            return Results.Redirect(start.AuthorizationUrl);
        }).AllowAnonymous();

        // Return from the provider: served on the new path and on the old one (already registered with providers, never redirected).
        app.MapGet(SignInRules.ReturnPath, CompleteAsync).AllowAnonymous();
        app.MapGet(SignInRules.LegacyReturnPath, CompleteAsync).AllowAnonymous();

        app.MapGet(LegacyStartPrefix + "{providerId}", (HttpContext context, string providerId) =>
            Results.LocalRedirect(StartPrefix + Uri.EscapeDataString(providerId) + context.Request.QueryString, permanent: true, preserveMethod: true)).AllowAnonymous();
        app.MapGet(LegacyPendingPath, () => Results.LocalRedirect(PendingPath, permanent: true, preserveMethod: true)).AllowAnonymous();

        // No rights: waiting page, reloaded every 30 s; as soon as a right is granted, the session is read again and the home page opens.
        app.MapGet(PendingPath, async (HttpContext context, IAntiforgery antiforgery, LocalAccountClient accounts, LocalSessions sessions, TimeProvider time) =>
        {
            if (context.User.Identity?.IsAuthenticated != true || context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value is not { } subject)
                return Results.Redirect(LocalAuthentication.LoginPath);
            var access = await accounts.AccessAsync(subject, context.User.FindFirst("preferred_username")?.Value ?? subject, context.RequestAborted,
                context.User.FindFirst(SignInRules.SourceClaim)?.Value);
            if (access is not null)
                sessions.Record(subject, access);
            // Account disabled, or password changed since this sign-in: the session closes, as at each reading of the account; it never takes
            // the new date of the password here.
            if (access is not null && (!access.Active
                || LocalLoginRules.PasswordChangedSince(context.User.FindFirst(LocalAuthentication.PasswordStampClaim)?.Value, access.PasswordStamp)))
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.Redirect(LocalAuthentication.LoginPath);
            }

            if (access is { Grants.Count: > 0 })
            {
                await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, LocalAuthentication.WithAccess(context.User, access, time.GetUtcNow()));
                return Results.LocalRedirect("/");
            }

            var tokens = antiforgery.GetAndStoreTokens(context);
            return new RazorComponentResult<PendingPage>(new Dictionary<string, object?>
            {
                [nameof(PendingPage.Name)] = FirstName(context.User.Identity?.Name),
                [nameof(PendingPage.Groups)] = (context.User.FindFirst(GroupsClaim)?.Value ?? "").Split('\t', StringSplitOptions.RemoveEmptyEntries),
                [nameof(PendingPage.AntiforgeryField)] = tokens.FormFieldName,
                [nameof(PendingPage.AntiforgeryValue)] = tokens.RequestToken
            });
        });
    }

    /// <summary>Return from a provider (new or old path): state read back from the encrypted cookie, then code handed to the API.</summary>
    private static async Task<IResult> CompleteAsync(HttpContext context, [FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error,
        LocalAccountClient accounts, LocalSessions sessions, IDataProtectionProvider protection, TimeProvider time, ILogger<LoginPage> logger)
    {
        var pending = ReadPending(context, protection);
        // State cookie cleared on both paths (the old one for a sign-in started before the update).
        context.Response.Cookies.Delete(StateCookie, new CookieOptions { Path = SignInRules.ReturnPath });
        context.Response.Cookies.Delete(StateCookie, new CookieOptions { Path = SignInRules.LegacyReturnPath });
        if (!string.IsNullOrEmpty(error) || pending is null || string.IsNullOrEmpty(code) || !string.Equals(pending.State, state, StringComparison.Ordinal))
        {
            logger.LogWarning("Retour d'un fournisseur refusé ({Reason}) depuis {Ip}",
                !string.IsNullOrEmpty(error) ? error : pending is null ? "sans état" : "état différent", context.Connection.RemoteIpAddress);
            return Results.Redirect($"{LocalAuthentication.LoginPath}?error=sso");
        }

        var ip = context.Connection.RemoteIpAddress?.ToString();
        var (check, person) = await accounts.CompleteSsoAsync(state!, code, ip, context.RequestAborted);
        if (check == LocalLoginCheck.Unavailable || person is null)
            return Results.Redirect($"{LocalAuthentication.LoginPath}?error={(check == LocalLoginCheck.Refused ? "sso" : "unavailable")}");

        var target = await SignInExternalAsync(context, person, accounts, sessions, time, pending.ReturnUrl);
        logger.LogInformation("Connexion par {Source} : {User} depuis {Ip}", person.SourceLabel, person.Login, ip);
        return Results.LocalRedirect(target);
    }

    /// <summary>
    ///     Session of a person who came through OpenID or the directory: their identifier, their source (the API reads their rights from the database),
    ///     their current roles; returns the page to go to (the waiting one if they have no rights).
    /// </summary>
    internal static async Task<string> SignInExternalAsync(HttpContext context, ExternalSignInDto person, LocalAccountClient accounts, LocalSessions sessions,
        TimeProvider time, string returnUrl)
    {
        var access = await accounts.AccessAsync(person.PrincipalId, person.Login, context.RequestAborted, person.Source);
        if (access is not null)
            sessions.Record(person.PrincipalId, access);
        var now = time.GetUtcNow();
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, person.PrincipalId),
            new(ClaimTypes.Name, person.DisplayName),
            new("preferred_username", person.Login),
            new(SignInRules.SourceClaim, person.Source),
            new(GroupsClaim, string.Join('\t', person.GroupNames.Take(20))),
            new(LocalAuthentication.RefreshedClaim, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new(LocalAuthentication.LoginClaim, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture))
        ];
        if (!string.IsNullOrEmpty(person.Email))
            claims.Add(new Claim(ClaimTypes.Email, person.Email));
        claims.AddRange((access?.Roles ?? []).Select(r => new Claim(ClaimTypes.Role, r)));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme, ClaimTypes.Name, ClaimTypes.Role));
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        return access is { Grants.Count: 0 } ? PendingPath : returnUrl;
    }

    /// <summary>Person who came through OpenID or the directory (their session carries its source): their rights are read again like those of a
    /// local account.</summary>
    internal static bool IsExternal(ClaimsPrincipal user) => user.HasClaim(c => c.Type == SignInRules.SourceClaim);

    private sealed record PendingSignIn(string State, string ReturnUrl);

    private static IDataProtector Protector(IDataProtectionProvider protection) => protection.CreateProtector("Wilco.Sso.State");

    private static PendingSignIn? ReadPending(HttpContext context, IDataProtectionProvider protection)
    {
        if (context.Request.Cookies[StateCookie] is not { Length: > 0 } cookie)
            return null;
        try
        {
            return JsonSerializer.Deserialize<PendingSignIn>(Protector(protection).Unprotect(cookie));
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or JsonException)
        {
            return null;
        }
    }

    private static string FirstName(string? name) => (name ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
}
