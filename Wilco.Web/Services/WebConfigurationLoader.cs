using System.Net.Http.Headers;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Wilco.Services.Auth;

namespace Wilco.Services;

/// <summary>
///     Configuration in force of the interface: read from the API at startup, read again afterwards; each request reads <see cref="Current" />
///     (HTTPS served or not, trusted proxies), Kestrel chooses the certificate at each connection: a change applies without restarting.
/// </summary>
public sealed class WebConfigurationState(Func<string, string?> legacy, bool isDevelopment)
{
    private readonly HashSet<string> _LegacyLogged = new(StringComparer.Ordinal);
    private readonly Lock _Gate = new();
    private WebConfiguration? _Current;
    private bool _Retry;
    private ILogger? _Logger;

    /// <summary>Log, set once the application is built: the old variables read before are reported at that moment.</summary>
    public ILogger Logger
    {
        set
        {
            lock (_Gate)
            {
                _Logger = value;
                if (_Current is { } current)
                    Log(current);
            }
        }
    }

    /// <summary>The log set by <see cref="Logger" />, null before.</summary>
    public ILogger? LoggerOrNull => _Logger;

    /// <summary>Raised when the configuration changes (proxies, mode, names, address).</summary>
    public event Action<WebConfiguration>? Changed;

    /// <summary>Configuration in force; before the first read from the API: old variables and defaults.</summary>
    public WebConfiguration Current
    {
        get
        {
            lock (_Gate)
                return _Current ??= Log(WebConfigurationRules.Resolve(null, legacy, isDevelopment));
        }
    }

    /// <summary>Applies the configuration read from the API; true if it changes. An impossible configuration (unknown mode) leaves the current one.</summary>
    public bool Apply(WebConfigurationDto fromApi)
    {
        WebConfiguration next;
        try
        {
            next = WebConfigurationRules.Resolve(fromApi, legacy, isDevelopment);
        }
        catch (InvalidOperationException ex)
        {
            _Logger?.LogWarning("Configuration de l'interface ignorée : {Reason}", ex.Message);
            return false;
        }

        WebConfiguration previous;
        lock (_Gate)
        {
            previous = _Current ??= WebConfigurationRules.Resolve(null, legacy, isDevelopment);
            if (Same(previous, next) && !_Retry)
                return false;
            _Retry = false;
            _Current = Log(next);
        }

        _Logger?.LogInformation("Configuration de l'interface relue : HTTPS {Mode}, proxys {Proxies}, noms {Names}", next.Tls,
            next.TrustedProxies.Length == 0 ? "boucle locale" : next.TrustedProxies, ObjectList.Values(next.CertificateNames));
        Changed?.Invoke(next);
        return true;
    }

    /// <summary>Change not followed yet (provided certificate not readable yet): the next read, even identical, raises <see cref="Changed" /> again.</summary>
    public void RetryNextApply()
    {
        lock (_Gate)
            _Retry = true;
    }

    internal static bool Same(WebConfiguration a, WebConfiguration b) =>
        a.Tls == b.Tls && a.TrustedProxies == b.TrustedProxies && a.PublicUrl == b.PublicUrl && a.CertificateNames.SequenceEqual(b.CertificateNames);

    // Old variable read for lack of a setting: reported once per variable (compatibility, as long as no setting replaces it).
    private WebConfiguration Log(WebConfiguration configuration)
    {
        if (_Logger is not { } logger)
            return configuration;
        foreach (var key in configuration.LegacyKeys.Where(_LegacyLogged.Add))
            logger.LogWarning("Ancienne variable {Key} lue faute de réglage (compatibilité) : la reprendre dans Paramètres › Sécurité", key);
        return configuration;
    }
}

/// <summary>
///     Reads the interface configuration from the API (technical token, nothing in Dev mode): once at startup, before opening the ports if the API
///     answers, then every 30 s. API unreachable: the configuration in place stays (at startup: old variables and defaults).
/// </summary>
internal sealed class WebConfigurationLoader(WebConfigurationState state, IHttpClientFactory factory, IConfiguration config,
    IOptions<UiAuthenticationOptions> options, TimeProvider time, ILogger<WebConfigurationLoader> logger) : BackgroundService
{
    public const string HttpClientName = "configuration-interface";

    // Technical, not adjustable: reread (a change made in Settings applies at the latest after this delay) and wait for the first attempt.
    private static readonly TimeSpan _Poll = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _FirstWait = TimeSpan.FromSeconds(10);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // First attempt before opening the ports: the interface serves the right mode from the start when the API is already there.
        using var first = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        first.CancelAfter(_FirstWait);
        try
        {
            await RefreshAsync(first.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("API pas encore prête : configuration de l'interface relue dans {Seconds} s", (int)_Poll.TotalSeconds);
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(_Poll, time, stoppingToken);
                await RefreshAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Interface shutdown.
        }
    }

    /// <summary>Reads and applies; false if the API did not answer.</summary>
    internal async Task<bool> RefreshAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiBase.Of(config) + "/web-configuration");
        if (LocalAuth.DecodeSigningKey(options.Value.LocalSigningKey) is { } key)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
                LocalApiTokens.ForWeb(key, time));
        else if (!options.Value.IsDev)
            return false;

        try
        {
            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Configuration de l'interface refusée par l'API ({Status})", (int)response.StatusCode);
                return false;
            }

            if ((await response.Content.ReadFromJsonAsync<ApiResponse<WebConfigurationDto>>(ct))?.Data is not { } read)
                return false;
            state.Apply(read);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogDebug(ex, "API injoignable, configuration de l'interface relue plus tard");
            return false;
        }
    }
}

/// <summary>
///     X-Forwarded-* headers trusted only from the proxies of the configuration in force: the ASP.NET filter is rebuilt when the list changes
///     (never modified in place while a request is reading it).
/// </summary>
internal sealed class HotForwardedHeadersMiddleware(RequestDelegate next, WebConfigurationState state, ILoggerFactory loggers)
{
    private volatile Built? _Built;

    public Task InvokeAsync(HttpContext context)
    {
        var proxies = state.Current.TrustedProxies;
        var built = _Built;
        if (built is null || built.Proxies != proxies)
            _Built = built = new Built(proxies, new ForwardedHeadersMiddleware(next, loggers, Options.Create(OptionsFor(proxies))));
        return built.Middleware.Invoke(context);
    }

    /// <summary>Filter for this list: empty, loopback only (never a browser that would set the address written to the audit log).</summary>
    internal static ForwardedHeadersOptions OptionsFor(string proxies)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
        };
        var (networks, addresses) = TrustedProxies.Parse(proxies);
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        networks.ToList().ForEach(options.KnownIPNetworks.Add);
        addresses.ToList().ForEach(options.KnownProxies.Add);
        return options;
    }

    private sealed record Built(string Proxies, ForwardedHeadersMiddleware Middleware);
}
