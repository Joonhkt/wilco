using System.Security.Claims;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Wilco.Components;

namespace Wilco.Services.Auth;

/// <summary>
///     Local mode: form sign-in (session cookie), brute-force protection, and short signed token to call the API.
/// </summary>
internal static class LocalAuthentication
{
    public const string LoginPath = LocalLoginRules.LoginPath;
    public const string LogoutPath = "/auth/logout";

    /// <summary>Longest wait of a sign-out for what the open pages still have to send.</summary>
    private static readonly TimeSpan _ClosingPatience = TimeSpan.FromSeconds(3);

    /// <summary>Session read again from the API (after a change of password or name), then back to "returnUrl".</summary>
    public const string RefreshPath = "/auth/refresh";

    /// <summary>Page where an account with a temporary password chooses its own (the only page open until then).</summary>
    public const string ChangePasswordPath = "/account/password";

    public static void AddLocalAuthentication(this IServiceCollection services, UiAuthenticationOptions settings)
    {
        if (LocalAuth.DecodeSigningKey(settings.LocalSigningKey) is null)
        {
            throw new InvalidOperationException(
                $"Authentication:Mode=Local : Authentication:LocalSigningKey doit contenir au moins {LocalAuth.MinSigningKeyBytes} octets en base64, " +
                "identique dans les conteneurs api et web.");
        }

        // Optional configuration account: without it, the first account is created at first launch (code from the logs).
        // A name without a hash (LOCAL_ADMIN_USER alone) does not count; a given hash must be valid.
        var users = settings.LocalUsers.Where(u => !string.IsNullOrWhiteSpace(u.Name) && !string.IsNullOrWhiteSpace(u.PasswordHash)).ToList();
        if (users.Any(u => !LocalPasswordHasher.IsValid(u.PasswordHash)))
        {
            throw new InvalidOperationException(
                "Authentication:Mode=Local : chaque compte Authentication:LocalUsers:N (Name, PasswordHash, Roles) demande un hash produit par " +
                "« dotnet Wilco.Web.dll hash-password ».");
        }

        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.LoginPath = LoginPath;
                options.LogoutPath = LogoutPath;
                // Page refused: the home page redirects to the person's space (Lab, Clients) instead of an error.
                options.AccessDeniedPath = "/no-access";
                // The cookie content is protected by Data Protection (keys of the web-keys volume, default discriminator).
                options.Cookie.Name = SessionCookieNames.Current;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                // The cookie follows the request scheme; HTTPS served by the interface (Tls:Mode auto or file): all cookies forced to Secure.
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.ExpireTimeSpan = TimeSpan.FromHours(Math.Clamp(settings.LocalSessionHours, 1, 24));
                options.SlidingExpiration = true;
                options.Events.OnValidatePrincipal = RefreshAccountRolesAsync;
                // Session expired (maximum duration): the sign-in page says why.
                var redirectToLogin = options.Events.OnRedirectToLogin;
                options.Events.OnRedirectToLogin = context =>
                {
                    if (context.HttpContext.Items.ContainsKey(SessionExpiredItem))
                        context.RedirectUri += (context.RedirectUri.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "error=" + SessionExpiredError;
                    return redirectToLogin(context);
                };
            });
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<BlockedLoginNotices>();
        services.AddSingleton<LocalSessions>();
        services.AddSingleton<UiSecurityPolicy>();
        // Open pages rechecked (active account, password, rights) and closed on sign-out.
        services.AddScoped<AuthenticationStateProvider, LocalRevalidatingAuthenticationStateProvider>();
        services.AddTransient<ClientIpForwardingHandler>();
        services.AddHttpClient(LocalAccountClient.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15))
            .AddHttpMessageHandler<ClientIpForwardingHandler>();
        services.AddSingleton<LocalAccountClient>();
        services.AddScoped<IApiTokenProvider, LocalApiTokenProvider>();
    }

    /// <summary>One-minute cookie that gives the sign-in page back the username of the last failed attempt.</summary>
    private const string LoginHintCookie = "wilco-login-hint";

    public static void MapLocalAuthentication(this WebApplication app)
    {
        app.MapGet(LoginPath, async (HttpContext context, IAntiforgery antiforgery, LocalAccountClient accounts, UiSecurityPolicy policy,
            LoginThrottle throttle, BrandState brand, [FromQuery] string? returnUrl, [FromQuery] string? error) =>
        {
            await policy.ApplyLockoutAsync(throttle, context.RequestAborted);
            var tokens = antiforgery.GetAndStoreTokens(context);
            // Provider buttons and directory domain (Settings › Security); API unreachable: the form alone.
            var options = await accounts.SignInOptionsAsync(context.RequestAborted);
            // Brand support link (Settings › Brand), under the form.
            var support = (await brand.GetAsync(context.RequestAborted))?.SupportUrl;
            // Username of the last failed attempt: read back only once (one-minute cookie), never put in the address.
            var hint = error == "invalid" ? context.Request.Cookies[LoginHintCookie] : null;
            context.Response.Cookies.Delete(LoginHintCookie, new CookieOptions { Path = LoginPath });
            return new RazorComponentResult<LoginPage>(new Dictionary<string, object?>
            {
                [nameof(LoginPage.Username)] = LoginThrottle.NormalizeUser(hint) is { Length: > 0 } kept ? kept : null,
                [nameof(LoginPage.ReturnUrl)] = SafeReturnUrl(returnUrl),
                // Session expired at this request (cookie still there, /login opened by a closed page): the message says so.
                [nameof(LoginPage.Error)] = error ?? (context.Items.ContainsKey(SessionExpiredItem) ? SessionExpiredError : null),
                [nameof(LoginPage.AntiforgeryField)] = tokens.FormFieldName,
                [nameof(LoginPage.AntiforgeryValue)] = tokens.RequestToken,
                [nameof(LoginPage.Buttons)] = options.Buttons,
                [nameof(LoginPage.DirectoryDomain)] = options.DirectoryDomain,
                [nameof(LoginPage.LockMinutes)] = (int)throttle.LockDuration.TotalMinutes,
                [nameof(LoginPage.SupportUrl)] = support
            });
        }).AllowAnonymous();

        // The form antiforgery token is checked by default ([FromForm] binding + UseAntiforgery).
        app.MapPost("/auth/login", async (HttpContext context, [FromForm] string? username, [FromForm] string? password, [FromForm] string? returnUrl,
            IOptions<UiAuthenticationOptions> options, LoginThrottle throttle, BlockedLoginNotices blockedNotices, LocalAccountClient accounts,
            LocalSessions sessions, TimeProvider time,
            UiSecurityPolicy policy, ILogger<LoginPage> logger) =>
        {
            // Lockout threshold and duration from Settings (read at most once per minute).
            await policy.ApplyLockoutAsync(throttle, context.RequestAborted);
            // Bounded username (counter memory, log, API call): a valid username is much shorter.
            var name = LoginThrottle.NormalizeUser(username);
            var ip = context.Connection.RemoteIpAddress?.ToString();
            var back = SafeReturnUrl(returnUrl);
            string Retry(string code) => $"{LoginPath}?error={code}&returnUrl={Uri.EscapeDataString(back)}";

            if (throttle.Lock(name, ip) is { } locked)
            {
                logger.LogWarning("Connexion locale refusée (blocage anti-bruteforce, {Cause}) : {User} depuis {Ip}", locked.ByAddress ? "adresse" : "compte", name, ip);
                // One log line per lockout, not an API call per attempt.
                if (blockedNotices.ShouldRecord(name, ip, locked.Until))
                    await accounts.RecordAsync(name, ip, LocalLoginOutcome.Blocked, context.RequestAborted);
                // Address locked out: the message says so (changing account does not help).
                return Results.Redirect(Retry(locked.ByAddress ? "locked-ip" : "locked"));
            }

            // Configuration accounts (break-glass administrator) first, then accounts managed on the Permissions page (checked by the API).
            var user = options.Value.LocalUsers.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));
            List<Claim>? claims = null;
            var mustChangePassword = false;
            var check = LocalLoginCheck.Refused;
            LocalLoginResult? found = null;
            if (user is not null)
            {
                if (LocalPasswordHasher.Verify(password, user.PasswordHash))
                {
                    claims =
                    [
                        new(ClaimTypes.NameIdentifier, "local:" + user.Name.ToLowerInvariant()),
                        new(ClaimTypes.Name, user.Name),
                        new("preferred_username", user.Name)
                    ];
                    claims.AddRange(user.Roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(r => new Claim(ClaimTypes.Role, r)));
                }
            }
            else if (!string.IsNullOrEmpty(name))
            {
                (check, found) = await accounts.VerifyAsync(name, password ?? "", context.RequestAborted);
            }

            if (check == LocalLoginCheck.Accepted && found is { } account)
            {
                var subject = AccountSubjectPrefix + account.UserId;
                var access = await accounts.AccessAsync(subject, account.Login, context.RequestAborted);
                // Unreadable rights: no session without the password fingerprint ("unavailable", the person tries again).
                check = LocalLoginRules.AfterRightsRead(check, access is not null);
                if (access is not null)
                {
                    sessions.Record(subject, access);
                    claims =
                    [
                        new(ClaimTypes.NameIdentifier, subject),
                        new(ClaimTypes.Name, account.DisplayName),
                        new("preferred_username", account.Login),
                        new(RefreshedClaim, time.GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
                        new(PasswordStampClaim, access.PasswordStamp.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    ];
                    claims.AddRange(access.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
                    // Break-glass account: shorter session ("securite.session.duree-secours").
                    if (account.BreakGlass || access.BreakGlass)
                        claims.Add(new Claim(BreakGlassClaim, "1"));
                    // Temporary password: the person chooses their own before any other page (they have no rights until then).
                    mustChangePassword = access.MustChangePassword;
                }
            }

            // Neither a configuration account nor a local account: directory account, if configured (checked by the directory itself).
            if (claims is null && user is null && check == LocalLoginCheck.Refused && !string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(password))
            {
                var (directoryCheck, person) = await accounts.DirectoryLoginAsync(name, password, context.RequestAborted);
                if (directoryCheck == LocalLoginCheck.Accepted && person is not null)
                {
                    throttle.RegisterSuccess(name, ip);
                    var target = await SsoAuthentication.SignInExternalAsync(context, person, accounts, sessions, time, back);
                    logger.LogInformation("Connexion par l'annuaire : {User} depuis {Ip}", name, ip);
                    await accounts.RecordAsync(name, ip, LocalLoginOutcome.Succeeded, context.RequestAborted);
                    return Results.LocalRedirect(target);
                }

                if (directoryCheck == LocalLoginCheck.Unavailable)
                    check = LocalLoginCheck.Unavailable;
            }

            if (claims is null && check == LocalLoginCheck.Unavailable)
            {
                // API unavailable (restart, outage): not a failed sign-in, the person is not locked out for a correct password.
                logger.LogWarning("Connexion locale impossible (API indisponible) : {User} depuis {Ip}", name, ip);
                return Results.Redirect(Retry("unavailable"));
            }

            if (claims is null)
            {
                throttle.RegisterFailure(name, ip);
                logger.LogWarning("Échec de connexion locale : {User} depuis {Ip}", name, ip);
                await accounts.RecordAsync(name, ip, LocalLoginOutcome.Failed, context.RequestAborted);
                context.Response.Cookies.Append(LoginHintCookie, name, new CookieOptions
                {
                    HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = context.Request.IsHttps, Path = LoginPath, MaxAge = TimeSpan.FromMinutes(1)
                });
                return Results.Redirect(Retry("invalid"));
            }

            // Sign-in time: a later sign-out closes this session everywhere (cookie, open pages, API token).
            claims.Add(new Claim(LoginClaim, time.GetUtcNow().ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
            throttle.RegisterSuccess(name, ip);
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme, ClaimTypes.Name, ClaimTypes.Role));
            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
            logger.LogInformation("Connexion locale : {User} depuis {Ip}{Temporary}", name, ip, mustChangePassword ? " (mot de passe provisoire)" : "");
            await accounts.RecordAsync(name, ip, LocalLoginOutcome.Succeeded, context.RequestAborted);
            return Results.LocalRedirect(mustChangePassword ? ChangePasswordUrl(back) : back);
        }).AllowAnonymous();

        // After a change of password (or name): rights and name read again from the API right away, without waiting for the role
        // reread (5 minutes by default) or asking to sign in again, cookie reissued, then back to the page. Only copies what the API says.
        // Password changed since the session was opened: only the session that changed it (single-use ticket handed by its circuit)
        // is read again; a cookie copied elsewhere is closed.
        app.MapGet(RefreshPath, async (HttpContext context, [FromQuery] string? returnUrl, [FromQuery] string? ticket, LocalAccountClient accounts,
            PasswordChangeTickets tickets, LocalSessions sessions, TimeProvider time) =>
        {
            var back = SafeReturnUrl(returnUrl);
            var subject = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            if (subject is null || !subject.StartsWith(AccountSubjectPrefix, StringComparison.Ordinal))
                return Results.LocalRedirect(back);

            var access = await accounts.AccessAsync(subject, context.User.FindFirst("preferred_username")?.Value ?? subject, context.RequestAborted);
            if (access is null)
                return Results.LocalRedirect(back);
            sessions.Record(subject, access);
            if (!access.Active
                || (LocalLoginRules.PasswordChangedSince(context.User.FindFirst(PasswordStampClaim)?.Value, access.PasswordStamp) && !tickets.Consume(ticket, subject)))
            {
                await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return Results.Redirect(LoginPath);
            }

            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, WithAccess(context.User, access, time.GetUtcNow()));
            return Results.LocalRedirect(access.MustChangePassword ? ChangePasswordUrl(back) : back);
        });

        // Sign-out by POST, antiforgery token checked (another site can no longer sign you out with a simple link); consoles and terminals
        // opened by the person closed, open pages too (back to sign-in), including in another tab. The token is checked here:
        // the middleware only checks it for a form, a POST without a body would get through.
        app.MapPost(LogoutPath, async (HttpContext context, IAntiforgery antiforgery, OpenRelays relays, LocalSessions sessions, LocalAccountClient accounts,
            TimeProvider time, ILogger<LoginPage> logger) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                logger.LogWarning("Déconnexion refusée (jeton antiforgery absent ou faux) pour {User}", context.User.Identity?.Name);
                // 400 as is: without this, the error page replayed as a POST fails on antiforgery too and gives a 500.
                if (context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>() is { } pages)
                    pages.Enabled = false;
                return Results.BadRequest();
            }

            // Sessions opened before this instant are closed: no more API token for them, even if a page has not been closed yet.
            var subject = OpenRelays.SubjectOf(context.User);
            var now = time.GetUtcNow().ToUnixTimeMilliseconds();
            // Before closing: what an open page still has to send (a token without a link to revoke) would find no session afterwards.
            await relays.FinishAsync(subject, _ClosingPatience);
            if (subject is not null)
                sessions.LogOut(subject, now);
            var closed = relays.CloseAll(subject);
            if (closed > 0)
                logger.LogInformation("Déconnexion de {User} : {Count} page(s), console(s) ou terminal(aux) fermé(s)", context.User.Identity?.Name, closed);
            // Kept by the API too, even if the browser is already gone: a restart of the interface does not reopen these sessions.
            if (subject is not null)
                await accounts.SignOutAsync(subject, now, CancellationToken.None);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Redirect(LoginPath);
        }).AllowAnonymous().DisableAntiforgery(); // checked in the body above, with a clean 400 response

        app.MapSsoAuthentication();
    }

    /// <summary>Local address to return to after sign-in (<see cref="LocalLoginRules.SafeReturnUrl" />, tested pure core).</summary>
    internal static string SafeReturnUrl(string? returnUrl) => LocalLoginRules.SafeReturnUrl(returnUrl);

    /// <summary>Password change page, with the page to return to afterwards.</summary>
    internal static string ChangePasswordUrl(string returnUrl) => $"{ChangePasswordPath}?returnUrl={Uri.EscapeDataString(SafeReturnUrl(returnUrl))}";

    /// <summary>Immediate reread of the session (after a change of password or name), then back to the page.</summary>
    internal static string RefreshUrl(string returnUrl, string? ticket = null) =>
        $"{RefreshPath}?returnUrl={Uri.EscapeDataString(SafeReturnUrl(returnUrl))}" + (ticket is null ? "" : $"&ticket={Uri.EscapeDataString(ticket)}");

    /// <summary>"sub" of the accounts of the Permissions page (configuration accounts keep "local:").</summary>
    internal const string AccountSubjectPrefix = AccountRules.LocalPrefix;

    internal const string RefreshedClaim = Entities.Constants.Product.Id + ":refreshed";

    /// <summary>Mark of the request whose session has just expired (maximum duration), and code of the sign-in page message.</summary>
    internal const string SessionExpiredItem = "wilco.sessionExpired";

    internal const string SessionExpiredError = "expired";

    /// <summary>Sign-in time (Unix milliseconds): a later sign-out of the person closes the session (<see cref="LocalSessions" />).</summary>
    internal const string LoginClaim = Entities.Constants.Product.Id + ":login";

    /// <summary>Date of the last password change seen at sign-in (<see cref="EffectiveAccessDto.PasswordStamp" />).</summary>
    internal const string PasswordStampClaim = Entities.Constants.Product.Id + ":pwd";

    /// <summary>Session of a break-glass account: its duration is that of a break-glass session (<see cref="UiSecurityPolicy.SessionMaxAgeAsync" />).</summary>
    internal const string BreakGlassClaim = Entities.Constants.Product.Id + ":secours";

    /// <summary>Session of a break-glass account?</summary>
    internal static bool IsBreakGlass(ClaimsPrincipal principal) => principal.HasClaim(BreakGlassClaim, "1");

    /// <summary>Session opened longer ago than the maximum duration (<see cref="LocalLoginRules.SessionExpired" />).</summary>
    internal static async Task<bool> SessionExpiredAsync(HttpContext context, ClaimsPrincipal principal)
    {
        var services = context.RequestServices;
        var maxAge = await services.GetRequiredService<UiSecurityPolicy>().SessionMaxAgeAsync(principal, context.RequestAborted);
        return LocalLoginRules.SessionExpired(principal.FindFirst(LoginClaim)?.Value, maxAge, services.GetRequiredService<TimeProvider>().GetUtcNow());
    }

    /// <summary>Same session, rights read again: roles given by the API, up-to-date display name, reread date.</summary>
    internal static ClaimsPrincipal WithAccess(ClaimsPrincipal principal, EffectiveAccessDto access, DateTimeOffset now)
    {
        var claims = principal.Claims.Where(c => c.Type is not (ClaimTypes.Role or RefreshedClaim or ClaimTypes.Name or PasswordStampClaim
            or BreakGlassClaim)).ToList();
        if (access.BreakGlass)
            claims.Add(new Claim(BreakGlassClaim, "1"));
        claims.Add(new Claim(PasswordStampClaim, access.PasswordStamp.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        claims.Add(new Claim(ClaimTypes.Name, string.IsNullOrWhiteSpace(access.DisplayName) ? principal.Identity?.Name ?? "" : access.DisplayName));
        claims.Add(new Claim(RefreshedClaim, now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
        claims.AddRange(access.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme, ClaimTypes.Name, ClaimTypes.Role));
    }

    /// <summary>
    ///     First request of a person since the interface started: their last sign-out is read from the API, the memory that held it is gone.
    ///     API unreachable: the session continues, asked again at the next request.
    /// </summary>
    private static async Task ReadSignOutAsync(HttpContext context, ClaimsPrincipal principal)
    {
        var sessions = context.RequestServices.GetRequiredService<LocalSessions>();
        if (OpenRelays.SubjectOf(principal) is not { } subject || sessions.SignOutKnown(subject))
            return;

        var access = await context.RequestServices.GetRequiredService<LocalAccountClient>().AccessAsync(subject,
            principal.FindFirst("preferred_username")?.Value ?? subject, context.RequestAborted, principal.FindFirst(SignInRules.SourceClaim)?.Value);
        if (access is not null)
            sessions.RecordSignOut(subject, access);
    }

    /// <summary>
    ///     Accounts of the Permissions page: roles (and display name) read again every 5 minutes, adjustable ("securite.session.relecture-roles");
    ///     a right granted or removed applies without signing in again, a reset password removes every right; a disabled or deleted account loses its session. API unreachable:
    ///     the session continues with its roles.
    /// </summary>
    private static async Task RefreshAccountRolesAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        if (principal is not null)
            await ReadSignOutAsync(context.HttpContext, principal);

        // Person signed out since this sign-in (other tab, other computer): this cookie is no longer valid.
        if (principal is not null && context.HttpContext.RequestServices.GetRequiredService<LocalSessions>().IsLoggedOut(principal))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        // Maximum session duration (Settings › Security), counted from sign-in: every account, even used nonstop.
        if (principal is not null && await SessionExpiredAsync(context.HttpContext, principal))
        {
            context.HttpContext.Items[SessionExpiredItem] = true;
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var subject = principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (principal is null || subject is null || (!subject.StartsWith(AccountSubjectPrefix, StringComparison.Ordinal) && !SsoAuthentication.IsExternal(principal)))
            return;

        // Session closed according to the last reading of the account kept in memory (password changed elsewhere, account disabled): closed
        // from this request on, without waiting for the reread interval. The reread after a password change (RefreshPath) is
        // exempt: it keeps the session that changed it (single-use ticket) and closes the others.
        if (context.HttpContext.RequestServices.GetRequiredService<LocalSessions>().IsClosed(principal)
            && !context.HttpContext.Request.Path.StartsWithSegments(RefreshPath, StringComparison.Ordinal))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        var time = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var refreshed = long.TryParse(principal.FindFirst(RefreshedClaim)?.Value, System.Globalization.CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.MinValue;
        var interval = await context.HttpContext.RequestServices.GetRequiredService<UiSecurityPolicy>().RolesRefreshIntervalAsync(context.HttpContext.RequestAborted);
        if (now - refreshed < interval)
            return;

        var accounts = context.HttpContext.RequestServices.GetRequiredService<LocalAccountClient>();
        var access = await accounts.AccessAsync(subject, principal.FindFirst("preferred_username")?.Value ?? subject, context.HttpContext.RequestAborted,
            principal.FindFirst(SignInRules.SourceClaim)?.Value);
        if (access is null)
            return;
        context.HttpContext.RequestServices.GetRequiredService<LocalSessions>().Record(subject, access);
        // Account disabled, or password changed since this sign-in (elsewhere): the session closes.
        if (!access.Active || LocalLoginRules.PasswordChangedSince(principal.FindFirst(PasswordStampClaim)?.Value, access.PasswordStamp))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        context.ReplacePrincipal(WithAccess(principal, access, now));
        context.ShouldRenew = true;
    }
}

/// <summary>Local mode: short JWT token, signed with the shared key, carrying the identity and roles of the signed-in user.</summary>
internal sealed class LocalApiTokenProvider(IHttpContextAccessor httpContextAccessor, IOptions<UiAuthenticationOptions> options, LocalSessions sessions,
    TimeProvider time)
    : IApiTokenProvider
{
    private byte[]? _Key;

    public Task<string?> GetTokenAsync()
    {
        if (httpContextAccessor.HttpContext?.User is not { Identity.IsAuthenticated: true } user)
            return Task.FromResult<string?>(null);
        // Open page: rights from the last reread of the account, no token for a closed session.
        if (sessions.TokenRoles(user) is not { } roles)
            return Task.FromResult<string?>(null);

        // Key decoded once per provider, no longer on every call to the API.
        var key = _Key ??= LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey)!;
        var token = LocalApiTokens.Create(key, user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "local:" + user.Identity!.Name,
            user.FindFirst("preferred_username")?.Value ?? user.Identity!.Name ?? "local", roles,
            time.GetUtcNow().UtcDateTime, user.FindFirst(SignInRules.SourceClaim)?.Value);
        return Task.FromResult<string?>(token);
    }
}
