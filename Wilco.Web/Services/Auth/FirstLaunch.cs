using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Wilco.Components;

namespace Wilco.Services.Auth;

/// <summary>
///     Brand read before any sign-in: name, support link and logo, from the public endpoints of the API (<c>/marque</c>, like
///     <c>/health/live</c>). Kept for one minute; a save in Settings › Brand reads it again right away (<see cref="Invalidate" />).
/// </summary>
internal sealed class BrandState(IHttpClientFactory factory, IConfiguration configuration, ILogger<BrandState> logger)
{
    private static TimeProvider Time => TimeProvider.System;

    public const string HttpClientName = "marque";

    private static readonly TimeSpan _Lifetime = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    // A reference to an immutable record, replaced in one go: two simultaneous requests never read half of the old one and
    // half of the new one (a tuple of several words could be read torn).
    private volatile BrandEntry? _Brand;
    private volatile LogoEntry? _Logo;

    private sealed record BrandEntry(BrandDto Brand, DateTimeOffset At);

    private sealed record LogoEntry(string Stamp, byte[] Content, string Type);

    /// <summary>Root of the API server (ApiBaseUrl points to "…/api").</summary>
    private Uri Root => new(new Uri(ApiBase.Of(configuration) + "/"), "../");

    /// <summary>Brand in service, or null if the API does not answer (nothing of the brand is then shown, the default logo stays).</summary>
    public async Task<BrandDto?> GetAsync(CancellationToken ct)
    {
        if (_Brand is { } cached && Time.GetUtcNow() - cached.At < _Lifetime)
            return cached.Brand;
        try
        {
            var brand = await factory.CreateClient(HttpClientName).GetFromJsonAsync<BrandDto>(new Uri(Root, "marque"), _Json, ct);
            if (brand is not null)
                _Brand = new BrandEntry(brand, Time.GetUtcNow());
            return brand;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogDebug(ex, "Marque pas lue sur l'API");
            return _Brand?.Brand;
        }
    }

    /// <summary>Saved logo (content, type), or null: the default logo from wwwroot.</summary>
    public async Task<(byte[] Content, string Type)?> LogoAsync(CancellationToken ct)
    {
        if (await GetAsync(ct) is not { LogoStamp: { } stamp })
            return null;
        if (_Logo is { } logo && logo.Stamp == stamp)
            return (logo.Content, logo.Type);
        try
        {
            using var response = await factory.CreateClient(HttpClientName).GetAsync(new Uri(Root, "marque/logo"), ct);
            if (!response.IsSuccessStatusCode)
                return null;
            var content = await response.Content.ReadAsByteArrayAsync(ct);
            var type = response.Content.Headers.ContentType?.MediaType ?? BrandRules.PngType;
            _Logo = new LogoEntry(stamp, content, type);
            return (content, type);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogDebug(ex, "Logo pas lu sur l'API");
            return null;
        }
    }

    /// <summary>Brand changed (Settings): read again at the next request.</summary>
    public void Invalidate() => _Brand = null;
}

