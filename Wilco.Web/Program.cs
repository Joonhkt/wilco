using Entities.Interfaces;
using Entities.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Localization;
using Wilco;
using Wilco.Components;
using Wilco.Services;
using Wilco.Services.Auth;
using Serilog;

// "hash-password": reads a password from standard input and prints its hash for Authentication:LocalUsers:N:PasswordHash
// (docker compose run --rm -T web hash-password < mot-de-passe.txt), then stops.
if (args is ["hash-password", ..])
{
    var password = Console.In.ReadLine();
    if (string.IsNullOrEmpty(password))
    {
        await Console.Error.WriteLineAsync("Mot de passe attendu sur l'entrée standard.");
        return 1;
    }

    Console.WriteLine(Entities.Services.LocalPasswordHasher.Hash(password));
    return 0;
}

var builder = WebApplication.CreateBuilder(args);
// No "Server: Kestrel" header: the server version is not to be given out.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
// "cles" volume: only its web subfolder is mounted here (signing key, certificate of the cookie keys), never the master key or the
// database password. The configuration variables remain a fallback; a variable that differs from the volume stops startup.
if (Entities.Services.ClesLecture.PourWeb(builder.Configuration[Entities.Services.ClesInstallation.ReglageDossier]
        ?? Entities.Services.ClesInstallation.DossierParDefaut, key => builder.Configuration[key]) is { Count: > 0 } cles)
    builder.Configuration.AddInMemoryCollection(cles);

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services));

var authMode = builder.Configuration.GetSection(UiAuthenticationOptions.SectionName).Get<UiAuthenticationOptions>() ?? new();
builder.Services.Configure<UiAuthenticationOptions>(builder.Configuration.GetSection(UiAuthenticationOptions.SectionName));

// Sign-in to the interface: a single scheme, chosen by Authentication:Mode (see AddSignIn at the bottom of the file).
AddSignIn(builder, authMode);

builder.Services.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();

builder.Services.AddTransient<ApiAuthorizationMessageHandler>();
builder.Services.AddTransient<ApiTimeoutHandler>();
// Per-call timeout (ApiTimeoutHandler: 5 min, more for an ISO upload) rather than a global client timeout.
builder.Services.AddHttpClient<IProxmoxApiClient, ProxmoxApiClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
    .AddHttpMessageHandler<ApiTimeoutHandler>()
    .AddHttpMessageHandler<ApiAuthorizationMessageHandler>();

