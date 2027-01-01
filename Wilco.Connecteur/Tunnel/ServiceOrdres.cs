using System.Collections.Concurrent;
using System.Text;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Connecteur.Tunnel;

/// <summary>
///     On the connector side: judges and executes the orders received through the tunnel with the local connector (veto, transport), journals
///     each order, accepted or refused, in the chain, and answers the core's repeated outcome requests after a cut without
///     ever executing again: the outcome comes from the journal.
/// </summary>
public sealed class ServiceOrdres(IConnecteurZone connecteur, JournalOrdres journal, ILogger logger)
{
    // Orders being executed (number read without verifying, correlation only): a repeated request does not answer them, the result will follow
    // (no. 41).
    private readonly ConcurrentDictionary<string, byte> _EnExecution = new(StringComparer.Ordinal);

    // Link of the current session: an order finished after a reconnection returns its result there (no. 41, 47).
    private LienTrames? _LienCourant;

    /// <summary>Judges an order or repeated request frame; null for a frame this service does not handle.</summary>
    public async Task<Trame?> TraiterAsync(Trame trame, CancellationToken ct) => (await TraiterAvecFluxAsync(trame, null, ct)).Reponse;

    private async Task<(Trame? Reponse, FluxOuvert? Flux)> TraiterAvecFluxAsync(Trame trame, CanalFlux? canal, CancellationToken ct)
    {
        switch (trame.Type)
        {
            case TypeTrame.Ordre or TypeTrame.Autoriser:
                var (resultat, flux) = await JugerAsync(trame, canal, ct);
                return (new Trame(Trame.CanalOrdres, TypeTrame.Resultat, SerialisationContrat.Ecrire(resultat)), flux);
            case TypeTrame.DemandeIssue:
                var id = Encoding.UTF8.GetString(trame.Charge.Span);
                var (enCours, issue) = IssueConnue(() => _EnExecution.ContainsKey(id), () => NumeroOrdre.EstValide(id) ? journal.Issue(id) : null);
                if (issue is null && enCours)
                    return (null, null); // Still running: never "unknown"; its result will go on the current link.
                return (new Trame(Trame.CanalOrdres, TypeTrame.Issue,
                    SerialisationContrat.Ecrire(issue ?? new Resultat(id, StatutResultat.Erreur, CodesTunnel.Inconnu, null, null, null, null, 0))), null);
            default:
                return (null, null);
        }
    }

    /// <summary>
    ///     State of an order: "running" read first, then the journal. An order is written in the journal before it stops running: read the other
    ///     way round, one that ends in between would look unknown.
    /// </summary>
    internal static (bool EnCours, Resultat? Issue) IssueConnue(Func<bool> enExecution, Func<Resultat?> journal)
    {
        var enCours = enExecution();
        return (enCours, journal());
    }

    /// <summary>
    ///     Serves a link until it closes: each order is judged separately (a slow order does not block the others); a result that can
    ///     no longer leave (cut) stays in the journal, readable by the core's repeated request.
    /// </summary>
    /// <summary>Reception of a certificate renewed by the core; ignored if nobody is waiting for it.</summary>
    public Func<ReadOnlyMemory<byte>, Task>? CertificatRecu { get; set; }

    /// <summary>Announcement of a new core key, judged by the host's keyring; ignored if nobody is waiting for it.</summary>
    public Action<ReadOnlyMemory<byte>>? AnnonceRecue { get; set; }

    /// <summary>Link with the core open (true) or closed (false): offline window of the passkey scopes (remote connector); ignored if absent.</summary>
    public Func<bool, Task>? Lien { get; set; }