/// <summary>
///     First launch as seen by the interface (local accounts): empty database or not, code entry, "Finish". Calls on behalf of the
///     interface (technical token), the only ones allowed before any sign-in. An installed database stays installed: never read again.
/// </summary>
internal sealed class FirstLaunchClient(IHttpClientFactory factory, IOptions<UiAuthenticationOptions> options, IConfiguration configuration,
    TimeProvider time, ILogger<FirstLaunchClient> logger)
{
    private static readonly TimeSpan _PendingCheck = TimeSpan.FromSeconds(3);
    private static readonly JsonSerializerOptions _Json = new(JsonSerializerDefaults.Web);

    private volatile bool _Installed;
    private DateTimeOffset _CheckedAt = DateTimeOffset.MinValue;

    private string BaseUrl => ApiBase.Of(configuration);

    /// <summary>Is the wizard still to be done? API unreachable: no (the sign-in page then says "service unavailable").</summary>
    public async Task<bool> IsPendingAsync(CancellationToken ct)
    {
        if (_Installed)
            return false;
        if (time.GetUtcNow() - _CheckedAt < _PendingCheck)
            return true;
        var (status, pending, _) = await CallAsync<bool>(HttpMethod.Get, "/premier-lancement", null, ct);
        if (status == 200 && !pending)
            _Installed = true;
        if (status == 200 && pending)
            _CheckedAt = time.GetUtcNow();
        return status == 200 && pending;
    }

    /// <summary>Initial form: the values in service (installation preset), the offered themes, the address seen by the browser.</summary>
    public async Task<FirstLaunchForm> NewFormAsync(string? host, CancellationToken ct)
    {
        var (status, defaults, _) = await CallAsync<FirstLaunchDefaultsDto>(HttpMethod.Get, "/premier-lancement/valeurs", null, ct);
        var suggested = FirstLaunchRules.SuggestAddress(host);
        return status == 200 && defaults is not null ? FirstLaunchForm.From(defaults, suggested) : FirstLaunchForm.From(new FirstLaunchDefaultsDto(), suggested);
    }

    /// <summary>Themes offered at the Brand step (read again: the base theme, then the shipped themes).</summary>
    public async Task<IReadOnlyList<SkinChoiceDto>> SkinsAsync(CancellationToken ct)
    {
        var (status, defaults, _) = await CallAsync<FirstLaunchDefaultsDto>(HttpMethod.Get, "/premier-lancement/valeurs", null, ct);
        return status == 200 && defaults is not null ? defaults.Skins : [];
    }

    /// <summary>Code accepted (null), or the refusal to show.</summary>
    public async Task<string?> VerifyAsync(string? code, string? ip, CancellationToken ct)
    {
        var (status, _, error) = await CallAsync<bool>(HttpMethod.Post, "/premier-lancement/code?ip=" + Uri.EscapeDataString(ip ?? ""),
            new FirstLaunchCodeRequest { Code = code ?? "" }, ct);
        return status == 200 ? null : Refusal(status, error);
    }

    /// <summary>Test of the entered connection: the result, or the refusal to show.</summary>
    public async Task<(SignInTestResultDto? Result, ErrorDetail? Error)> TestSignInAsync(FirstLaunchSignInTestRequest request, string? ip, CancellationToken ct)
    {
        var (status, result, error) = await CallAsync<SignInTestResultDto>(HttpMethod.Post, "/premier-lancement/connexion/essai?ip=" + Uri.EscapeDataString(ip ?? ""),
            request, ct);
        return status == 200 && result is not null
            ? (result, null)
            : (null, error ?? new ErrorDetail { Code = ApiErrorCodes.InternalError, Message = Refusal(status, null) });
    }

    /// <summary>"Finish": the created account, or the refusal to show (with its error code).</summary>
    public async Task<(FirstLaunchResultDto? Result, ErrorDetail? Error)> CompleteAsync(FirstLaunchRequest request, string? ip, CancellationToken ct)
    {
        var (status, result, error) = await CallAsync<FirstLaunchResultDto>(HttpMethod.Post,
            "/premier-lancement?ip=" + Uri.EscapeDataString(ip ?? ""), request, ct);
        if (status == 200 && result is not null)
        {
            _Installed = true;
            return (result, null);
        }

        return (null, error ?? new ErrorDetail { Code = ApiErrorCodes.InternalError, Message = Refusal(status, null) });
    }

    private static string Refusal(int? status, ErrorDetail? error) =>
        error?.Message is { Length: > 0 } message ? message
        : status == 429 ? Messages.Ui_RateLimited
        : Messages.FirstLaunch_Unavailable;

    private async Task<(int? Status, T? Data, ErrorDetail? Error)> CallAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var key = LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey)!;
        var token = LocalApiTokens.ForWeb(key, time);
        using var request = new HttpRequestMessage(method, BaseUrl + path);
        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType());
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue(CultureInfo.CurrentUICulture.Name));
        try
        {
            using var response = await factory.CreateClient(BrandState.HttpClientName).SendAsync(request, ct);
            var json = response.Content.Headers.ContentType?.MediaType == "application/json";
            if (response.IsSuccessStatusCode)
                return ((int)response.StatusCode, json ? (await response.Content.ReadFromJsonAsync<ApiResponse<T>>(_Json, ct))!.Data : default, null);
            // Refusal: without data (empty "data"), only the error to show.
            logger.LogWarning("Premier lancement : {Path} refusé par l'API ({Status})", path, (int)response.StatusCode);
            var refusal = json ? await response.Content.ReadFromJsonAsync<ApiResponse<JsonElement>>(_Json, ct) : null;
            return ((int)response.StatusCode, default, refusal?.Error);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogError(ex, "API injoignable pour le premier lancement ({Path})", path);
            return (null, default, null);
        }
    }
}

/// <summary>
///     First launch and logo in the interface: <c>/logo.svg</c> served from the brand if there is one; with local accounts, every
///     page redirects to the wizard while the database is empty, and the wizard (<see cref="FirstLaunchPage" />, standalone page like
///     the sign-in one, without a circuit) never opens on an installed database.
/// </summary>
internal static class FirstLaunchEndpoints
{
    public const string Path = "/premier-lancement";

    /// <summary>Brand logo instead of <c>/logo.svg</c> and <c>/logo-grand.svg</c> (sidebar, sign-in, tab), otherwise the default one.</summary>
    public static void UseBrandLogo(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Value is "/logo.svg" or "/logo-grand.svg"
                                                         && await context.RequestServices.GetRequiredService<BrandState>().LogoAsync(context.RequestAborted) is { } logo)
            {
                context.Response.ContentType = logo.Type;
                context.Response.Headers.CacheControl = "no-cache";
                // An uploaded SVG never executes, even opened on its own.
                context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
                context.Response.Headers.XContentTypeOptions = "nosniff";
                await context.Response.Body.WriteAsync(logo.Content, context.RequestAborted);
                return;
            }

