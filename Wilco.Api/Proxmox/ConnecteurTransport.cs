using System.Text.Json;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;
using static Entities.Localization.Text;

namespace Wilco.Api.Proxmox;

/// <summary>
///     Transport of a <c>CreateWriter</c> client: every change becomes an <see cref="Ordre" /> signed by the core,
///     executed by the connector of the zone, the only holder of the real transport; the core has no other path to Proxmox. Reads
///     go through the connector's allow list.
/// </summary>
internal sealed class ConnecteurTransport(
    DatacenterRecord datacenter,
    AppUser user,
    IProxmoxTransport lecture,
    IConnecteurZone connecteur,
    EmetteurOrdres emetteur,
    Action? connaitre = null) : IProxmoxTransport
{
    public async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct)
    {
        if (!ProxmoxPaths.IsSafePath(path))
            throw ProxmoxTransportException.UnsafePath(Messages.Error_Validation_Data);
        if (method == HttpMethod.Get || method == HttpMethod.Head)
            return await lecture.SendAsync(method, path, form, body, timeout, ct);

        // Datacenter connection handed to the connector again (a datacenter changed during a long job: its current configuration).
        connaitre?.Invoke();
        // Streamed body (file upload): in memory it is passed as is; over a tunnel it goes on a reserved channel, whose number,
        // content type and length are signed with the order.
        ContenuEnvoye? envoi = null;
        if (body is not null && connecteur.ReserverCanal() is > 0 and var canal)
        {
            var contenu = body();
            envoi = new ContenuEnvoye(canal, contenu.Headers.ContentType?.ToString() ?? "application/octet-stream", contenu.Headers.ContentLength);
            body = () => contenu;
        }

        var champs = (form ?? []).Where(kv => kv.Value is not null).Select(kv => new ChampFormulaire(kv.Key, kv.Value!)).ToList();
        var corps = new Ecriture(datacenter.Kind == EndpointKind.Pbs ? CibleEcriture.Pbs : CibleEcriture.Pve, method.Method, path, champs,
            (int)Math.Ceiling(timeout.TotalSeconds), envoi);
        var resultat = await emetteur.EnvoyerAsync(datacenter, user, corps, (enveloppe, token) => connecteur.ExecuterAsync(enveloppe, body, token), ct);
        return Enveloppe(resultat.Donnees);
    }

    /// <summary>Download of a backup file: the connector opens it (in-memory stream or tunnel channel), the core reads it.</summary>
    public async Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct)
    {
        var chemin = ProxmoxPaths.WithQuery(path, query).TrimStart('/');
        if (!ProxmoxPaths.IsSafePath(chemin))
            throw ProxmoxTransportException.UnsafePath(Messages.Error_Validation_Data);
        connaitre?.Invoke();
        var corps = new OuvrirFlux(NatureFlux.Telechargement, chemin, connecteur.ReserverCanal(), (int)Math.Ceiling(timeout.TotalSeconds));
        var flux = await emetteur.OuvrirAsync(datacenter, user, corps, connecteur.OuvrirFluxAsync, ct);
        return flux.Telechargement!;
    }

    public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => lecture.ProbeEntryPointsAsync(timeout, ct);

    /// <summary>"{ data }" response rebuilt from the raw <c>data</c> of the result: the core parsers do not change.</summary>
    internal static JsonElement Enveloppe(JsonElement? donnees)
    {
        using var document = JsonDocument.Parse(donnees is { } data ? $"{{\"data\":{data.GetRawText()}}}" : "{\"data\":null}");
        return document.RootElement.Clone();
    }
}

/// <summary>
///     An order ready to leave: with its proof or the word of the core, or already refused here (<paramref name="Refus" />).
/// </summary>
/// <param name="Ordre">The order.</param>
/// <param name="Refus">Refusal of the core itself: the order does not leave.</param>
/// <param name="Fin">End of the signature of a screen: it closes then.</param>
/// <param name="Suite">What to do with its result.</param>
internal sealed record OrdreComplet(Ordre Ordre, Resultat? Refus = null, DateTimeOffset? Fin = null, Action<Resultat>? Suite = null);