// Relay of the lab MCP server (Claude Code): a creation can wait several minutes, the client follows the cancellation of the request.
builder.Services.AddHttpClient(McpRelayEndpoint.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient(EnrolementRelayEndpoint.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient(PublicWallEndpoint.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHttpClient(PublicAddressProbeEndpoint.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
// File of an application template relayed to the VM: large file, the client follows the cancellation of the request.
builder.Services.AddHttpClient(AppFileRelayEndpoint.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        options.DisconnectedCircuitMaxRetained = 20;
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(2);
    });

builder.Services.AddHealthChecks();
// Data Protection (session cookies): default settings, discriminator = application folder (/app), keys in the web-keys volume.
// Do not set SetApplicationName ("Wilco" or anything else): existing cookies and keys would become unreadable.
// Certificate provided (DATAPROTECTION_PFX, .pfx in base64): new keys are encrypted with it; old ones, in clear, are still read.
if (builder.Configuration["DataProtection:CertificatePfx"] is { Length: > 0 } dataProtectionPfx)
{
    builder.Services.AddDataProtection().ProtectKeysWithCertificate(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(
        Convert.FromBase64String(dataProtectionPfx), builder.Configuration["DataProtection:CertificatePassword"]));
}

builder.Services.AddScoped<IToastService, ToastService>();
builder.Services.AddScoped<IDialogService, DialogService>();
builder.Services.AddScoped<ModuleOrderSigner>();
builder.Services.AddScoped<UiState>();
builder.Services.AddScoped<VulnerabilitySortState>();
builder.Services.AddScoped<PageHistory>();
builder.Services.AddScoped<InventoryReturnState>();
builder.Services.AddScoped<DockerReturnState>();
builder.Services.AddScoped<ActionPlannerDraft>();
builder.Services.AddScoped<ReportsHomeState>();
builder.Services.AddScoped<DatacentersHomeState>();
builder.Services.AddScoped<CephOverviewState>();
builder.Services.AddScoped<RouteResolver>();
builder.Services.AddScoped<ViewAsState>();
// "View as" left open: its end is recorded when the circuit closes.
builder.Services.AddScoped<CircuitHandler, ViewAsCircuitHandler>();
builder.Services.AddScoped<AccessState>();
// "View as": AuthorizeView and IsInRole read the roles of the viewed person, through a provider placed in front of the mode's one.
ViewAsAuthenticationStateProvider.Register(builder.Services);
builder.Services.AddScoped<HubService>();
// Live: hub opened on the first subscription of a tile or a card.
builder.Services.AddScoped<LiveClient>();
// Readings kept for the card and tile charts, and detail window opened by clicking a chart.
builder.Services.AddScoped<LiveStore>();
builder.Services.AddScoped<LiveDetailService>();
builder.Services.AddScoped<OperationsState>();
// Displayed targets whose arming code has been typed: armed in one action along with the action.
builder.Services.AddScoped<ArmingGate>();
builder.Services.AddScoped<GuestActionRunner>();
builder.Services.AddScoped<BulkBarPlacement>();
builder.Services.AddScoped<AiSolutionRunner>();
// Ready terminal: command proposed by the AI handed to the terminal that opens, typed without Enter.
builder.Services.AddScoped<AiTerminalHandoff>(_ => new AiTerminalHandoff(TimeProvider.System));
builder.Services.AddScoped<AiStatusState>();
builder.Services.AddScoped<DockerActionRunner>();
builder.Services.AddScoped<ContextMenuService>();
builder.Services.AddScoped<PublicSettingsState>();
builder.Services.AddScoped<MyPreferencesState>();
builder.Services.AddScoped<HiddenOperationsState>();
// Application name (white label) read once at startup, for pages viewed before any sign-in.
builder.Services.AddHttpClient(AppIdentityLoader.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHostedService<AppIdentityLoader>();
// Brand (name, link, logo) read before any sign-in; first launch (local accounts, empty database).
builder.Services.AddHttpClient(BrandState.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<BrandState>();
builder.Services.AddSingleton<FirstLaunchClient>();
builder.Services.AddSingleton<InstallationUploads>();
// Themes: catalog and stylesheets kept in memory, read on behalf of the interface (sign-in page included).
builder.Services.AddHttpClient(ThemeCatalog.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<ThemeCatalog>();
builder.Services.AddSingleton<DocsService>();
builder.Services.AddSingleton<PasswordChangeTickets>(_ => new PasswordChangeTickets(TimeProvider.System));
builder.Services.AddSingleton<OpenRelays>();

builder.Services.AddLocalization();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    // Person's language: cookie set by /langue/{code}, never the browser's one; without a cookie, WILCO_LANGUAGE, then
    // LanguageSync reloads the page in the language chosen in My account or the one from Settings.
    var supported = Entities.Localization.Languages.Cultures.ToList();
    options.DefaultRequestCulture = new RequestCulture(Entities.Localization.Languages.CultureOf(builder.Configuration["Wilco:Language"]));
    options.SupportedCultures = supported;
    options.SupportedUICultures = supported;
    options.RequestCultureProviders = [new CookieRequestCultureProvider()];
});

// Interface configuration: read from the API (address, proxies, HTTPS), reloaded live; until then the old variables
// (compatibility, one version) and the defaults. The file mode (TLS_CERTIFICATE) only exists as an old variable now.
var webConfiguration = new WebConfigurationState(key => builder.Configuration[key], builder.Environment.IsDevelopment());
var startup = webConfiguration.Current;
builder.Services.AddSingleton<WebConfigurationState>(webConfiguration);
builder.Services.AddHttpClient(WebConfigurationLoader.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<WebConfigurationLoader>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<WebConfigurationLoader>());

// HTTPS: 8443 (certificate chosen at each connection) and 8080 opened at startup, except on a dev machine without HTTPS; the mode in force
// decides at each request: wilco certificate (8080 only redirects, 308, Secure cookies) or TLS proxy in front (HTTP on 8080).
var listens = startup.ServesHttps || !builder.Environment.IsDevelopment();
// File mode: certificate reloaded when its file changes (renewal without restart, otherwise HSTS would block access at expiry).
var tlsFile = startup.Tls == TlsMode.File ? TlsCertificateProvider.FileSource(builder.Configuration) : null;
var tlsDirectory = builder.Configuration["Tls:Directory"] is { Length: > 0 } tlsDir ? tlsDir : TlsCertificateProvider.DefaultDirectory;
var tlsPassword = builder.Configuration["Tls:Password"] is { Length: > 0 } tlsPass ? tlsPass : null;
var tls = tlsFile is not null ? (Certificate: tlsFile.Current, Created: false)
    : listens ? new TlsCertificateProvider(tlsDirectory, tlsPassword, TimeProvider.System).GetOrCreate(startup.CertificateNames) : default;
// Served certificate, replaceable from Administration › Certificates without restarting; an imported one taken from the volume comes before
// the self-signed one.
var wilcoCertificate = new WilcoCertificateStore(tlsFile is not null ? TlsMode.File : TlsMode.Auto, () => tlsFile?.Current ?? tls.Certificate,
    tlsDirectory, startup.PublicUrl,
    tlsFile is null && listens ? TlsCertificateProvider.Regenerator(builder.Configuration, TimeProvider.System) : null);
builder.Services.AddSingleton<WilcoCertificateStore>(wilcoCertificate);
// Names or address changed: new self-signed certificate for the new names (unless imported or provided), served right away.
Func<System.Security.Cryptography.X509Certificates.X509Certificate2?>? providedCertificate = null;
webConfiguration.Changed += changed =>
{
    wilcoCertificate.PublicUrl = changed.PublicUrl;
    // "file" mode set (certificate stored by the wizard) or left: followed live; an unreadable certificate leaves the current mode.
    if (tlsFile is null)
    {
        try
        {
            if (changed.Tls == TlsMode.File)
            {
                var provided = TlsCertificateProvider.ProvidedSource(builder.Configuration);
                _ = provided.Current;
                provided.Logger = webConfiguration.LoggerOrNull;
                wilcoCertificate.Follow(TlsMode.File, providedCertificate ??= () => provided.Current);
            }
            else
            {
                wilcoCertificate.Follow(TlsMode.Auto, null);
                providedCertificate = null;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            // File not stored yet (or unreadable): new attempt at the next read of the configuration, as long as it fails.
            webConfiguration.RetryNextApply();
            webConfiguration.LoggerOrNull?.LogWarning("HTTPS : certificat fourni illisible, le mode actuel reste en service, nouvel essai dans 30 s : {Error}", ex.Message);
        }
    }

    wilcoCertificate.EnsureNames(changed.CertificateNames, TimeProvider.System.GetUtcNow());
};
// Served certificate passed to the API (health check "Self-signed interface"), at startup and on each change.
builder.Services.AddHttpClient(WebCertificateReporter.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHostedService<WebCertificateReporter>();
if (tls.Certificate is not null)
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(TlsPlan.HttpPort);
        options.ListenAnyIP(TlsPlan.HttpsPort, listen => listen.UseHttps(https =>
        {
            https.ServerCertificateSelector = (_, _) => wilcoCertificate.Current;
        }));
    });
}

// HTTPS port as seen by the browser (published port): target of the redirect.
builder.Services.AddHttpsRedirection(options =>
{
    options.RedirectStatusCode = StatusCodes.Status308PermanentRedirect;
    options.HttpsPort = builder.Configuration.GetValue("Tls:PublicHttpsPort", TlsPlan.HttpsPort);
});
// Secure cookies as long as the interface serves HTTPS (read at each cookie set); behind a TLS proxy, those of an HTTPS request are too.
builder.Services.AddOptions<CookiePolicyOptions>().Configure<WebConfigurationState>((options, state) =>
{
    options.Secure = CookieSecurePolicy.SameAsRequest;
    options.OnAppendCookie = cookie =>
    {
        if (state.Current.ServesHttps)
            cookie.CookieOptions.Secure = true;
    };
});

var app = builder.Build();
tlsFile?.Logger = app.Logger;
webConfiguration.Logger = app.Services.GetRequiredService<ILogger<WebConfigurationState>>();

if (wilcoCertificate.Current is { } served)
{
    app.Logger.LogInformation("HTTPS ({Mode}) : certificat {Subject}{Created}, valable jusqu'au {NotAfter:yyyy-MM-dd}, noms {Names}, empreinte SHA-256 {Fingerprint}",
        startup.Tls, served.Subject, tls.Created ? " créé à ce démarrage" : "", served.NotAfter, ObjectList.Values(TlsCertificateProvider.NamesOf(served)),
        TlsCertificateProvider.Fingerprint(served));
}

// X-Forwarded-* accepted only from the declared reverse proxy (Settings › Security, "Trusted proxies of the interface", reloaded live;
// loopback by default): without this, a browser could forge the IP address written to the audit log.
app.UseMiddleware<HotForwardedHeadersMiddleware>();
// HTTP → HTTPS (308) as long as the interface serves HTTPS, except the container liveness probe (curl http://localhost:8080/health/live).
// API and MCP (or any request with a token) over HTTP: explicit refusal, never a redirect (the token would be sent again in clear).
app.Use(async (context, next) =>
{
    if (webConfiguration.Current.ServesHttps && !context.Request.IsHttps
        && TlsPlan.RefusesPlainHttp(context.Request.Path.Value ?? "", context.Request.Headers.ContainsKey("Authorization")))
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(Entities.Resources.Messages.Tls_PlainHttpRefused);
        return;
    }
    await next();
});
app.UseWhen(context => webConfiguration.Current.ServesHttps && !context.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal),
    branch => branch.UseHttpsRedirection());
app.UseCookiePolicy();

if (!app.Environment.IsDevelopment())
{
    // Unexpected error: standalone /Error page (Components/ErrorPage, served further down), without circuit or authentication.
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // No HSTS with a self-signed certificate: the browser would no longer let you bypass the certificate warning.
    app.UseWhen(_ => webConfiguration.Current.UseHsts, branch => branch.UseHsts());
}

// Unknown address (no page and no endpoint): the router's "This page does not exist" page, inside the application layout.
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// Modules closed: their addresses are unknown ones. A link followed inside the application is refused by Routes.
if (!app.Configuration.GetValue<bool>(Entities.Services.OpenModules.Key))
{
    app.MapWhen(context => context.Request.Path.StartsWithSegments(Entities.Services.OpenModules.Pages, StringComparison.OrdinalIgnoreCase),
        closed => closed.Run(context =>
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }));
}

