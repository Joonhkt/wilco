using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Tunnel;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Tunnel;

/// <summary>
///     Remote connector seen from the core: signed orders go through the tunnel the connector opened (the core opens
///     nothing towards a production). On a cut, in-flight orders become "unknown outcome" and are NEVER sent again; when
///     the connector comes back, the core only asks again for their outcome, kept 15 min by the connector.
/// </summary>
public sealed class ConnecteurDistant(string id, TimeProvider temps, ILogger<ConnecteurDistant> logger, RegistreConnecteurs? registre = null)
    : IConnecteurZone
{
    /// <summary>
    ///     An unknown outcome is asked again at each connection for this long: the longest order (upload of a file), then the 15 min the connector keeps an
    ///     outcome. Later, nobody has the answer.
    /// </summary>
    internal static readonly TimeSpan GardeInconnus = TimeSpan.FromSeconds(ConnecteurLocal.DelaiEnvoiMaxSecondes) + TimeSpan.FromMinutes(15);

    private readonly Lock _Verrou = new();
    private readonly OrdresEnVol _EnVol = new(temps);
    private readonly ConcurrentDictionary<string, Attente> _Attentes = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _Inconnus = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _Revoquees = new(StringComparer.Ordinal);
    private Func<IReadOnlyList<PorteeRevoquee>, EnveloppeSignee>? _SignerRevocation;
    private LienTrames? _Lien;
    private MultiplexeurFlux? _Canaux;
    private int _Compteur;
    private int _VersionRevocations;

    public string Id { get; } = id;

    /// <summary>True as long as a tunnel of this connector is open.</summary>
    public bool Connecte => _Lien is { Ouvert: true };

    /// <summary>Hello of the current session (or of the last one).</summary>
    public Bonjour? Bonjour { get; private set; }

    /// <summary>Update: stated in the Hello, then read again in the response to a request; null without update tool.</summary>
    public EtatMiseAJour? MiseAJour { get; set; }

    /// <summary>Last message received from the connector (Health: "silent connector" after 2 min).</summary>
    public DateTimeOffset? DernierContact { get; private set; }

    /// <summary>Opening of the tunnel of the current session (wilco status page: "connected since").</summary>
    public DateTimeOffset? ConnecteDepuis { get; private set; }

    /// <summary>Expiry of the client certificate presented when the tunnel opened (wilco status page, alert under N days).</summary>
    public DateTimeOffset? CertificatExpire { get; private set; }

    /// <summary>Address the tunnel was opened from (panel of the Status page, never a secret).</summary>
    public string? Adresse { get; private set; }

    /// <summary>Records what the certificate and the connection say about this connector, before <see cref="ServirAsync" />.</summary>
    public void NoterConnexion(DateTimeOffset certificatExpire, string? adresse)
    {
        CertificatExpire = certificatExpire;
        Adresse = adresse;
    }

    /// <summary>Step of an order sent to this connector, null if it is not (or no longer) tracked.</summary>
    /// <summary>Callers waiting for the result of an order (tests: no wait kept after a canceled send).</summary>
    internal int AttentesEnCours => _Attentes.Count;

    public EtatOrdreEnVol? EtatOrdre(string ordre) => _EnVol.Etat(ordre);

    /// <summary>Outcome received for an order (including through the repeated request after a cut), null otherwise.</summary>
    public Resultat? IssueDe(string ordre) => _EnVol.ResultatDe(ordre);

    public uint ReserverCanal()
    {
        uint numero;
        do
        {
            numero = unchecked((uint)Interlocked.Increment(ref _Compteur));
        }
        while (numero == Trame.CanalOrdres);
        return numero;
    }

    /// <summary>
    ///     Write (streamed body included): a file upload goes on the channel that the signed order announces, at the same time as the order,
    ///     and is only awaited at the end of the upload (the write timeout is added to that of the order).
    /// </summary>
    public async Task<Resultat> ExecuterAsync(EnveloppeSignee enveloppe, Func<HttpContent>? flux, CancellationToken ct)
    {
        if (flux is null)
            return await EnvoyerAsync(TypeTrame.Ordre, enveloppe, ct);

        var ordre = Correlation.LireNonVerifie(enveloppe);
        var numero = ordre?.Id ?? "";
        // Body of a file upload, or standard input of a node command (root password of "join"): never in the order.
        if ((ordre?.Corps switch { Ecriture e => e.Contenu, CommandeNoeud c => c.Entree, _ => null }) is not { } contenu)
            return Erreur(numero, nameof(CodeRefus.Malforme));
        if (_Canaux is not { } canaux || !Connecte)
            return Erreur(numero, CodesTunnel.Absent);
        CanalFlux canal;
        try
        {
            canal = canaux.Ouvrir(contenu.Canal);
        }
        catch (InvalidOperationException)
        {
            return Erreur(numero, CodesTunnel.Absent);
        }

        using var arret = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var envoi = Task.CompletedTask;
        try
        {
            return await EnvoyerAsync(TypeTrame.Ordre, enveloppe, ct, () => envoi = EnvoyerContenuAsync(flux, canal, arret.Token));
        }
        finally
        {
            await arret.CancelAsync();
            await envoi;
            await canal.DisposeAsync();
        }
    }

    /// <summary>
    ///     Opens a stream through a tunnel channel: the signed order (<see cref="OuvrirFlux" />) goes on channel 0, the connector opens the
    ///     upstream socket (or the download) and answers; then the bytes flow on the channel. The core opens nothing towards Proxmox.
    /// </summary>
    public async Task<FluxOuvert> OuvrirFluxAsync(EnveloppeSignee enveloppe, CancellationToken ct)
    {
        var ordre = Correlation.LireNonVerifie(enveloppe);
        var numero = ordre?.Id ?? "";
        if (ordre?.Corps is not OuvrirFlux { Canal: > 0 } flux)
            return new FluxOuvert(Erreur(numero, nameof(CodeRefus.Malforme)));
        if (_Canaux is not { } canaux || !Connecte)
            return new FluxOuvert(Erreur(numero, CodesTunnel.Absent));
        CanalFlux canal;
        try
        {
            canal = canaux.Ouvrir(flux.Canal);
        }
        catch (InvalidOperationException)
        {
            return new FluxOuvert(Erreur(numero, CodesTunnel.Absent));
        }

        Resultat resultat;
        try
        {
            resultat = await EnvoyerAsync(TypeTrame.Ordre, enveloppe, ct, canalOuvert: true);
        }
        catch
        {
            await canal.DisposeAsync();
            throw;
        }

        if (resultat.Statut != StatutResultat.Ok)
        {
            await canal.DisposeAsync();
            return resultat.Code == CodesTunnel.FluxImpossible
                ? throw new WebSocketException(resultat.Raison ?? "Connexion impossible")
                : new FluxOuvert(resultat);
        }

        return ReglesFlux.EstSocket(flux.Nature)
            ? new FluxOuvert(resultat, new WebSocketCanal(canal))
            : new FluxOuvert(resultat, null, Telechargement(resultat, canal));
    }

    private static ProxmoxDownload Telechargement(Resultat resultat, CanalFlux canal)
    {
        string? type = null;
        long? longueur = null;
        if (resultat.Donnees is { ValueKind: JsonValueKind.Object } entete)
        {
            type = entete.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            longueur = entete.TryGetProperty("longueur", out var l) && l.ValueKind == JsonValueKind.Number ? l.GetInt64() : null;
        }

        var flux = new CanalLectureStream(canal);
        var reponse = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(flux) };
        reponse.Content.Headers.ContentType = MediaTypeHeaderValue.TryParse(type, out var contentType) ? contentType : new MediaTypeHeaderValue("application/octet-stream");
        reponse.Content.Headers.ContentLength = longueur;
        return new ProxmoxDownload(new HttpRequestMessage(HttpMethod.Get, "/"), reponse, flux);
    }

    private static async Task EnvoyerContenuAsync(Func<HttpContent> flux, CanalFlux canal, CancellationToken ct)
    {
        try
        {
            using var contenu = flux();
            await using var sortie = new CanalEcritureStream(canal);
            await contenu.CopyToAsync(sortie, ct);
            await sortie.TerminerAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The cause (upload interrupted on the browser side, channel closed by the connector, tunnel cut) can be read in the order's result.
        }
    }

    public Task<Resultat> AutoriserAsync(EnveloppeSignee enveloppe, CancellationToken ct) => EnvoyerAsync(TypeTrame.Autoriser, enveloppe, ct);

    /// <summary>
    ///     Serves the tunnel opened by this connector until it closes (one session at a time: a new one replaces the old one). At the start,
    ///     asks again for the outcome of the cut orders; at the end, in-flight orders become unknown outcome.
    ///     <paramref name="admis" />: is the certificate of this session still admitted? Asked once the link is in place, where <see cref="FermerAsync" /> sees
    ///     it: a connector removed since its admission is never served.
    /// </summary>
    public async Task ServirAsync(LienTrames lien, Bonjour bonjour, CancellationToken ct, Func<string, string?>? renouveler = null,
        Func<IReadOnlyList<EnveloppeSignee>>? annonces = null, Func<bool>? admis = null)
    {
        LienTrames? ancien;
        var canaux = new MultiplexeurFlux(lien.EnvoyerAsync);
        var envoyees = annonces?.Invoke() ?? [];
        var versionRevocations = Volatile.Read(ref _VersionRevocations);
        try
        {
            // Core keys announced during the overlap, then revoked scopes: sent BEFORE the link serves the
            // orders, no order can overtake them (the connector processes them in frame order).
            foreach (var annonce in envoyees)
                await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.AnnonceCle, SerialisationContrat.Ecrire(annonce)), ct);
            await EnvoyerRevocationsAsync(lien, ct, relire: bonjour.Approbation == Approbations.Coeur || registre?.RevocationsActives?.Invoke() != false);
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidDataException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogInformation("Tunnel du connecteur {Connecteur} fermé à l'ouverture : {Raison}", Id, ex.Message);
            return;
        }

        lock (_Verrou)
        {
            ancien = _Lien;
            _Lien = lien;
            _Canaux = canaux;
            Bonjour = bonjour;
            MiseAJour = bonjour.MiseAJour;
            DernierContact = ConnecteDepuis = temps.GetUtcNow();
        }

        var sorti = admis?.Invoke() == false;
        if (sorti)
            Couper(lien);
        if (ancien is not null)
            await ancien.FermerAsync(WebSocketCloseStatus.PolicyViolation, "Remplacé par une nouvelle connexion", ct);
        if (sorti)
        {
            logger.LogWarning("Tunnel du connecteur {Connecteur} refermé : sorti pendant l'ouverture", Id);
            await lien.FermerAsync(WebSocketCloseStatus.PolicyViolation, "Connecteur sorti", ct);
            return;
        }

        try
        {
            // Rotation or revocation that happened between the first send and the setting of the link: it could not be pushed, sent again here
            // (an announcement or a revocation received twice changes nothing on the connector).
            foreach (var annonce in annonces?.Invoke() ?? [])
                if (!envoyees.Contains(annonce))
                    await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.AnnonceCle, SerialisationContrat.Ecrire(annonce)), ct);
            if (Volatile.Read(ref _VersionRevocations) != versionRevocations)
                await EnvoyerRevocationsAsync(lien, ct);

            foreach (var ancienne in _Inconnus.Where(i => temps.GetUtcNow() - i.Value > GardeInconnus).Select(i => i.Key).ToList())
                _Inconnus.TryRemove(ancienne, out _);
            foreach (var inconnu in _Inconnus.Keys)
                await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.DemandeIssue, Encoding.UTF8.GetBytes(inconnu)), ct);

            while (await lien.RecevoirAsync(ct) is { } trame)
            {
                DernierContact = temps.GetUtcNow();
                if (trame.Canal != Trame.CanalOrdres)
                {
                    canaux.Recevoir(trame);
                    continue;
                }

                if (trame.Canal == Trame.CanalOrdres && trame.Type == TypeTrame.Renouveler)
                {
                    // Certificate renewal: judged by the enrollment from the certificate of THIS session; empty = refused.
                    var pem = renouveler?.Invoke(Encoding.UTF8.GetString(trame.Charge.Span)) ?? "";
                    await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.Certificat, Encoding.UTF8.GetBytes(pem)), ct);
                    continue;
                }

                if (trame.Type is TypeTrame.Resultat or TypeTrame.Issue
                    && SerialisationContrat.LireResultat(trame.Charge.Span) is { } resultat)
                    Recevoir(resultat);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidDataException or OperationCanceledException)
        {
            logger.LogInformation("Tunnel du connecteur {Connecteur} fermé : {Raison}", Id, ex.Message);
        }
        finally
        {
            // Last instant when the tunnel was alive: the silence is counted from there (Health and wilco status).
            DernierContact = temps.GetUtcNow();
            // Consoles and uploads closed with a message; in-flight orders become unknown outcome.
            canaux.FermerTous("Connecteur coupé");
            Couper(lien);
        }
    }

    /// <summary>Pushes the announcement of a new core key if the tunnel is open (otherwise it goes at the next connection). True if sent.</summary>
    public async Task<bool> AnnoncerAsync(EnveloppeSignee annonce, CancellationToken ct)
    {
        if (_Lien is not { Ouvert: true } lien)
            return false;
        try
        {
            await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.AnnonceCle, SerialisationContrat.Ecrire(annonce)), ct);
            return true;
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidDataException or ObjectDisposedException)
        {
            logger.LogWarning("Annonce de la clé du cœur non envoyée au connecteur {Connecteur} : {Raison}", Id, ex.Message);
            return false;
        }
    }

    /// <summary>
    ///     Passkey scopes revoked by the core: kept until their end and sent again at each reconnection (the connector keeps them,
    ///     sending again changes nothing); pushed right away if the tunnel is open. <paramref name="signer" /> signs the order with the
    ///     current core key, at send time (rotation included).
    /// </summary>
    public void Revoquer(IEnumerable<PorteeRevoquee> portees, Func<IReadOnlyList<PorteeRevoquee>, EnveloppeSignee>? signer = null)
    {
        if (signer is not null)
            _SignerRevocation = signer;
        var liste = portees.ToList();
        foreach (var portee in liste)
            _Revoquees[portee.Id] = portee.Fin;
        Interlocked.Increment(ref _VersionRevocations);
        _ = GarderPuisPousserAsync(liste);
    }

    /// <summary>Database first (a core restart loses none), then pushed if the tunnel is open.</summary>
    private async Task GarderPuisPousserAsync(IReadOnlyList<PorteeRevoquee> portees)
    {
        if (registre?.Revocations is { } magasin)
        {
            try
            {
                await magasin.KeepAsync(Id, portees, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                logger.LogError(ex, "Révocation de portées non gardée en base pour le connecteur {Connecteur} (gardée en mémoire)", Id);
            }
        }

        if (_Lien is { Ouvert: true } lien)
            await PousserRevocationsAsync(lien);
    }

    /// <summary>Signature of the revocation order: the one given with the revocation, otherwise the registry's (core restarted).</summary>
    private Func<IReadOnlyList<PorteeRevoquee>, EnveloppeSignee>? Signataire() =>
        _SignerRevocation ?? (registre?.SignerRevocation is { } signer ? lot => signer(Id, lot) : null);

    /// <summary>Revoked scopes still kept for this connector.</summary>
    public IReadOnlyCollection<string> Revoquees => [.. _Revoquees.Keys];

    private async Task PousserRevocationsAsync(LienTrames lien)
    {
        try
        {
            await EnvoyerRevocationsAsync(lien, CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            logger.LogWarning("Révocation de portées non envoyée au connecteur {Connecteur} (renvoyée à la reconnexion) : {Raison}", Id, ex.Message);
        }
    }

    private async Task EnvoyerRevocationsAsync(LienTrames lien, CancellationToken ct, bool relire = false)
    {
        // Tunnel opening: those kept in the database read again; unreadable database, the tunnel closes (no order goes through without them).
        if (relire && registre?.Revocations is { } magasin)
        {
            try
            {
                foreach (var gardee in await magasin.PendingAsync(Id, ct))
                    _Revoquees.TryAdd(gardee.Id, gardee.Fin);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                logger.LogError(ex, "Révocations de portées illisibles pour le connecteur {Connecteur} : tunnel refermé", Id);
                throw new InvalidDataException("Révocations de portées illisibles", ex);
            }
        }

        var maintenant = temps.GetUtcNow();
        foreach (var finie in _Revoquees.Where(r => r.Value <= maintenant).Select(r => r.Key).ToList())
            _Revoquees.TryRemove(finie, out _);
        if (Signataire() is not { } signer || _Revoquees.IsEmpty)
            return;
        foreach (var lot in _Revoquees.Select(r => new PorteeRevoquee(r.Key, r.Value)).Chunk(Wilco.Connecteur.Zone.Passkeys.RevocationsPortees.ParOrdreMax))
            await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.Ordre, SerialisationContrat.Ecrire(signer(lot))), ct);
    }

    /// <summary>Closes the current tunnel (connector removed): its in-flight orders become unknown outcome.</summary>
    public async Task FermerAsync(string raison)
    {
        if (_Lien is { } lien)
        {
            await lien.FermerAsync(WebSocketCloseStatus.PolicyViolation, raison, CancellationToken.None);
            Couper(lien);
        }
    }

    private async Task<Resultat> EnvoyerAsync(TypeTrame type, EnveloppeSignee enveloppe, CancellationToken ct, Action? apresEnvoi = null,
        bool canalOuvert = false)
    {
        // Number read without verifying (the core has just signed it): correlation only.
        var ordre = Correlation.LireNonVerifie(enveloppe);
        var numero = ordre?.Id ?? "";
        var lien = _Lien;
        if (ordre is null || lien is not { Ouvert: true })
            return Erreur(numero, CodesTunnel.Absent);
        var charge = SerialisationContrat.Ecrire(enveloppe);
        // Beyond the connector's frame, it would close the link: refused here, before leaving.
        if (Trame.TailleEntete + charge.Length > lien.TailleMax)
            return Erreur(numero, CodesTunnel.OrdreTropGros);
        var lecture = ordre.Corps is Lecture or LectureCarte;
        if (!_EnVol.Envoyer(numero, lecture))
            return Erreur(numero, CodesTunnel.IssueInconnue); // Already sent once: never sent again.

        var attente = new TaskCompletionSource<Resultat>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A stream (channel) or a read dies with its session; a write, an action, a command follow the new one (no. 41).
        _Attentes[numero] = new Attente(attente, lien, !lecture && !canalOuvert && apresEnvoi is null);
        try
        {
            await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, type, charge), ct);
            apresEnvoi?.Invoke();
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or IOException)
        {
            // Sent or not: unknown. Unknown outcome, asked again on return, never replayed.
            Couper(lien);
        }
        catch
        {
            // Canceled before or during the send: nobody is waiting for this result any more (the wait stayed kept, with its link, forever).
            _Attentes.TryRemove(numero, out _);
            throw;
        }

        try
        {
            // No result before expiry + the execution timeout (write, command, stream; 5 s at least): outcome to be asked again.
            var delai = ordre.Expire - temps.GetUtcNow() + DelaiExecution(ordre.Corps);
            var resultat = await attente.Task.WaitAsync(delai > TimeSpan.Zero ? delai : TimeSpan.FromSeconds(5), temps, ct);
            return resultat.Statut == StatutResultat.Erreur && resultat.StatutApi is { } statutApi
                ? throw new ProxmoxTransportException(resultat.Code ?? "", resultat.Raison ?? "", statutApi, resultat.StatutHttp, resultat.Details, null)
                : resultat;
        }
        catch (TimeoutException)
        {
            _Inconnus.TryAdd(numero, temps.GetUtcNow());
            return Erreur(numero, CodesTunnel.Delai);
        }
        finally
        {
            _Attentes.TryRemove(numero, out _);
        }
    }

    /// <summary>
    ///     Execution timeout beyond the validity (no. 7, 49, 77): the connector runs to completion even after expiry; the core
    ///     therefore waits at least for the timeout the order gives it, otherwise a slow order would pass for lost while it is being done.
    /// </summary>
    internal static TimeSpan DelaiExecution(CorpsOrdre? corps)
    {
        var secondes = corps switch
        {
            Ecriture e => e.DelaiSecondes,
            CommandeNoeud c => c.DelaiSecondes,
            OuvrirFlux f => f.DelaiSecondes,
            Lecture l => l.DelaiSecondes,
            ProvisionnerZone p => p.DelaiSecondes,
            _ => null
        };
        return TimeSpan.FromSeconds(Math.Max(5, secondes ?? 0));
    }

    private void Recevoir(Resultat resultat)
    {
        _EnVol.Terminer(resultat);
        _Inconnus.TryRemove(resultat.Ordre, out _);
        if (_Attentes.TryGetValue(resultat.Ordre, out var attente))
            attente.Tache.TrySetResult(resultat);
        if (resultat.Code == CodesTunnel.Inconnu)
            logger.LogWarning("Ordre {Id} jamais reçu par le connecteur {Connecteur} : non exécuté", resultat.Ordre, Id);
    }

    private void Couper(LienTrames lien)
    {
        LienTrames? nouveau;
        lock (_Verrou)
        {
            nouveau = _Lien;
            if (ReferenceEquals(nouveau, lien))
            {
                _Lien = null;
                _Canaux = null;
                nouveau = null;
            }
        }

        if (nouveau is null)
        {
            // No more tunnel: every in-flight order becomes unknown outcome (asked again on return, never replayed).
            foreach (var numero in _EnVol.Couper())
                _Inconnus.TryAdd(numero, temps.GetUtcNow());
            foreach (var (numero, attente) in _Attentes)
                attente.Tache.TrySetResult(Erreur(numero, CodesTunnel.IssueInconnue));
            return;
        }

        // Session replaced (no. 41): its orders become unknown outcome and their outcome is asked right away on the new one,
        // the caller is still waiting; a stream or a read dies with its session.
        var ancienne = _Attentes.Where(a => ReferenceEquals(a.Value.Lien, lien)).ToList();
        _EnVol.Couper(ancienne.Select(a => a.Key));
        foreach (var (numero, attente) in ancienne)
        {
            if (!attente.Redemandable)
            {
                attente.Tache.TrySetResult(Erreur(numero, CodesTunnel.IssueInconnue));
                continue;
            }

            _Inconnus.TryAdd(numero, temps.GetUtcNow());
            _ = RedemanderAsync(nouveau, numero);
        }
    }

    private async Task RedemanderAsync(LienTrames lien, string numero)
    {
        try
        {
            await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.DemandeIssue, Encoding.UTF8.GetBytes(numero)), CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            logger.LogInformation("Issue de l'ordre {Id} non redemandée au connecteur {Connecteur} : {Raison}", numero, Id, ex.Message);
        }
    }

    private sealed record Attente(TaskCompletionSource<Resultat> Tache, LienTrames Lien, bool Redemandable);

    private static Resultat Erreur(string ordre, string code) => new(ordre, StatutResultat.Erreur, code, null, null, null, null, 0);
}