    public async Task ServirAsync(LienTrames lien, CancellationToken ct)
    {
        var enCours = new ConcurrentDictionary<Task, byte>();
        var canaux = new MultiplexeurFlux(lien.EnvoyerAsync);
        Volatile.Write(ref _LienCourant, lien);
        if (Lien is { } ouvert)
            await ouvert(true);
        try
        {
            while (await lien.RecevoirAsync(ct) is { } trame)
            {
                if (trame.Canal != Trame.CanalOrdres)
                {
                    canaux.Recevoir(trame); // Unknown channel (already closed): frame dropped.
                    continue;
                }

                if (trame.Type == TypeTrame.AnnonceCle)
                {
                    AnnonceRecue?.Invoke(trame.Charge);
                    continue;
                }

                if (trame.Type == TypeTrame.Certificat)
                {
                    if (CertificatRecu is { } recu)
                        await recu(trame.Charge);
                    continue;
                }

                // Revocation of scopes: handled here, in frame order, before any following frame (no order overtakes it).
                if (trame.Type == TypeTrame.Ordre
                    && Correlation.LireNonVerifie(SerialisationContrat.LireEnveloppe(trame.Charge.Span)) is { Corps: RevoquerPortees })
                {
                    await RepondreAsync(lien, canaux, trame, ct);
                    continue;
                }

                var tache = RepondreAsync(lien, canaux, trame, ct);
                enCours.TryAdd(tache, 0);
                _ = tache.ContinueWith(t => enCours.TryRemove(t, out _), TaskScheduler.Default);
            }
        }
        finally
        {
            // Streams do not survive the link (consoles closed with a message); orders in progress finish (and are journaled) even if
            // the link drops: no execution is abandoned halfway. Link cut: the reconnection does not wait for them to end (no. 47), their
            // result goes on the next link; host stopping (token canceled): we wait for them to finish.
            Interlocked.CompareExchange(ref _LienCourant, null, lien);
            canaux.FermerTous("Tunnel coupé");
            if (Lien is { } ferme)
                await ferme(false);
            if (ct.IsCancellationRequested)
                await Task.WhenAll(enCours.Keys);
        }
    }

    private async Task RepondreAsync(LienTrames lien, MultiplexeurFlux canaux, Trame trame, CancellationToken ct)
    {
        // The channel announced by the order is opened BEFORE reading the next frame: the first data of an upload is not lost.
        // Number read without verifying; if the signature is wrong, the order is refused and the channel closed below.
        CanalFlux? canal = null;
        if (trame.Type == TypeTrame.Ordre && CanalAnnonce(Correlation.LireNonVerifie(SerialisationContrat.LireEnveloppe(trame.Charge.Span))) is { } numero)
        {
            try
            {
                canal = canaux.Ouvrir(numero);
            }
            catch (InvalidOperationException ex)
            {
                logger.LogWarning("Canal {Canal} refusé : {Raison}", numero, ex.Message);
            }
        }

        FluxOuvert? flux = null;
        var numeroSuivi = trame.Type is TypeTrame.Ordre or TypeTrame.Autoriser
            ? Correlation.LireNonVerifie(SerialisationContrat.LireEnveloppe(trame.Charge.Span))?.Id
            : null;
        // Number received twice: only the first one carries the "running" mark, the refused copy never removes it.
        var suivi = numeroSuivi is not null && _EnExecution.TryAdd(numeroSuivi, 0);
        var sortie = lien;
        try
        {
            // Execution detached from the link: a cut does not interrupt a started order (its timeout is that of the order), it finishes and
            // is journaled; only sending the response depends on the link. Without channel, the response goes on the current link (reconnection).
            (Trame? reponse, flux) = await TraiterAvecFluxAsync(trame, canal, CancellationToken.None);
            if (canal is null && Volatile.Read(ref _LienCourant) is { Ouvert: true } courant)
                sortie = courant;
            if (reponse is { } && sortie.Ouvert)
                await sortie.EnvoyerAsync(TenirDansUneTrame(reponse.Value, sortie.TailleMax), sortie == lien ? ct : CancellationToken.None);
            if (flux is { Resultat.Statut: StatutResultat.Ok } && canal is not null)
                await PomperAsync(flux, canal);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            logger.LogInformation("Résultat non remis (lien coupé) : il reste lisible par la redemande du cœur.");
        }
        catch (Exception ex)
        {
            // Never a silently faulted task or a host shutdown: logged, and the core receives an error if it is waiting.
            logger.LogError(ex, "Réponse du tunnel en erreur pour l'ordre {Id}", numeroSuivi);
            await RepondreErreurAsync(sortie, numeroSuivi);
        }
        finally
        {
            if (suivi)
                _EnExecution.TryRemove(numeroSuivi!, out _);
            if (flux is not null)
                await flux.DisposeAsync();
            if (canal is not null)
                await canal.DisposeAsync();
        }
    }

