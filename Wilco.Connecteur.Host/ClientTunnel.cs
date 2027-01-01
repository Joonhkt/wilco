using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Tunnel;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Connecteur.Host;

/// <summary>
///     Tunnel from the connector to the core: OUTGOING connection only (no inbound port), WebSocket in mTLS; the core certificate must
///     chain to the pinned internal CA and carry the core role. Cut: retry from 1 to 60 s; orders in progress finish and remain
///     in the journal (the core asks again for their outcome, it never sends them again). The private key only serves TLS: only the fingerprint
///     of the certificate goes into the <see cref="Bonjour" />.
/// </summary>
internal sealed class ClientTunnel(
    OptionsHote options,
    X509Certificate2 certificat,
    X509Certificate2 ac,
    ServiceOrdres service,
    JournalOrdres journal,
    TimeProvider temps,
    ILogger<ClientTunnel> logger,
    Wilco.Connecteur.MiseAJour.DossierMiseAJour? miseAJour = null,
    CancellationToken sansCle = default) : BackgroundService
{
    /// <summary>Renewal requested when the certificate has less than this left (the core refuses earlier).</summary>
    internal static readonly TimeSpan AvantFin = TimeSpan.FromDays(10);

    /// <summary>The certificate is reviewed during the session at this interval (no. 5): renewal requested again, session closed at its
    /// expiry.</summary>
    internal static readonly TimeSpan VerificationCertificat = TimeSpan.FromHours(1);

    /// <summary>Delay without a ping response before considering the core frozen (no. 62).</summary>
    internal static readonly TimeSpan DelaiPing = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     Duration from which a session counts as held: below it, a closing by the core (contract refused, certificate of another
    ///     connector) is a failure and the wait before the next attempt grows; the version's sign of life is only set after it.
    /// </summary>
    internal static readonly TimeSpan SessionTenue = TimeSpan.FromSeconds(30);

    private readonly string _EmpreinteDepart = certificat.Thumbprint;
    private X509Certificate2 _Certificat = certificat;

    /// <summary>Certificate of the next session (replaced after a renewal).</summary>
    internal X509Certificate2 Certificat => _Certificat;

    public override void Dispose()
    {
        // The starting certificate belongs to the caller; only a renewed certificate is ours.
        if (_Certificat.Thumbprint != _EmpreinteDepart)
            _Certificat.Dispose();
        base.Dispose();
    }

    /// <summary>True while a tunnel is open (tests, "etat" command).</summary>
    public bool Connecte { get; private set; }

    /// <summary>
    ///     Keeps the tunnel open until the service stops, or until no core key is active any more (<paramref name="stoppingToken" /> or
    ///     <see cref="TrousseauHote.SansCle" />): the session and its channels (consoles, terminals, files) then end at once, without waiting
    ///     for the core to answer, and none opens again.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var fin = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, sansCle);
        await TenirAsync(fin.Token);
        if (sansCle.IsCancellationRequested)
            logger.LogWarning("Plus aucune clé du cœur active : tunnel fermé jusqu'à un nouvel enrôlement");
    }

    private async Task TenirAsync(CancellationToken stoppingToken)
    {
        var echecs = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            var tenue = false;
            try
            {
                tenue = await SessionAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or InvalidDataException or IOException or AuthenticationException)
            {
                logger.LogWarning("Tunnel vers le cœur indisponible : {Raison}", ex.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException ex)
            {
                // Nobody asked to stop: a cut like another one, the host must not stop with it.
                logger.LogWarning("Tunnel vers le cœur coupé : {Raison}", ex.Message);
            }

            echecs = tenue ? 0 : echecs + 1;
            var attente = AttenteReconnexion.Apres(Math.Max(0, echecs - 1), TimeSpan.FromSeconds(options.ReconnexionMinSecondes),
                TimeSpan.FromSeconds(options.ReconnexionMaxSecondes));
            logger.LogInformation("Nouvel essai du tunnel dans {Attente} s", attente.TotalSeconds);
            try
            {
                await Task.Delay(attente, temps, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>True when the connector itself closed the current session (certificate renewed or expired).</summary>
    private volatile bool _FermeeParLeConnecteur;

    /// <summary>
    ///     One session: connection, hello, service until the cut. True if it held: at least <see cref="SessionTenue" />, or closed by
    ///     the connector itself (renewal, expiry); false if the core closed it right away.
    /// </summary>
    internal async Task<bool> SessionAsync(CancellationToken ct)
    {
        var certificat = _Certificat;
        using var socket = new ClientWebSocket();
        socket.Options.ClientCertificates.Add(certificat);
        socket.Options.RemoteCertificateValidationCallback = (_, serveur, _, erreurs) => ValiderCoeur(serveur as X509Certificate2, erreurs, ac, temps);
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
        socket.Options.KeepAliveTimeout = DelaiPing;
        await socket.ConnectAsync(new Uri(options.Coeur!), ct);

        await using var lien = new LienTrames(socket);
        await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.Bonjour, SerialisationContrat.Ecrire(Bonjour(options.Id!, certificat, journal, lien.TailleMax,
            miseAJour?.Etat()))), ct);
        logger.LogInformation("Tunnel ouvert vers {Coeur}", options.Coeur);
        var ouverte = temps.GetUtcNow();
        _FermeeParLeConnecteur = false;
        Connecte = true;
        using var surveillance = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var echeance = SurveillerCertificatAsync(lien, certificat, surveillance.Token);
        var vivant = SignalerVivantAsync(surveillance.Token);
        try
        {
            await service.ServirAsync(lien, ct);
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidDataException)
        {
            logger.LogWarning("Tunnel coupé : {Raison}", ex.Message);
        }
        finally
        {
            Connecte = false;
            await surveillance.CancelAsync();
            await echeance;
            await vivant;
        }

        return _FermeeParLeConnecteur || temps.GetUtcNow() - ouverte >= SessionTenue || certificat.NotAfter.ToUniversalTime() <= temps.GetUtcNow();
    }

    // Sign of life of this version, awaited by the update tool's health check after a switch: only for a
    // held session (an image that the core closes right away is not healthy).
    private async Task SignalerVivantAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(SessionTenue, temps, ct);
            miseAJour?.SignalerVivant(VersionImage, temps.GetUtcNow());
        }
        catch (OperationCanceledException)
        {
            // Session finie avant d'avoir tenu.
        }
    }

    /// <summary>
    ///     Certificate expiry seen during the session (no. 5): close if it has expired; otherwise renew in its last <see cref="AvantFin" />
    ///     days; next review at the latest at expiry.
    /// </summary>
    internal static (bool Fermer, bool Renouveler, TimeSpan Prochaine) Echeance(DateTimeOffset fin, DateTimeOffset maintenant)
    {
        var restant = fin - maintenant;
        return restant <= TimeSpan.Zero
            ? (true, false, TimeSpan.Zero)
            : (false, restant < AvantFin, restant < VerificationCertificat ? restant : VerificationCertificat);
    }

    // A session held for days asks for its renewal again every hour in the last 10 days, and closes at expiry
    // (the core closes too); never an exception: the end of the session stops it.
    private async Task SurveillerCertificatAsync(LienTrames lien, X509Certificate2 certificat, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var (fermer, renouveler, prochaine) = Echeance(certificat.NotAfter.ToUniversalTime(), temps.GetUtcNow());
                if (fermer)
                {
                    logger.LogWarning("Certificat du tunnel arrivé à échéance : session fermée");
                    _FermeeParLeConnecteur = true;
                    await lien.FermerAsync(WebSocketCloseStatus.PolicyViolation, "Certificat expiré", CancellationToken.None);
                    return;
                }

                if (renouveler)
                    await DemanderRenouvellementAsync(lien, certificat, ct);
                await Task.Delay(prochaine, temps, ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException or InvalidOperationException)
        {
            // Session finished or link down: the reconnection resumes the monitoring.
        }
    }

    /// <summary>
    ///     Renewal: new key born here, request sent through the tunnel; the returned certificate must chain to the CA, carry the
    ///     same connector and the new key; it is written to the state folder (key 0400, <see cref="PaireTls" />) then the session is
    ///     closed to resume with it.
    /// </summary>
    private async Task DemanderRenouvellementAsync(LienTrames lien, X509Certificate2 actuel, CancellationToken ct)
    {
        var cle = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var csr = new CertificateRequest("CN=wilco-connecteur", cle, HashAlgorithmName.SHA256).CreateSigningRequestPem();
        service.CertificatRecu = async charge =>
        {
            service.CertificatRecu = null;
            using (cle)
            {
                if (Renouvele(System.Text.Encoding.UTF8.GetString(charge.Span), cle, actuel) is not { } nouveau)
                {
                    logger.LogWarning("Renouvellement du certificat refusé par le cœur ou invalide");
                    return;
                }

                using (nouveau)
                {
                    if (Adopter(nouveau, cle))
                    {
                        _FermeeParLeConnecteur = true;
                        await lien.FermerAsync(WebSocketCloseStatus.NormalClosure, "Certificat renouvelé", CancellationToken.None);
                    }
                }
            }
        };
        await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.Renouveler, System.Text.Encoding.UTF8.GetBytes(csr)), ct);
    }

    /// <summary>
    ///     Renewed pair written to the state folder (not /etc/wilco-connecteur, read-only), then taken for the next
    ///     session. Writing impossible: the old certificate, still admitted by the core as long as the new one has not been used, is kept and the
    ///     session continues; the next review asks for the renewal again. True if the new pair is adopted.
    /// </summary>
    internal bool Adopter(X509Certificate2 nouveau, ECDsa cle)
    {
        if (!PaireTls.Ecrire(PaireTls.Dossier(options), cle.ExportPkcs8PrivateKeyPem(), nouveau.ExportCertificatePem(), logger))
        {
            logger.LogWarning("Certificat renouvelé non adopté (écriture impossible) : l'ancien est gardé, renouvellement redemandé à la prochaine revue");
            return false;
        }

        _Certificat = X509CertificateLoader.LoadPkcs12(nouveau.CopyWithPrivateKey(cle).Export(X509ContentType.Pkcs12), null);
        logger.LogInformation("Certificat renouvelé jusqu'au {Fin:O} : reprise du tunnel", nouveau.NotAfter.ToUniversalTime());
        return true;
    }

    /// <summary>Renewed certificate accepted: chained to the CA, same connector, new key; null otherwise.</summary>
    internal X509Certificate2? Renouvele(string pem, ECDsa cle, X509Certificate2 actuel)
    {
        if (string.IsNullOrWhiteSpace(pem))
            return null;
        try
        {
            var nouveau = X509Certificate2.CreateFromPem(pem);
            var identite = CertificatsTunnel.Identite(nouveau);
            return CertificatsTunnel.Valider(nouveau, ac, temps.GetUtcNow()) && identite?.Role == RoleCertificat.Connecteur
                && identite.Id == CertificatsTunnel.Identite(actuel)?.Id
                && nouveau.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(cle.ExportSubjectPublicKeyInfo())
                    ? nouveau
                    : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    ///     Version of the running image: that of the assembly, compiled to the published version (<c>-p:Version</c> of the Dockerfiles), "1.0.1.0"
    ///     for 1.0.1.
    /// </summary>
    internal static string VersionImage => typeof(ClientTunnel).Assembly.GetName().Version?.ToString() ?? "?";

    /// <summary>Connector hello: identifier, contract versions (N and N-1), image, FINGERPRINT of the certificate (never its key), journal
    /// head.</summary>
    internal static Bonjour Bonjour(string id, X509Certificate2 certificat, JournalOrdres journal, int tailleMaxTrame = Trame.TailleMaxDefaut,
        EtatMiseAJour? miseAJour = null)
    {
        var versions = VersionsContrat.Courante > 1 ? new[] { VersionsContrat.Courante, VersionsContrat.Courante - 1 } : [VersionsContrat.Courante];
        return new Bonjour(id, versions, VersionImage, Convert.ToHexStringLower(SHA256.HashData(certificat.RawData)), journal.Tete, tailleMaxTrame,
            miseAJour);
    }

    /// <summary>Core certificate: compliant name, chained to the internal CA only, within validity, core role.</summary>
    internal static bool ValiderCoeur(X509Certificate2? serveur, SslPolicyErrors erreurs, X509Certificate2 ac, TimeProvider temps) =>
        (erreurs & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
        && CertificatsTunnel.Valider(serveur, ac, temps.GetUtcNow())
        && CertificatsTunnel.Identite(serveur)?.Role == RoleCertificat.Coeur;
}