            await next();
        });

    /// <summary>Local accounts, empty database: every page (not files) redirects to the wizard.</summary>
    public static void UseFirstLaunchRedirect(this WebApplication app) =>
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "/";
            if (HttpMethods.IsGet(context.Request.Method) && !IsExempt(path)
                                                         && await context.RequestServices.GetRequiredService<FirstLaunchClient>().IsPendingAsync(context.RequestAborted))
            {
                context.Response.Redirect(Path);
                return;
            }

            await next();
        });

    /// <summary>Files, circuit, health, language and the wizard itself: never redirected.</summary>
    internal static bool IsExempt(string path) =>
        path.StartsWith(Path, StringComparison.OrdinalIgnoreCase) || path.StartsWith("/_", StringComparison.Ordinal)
                                                                  || path.StartsWith("/health", StringComparison.OrdinalIgnoreCase)
                                                                  || path.StartsWith("/langue", StringComparison.OrdinalIgnoreCase)
                                                                  || path.StartsWith("/Error", StringComparison.Ordinal)
                                                                  || path[(path.LastIndexOf('/') + 1)..].Contains('.', StringComparison.Ordinal);

    public static void MapFirstLaunch(this WebApplication app)
    {
        app.MapGet(Path, async (HttpContext context, IAntiforgery antiforgery, FirstLaunchClient client) =>
            await client.IsPendingAsync(context.RequestAborted)
                ? Page(context, antiforgery, await client.NewFormAsync(context.Request.Host.Value, context.RequestAborted))
                : Results.Redirect("/")).AllowAnonymous();

        // Each screen comes back here (classic form, antiforgery token checked by default): the fields of the other screens follow as hidden
        // fields, files and secrets as markers of a server-side store; only the code, the connection test and "Finish"
        // go to the API, which validates everything again.
        app.MapPost(Path, async (HttpContext context, IFormCollection posted, IAntiforgery antiforgery, FirstLaunchClient client, LocalAccountClient accounts,
            LocalSessions sessions, BrandState brand, InstallationUploads uploads, IConfiguration configuration, TimeProvider time,
            WebConfigurationLoader webConfiguration, ILogger<FirstLaunchPage> logger) =>
        {
            if (!await client.IsPendingAsync(context.RequestAborted))
                return Results.Redirect(LocalAuthentication.LoginPath);

            var ip = context.Connection.RemoteIpAddress?.ToString();
            var ct = context.RequestAborted;
            var form = FirstLaunchForm.Read(posted) with { Skins = await client.SkinsAsync(ct) };
            // The server keeps nothing (file, secret, password) without the right code: the API checks it again first.
            if (InstallationStepRules.Keeps(posted) && await client.VerifyAsync(form.Code, ip, ct) is { } codeRefusal)
                return Page(context, antiforgery, (form with { Step = InstallationStep.Code, Code = "" }).WithError("code", codeRefusal));
            form = await InstallationStepRules.ReadUploadsAsync(form, posted, uploads, time, ct);
            var back = posted["action"] == "back";

            if (back)
                return Page(context, antiforgery, form with { Step = FirstLaunchRules.Previous(form.Step), Errors = new Dictionary<string, string>() });

            if (form.Step == InstallationStep.Code)
            {
                var refusal = await client.VerifyAsync(form.Code, ip, ct);
                return Page(context, antiforgery, refusal is null ? form with { Step = InstallationStep.Brand } : form.WithError("code", refusal));
            }

            form = InstallationStepRules.Validate(form, uploads, posted["pw"], posted["pwConfirm"]);
            if (form.Errors.Count > 0)
                return Page(context, antiforgery, form);

            if (posted["action"] == "test" && form.Step == InstallationStep.SignIn)
            {
                var (result, failure) = await client.TestSignInAsync(form.ToTestRequest(uploads), ip, ct);
                return Page(context, antiforgery, result is not null
                    ? form with { Test = result }
                    : form.WithError("signIn", failure?.Message));
            }

            if (form.Step != InstallationStep.Summary)
                return Page(context, antiforgery, form with { Step = FirstLaunchRules.Next(form.Step) });

            // Finish: everything checked again by the API; the provided certificate is placed first under a staging name (folder accessible?), and only
            // takes its served name once the code is accepted, before sign-in, so that the interface finds it when reloading.
            var request = form.ToRequest(uploads);
            if (request is null)
                return Page(context, antiforgery, (form with { Step = InstallationStep.Account }).WithError("pw", Messages.FirstLaunch_PasswordLost));
            PendingCertificate? certificate = null;
            if (form.HttpsMode == InstallationSettings.HttpsFile && (certificate = InstallationStepRules.StoreCertificate(form, uploads, configuration, logger)) is null)
                return Page(context, antiforgery, (form with { Step = InstallationStep.Address }).WithError("cert", Messages.FirstLaunch_CertificateStore));
            FirstLaunchResultDto? done;
            ErrorDetail? failed;
            try
            {
                // Without the request: a browser that leaves now does not undo an installation already done, nor its certificate and its session.
                (done, failed) = await client.CompleteAsync(request, ip, CancellationToken.None);
            }
            catch
            {
                if (certificate is not null)
                    InstallationStepRules.DiscardCertificate(certificate, logger);
                throw;
            }

            if (certificate is not null)
            {
                if (done is null)
                    InstallationStepRules.DiscardCertificate(certificate, logger);
                else
                    InstallationStepRules.CommitCertificate(certificate, logger);
            }

            if (done is null)
            {
                // Code expired or refused in the meantime: back to the code, the rest kept; installed in the meantime: sign-in; other refusal: on the summary.
                var codeRefused = failed?.Message is { } message
                                  && (message == Messages.FirstLaunch_CodeExpired || message == Messages.FirstLaunch_CodeRenewed || message == Messages.FirstLaunch_CodeWrong);
                if (failed?.Code == ApiErrorCodes.InvalidState)
                    return Results.Redirect(LocalAuthentication.LoginPath);
                return Page(context, antiforgery, codeRefused
                    ? (form with { Step = InstallationStep.Code, Code = "" }).WithError("code", failed!.Message)
                    : form.WithError("finish", failed?.Message));
            }

            logger.LogInformation("Premier lancement terminé par {User} depuis {Ip}", done.Login, ip);
            foreach (var token in form.Tokens)
                uploads.Remove(token);
            // Name, logo and theme just saved: read again right away (sidebar, sign-in).
            brand.Invalidate();
            // Title of the first page (before any read of the public settings): already the new name.
            AppIdentity.Set(form.Name.Trim());
            // Address just saved: read right away, otherwise the first page opens before the next reading and its WebSocket is refused (403).
            await webConfiguration.RefreshAsync(CancellationToken.None);
            await SignInAsync(context, done, accounts, sessions, time);
            await accounts.RecordAsync(done.Login ?? "", ip, LocalLoginOutcome.Succeeded, CancellationToken.None);
            return Results.LocalRedirect("/");
        }).AllowAnonymous();
    }

    private static RazorComponentResult<FirstLaunchPage> Page(HttpContext context, IAntiforgery antiforgery, FirstLaunchForm form)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        return new RazorComponentResult<FirstLaunchPage>(new Dictionary<string, object?>
        {
            [nameof(FirstLaunchPage.Form)] = form,
            [nameof(FirstLaunchPage.AntiforgeryField)] = tokens.FormFieldName,
            [nameof(FirstLaunchPage.AntiforgeryValue)] = tokens.RequestToken
        });
    }

    /// <summary>Session of the account that has just been created, as at sign-in: "Finish" opens the Dashboard, already signed in.</summary>
    private static async Task SignInAsync(HttpContext context, FirstLaunchResultDto result, LocalAccountClient accounts, LocalSessions sessions, TimeProvider time)
    {
        var subject = LocalAuthentication.AccountSubjectPrefix + result.UserId;
        var access = await accounts.AccessAsync(subject, result.Login ?? "", CancellationToken.None);
        if (access is not null)
            sessions.Record(subject, access);
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(SessionClaims(subject, result, access, time.GetUtcNow()), CookieAuthenticationDefaults.AuthenticationScheme, ClaimTypes.Name, ClaimTypes.Role)));
    }

    /// <summary>Claims of this first session, like those of an ordinary sign-in.</summary>
    internal static IReadOnlyList<Claim> SessionClaims(string subject, FirstLaunchResultDto result, EffectiveAccessDto? access, DateTimeOffset now)
    {
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, subject),
            new(ClaimTypes.Name, result.DisplayName ?? result.Login ?? ""),
            new("preferred_username", result.Login ?? ""),
            new(LocalAuthentication.RefreshedClaim, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new(LocalAuthentication.LoginClaim, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture))
        ];
        if (access is not null)
            claims.Add(new Claim(LocalAuthentication.PasswordStampClaim, access.PasswordStamp.ToString(CultureInfo.InvariantCulture)));
        // Break-glass account, shorter session; rights not read: the wizard only creates this kind of account.
        if (access is null or { BreakGlass: true })
            claims.Add(new Claim(LocalAuthentication.BreakGlassClaim, "1"));
        claims.AddRange((access?.Roles ?? []).Select(r => new Claim(ClaimTypes.Role, r)));
        return claims;
    }
}
