using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Wilco.Api.Configuration;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using Wilco.Connecteur.Tunnel;
using Wilco.Contrats;

namespace Wilco.Api.Tunnel;

/// <summary>
///     Tunnel listener settings (<c>Tunnel</c> section of the configuration: read at startup, Kestrel does not change port on the
///     fly). Inactive as long as the certificate, its key and the CA are not given: 7424 is not open by default
///     (it only opens if a connector runs outside the stack) and is not published by any compose. The modules installed beside the core
///     have a port of their own (<see cref="Beside" />).
/// </summary>
public sealed class OptionsTunnel
{
    public const string Section = "Tunnel";

    /// <summary>Listener port (7424; fallback to 443 if 7424 is blocked outbound at a client's).</summary>
    public int Port { get; init; } = CertificatsTunnel.PortDefaut;

    /// <summary>Core certificate (PEM, role <c>urn:wilco:coeur</c>).</summary>
    public string? Certificat { get; init; }

    /// <summary>Private key of the core certificate (PEM).</summary>
    public string? Cle { get; init; }

    /// <summary>Internal CA (PEM): only root accepted for connector certificates.</summary>
    public string? Ac { get; init; }

    /// <summary>Maximum size of a frame before the Hello, in KB; afterwards, the connector's.</summary>
    public int TrameMaxKo { get; init; } = Trame.TailleMaxDefaut / 1024;

    /// <summary>
    ///     Opens the port with the core's internal CA: core certificate issued by it at startup, only enrolled connectors
    ///     admitted. False by default: 7424 only opens if a connector runs outside the stack.
    /// </summary>
    public bool Ouvrir { get; init; }

    /// <summary>Tunnel address as seen from the productions, e.g. <c>wss://wilco.example:7424/tunnel</c> (given to the VM at enrollment; its name
    /// goes into the core certificate).</summary>
    public string? Adresse { get; init; }

    /// <summary>
    ///     The same for the modules installed beside the core (<see cref="WilcoOptions.FirstLinksTunnel" />). Its port is always open: nothing publishes it
    ///     out of their network.
    /// </summary>
    public string? Beside { get; init; }

    /// <summary>Files mode (CA and certificates given by hand: tests).</summary>
    public bool Fichiers => !string.IsNullOrWhiteSpace(Certificat) && !string.IsNullOrWhiteSpace(Cle) && !string.IsNullOrWhiteSpace(Ac);

    /// <summary>Ports that listen, each with the same checks. Empty: no tunnel.</summary>
    public IReadOnlySet<int> Ports
    {
        get
        {
            var ports = new HashSet<int>();
            if (Fichiers || Ouvrir)
                ports.Add(Port);
            if (Uri.TryCreate(Beside, UriKind.Absolute, out var beside))
                ports.Add(beside.Port);
            return ports;
        }
    }

    /// <summary>
    ///     The same options with the Settings values ("listening open", "tunnel address"): listening opens if either of the two
    ///     asks for it, the Settings address takes precedence when it is given.
    /// </summary>
    public OptionsTunnel AvecReglages(bool ouvert, string? adresse) => new()
    {
        Port = Port, Certificat = Certificat, Cle = Cle, Ac = Ac, TrameMaxKo = TrameMaxKo, Ouvrir = Ouvrir || ouvert,
        Adresse = string.IsNullOrWhiteSpace(adresse) ? Adresse : adresse.Trim(), Beside = Beside
    };

    /// <summary>Names of the core certificate: the host of <see cref="Adresse" />, that of <see cref="Beside" />, and localhost.</summary>
    public IReadOnlyList<string> Noms() =>
        [.. new[] { Adresse, Beside }.Select(a => Uri.TryCreate(a, UriKind.Absolute, out var uri) ? uri.Host : "localhost").Append("localhost").Distinct()];
}