/// <summary>Remote connectors known to the core, by identifier (that of their certificate).</summary>
public sealed class RegistreConnecteurs(TimeProvider temps, ILoggerFactory journaux, Wilco.Api.Data.IPasskeyRemoteRevocationStore? revocations = null)
{
    private readonly ConcurrentDictionary<string, ConnecteurDistant> _Connecteurs = new(StringComparer.Ordinal);

    /// <summary>Revoked scopes kept in the database for the remote connectors; null: in memory only.</summary>
    public Wilco.Api.Data.IPasskeyRemoteRevocationStore? Revocations { get; } = revocations;

    /// <summary>
    ///     Signs a revocation order for a connector with the current core key (set at startup by the client factory): the
    ///     revocations kept in the database go out on reconnection even if none was raised since the restart.
    /// </summary>
    public Func<string, IReadOnlyList<PorteeRevoquee>, EnveloppeSignee>? SignerRevocation { get; set; }

    /// <summary>True under "Production arming by passkey" (set by the client factory); off, the database is not read again.</summary>
    public Func<bool>? RevocationsActives { get; set; }

    /// <summary>Remote connector <paramref name="id" /> (created at the first tunnel or the first order).</summary>
    public ConnecteurDistant Obtenir(string id) =>
        _Connecteurs.GetOrAdd(id, i => new ConnecteurDistant(i, temps, journaux.CreateLogger<ConnecteurDistant>(), this));

    /// <summary>Connecteurs connus.</summary>
    public IReadOnlyCollection<ConnecteurDistant> Tous => [.. _Connecteurs.Values];
}