// Old French addresses (older versions: bookmarks and old emails): permanent redirect, parameters kept.
app.Use(async (context, next) =>
{
    if (HttpMethods.IsGet(context.Request.Method)
        && Entities.Services.LegacyAddressRules.Redirect(context.Request.Path.Value, context.Request.QueryString.Value) is { } legacy)
    {
        context.Response.Redirect(context.Request.PathBase + legacy, permanent: true);
        return;
    }

    await next();
});

// Security headers (UiSecurityHeaders): no display inside a frame of another site, page addresses kept for the interface.
app.Use(async (context, next) =>
{
    foreach (var (name, value) in UiSecurityHeaders.All)
        context.Response.Headers[name] = value;
    await next();
});

// Brand logo instead of the default logo; local accounts, empty database: every page leads to the first launch.
app.UseBrandLogo();
if (!authMode.IsDev)
    app.UseFirstLaunchRedirect();

// CSS, scripts and images are public: the sign-in page (Local mode) needs them before authentication.
app.MapStaticAssets().AllowAnonymous();
app.UseRequestLocalization();
app.UseRouting();
// Console VNC : WebSocket navigateur ↔ interface ↔ API.
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });
// WebSocket origin limited to the public address (reloaded live); fallback: Security:WebSocketOrigins.
app.UseMiddleware<WebSocketOriginMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