/// <summary>
///     Emission of the core's orders (all-in-one): builds the order (number, emission, expiry from the setting, recipient, issuer,
///     scope), signs it, sends it, and translates a connector refusal into the usual error ("read only" if not armed).
///     <paramref name="suivi" /> receives each result (audit of the token used); it must never throw.
/// </summary>
internal sealed class EmetteurOrdres(
    string connecteur,
    SignataireOrdres signataire,
    ArmementCoeur armement,
    Func<TimeSpan> validite,
    TimeProvider temps,
    Func<DatacenterRecord, AppUser, Resultat, Task>? suivi = null,
    Func<DatacenterRecord, AppUser, Ordre, CancellationToken, Task<OrdreComplet>>? completer = null)
{
    /// <summary>
    ///     Order completed for a remote connector: the passkey proof that covers it ("Production arming by passkey"), checked again and counted over there,
    ///     or the word of the core. Without either, the order goes as is (the connector refuses it if it writes).
    /// </summary>
    private async Task<OrdreComplet> CompleterAsync(DatacenterRecord datacenter, AppUser user, Ordre ordre, CancellationToken ct) =>
        completer is null ? new OrdreComplet(ordre) : await completer(datacenter, user, ordre, ct);

    /// <summary>
    ///     Order of an API key revoked in the meantime (long job): refused before it is signed, for a local or remote connector, exempted
    ///     writes included; read again at each order, so the job stops at its next write. Its closing steps still pass
    ///     (<see cref="OperationScope.Closing" />): noout removed, HA maintenance left.
    /// </summary>
    private async Task RefuserCleRevoqueeAsync(AppUser user, CancellationToken ct)
    {
        if (user.TokenId is not null && !OperationScope.Closing && await armement.CleRevoqueeAsync(user, ct))
            throw ApiException.Forbidden(Messages.Error_ApiToken_Revoked);
    }

    /// <summary>
    ///     Author of an order: system for a technical user (<c>system</c>, <c>system:*</c>), automation for a scheduled or automatic action
    ///     launched by a person (<see cref="AppUser.Automated" />, <c>!auto</c> token), person otherwise.
    /// </summary>
    internal static Emetteur EmetteurDe(AppUser user) => new(user.Id, user.Email,
        Wilco.Connecteur.Identite.JetonEcriture.IsSystem(user.Id) ? NatureEmetteur.Systeme : user.Automated ? NatureEmetteur.Auto : NatureEmetteur.Personne,
        ArmingService.CurrentJobId, OperationScope.Current, user.PortalClient);

    /// <summary>Signs and sends a change. <paramref name="demande" />: for the arming question, the action asked (<see cref="ArmementCoeur.NumeroterAsync" />).</summary>
    public async Task<Resultat> EnvoyerAsync(DatacenterRecord datacenter, AppUser user, CorpsOrdre corps,
        Func<EnveloppeSignee, CancellationToken, Task<Resultat>> envoyer, CancellationToken ct, OperationCode? demande = null)
    {
        await RefuserCleRevoqueeAsync(user, ct);
        // Every change goes through here (screen, MCP, job, schedule, remote connector): without a writable audit, the order never leaves.
        if (!EstLecture(corps))
            await armement.ExigerAuditAsync(ct);
        using var portee = armement.Ouvrir(user, datacenter);
        var emis = temps.GetUtcNow();
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), emis, emis + validite(), connecteur, datacenter.Id,
            EmetteurDe(user), portee.Id, corps);
        var complet = await CompleterAsync(datacenter, user, await armement.NumeroterAsync(user, datacenter, ordre, demande, ct), ct);
        ordre = complet.Ordre;
        var resultat = await PartirAsync(ordre, complet.Refus is { } refus ? (_, _) => Task.FromResult(refus) : envoyer, r => r, ct);
        complet.Suite?.Invoke(resultat);
        if (suivi is not null && resultat.Jeton is not null)
            await suivi(datacenter, user, resultat);
        return resultat.Statut == StatutResultat.Ok
            ? resultat
            : throw RefusOuverture(resultat, datacenter, user, ordre) ?? RefusArme(resultat, datacenter, user) ?? Refus(resultat, datacenter, corps);
    }

    /// <summary>Signs and sends the order. Refused, or without an answer (it may have run), it closes its operation number: no other order leaves with it.</summary>
    private async Task<T> PartirAsync<T>(Ordre ordre, Func<EnveloppeSignee, CancellationToken, Task<T>> envoyer, Func<T, Resultat> lire, CancellationToken ct)
    {
        var clos = true;
        try
        {
            var recu = await envoyer(signataire.Signer(ordre), ct);
            clos = lire(recu) is { Statut: StatutResultat.Refuse } or { Code: CodesTunnel.Absent or CodesTunnel.Delai or CodesTunnel.Inconnu or CodesTunnel.IssueInconnue };
            return recu;
        }
        catch (ProxmoxTransportException e) when (e.ProxmoxStatus is not null)
        {
            clos = false;
            throw;
        }
        finally
        {
            if (clos && ordre.Emetteur.NumeroOperation is { } numero)
                OperationScope.Direct?.Close(numero);
        }
    }

    /// <summary>
    ///     Screen, terminal or backup file without its signature, on a production armed by passkey: the person signs it, an API key never can; null in every
    ///     other case.
    /// </summary>
    private ApiException? RefusOuverture(Resultat resultat, DatacenterRecord datacenter, AppUser user, Ordre ordre)
    {
        if (resultat.Code is not (CodesVeto.NonArme or CodesPasskey.PorteeDepassee or CodesPasskey.PorteeRevoquee) || !armement.PasskeyExigee(datacenter)
            || OuvertureSignee.De(ordre, ArmementCoeur.EcritureDe(ordre)) is null)
            return null;
        if (user.TokenId is not null)
            return ApiException.Forbidden(Messages.Error_ApiToken_NoOpening);
        // Revoked on the remote connector: forgotten here too, otherwise it would still count as signed.
        if (resultat.Code == CodesPasskey.PorteeRevoquee)
            armement.Oublier(user, datacenter);
        return ApiException.Locked(F(Messages.Error_Passkey_Opening, datacenter.Name), datacenter.Name);
    }

    /// <summary>
    ///     "Not armed" from a remote connector while the person is armed here: it only knows a signature by passkey. Asking to arm again would
    ///     send the person round in circles; null in every other case.
    /// </summary>
    private ApiException? RefusArme(Resultat resultat, DatacenterRecord datacenter, AppUser user) =>
        resultat.Code == CodesVeto.NonArme && resultat.Raison == datacenter.Id && armement.EstArme(user, datacenter)
            ? ApiException.Forbidden(F(Messages.Error_Connecteur_NotSigned, datacenter.Name))
            : null;

    /// <summary>Opens a stream (console, terminal or shell socket, download): the order is signed and judged like any other; a refusal is an API error.</summary>
    public async Task<FluxOuvert> OuvrirAsync(DatacenterRecord datacenter, AppUser user, OuvrirFlux corps,
        Func<EnveloppeSignee, CancellationToken, Task<FluxOuvert>> ouvrir, CancellationToken ct)
    {
        await RefuserCleRevoqueeAsync(user, ct);
        await armement.ExigerAuditAsync(ct);
        using var portee = armement.Ouvrir(user, datacenter);
        var emis = temps.GetUtcNow();
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), emis, emis + validite(), connecteur, datacenter.Id,
            EmetteurDe(user), portee.Id, corps);
        var complet = await CompleterAsync(datacenter, user, await armement.NumeroterAsync(user, datacenter, ordre, null, ct), ct);
        ordre = complet.Ordre;
        var flux = await PartirAsync(ordre, complet.Refus is { } refus ? (_, _) => Task.FromResult(new FluxOuvert(refus)) : ouvrir, f => f.Resultat, ct);
        if (suivi is not null && flux.Resultat.Jeton is not null)
            await suivi(datacenter, user, flux.Resultat);
        if (flux.Resultat.Statut == StatutResultat.Ok)
            return complet.Fin is { } fin && flux.Socket is { } socket ? new FluxOuvert(flux.Resultat, new SocketSigne(socket, fin, temps)) : flux;
        await flux.DisposeAsync();
        throw RefusOuverture(flux.Resultat, datacenter, user, ordre) ?? RefusArme(flux.Resultat, datacenter, user) ?? Refus(flux.Resultat, datacenter, corps);
    }

    /// <summary>
    ///     System order through the tunnel (connector outside the stack), without scope: Proxmox reading (connector allow list), card
    ///     reading, identity provisioning pass (paths allowed in the connector).
    /// </summary>
    public async Task<Resultat> LireAsync(DatacenterRecord datacenter, CorpsOrdre corps, Func<EnveloppeSignee, CancellationToken, Task<Resultat>> envoyer,
        CancellationToken ct)
    {
        var emis = temps.GetUtcNow();
        var ordre = new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), emis, emis + validite(), connecteur, datacenter.Id,
            new Emetteur(null, null, NatureEmetteur.Systeme, null, OperationScope.Current), null, corps);
        var resultat = await envoyer(signataire.Signer(ordre), ct);
        return resultat.Statut == StatutResultat.Ok ? resultat : throw Refus(resultat, datacenter, corps);
    }

    /// <summary>
    ///     Connector refusal as an API error: not armed or invalid scope = "read only"; any other refusal named. <paramref name="corps" />: the
    ///     order sent (null: a write), to tell a read that was cut from a write whose outcome is unknown.
    /// </summary>
    internal static ApiException Refus(Resultat resultat, DatacenterRecord datacenter, CorpsOrdre? corps = null) => resultat.Code switch
    {
        // No tunnel: the order never left; a read that was cut changed nothing. Like a Proxmox that does not answer: read again later.
        CodesTunnel.Absent => Injoignable(datacenter),
        CodesTunnel.Delai or CodesTunnel.Inconnu or CodesTunnel.IssueInconnue when EstLecture(corps) => Injoignable(datacenter),
        CodesVeto.NonArme or CodesVeto.PorteeInvalide => ApiException.Locked(
            F(Locked(datacenter), NomDe(resultat, datacenter)), NomDe(resultat, datacenter)),
        CodesVeto.CheminRefuse => ApiException.Validation(Messages.Error_Validation_Data),
        nameof(CodeRefus.NonDisponibleADistance) => ProxmoxClientFactory.NonDisponibleADistance(datacenter),
        CodesVeto.IdentiteAbsente => ApiException.Forbidden(F(datacenter.Kind == EndpointKind.Pbs ? Messages.Error_Identity_MissingPbs : Messages.Error_Identity_Missing,
            datacenter.Name)),
        // Scope revoked on the remote connector (disarmed, long outage): read only, to be armed again.
        CodesPasskey.PorteeRevoquee => ApiException.Locked(
            F(Locked(datacenter), NomDe(resultat, datacenter)), NomDe(resultat, datacenter)),
        CodesPasskey.PorteeDepassee => ApiException.Locked(
            F(Messages.Error_Passkey_ScopeExceeded, NomDe(resultat, datacenter)), NomDe(resultat, datacenter)),
        CodesVeto.CommandeNonSignee => ApiException.Locked(
            F(Messages.Error_Passkey_FreeCommand, NomDe(resultat, datacenter)), NomDe(resultat, datacenter)),
        // Timeout, outage, unknown order: the outcome is not known, the order may have run; never "refused" (403) nor retried (no. 7).
        CodesTunnel.Delai or CodesTunnel.Inconnu or CodesTunnel.IssueInconnue => new UnknownOutcomeException(
            F(Messages.Error_Connecteur_UnknownOutcome, datacenter.Name)),
        CodesTunnel.AutreCleHote => new OtherHostKeyException(
            F(Messages.NodeSsh_HostKeyChanged, (corps as CommandeNoeud)?.Noeud ?? "?", datacenter.Name, resultat.Details ?? "?", "?"), resultat.Details ?? "?"),
        CodesTunnel.NoeudInjoignable => new ApiException(ApiErrorCodes.ProxmoxUnreachable,
            F(Messages.Error_Connecteur_NodeUnreachable, (corps as CommandeNoeud)?.Noeud ?? datacenter.Name, resultat.Raison ?? "?"), StatusCodes.Status503ServiceUnavailable),
        CodesTunnel.PremierContact => ApiException.InvalidState(F(Messages.NodeSsh_TryFirst, (corps as CommandeNoeud)?.Noeud ?? datacenter.Name)),
        // The script no longer fits in the input that an older connector reads.
        CodesVeto.HorsCatalogue when corps is CommandeNoeud commande && Catalogue.Nommee(commande.Commande) == NodeSshCommand.SelfUpdate => ApiException.Forbidden(
            F(Messages.Error_Connecteur_ScriptTooOld, datacenter.Name)),
        CodesTunnel.ResultatTropGros => ApiException.ConnectorUnavailable(
            F(Messages.Error_Connecteur_ResultTooLarge, datacenter.Name)),
        _ => ApiException.Forbidden(F(Messages.Error_Connecteur_Refused, resultat.Code))
    };

    private static ProxmoxApiException Injoignable(DatacenterRecord datacenter)
    {
        var message = LocalText.Format(() => Messages.Error_Proxmox_Unreachable, datacenter.Name);
        return new ProxmoxApiException(ApiErrorCodes.ProxmoxUnreachable, message.ToString(), StatusCodes.Status503ServiceUnavailable, null, null, datacenter.Name)
        {
            Text = message
        };
    }

    /// <summary>True if the order changes nothing: sent again without risk. An unknown command counts as a write.</summary>
    internal static bool EstLecture(CorpsOrdre? corps) => corps switch
    {
        Lecture or LectureCarte => true,
        CommandeNoeud commande => Catalogue.Nommee(commande.Commande) is { } nommee && !NodeSshRules.Modifies(nommee),
        _ => false
    };

    /// <summary>"Read-only" named after the targeted object: PBS server or datacenter.</summary>
    private static string Locked(DatacenterRecord datacenter) =>
        datacenter.Kind == EndpointKind.Pbs ? Messages.Error_Pbs_Locked : Messages.Error_Datacenter_Locked;

    // Name read again by the veto (current protection); failing that, the client's one.
    private static string NomDe(Resultat resultat, DatacenterRecord datacenter) =>
        string.IsNullOrEmpty(resultat.Raison) || resultat.Raison == datacenter.Id ? datacenter.Name : resultat.Raison;
}