    /// <summary>
    ///     Result bigger than a frame (no. 3): a <see cref="CodesTunnel.ResultatTropGros" /> error goes in its place, instead of an
    ///     exception without response; the order is never replayed.
    /// </summary>
    internal static Trame TenirDansUneTrame(Trame reponse, int tailleMax)
    {
        if (Trame.TailleEntete + reponse.Charge.Length <= tailleMax)
            return reponse;
        var ordre = SerialisationContrat.LireResultat(reponse.Charge.Span)?.Ordre ?? "";
        return new Trame(reponse.Canal, reponse.Type,
            SerialisationContrat.Ecrire(new Resultat(ordre, StatutResultat.Erreur, CodesTunnel.ResultatTropGros, null, null, null, null, 0)));
    }

    private async Task RepondreErreurAsync(LienTrames lien, string? ordre)
    {
        if (ordre is null || !lien.Ouvert)
            return;
        try
        {
            var erreur = new Resultat(ordre, StatutResultat.Erreur, "erreur-connecteur", null, null, null, null, 0);
            await lien.EnvoyerAsync(new Trame(Trame.CanalOrdres, TypeTrame.Resultat, SerialisationContrat.Ecrire(erreur)), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogInformation("Erreur de l'ordre {Id} non remise : {Raison}", ordre, ex.Message);
        }
    }

    private static uint? CanalAnnonce(Ordre? ordre) => ordre?.Corps switch
    {
        OuvrirFlux { Canal: > 0 } flux => flux.Canal,
        Ecriture { Contenu.Canal: > 0 } ecriture => ecriture.Contenu.Canal,
        CommandeNoeud { Entree.Canal: > 0 } commande => commande.Entree.Canal,
        _ => null
    };

    private static Task PomperAsync(FluxOuvert flux, CanalFlux canal) => flux switch
    {
        { Socket: { } socket } => PompeFlux.PomperAsync(socket, canal, CancellationToken.None),
        { Telechargement: { } telechargement } => PompeFlux.PomperAsync(telechargement.Content, canal, CancellationToken.None),
        _ => Task.CompletedTask
    };

    /// <summary>Streamed body of an upload: read on the channel the signed order announces, with the signed type and length.</summary>
    private static Func<HttpContent>? ContenuEnvoye(Ordre? ordre, CanalFlux? canal) =>
        (ordre?.Corps switch { Ecriture e => e.Contenu, CommandeNoeud c => c.Entree, _ => null }) is { } contenu && canal is not null
        && canal.Numero == contenu.Canal
            ? () =>
            {
                var corps = new StreamContent(new CanalLectureStream(canal));
                corps.Headers.TryAddWithoutValidation("Content-Type", contenu.TypeContenu);
                if (contenu.Longueur is { } longueur)
                    corps.Headers.ContentLength = longueur;
                return corps;
            }
            : null;

    /// <summary>Header of an opened download, returned to the core in the result: content type and length.</summary>
    private static JsonElement Entete(ProxmoxDownload telechargement)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { type = telechargement.ContentType, longueur = telechargement.Length }));
        return document.RootElement.Clone();
    }

    private async Task<(Resultat Resultat, FluxOuvert? Flux)> JugerAsync(Trame trame, CanalFlux? canal, CancellationToken ct)
    {
        var enveloppe = SerialisationContrat.LireEnveloppe(trame.Charge.Span);
        var lu = Correlation.LireNonVerifie(enveloppe);
        var correlation = lu?.Id ?? "";
        var corps = trame.Type == TypeTrame.Autoriser ? "autoriser" : CorpsDe(lu);
        Resultat resultat;
        FluxOuvert? flux = null;
        try
        {
            if (enveloppe is null)
            {
                resultat = Refus(correlation, nameof(CodeRefus.Malforme));
            }
            else if (trame.Type == TypeTrame.Autoriser)
            {
                resultat = await connecteur.AutoriserAsync(enveloppe, ct);
            }
            else if (lu?.Corps is OuvrirFlux)
            {
                flux = await connecteur.OuvrirFluxAsync(enveloppe, ct);
                resultat = flux.Resultat;
                if (resultat.Statut == StatutResultat.Ok && canal is null)
                {
                    // A stream without a channel cannot travel through the tunnel.
                    await flux.DisposeAsync();
                    flux = null;
                    resultat = Refus(resultat.Ordre, CodesVeto.FluxRefuse);
                }
                else if (resultat.Statut == StatutResultat.Ok && flux.Telechargement is { } telechargement)
                {
                    resultat = resultat with { Donnees = Entete(telechargement) };
                }
            }
            else
            {
                resultat = await connecteur.ExecuterAsync(enveloppe, ContenuEnvoye(lu, canal), ct);
            }
        }
        catch (ProxmoxTransportException ex)
        {
            resultat = new Resultat(correlation, StatutResultat.Erreur, ex.Code, ex.ProxmoxStatus, ex.Message, null, null, 0)
            {
                StatutApi = ex.StatusCode, Details = ex.Details
            };
        }
        catch (Exception ex) when (lu?.Corps is OuvrirFlux && ex is WebSocketException or HttpRequestException or AuthenticationException or InvalidOperationException)
        {
            logger.LogWarning("Flux de l'ordre {Id} impossible à ouvrir : {Raison}", correlation, ex.Message);
            resultat = new Resultat(correlation, StatutResultat.Erreur, CodesTunnel.FluxImpossible, null, ex.Message, null, null, 0);
        }
        catch (NodeShellHostKeyException ex)
        {
            logger.LogWarning("Ordre {Id} : le nœud montre une autre clé d'hôte ({Empreinte})", correlation, ex.Seen);
            resultat = new Resultat(correlation, StatutResultat.Erreur, CodesTunnel.AutreCleHote, null, null, null, null, 0) { Details = ex.Seen };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Ordre {Id} en erreur dans le connecteur", correlation);
            resultat = new Resultat(correlation, StatutResultat.Erreur, "erreur-connecteur", null, null, null, null, 0);
        }

        if (resultat.Statut != StatutResultat.Ok)
        {
            if (flux is not null)
                await flux.DisposeAsync();
            flux = null;
        }

        // Refusal by the verifier: returned without number (unauthentic payload); the core finds it through the correlation.
        journal.Noter(resultat.Ordre, resultat.Ordre.Length > 0 ? lu?.Datacenter ?? "" : "", corps, resultat);
        return (resultat.Ordre.Length > 0 ? resultat : resultat with { Ordre = correlation }, flux);
    }

    private static Resultat Refus(string ordre, string code) => new(ordre, StatutResultat.Refuse, code, null, null, null, null, 0);

    private static string CorpsDe(Ordre? ordre) => ordre?.Corps switch
    {
        Ecriture => "ecriture",
        Lecture => "lecture",
        Geste => "geste",
        CommandeNoeud => "commandeNoeud",
        OuvrirFlux => "ouvrirFlux",
        Provisionner => "provisionner",
        Config => "config",
        LectureCarte => "lectureCarte",
        ProvisionnerZone => "provisionnerZone",
        MiseAJourImage => "miseAJourImage",
        _ => "?"
    };
}