/// <summary>
///     Tunnel listener on the core side: separate Kestrel ports (<see cref="OptionsTunnel.Ports" />), in mTLS (client certificate required, chained to the internal CA only),
///     that serves ONLY <c>/tunnel</c> to connector certificates (certificate bound to the path): nothing of the API is reachable there, and the
///     tunnel is not reachable through any other port.
/// </summary>
public static class EcouteurTunnel
{
    private static readonly TimeSpan _DelaiBonjour = TimeSpan.FromSeconds(10);

    /// <summary>Cap of a frame, whatever the announced size (that of the connector's "Maximum payload size" setting).</summary>
    private const int _PlafondTrame = 4 * 1024 * 1024;

    /// <summary>Floor of an agreed frame: a signed order (payload of 256 KB at most, in Base64) must fit in it.</summary>
    private const int _PlancherTrame = 512 * 1024;

    /// <summary>
    ///     Size of the link's frames, in both directions: the connector's, which sizes its results and reads orders to that
    ///     measure. The core setting only bounds the Hello: a frame between the two closed the link in a loop. An earlier connector
    ///     (nothing announced) had the default size hard-coded; an announcement out of bounds is brought back between floor and cap.
    /// </summary>
    internal static int TailleConvenue(int? annoncee) => Math.Clamp(annoncee ?? Trame.TailleMaxDefaut, _PlancherTrame, _PlafondTrame);

    /// <summary>Opens the tunnel ports that the configuration asks for, keeping the API's HTTP ports.</summary>
    public static void AjouterEcouteurTunnel(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(OptionsTunnel.Section).Get<OptionsTunnel>() ?? new OptionsTunnel();
        // Settings from the wizard or from Settings (listening open, address): read from the database before Kestrel chooses its ports.
        var reglages = ReglagesTunnelDemarrage.Lire(builder.Configuration);
        options = new OptionsTunnel
        {
            Port = options.Port, Certificat = options.Certificat, Cle = options.Cle, Ac = options.Ac, TrameMaxKo = options.TrameMaxKo, Ouvrir = options.Ouvrir,
            Adresse = options.Adresse, Beside = ModulesOpen(builder.Configuration) ? builder.Configuration["Wilco:FirstLinksTunnel"] : null
        }.AvecReglages(reglages.Ouvert, reglages.Adresse);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<RegistreConnecteurs>();
        // Internal CA (key in the vault) and enrollments (data folder): always there, for "Add a production" even with the port closed.
        // Vault lost while connectors are linked: stop with "restore the connecteur-data volume", never a new CA or key (no. 42).
        builder.Services.AddSingleton(sp => AcInterne.ChargerOuCreer(sp.GetRequiredService<Wilco.Connecteur.Coffre.ICoffreSecrets>(),
            sp.GetRequiredService<TimeProvider>().GetUtcNow(), EstLie(sp)));
        // Signing key of the core: in the vault, the same from one startup to the next.
        builder.Services.AddSingleton(sp => ClesCoeur.ChargerOuCreer(sp.GetRequiredService<Wilco.Connecteur.Coffre.ICoffreSecrets>(),
            sp.GetRequiredService<TimeProvider>(), EstLie(sp)));
        builder.Services.AddSingleton(sp => new ServiceEnrolement(sp.GetRequiredService<AcInterne>(), FichierEnrolements(sp),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<ServiceEnrolement>>()));
        builder.Services.AddSingleton(sp => new ModuleHub(sp.GetRequiredService<IModuleStore>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WilcoOptions>>().Value.HostPlace, sp.GetRequiredService<TimeProvider>()));
        // The certificates of the modules: same authority, same steps, a list of their own.
        builder.Services.AddSingleton(sp => new ModuleLinks(new ServiceEnrolement(sp.GetRequiredService<AcInterne>(), FichierModules(sp),
            sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<ServiceEnrolement>>()), sp.GetRequiredService<ModuleHub>()));
        var ports = options.Ports;
        if (ports.Count == 0)
            return;

        if (options.Fichiers)
            builder.Services.AddSingleton(new AcTunnel(X509Certificate2.CreateFromPem(File.ReadAllText(options.Ac!))));
        else
            builder.Services.AddSingleton(sp => new AcTunnel(sp.GetRequiredService<AcInterne>().Certificat));
        builder.WebHost.ConfigureKestrel((contexte, kestrel) =>
        {
            // A port declared here replaces ASPNETCORE_HTTP_PORTS / URLS: those of the API are declared again.
            foreach (var (boucleLocale, port) in AdressesHttp(contexte.Configuration["urls"], contexte.Configuration["http_ports"]))
            {
                if (boucleLocale)
                    kestrel.ListenLocalhost(port);
                else
                    kestrel.ListenAnyIP(port);
            }

            foreach (var port in ports)
            {
                kestrel.ListenAnyIP(port, ecoute =>
                {
                    if (options.Fichiers)
                    {
                        ecoute.UseHttps(Https(X509Certificate2.CreateFromPemFile(options.Certificat!, options.Cle!),
                            X509Certificate2.CreateFromPem(File.ReadAllText(options.Ac!)), TimeProvider.System));
                        return;
                    }

                    // Internal CA: core certificate issued at startup, reissued in its last 10 days.
                    var ac = kestrel.ApplicationServices.GetRequiredService<AcInterne>();
                    var coeur = new CertificatCoeur(ac, options.Noms(), TimeProvider.System);
                    var https = Https(coeur.Courant(), ac.Certificat, TimeProvider.System);
                    https.ServerCertificate = null;
                    https.ServerCertificateSelector = (_, _) => coeur.Courant();
                    ecoute.UseHttps(https);
                });
            }
        });
    }