if (!authMode.IsDev)
{
    app.MapLocalAuthentication();
    app.MapFirstLaunch();
}

app.MapLanguageCookie();
app.MapEnrolementRelay();
// TV of a display link (/tv#jeton): without sign-in, read-only, relayed to the API, which judges the token.
app.MapPublicWall();
app.MapPublicAddressProbe();
// File of an application template: single-use link called by the VM, without a session.
app.MapAppFileRelay();
app.MapThemeFiles();
// Files of a PBS backup: download relayed from the API, as a stream.
app.MapBackupFilesDownload();
// Load and optimization report: zip of the raw data, relayed from the API as a stream.
app.MapLoadRawDownload();
app.MapConsoleRelay();
app.MapDockerRelay();
// Lab MCP server (Claude Code, personal token): relayed to the API, which authenticates.
app.MapMcpRelay();
// "/api/…" requested from the interface: 401/404 as JSON, never a redirect to /login (the API has its own port).
app.MapApiPathGuard();
// Help images (docs/images): name checked, no path.
app.MapGet("/help/images/{file}", (string file, DocsService docs) =>
    docs.ImagePath(file) is { } path ? Results.File(path, file.EndsWith(".svg", StringComparison.Ordinal) ? "image/svg+xml" : $"image/{Path.GetExtension(file).TrimStart('.').Replace("jpg", "jpeg", StringComparison.Ordinal)}") : Results.NotFound());
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(BuildVersion.Live(report.Status.ToString()))
}).AllowAnonymous();
app.Map("/Error", (HttpContext context) => new RazorComponentResult<ErrorPage>(new Dictionary<string, object?>
{
    [nameof(ErrorPage.RequestId)] = System.Diagnostics.Activity.Current?.Id ?? context.TraceIdentifier
}) { StatusCode = StatusCodes.Status500InternalServerError }).AllowAnonymous();

