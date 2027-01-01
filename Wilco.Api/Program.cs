using System.Reflection;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Wilco.Api.Auth;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Extensions;
using Wilco.Api.HealthChecks;
using Wilco.Api.Hubs;
using Wilco.Api.LinkedModules;
using Wilco.Api.Mcp;
using Wilco.Api.Middleware;
using Wilco.Api.Tunnel;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

// "cles" (cles service of the compose, API image, no network): creates only once the missing secrets in the cles volume, then
// stops. Only displays the file names, never a value.
if (args is ["cles", ..])
{
    try
    {
        var dossier = Environment.GetEnvironmentVariable("Wilco__KeysDirectory") is { Length: > 0 } d ? d : ClesInstallation.DossierParDefaut;
        foreach (var produite in ClesInstallation.Generer(dossier))
            Console.WriteLine("cles : " + produite);
        return 0;
    }
    catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
    {
        await Console.Error.WriteLineAsync("cles : " + e.Message);
        return 1;
    }
}

var isTestEnvironment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Testing";
if (!isTestEnvironment)
{
    Log.Logger = new LoggerConfiguration()
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
        .Enrich.FromLogContext()
        .WriteTo.Console(new CompactJsonFormatter())
        .CreateBootstrapLogger();
}

try
{
    var builder = WebApplication.CreateBuilder(args);
    // No "Server: Kestrel" header: the server version is not to be given out.
    builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);
    // "cles" volume (installation without .env): master key, signing key and database password read from /cles; the configuration
    // variables remain a fallback, and a variable differing from the volume stops the API.
    if (ClesLecture.PourApi(builder.Configuration[ClesInstallation.ReglageDossier] ?? ClesInstallation.DossierParDefaut, key => builder.Configuration[key])
        is { Count: > 0 } cles)
        builder.Configuration.AddInMemoryCollection(cles);

    if (!builder.Environment.IsEnvironment("Testing"))
    {
        builder.Host.UseSerilog((context, services, configuration) => configuration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .Enrich.WithEnvironmentName()
            .Enrich.WithMachineName());
    }

    var authMode = builder.Configuration.GetSection(AuthenticationModeOptions.SectionName).Get<AuthenticationModeOptions>() ?? new();
    EnsureDevEncryptionKey(builder);

    builder.Services
        .AddCoreServices(builder.Configuration)
        .AddStorageServices(builder.Configuration)
        .AddProxmoxServices()
        .AddIntegrationServices(builder.Configuration)
        .AddRealTimeServices();
    builder.Services.AddDashboardServices();
    builder.Services.AddConnexionServices();
    builder.Services.AddBrandServices();

    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
    builder.Services.AddProblemDetails();
    builder.Services.AddControllers()
        // A number outside the enumeration is refused ("valeur inconnue"), not accepted as is.
        .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new Wilco.Api.Middleware.DefinedEnumJsonConverterFactory()))
        .ConfigureApiBehaviorOptions(options =>
        {
            // Unreadable body or badly typed field: same ApiResponse contract as any other error (otherwise the front end
            // would receive a ProblemDetails that it would take for a transport error).
            options.InvalidModelStateResponseFactory = context =>
            {
                // Missing field, empty body, unknown value, unreadable JSON: a short French sentence per field, never the framework's text.
                var bodyType = context.ActionDescriptor.Parameters
                    .FirstOrDefault(p => p.BindingInfo?.BindingSource == Microsoft.AspNetCore.Mvc.ModelBinding.BindingSource.Body)?.ParameterType;
                var errors = Wilco.Api.Middleware.BindingErrorTexts.Describe(context.ModelState, bodyType);
                return new BadRequestObjectResult(ApiResponse<object>.Fail(new ErrorDetail
                {
                    Code = ApiErrorCodes.ValidationError,
                    Message = Messages.Error_Validation_Data,
                    ValidationErrors = errors,
                    TechnicalDetails = string.Join("\n", errors.Select(e => $"{e.Key} : {string.Join(" ", e.Value)}")),
                    TraceId = context.HttpContext.TraceIdentifier
                }));
            };
        });
    builder.Services.AddEndpointsApiExplorer();

    // --- Authentication: local accounts, directory and providers (token signed by the UI); fixed user in Dev mode ---
    if (authMode.IsDev)
    {
        if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing") && !authMode.AllowDevModeOutsideDevelopment)
        {
            throw new InvalidOperationException(
                "Authentication:Mode=Dev refusé hors environnement Development : toute requête serait authentifiée sans contrôle. " +
                "Laisser Authentication:Mode vide (comptes locaux et fournisseurs), ou poser Authentication:AllowDevModeOutsideDevelopment=true pour une démo isolée.");
        }

        builder.Services.AddAuthentication(DevAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, DevAuthenticationHandler>(DevAuthenticationHandler.SchemeName, null);
    }
    else
    {
        // The UI authenticates the person (local account, directory or OpenID provider) and signs a short token with the shared key.
        var signingKey = LocalAuth.DecodeSigningKey(authMode.LocalSigningKey)
                         ?? throw new InvalidOperationException(
                             $"Authentication:LocalSigningKey doit contenir au moins {LocalAuth.MinSigningKeyBytes} octets en base64 (volume cles, " +
                             "sous-dossier web), identique dans les conteneurs api et web.");
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuers = [LocalAuth.Issuer],
                    ValidAudiences = [LocalAuth.Audience],
                    IssuerSigningKey = new SymmetricSecurityKey(signingKey),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = "preferred_username",
                    RoleClaimType = "roles",
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
            });

        // SignalR: over WebSocket, the token arrives in the query string (access_token), not in the header.
        builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            options.Events ??= new JwtBearerEvents();
            var previous = options.Events.OnMessageReceived;
            options.Events.OnMessageReceived = async context =>
            {
                await previous(context);
                var token = context.Request.Query["access_token"].ToString();
                if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments(HubMethods.HubPath, StringComparison.OrdinalIgnoreCase))
                    context.Token = token;
            };
        });
    }

    // Personal API token ("Bearer wlc_…", My account) alongside the usual scheme: the first one recognized wins.
    builder.Services.AddPersonalTokenAuthentication(authMode.IsDev ? DevAuthenticationHandler.SchemeName : JwtBearerDefaults.AuthenticationScheme);
    // Authenticated by default (like the UI): an endpoint without [Authorize] is closed; public endpoints carry AllowAnonymous.
    builder.Services.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
    builder.Services.AddLaboMcp();

    builder.Services.AddSwaggerGen(options =>
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = $"{Entities.Localization.AppIdentity.DefaultName} API",
            Version = "v1",
            Description = "Gestion multi-datacenters Proxmox VE : inventaire, cycle de vie des VM, snapshots, sauvegardes, migration, HA, audit."
        });
        var xmlPath = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
        if (File.Exists(xmlPath))
            options.IncludeXmlComments(xmlPath, true);
    });

    builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("postgres", HealthStatus.Unhealthy, ["ready"]);

    // UI's technical token: one partition per forwarded IP (X-Forwarded-For), otherwise one blocked address deprives everyone of sign-in.
    static string ResolveRateLimitPartition(HttpContext context) =>
        Entities.Services.RateLimitRules.Partition(AppUser.ResolveId(context.User), context.Connection.RemoteIpAddress?.ToString());

    // Rate limits per person and per minute: settings of the Settings page (securite.debit.*), read when each person's limiter is
    // created ("restart required"). Token bucket refilled about every second (RateLimitRules.Bucket): the short queue waits
    // at most two seconds, never the minute.
    static RateLimitPartition<string> PerMinute(HttpContext context, Entities.Settings.SettingDefinition permits, int queue) =>
        RateLimitPartition.GetTokenBucketLimiter(ResolveRateLimitPartition(context), _ =>
        {
            var (limit, perPeriod, period) = RateLimitRules.Bucket(
                context.RequestServices.GetRequiredService<Wilco.Api.Services.ISettingsService>().GetInteger(permits));
            return new TokenBucketRateLimiterOptions
            {
                TokenLimit = limit, TokensPerPeriod = perPeriod, ReplenishmentPeriod = period, QueueLimit = queue, AutoReplenishment = true
            };
        });

    // Refusals logged (one line per person and per minute): without them, a burst of 429 left no trace.
    var rateLimitLogged = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset>(StringComparer.Ordinal);
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = (rejected, _) =>
        {
            var http = rejected.HttpContext;
            var partition = ResolveRateLimitPartition(http);
            var now = DateTimeOffset.UtcNow;
            if (rateLimitLogged.Count > 10_000)
                rateLimitLogged.Clear();
            if (rateLimitLogged.TryGetValue(partition, out var last) && now - last < TimeSpan.FromMinutes(1))
                return ValueTask.CompletedTask;
            rateLimitLogged[partition] = now;
            var policy = http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>()?.PolicyName ?? "?";
            http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Wilco.Api.RateLimit")
                .LogWarning("Débit dépassé (429) : {Partition}, politique {Policy}, {Method} {Path}", partition, policy, http.Request.Method, http.Request.Path.Value);
            return ValueTask.CompletedTask;
        };
        options.AddPolicy("standard", context => PerMinute(context, Entities.Settings.SecuritySettings.RateLimitStandard, 10));
        options.AddPolicy("strict", context => PerMinute(context, Entities.Settings.SecuritySettings.RateLimitStrict, 5));
        options.AddPolicy("bulk", context => PerMinute(context, Entities.Settings.SecuritySettings.RateLimitBulk, 2));
        // Read-ahead: regulated on the UI side (requests at a time per tab, targets per page); wide bound, never a warning.
        options.AddPolicy("prefetch", context => PerMinute(context, Entities.Settings.SecuritySettings.RateLimitStandard, 10));
        // TVs of display links: by the TV's address (forwarded by the UI), never by the technical account they share.
        options.AddPolicy("wall-display", context => RateLimitPartition.GetFixedWindowLimiter("wall:" + context.Connection.RemoteIpAddress, _ =>
            new FixedWindowRateLimiterOptions
            {
                PermitLimit = (int)Math.Max(1, context.RequestServices.GetRequiredService<Wilco.Api.Services.ISettingsService>()
                    .GetInteger(Entities.Settings.SecuritySettings.RateLimitStandard)),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    });

    // Tunnel of the remote connectors: port 7424 in mTLS, opened only if configured.
    builder.AjouterEcouteurTunnel();

    var app = builder.Build();
    // Startup option (environment variable, never a UI setting): loopback allowed for the administrator's outbound calls.
    OutboundAddressRules.SetLoopbackAllowed(app.Configuration.GetValue<bool>(OutboundAddressRules.LoopbackOption));

    // Fail-fast: valid encryption key and up-to-date PostgreSQL schema before serving.
    _ = app.Services.GetRequiredService<IEncryptionService>();
    try
    {
        // One core per database, before any write. Outside tests: their factories share a database.
        if (!app.Environment.IsEnvironment("Testing"))
            await app.Services.GetRequiredService<CoreLock>().TakeAsync(CancellationToken.None);
        await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(CancellationToken.None);
    }
    catch (InvalidOperationException e) when (args is ["modules", ..] && e.Message == CoreLock.Refusal)
    {
        // The person who types it reads what to do, in the name and the language of the wilco that runs. Nothing was written.
        await app.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>().ReloadAsync(CancellationToken.None);
        Console.WriteLine(Messages.Module_Back_Running);
        return 1;
    }
    catch (Npgsql.PostgresException e) when (e.SqlState == Npgsql.PostgresErrorCodes.InvalidPassword)
    {
        throw new InvalidOperationException(
            "PostgreSQL refuse le mot de passe de la base (volume cles, fichier base/postgres, ou ancienne variable POSTGRES_PASSWORD) : " +
            "restaurer le volume cles depuis sa sauvegarde. Rien n'est réinitialisé d'office.", e);
    }

    // Fingerprint of the master key (cles volume): another key, or none, in front of an already encrypted database stops the API. Outside tests: their
    // factories share a database with a key drawn each time.
    if (!app.Environment.IsEnvironment("Testing"))
    {
        await using var scope = app.Services.CreateAsyncScope();
        await CleMaitreGarde.VerifierAsync(scope.ServiceProvider.GetRequiredService<WilcoDbContext>(), app.Configuration[ClesLecture.CleMaitre],
            app.Logger, CancellationToken.None);
    }

    if (app.Services.GetRequiredService<DatabaseInitializer>().HasAddedScheduleArming)
    {
        try
        {
            await app.Services.GetRequiredService<Wilco.Api.Services.ScheduleUpgrade>().RunAsync(CancellationToken.None);
        }
        catch (Exception e)
        {
            // Without arming, they start nothing on production: wilco itself starts.
            app.Logger.LogError(e, "Programmations d'avant la mise à jour non triées : celles en production attendent d'être enregistrées de nouveau");
        }
    }

    // Connector's vault: access point tokens taken out of the database (single transfer, idempotent), or copied back into the database for a
    // rollback to a version without a vault (Wilco:VaultBackToDatabase).
    var coffreTransfert = app.Services.GetRequiredService<CoffreTransfert>();
    if (app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<WilcoOptions>>().Value.VaultBackToDatabase)
        await coffreTransfert.RetourBaseAsync(CancellationToken.None);
    else
        await coffreTransfert.TransfererAsync(CancellationToken.None);

    // "modules take-back <kind> <record>", wilco stopped: the core reaches this server by itself again. Mistyped, it never starts a wilco.
    if (args is ["modules", .. var typed])
    {
        // Its name and its language.
        await app.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>().ReloadAsync(CancellationToken.None);
        var (exit, said) = await app.Services.GetRequiredService<Wilco.Api.LinkedModules.TakeBackCommand>().RunAsync(typed, CancellationToken.None);
        Console.WriteLine(said);
        return exit;
    }

    if (authMode.IsDev)
        app.Logger.LogWarning("Authentification en mode Dev : toutes les requêtes sont authentifiées comme {User} ({Roles})", authMode.DevUser,
            authMode.DevRoles);

    if (OutboundAddressRules.LoopbackAllowed)
        app.Logger.LogWarning("Sorties vers la boucle locale permises ({Option}=true) : datacenters, PBS et intégrations peuvent joindre 127.0.0.1 ou localhost",
            OutboundAddressRules.LoopbackOption);

    var forwardedHeaders = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
    };
    // The API is not published: only the UI calls it, from the stack's Docker network. By default only that network
    // and the loopback are trusted, plus all private addresses; the "Trusted proxies" setting (Settings) replaces it.
    var startupSettings = app.Services.GetRequiredService<Wilco.Api.Services.ISettingsService>();
    await startupSettings.ReloadAsync(CancellationToken.None);
    var (proxyNetworks, proxyAddresses) = TrustedProxies.Resolve(startupSettings.GetText(Entities.Settings.SecuritySettings.TrustedProxies), TrustedProxies.LocalInterfaces());
    app.Logger.LogInformation("Proxys crus pour X-Forwarded-* : {Proxies}", string.Join(", ", proxyNetworks.Select(n => $"{n.BaseAddress}/{n.PrefixLength}").Concat(proxyAddresses.Select(a => a.ToString()))));
    forwardedHeaders.KnownIPNetworks.Clear();
    forwardedHeaders.KnownProxies.Clear();
    proxyNetworks.ToList().ForEach(forwardedHeaders.KnownIPNetworks.Add);
    proxyAddresses.ToList().ForEach(forwardedHeaders.KnownProxies.Add);
    app.UseForwardedHeaders(forwardedHeaders);

    if (!app.Environment.IsDevelopment())
        app.UseHsts();
    app.UseMiddleware<SecurityHeadersMiddleware>();
    app.UseMiddleware<CorrelationIdMiddleware>();
    app.Use(static (_, next) =>
    {
        Wilco.Api.Services.OperationScope.Direct = new Wilco.Api.Services.DirectNumbers();
        return next();
    });
    // Language of the calling UI (Accept-Language header): messages and errors in the person's language; otherwise French.
    app.UseRequestLocalization(new RequestLocalizationOptions
    {
        DefaultRequestCulture = new Microsoft.AspNetCore.Localization.RequestCulture(Entities.Localization.Languages.FrenchCulture),
        SupportedCultures = Entities.Localization.Languages.Cultures.ToList(),
        SupportedUICultures = Entities.Localization.Languages.Cultures.ToList(),
        RequestCultureProviders = [new Microsoft.AspNetCore.Localization.AcceptLanguageHeaderRequestCultureProvider()]
    });
    app.UseExceptionHandler();

    if (app.Environment.IsDevelopment())
    {
        // Product name = application name from the Settings (white label), re-read at each read of the document.
        app.UseSwagger(o => o.PreSerializeFilters.Add((doc, _) => doc.Info.Title = $"{Entities.Localization.AppIdentity.Name} API"));
        app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", $"{Entities.Localization.AppIdentity.Name} API v1"));
    }

    // VNC console: the stream goes over WebSocket (UI → API → Proxmox).
    app.UseWebSockets(Wilco.Api.Tunnel.OptionsWebSockets.Creer());
    // Tunnel port: handled here entirely, nothing of the API is reachable there.
    app.UtiliserTunnel();
    app.UseClosedModules();
    // /mcp is published (UI's relay): rate limit per IP address before authentication, which reads the token from the database.
    app.UseMiddleware<McpIpLimiterMiddleware>();
    app.UseMiddleware<Wilco.Api.Diagnostics.RequestTimingMiddleware>();
    app.UseAuthentication();
    // Audit of refusals right after authentication (person known): it sees those of "view as", of authorization (missing role),
    // of the limiter and the refusals thrown as exceptions by controllers, before the error handler.
    app.UseMiddleware<SecurityAuditMiddleware>();
    // "View as": read-only, and reserved for admins (rights set by WilcoClaimsTransformation).
    app.UseViewAsGuard();
    app.UseAuthorization();
    // "POST /mcp" without a JSON body: 415 JSON-RPC (after authorization, the 401 remains first).
    app.UseMiddleware<McpContentTypeMiddleware>();
    app.UseRateLimiter();

    app.MapControllers();
    // Expired token: connection closed, the UI reconnects with a new token (groups and rights re-read).
    // Hub: the UI only (its short token), never a personal token (the MCP server does not go through the hub).
    app.MapHub<ProxmoxHub>(HubMethods.HubPath, options => options.CloseOnAuthenticationExpiration = true)
        .RequireAuthorization(policy => policy.AddRequirements(new NotByTokenRequirement()));
    app.MapConsoleRelay();
    app.MapDockerRelay();
    app.MapNodeShellRelay();
    // Lab MCP server (Claude Code), authenticated by personal token.
    app.MapLaboMcp();
    // Brand (name, link, logo) read before any sign-in.
    app.MapBrand();

    // Challenge of the Test button of the application's address, relayed by the UI (anonymous): true only for a challenge issued here
    // less than a minute ago, consumed on read; nothing else comes out.
    app.MapGet(Entities.Services.PublicAddressRules.ApiProbePath + "/{nonce}", (string nonce, Wilco.Api.Services.PublicAddress.IPublicAddressService probe) =>
        Results.Json(new { match = probe.Answer(nonce) })).AllowAnonymous();
    // File of an application template: single-use link, token in a header, relayed by the UI.
    app.MapGet(Wilco.Api.Services.AppFileEndpoint.Path, Wilco.Api.Services.AppFileEndpoint.ServeAsync).AllowAnonymous();
    app.MapHealthChecks("/health/live", new HealthCheckOptions
    {
        Predicate = _ => false,
        ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(BuildVersion.Live(report.Status.ToString(), Entities.Localization.AppIdentity.Name))
    }).AllowAnonymous();
    app.MapHealthChecks("/health/ready", new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready"),
        ResultStatusCodes =
        {
            [HealthStatus.Healthy] = StatusCodes.Status200OK,
            [HealthStatus.Degraded] = StatusCodes.Status200OK,
            [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
        }
    }).AllowAnonymous();

    await app.RunAsync();
    return Environment.ExitCode;
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

// Outside production only: a key generated once in the data folder, so that the dev machine
// can re-read its own secrets after a restart. In production, the absence of a key stops the API (EncryptionService).
static void EnsureDevEncryptionKey(WebApplicationBuilder builder)
{
    if (!builder.Environment.IsDevelopment() || !string.IsNullOrWhiteSpace(builder.Configuration["Encryption:MasterKey"]))
        return;

    var options = builder.Configuration.GetSection(WilcoOptions.SectionName).Get<WilcoOptions>() ?? new();
    var directory = Path.GetFullPath(options.DataDirectory);
    Directory.CreateDirectory(directory);
    var keyFile = Path.Combine(directory, ".dev-master-key");
    if (!File.Exists(keyFile))
        File.WriteAllText(keyFile, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    builder.Configuration["Encryption:MasterKey"] = File.ReadAllText(keyFile).Trim();
}

namespace Wilco.Api
{
    // Marker for WebApplicationFactory<Program>.
    // ReSharper disable once ClassNeverInstantiated.Global
    public partial class Program;
}