/// <summary>
///     Reads of a datacenter served by a connector outside the stack: each GET becomes a signed <see cref="Lecture" /> order,
///     sent through the tunnel; the core opens no connection to that production. A change goes through <see cref="ConnecteurTransport" />.
///     Downloads and probes of the entry nodes: through the stream channels, unavailable here.
/// </summary>
internal sealed class TransportDistant(DatacenterRecord datacenter, IConnecteurZone connecteur, EmetteurOrdres emetteur) : IProxmoxTransport
{
    public async Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
        TimeSpan timeout, CancellationToken ct)
    {
        if (method != HttpMethod.Get && method != HttpMethod.Head)
            throw new InvalidOperationException("Client Proxmox en lecture seule : utiliser CreateWriter pour modifier un datacenter.");
        if (!ProxmoxPaths.IsSafePath(path))
            throw ProxmoxTransportException.UnsafePath(Messages.Error_Validation_Data);
        var requete = (form ?? []).Where(kv => kv.Value is not null).Select(kv => new ChampFormulaire(kv.Key, kv.Value!)).ToList();
        // Caller's timeout carried by the order (no. 52): otherwise the connector would apply its default.
        int? delai = timeout > TimeSpan.Zero && timeout < TimeSpan.FromHours(1) ? (int)Math.Ceiling(timeout.TotalSeconds) : null;
        var resultat = await emetteur.LireAsync(datacenter, new Lecture(path, requete, delai), (enveloppe, token) => connecteur.ExecuterAsync(enveloppe, null, token), ct);
        return ConnecteurTransport.Enveloppe(resultat.Donnees);
    }

    public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
        throw new InvalidOperationException("Téléchargement par le tunnel : canaux de flux.");

    public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<EntryPointProbe>>([]);
}