app.MapRazorComponents<App>()
    // frame-ancestors set only once, by UiSecurityHeaders ("none"): Blazor added its own ("self"), duplicated header.
    .AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = null)
    .WithStaticAssets();

if (authMode.IsDev)
    app.Logger.LogWarning("Interface en mode Dev : utilisateur fixe {User} ({Roles})", authMode.DevUser, authMode.DevRoles);

await app.RunAsync();
return 0;

// Dev mode: a fixed user, without a form (isolated demo, developer machine), never elsewhere without saying so.
// Otherwise: local accounts, directory and OpenID providers configured in the application; session cookie, and a token signed with the
// shared key (keys volume) for each call to the API.
static void AddSignIn(WebApplicationBuilder builder, UiAuthenticationOptions mode)
{
    if (!mode.IsDev)
    {
        builder.Services.AddLocalAuthentication(mode);
        return;
    }

    var devAllowedHere = builder.Environment.IsDevelopment() || mode.AllowDevModeOutsideDevelopment;
    if (!devAllowedHere)
        throw new InvalidOperationException(
            "Authentication:Mode=Dev refusé hors environnement Development. Laisser Authentication:Mode vide (comptes locaux et fournisseurs), " +
            "ou poser Authentication:AllowDevModeOutsideDevelopment=true pour une démo isolée.");

    builder.Services
        .AddAuthentication(DevUiAuthenticationHandler.SchemeName)
        .AddScheme<AuthenticationSchemeOptions, DevUiAuthenticationHandler>(DevUiAuthenticationHandler.SchemeName, configureOptions: null);
    // The API is also in Dev mode: no token to send it.
    builder.Services.AddScoped<IApiTokenProvider, NoApiTokenProvider>();
}

/// <summary>Entry point, visible to the interface integration tests (WebApplicationFactory).</summary>
public partial class Program;