    /// <summary>Plugs the tunnel at the head of the pipeline: every request received on its ports stops here.</summary>
    public static void UtiliserTunnel(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<OptionsTunnel>();
        var ports = options.Ports;
        if (ports.Count == 0)
            return;
        var ac = app.Services.GetRequiredService<AcTunnel>().Certificat;
        var registre = app.Services.GetRequiredService<RegistreConnecteurs>();
        // Internal CA: only the current certificate of a linked connector is admitted, and it can be renewed through the tunnel.
        var enrolement = options.Fichiers ? null : app.Services.GetRequiredService<ServiceEnrolement>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(EcouteurTunnel));
        var modules = Admitted(app.Services, options);
        var cles = app.Services.GetRequiredService<ClesCoeur>();
        // Client factory created before the first tunnel: it sets the signature of the revocations kept in the database.
        _ = app.Services.GetService<Wilco.Api.Proxmox.IProxmoxClientFactory>();
        app.Use(async (contexte, suite) =>
        {
            if (!ports.Contains(contexte.Connection.LocalPort))
                await suite(contexte);
            else
                await TraiterAsync(contexte, registre, ac, TimeProvider.System, options.TrameMaxKo * 1024, logger, enrolement, cles, modules);
        });
    }

    /// <summary>TLS of the listener: TLS 1.2 or 1.3, client certificate required and validated against the internal CA only.</summary>
    public static HttpsConnectionAdapterOptions Https(X509Certificate2 certificat, X509Certificate2 ac, TimeProvider temps) => new()
    {
        ServerCertificate = certificat,
        SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        ClientCertificateMode = ClientCertificateMode.RequireCertificate,
        CheckCertificateRevocation = false,
        ClientCertificateValidation = (client, _, _) => CertificatsTunnel.Valider(client, ac, temps.GetUtcNow())
    };

    /// <summary>
    ///     Request received on the tunnel port: certificate validated again, bound to the path (connector → <c>/tunnel</c>); WebSocket; first
    ///     message <see cref="Bonjour" /> from the same connector as the certificate, in an accepted version; then the session.
    /// </summary>
    internal static async Task TraiterAsync(HttpContext contexte, RegistreConnecteurs registre, X509Certificate2 ac, TimeProvider temps, int tailleMax,
        ILogger logger, ServiceEnrolement? enrolement = null, ClesCoeur? cles = null, ModuleLinks? modules = null)
    {
        var certificat = contexte.Connection.ClientCertificate;
        var identite = CertificatsTunnel.Valider(certificat, ac, temps.GetUtcNow()) ? CertificatsTunnel.Identite(certificat) : null;
        // Unknown to the connectors: judged by the list of the modules.
        if (identite is not null && modules is not null && cles is not null && enrolement?.Trouver(identite.Id) is null)
        {
            await ModuleListener.HandleAsync(contexte, modules, cles, identite, certificat!, temps, logger);
            return;
        }

        if (identite is null || !CertificatsTunnel.CheminAutorise(identite.Role, contexte.Request.Path.Value)
            || (enrolement is not null && !enrolement.Admis(identite, certificat!)))
        {
            logger.LogWarning("Tunnel : accès refusé à {Chemin} (certificat {Sujet})", contexte.Request.Path.Value, certificat?.Subject);
            contexte.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!contexte.WebSockets.IsWebSocketRequest)
        {
            contexte.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        await using var lien = new LienTrames(await contexte.WebSockets.AcceptWebSocketAsync(), tailleMax);
        using var delai = CancellationTokenSource.CreateLinkedTokenSource(contexte.RequestAborted);
        delai.CancelAfter(_DelaiBonjour);
        Bonjour? bonjour;
        try
        {
            bonjour = await lien.RecevoirAsync(delai.Token) is { Type: TypeTrame.Bonjour, Canal: Trame.CanalOrdres } trame
                ? SerialisationContrat.LireBonjour(trame.Charge.Span)
                : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidDataException or WebSocketException)
        {
            bonjour = null;
        }

        if (bonjour is null || !string.Equals(bonjour.Id, identite.Id, StringComparison.Ordinal))
        {
            logger.LogWarning("Tunnel : bonjour absent ou d'un autre connecteur que le certificat ({Connecteur})", identite.Id);
            await lien.FermerAsync(WebSocketCloseStatus.PolicyViolation, "Bonjour attendu, du connecteur du certificat", CancellationToken.None);
            return;
        }

        if (VersionsContrat.Negocier(bonjour.Versions) is null)
        {
            logger.LogWarning("Tunnel : connecteur {Connecteur} refusé, contrat {Versions} hors N/N-1", identite.Id, string.Join(',', bonjour.Versions));
            await lien.FermerAsync(WebSocketCloseStatus.PolicyViolation, "Version du contrat refusée", CancellationToken.None);
            return;
        }

        if (bonjour.Approbation is not (null or Approbations.Passkey or Approbations.Coeur))
        {
            logger.LogWarning("Tunnel : connecteur {Connecteur} refusé, approbation inconnue", identite.Id);
            await lien.FermerAsync(WebSocketCloseStatus.PolicyViolation, "Approbation inconnue", CancellationToken.None);
            return;
        }

        // Frame size: the one the connector announces (its results are sized to it), otherwise a frame between the two closed the link in a loop.
        lien.Convenir(TailleConvenue(bonjour.TailleMaxTrame));
        logger.LogInformation("Tunnel ouvert par le connecteur {Connecteur} (image {Version})", identite.Id, bonjour.VersionImage);
        var serie = certificat!.SerialNumber;
        var connecteur = registre.Obtenir(identite.Id);
        connecteur.NoterConnexion(certificat.NotAfter.ToUniversalTime(), contexte.Connection.RemoteIpAddress?.ToString());
        // Session closed when the certificate expires (no. 5): it is only validated at the handshake.
        using var expiration = new CancellationTokenSource(Echeance(certificat.NotAfter.ToUniversalTime(), temps.GetUtcNow()), temps);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(contexte.RequestAborted, expiration.Token);
        await connecteur.ServirAsync(lien, bonjour, session.Token,
            enrolement is null ? null : csr => enrolement.Renouveler(identite.Id, serie, csr), cles is null ? null : () => cles.Annonces,
            enrolement is null ? null : () => enrolement.Admis(identite, certificat));
        if (expiration.IsCancellationRequested)
            logger.LogWarning("Tunnel du connecteur {Connecteur} fermé : certificat {Serie} arrivé à échéance", identite.Id, serie);
    }

    /// <summary>The modules that the tunnel lets in; null while they are closed: a module is then an identity that nobody knows, refused like any other.</summary>
    internal static ModuleLinks? Admitted(IServiceProvider services, OptionsTunnel options) =>
        options.Fichiers || !ModulesOpen(services.GetRequiredService<IConfiguration>()) ? null : services.GetRequiredService<ModuleLinks>();

    private static bool ModulesOpen(IConfiguration configuration) => configuration.GetValue<bool>(Entities.Services.OpenModules.Key);

    /// <summary>Certificates of the modules, in the data folder.</summary>
    internal const string ModulesFile = "modules.json";

    private static string FichierEnrolements(IServiceProvider sp) => FichierDonnees(sp, "connecteurs.json");

    private static string FichierModules(IServiceProvider sp) => FichierDonnees(sp, ModulesFile);

    private static string FichierDonnees(IServiceProvider sp, string nom) =>
        Path.Combine(Path.GetFullPath(sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<WilcoOptions>>().Value.DataDirectory), nom);

    // A connector or a module knows the authority and the key: neither is ever born again.
    private static bool EstLie(IServiceProvider sp) =>
        ServiceEnrolement.ConnecteursLies(FichierEnrolements(sp)) || ServiceEnrolement.ConnecteursLies(FichierModules(sp));

    /// <summary>Delay until a certificate expires, for a timer (at least zero; beyond 40 days, never).</summary>
    internal static TimeSpan Echeance(DateTimeOffset fin, DateTimeOffset maintenant)
    {
        var restant = fin - maintenant;
        return restant <= TimeSpan.Zero ? TimeSpan.Zero : restant > TimeSpan.FromDays(40) ? Timeout.InfiniteTimeSpan : restant;
    }

    /// <summary>
    ///     HTTP ports of the API to declare again (<c>urls</c>, otherwise <c>http_ports</c>, otherwise 8080): <c>localhost</c> stays on loopback;
    ///     https URLs are ignored (the API is in HTTP behind the web).
    /// </summary>
    public static IReadOnlyList<(bool BoucleLocale, int Port)> AdressesHttp(string? urls, string? httpPorts)
    {
        if (!string.IsNullOrWhiteSpace(urls))
        {
            return
            [
                .. urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(u => u.Replace("://*", "://0.0.0.0", StringComparison.Ordinal).Replace("://+", "://0.0.0.0", StringComparison.Ordinal))
                    .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp ? uri : null)
                    .OfType<Uri>()
                    .Select(u => (u.IsLoopback && u.Host != "0.0.0.0", u.Port))
                    .Distinct()
            ];
        }

        var ports = (httpPorts ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => int.TryParse(p, out var port) && port is > 0 and < 65536 ? port : 0)
            .Where(p => p > 0)
            .Distinct()
            .Select(p => (false, p))
            .ToList();
        return ports.Count > 0 ? ports : [(false, 8080)];
    }
}

/// <summary>Core certificate on 7424, issued by the internal CA, reissued in its last 10 days.</summary>
internal sealed class CertificatCoeur(AcInterne ac, IReadOnlyList<string> noms, TimeProvider temps)
{
    private readonly Lock _Verrou = new();
    private X509Certificate2? _Courant;

    public X509Certificate2 Courant()
    {
        lock (_Verrou)
        {
            if (_Courant is null || _Courant.NotAfter.ToUniversalTime() - temps.GetUtcNow() < ServiceEnrolement.AvantFin)
                _Courant = ac.EmettreCoeur(noms, temps.GetUtcNow());
            return _Courant;
        }
    }
}

/// <summary>Internal CA pinned by the tunnel listener.</summary>
public sealed record AcTunnel(X509Certificate2 Certificat);
