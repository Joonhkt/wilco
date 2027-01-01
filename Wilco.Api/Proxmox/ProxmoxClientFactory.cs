using System.Globalization;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Proxmox;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Data;
using Wilco.Api.LinkedModules;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Api.Services.Connexion;
using Wilco.Contrats;
using Wilco.Api.Services;

namespace Wilco.Api.Proxmox;

public interface IProxmoxClientFactory
{
    /// <summary>Read-only client: any change request raises a programming error.</summary>
    ProxmoxClient CreateReader(DatacenterRecord datacenter);

    /// <summary>
    ///     <see cref="CreateReader" /> with the token of wilco itself, even for a PBS that a module serves: the accounts of the PBS, and what its nodes do with
    ///     this token (restore without a key). Never for what the PBS holds.
    /// </summary>
    ProxmoxClient CreateOwnTokenReader(DatacenterRecord server);

    /// <summary>
    ///     Read made on a new connection, closed afterwards: proves an access after a firewall change, where a connection kept from before still
    ///     answers. Datacenter of a remote connector: its own connections, as for <see cref="CreateReader" />.
    /// </summary>
    Task<T> ReadOnNewConnectionAsync<T>(DatacenterRecord datacenter, Func<ProxmoxClient, Task<T>> read);

    /// <summary>
    ///     Client allowed to change the datacenter, subject to arming: the veto is evaluated at
    ///     each change request (arming may expire between two calls), on the protection recorded at that instant
    ///     (a datacenter switched from test to production during a long job is no longer armed by default).
    /// </summary>
    ProxmoxClient CreateWriter(DatacenterRecord datacenter, AppUser user);

    /// <summary>
    ///     Arming veto of a change outside the Proxmox API (command of the maintenance SSH key on a node): the same as that
    ///     of the write clients, evaluated just before the command. <paramref name="action" />: the action asked, whose signature is the only one that
    ///     counts under arming by passkey; null is refused there.
    /// </summary>
    Task EnsureArmedAsync(DatacenterRecord datacenter, AppUser user, OperationCode? action, CancellationToken ct);

    /// <summary>
    ///     Arming veto of a command of the maintenance SSH key: exempted if the <see cref="ArmingExemptions" /> allow list
    ///     covers it (backup of a host), arming otherwise.
    /// </summary>
    Task EnsureNodeCommandArmedAsync(DatacenterRecord datacenter, AppUser user, NodeSshCommand command, CancellationToken ct);

    /// <summary>
    ///     Action inside a VM (<see cref="CatalogueVm" />: restart a service, write a file, balloon): signed order that carries an action
    ///     name and its arguments, never a command line; the connector translates it from its catalogue, judges it, executes it. Returns the
    ///     <c>data</c> of Proxmox. Refusal: the usual error; Proxmox error: <see cref="ProxmoxApiException" />.
    /// </summary>
    Task<System.Text.Json.JsonElement?> GesteVmAsync(DatacenterRecord datacenter, AppUser user, Geste geste, CancellationToken ct);

    /// <summary>
    ///     Power read from an IPMI card, by the connector; datacenter served by a connector outside the stack: signed
    ///     <see cref="LectureCarte" /> order through its tunnel, the card and its password known to its VM. Never a command.
    /// </summary>
    Task<HostPowerState> IpmiPowerAsync(DatacenterRecord datacenter, IpmiCible cible, CancellationToken ct);

    /// <summary>Log of an IPMI card (<paramref name="count" /> entries at most), by the connector or the tunnel; never a command.</summary>
    Task<IReadOnlyList<HardwareEventDto>> IpmiEventsAsync(DatacenterRecord datacenter, IpmiCible cible, int count, CancellationToken ct);

    /// <summary>Redfish read (GET) under the root of the card, by the connector or the tunnel; never an action.</summary>
    Task<RedfishEnvoi> RedfishGetAsync(DatacenterRecord datacenter, RedfishCible cible, Uri uri, CancellationToken ct);

    /// <summary>
    ///     IPMI command (<see cref="GestesBmc" />: power on, shut down, cut): signed order, catalogue and arming veto of the connector, then
    ///     the command by the connector. Refusal: the usual error ("read only").
    /// </summary>
    Task IpmiAsync(DatacenterRecord datacenter, AppUser user, string geste, IpmiCible cible, CancellationToken ct);

    /// <summary>Redfish action (POST): signed order bound to the card, the path and the body, catalogue and veto of the connector, then the action.</summary>
    Task<RedfishEnvoi> RedfishAsync(DatacenterRecord datacenter, AppUser user, RedfishCible cible, Uri uri, string json, CancellationToken ct);

    /// <summary>
    ///     Command of the maintenance SSH key on a node: signed order (command, node, argument), catalogue and veto of the connector (free
    ///     read, exemption, arming), then SSH by the connector. <paramref name="line" />: wire word then the optional argument.
    /// </summary>
    Task<NodeShellResult> NodeCommandAsync(DatacenterRecord datacenter, AppUser user, string node, string line, SshNodeTarget ssh,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct);

    /// <summary>
    ///     Root shell of a node through the maintenance key: signed "shell" order, catalogue and arming veto of the connector of the
    ///     stack, then the SSH pseudo-terminal (stored host fingerprint required). Datacenter served by a connector outside the stack: refused
    ///     (<see cref="ProxmoxClientFactory.NonDisponibleADistance" />), the shell then goes through termproxy.
    /// </summary>
    /// <summary>Datacenter served by a connector outside the stack (actions through its tunnel).</summary>
    bool IsRemote(DatacenterRecord datacenter);

    Task<INodePty> OpenNodePtyAsync(DatacenterRecord datacenter, AppUser user, string node, SshNodeTarget ssh, int columns, int rows, CancellationToken ct);

    /// <summary>
    ///     Opens the socket of a single-use session (VNC console, terminal of a guest, shell or terminal of a node): the connector of the
    ///     zone opens it to the entry node of the datacenter (in memory in all-in-one, through a tunnel channel when remote), the core opens
    ///     no upstream socket. <paramref name="cible" />: <c>nodes/…/vncwebsocket?port=…&amp;vncticket=…</c>. An impossible connection throws
    ///     <see cref="System.Net.WebSockets.WebSocketException" />.
    /// </summary>
    Task<System.Net.WebSockets.WebSocket> OpenSessionSocketAsync(DatacenterRecord datacenter, AppUser user, NatureFlux nature, string cible, CancellationToken ct);

    /// <summary>
    ///     Ephemeral client to test an unsaved configuration (read-only). <paramref name="connect" />: each TCP connection goes
    ///     through it (address typed by a person: resolved and checked at connection time, not only before).
    /// </summary>
    ProxmoxClient CreateForTest(ProxmoxConnection connection, CertificateCapture capture, Func<System.Net.DnsEndPoint, CancellationToken, ValueTask<Stream>>? connect = null);

    /// <summary>
    ///     "wilco creates the token" ("New datacenter" wizard): ephemeral client of the primary URL of a cluster not yet
    ///     saved, without arming (it does not exist yet: the person adding it gives the root password in this window); instead
    ///     of the veto, the <see cref="Wilco.Connecteur.Identite.JetonInitialPaths" /> allow list of the connector, limited to this user
    ///     and this token. Unverified certificate: refused.
    /// </summary>
    ProxmoxClient CreateForTokenBootstrap(ProxmoxConnection connection, Wilco.Connecteur.Identite.JetonInitialCible target, CertificateCapture? capture = null);

    /// <summary>Releases the HTTP client of a datacenter (changed or deleted).</summary>
    void Evict(string datacenterId);

    /// <summary>Entry nodes of the datacenter as the requests see them: active URL, failed URLs (page, list).</summary>
    IReadOnlyList<EntryPointStatusDto> EntryPoints(DatacenterRecord datacenter);
}

/// <summary>
///     Factory of the Proxmox clients: the connector of the zone (<see cref="ConnecteurLocal" />, all-in-one) holds the
///     HTTP clients of the datacenters and the veto; a <c>CreateWriter</c> client only writes through signed orders (<see cref="ConnecteurTransport" />),
///     a <c>CreateReader</c> client only reads within the allow list. The factory builds no request to Proxmox.
/// </summary>
internal sealed class ProxmoxClientFactory : IProxmoxClientFactory, IProvisioningAccessFactory, IPbsProvisioningAccessFactory, IDisposable
{

    private readonly ISettingsService _Settings;
    private readonly ILogger _Logger;
    private readonly Wilco.Api.Tunnel.ClesCoeur _Cles;
    private readonly bool _ClesANous;
    private readonly TrousseauCles _Trousseau;
    private readonly ConnecteurLocal _Connecteur;

    /// <summary>Prefetched reads (next click): served to read clients, forgotten by any write of a <c>CreateWriter</c> client.</summary>
    private readonly Wilco.Api.Services.Prefetch.PrefetchStore? _Prefetch;
    private volatile EmetteurOrdres _Emetteur;
    private readonly ArmementCoeur _Armement;
    private readonly Func<TimeSpan> _Validite;
    private readonly TimeProvider _Time;
    private readonly Wilco.Api.Tunnel.ServiceEnrolement? _Enrolements;
    private readonly Wilco.Api.Tunnel.RegistreConnecteurs? _Distants;
    private readonly IAuditService? _Audit;
    private readonly RegistrePortees? _Portees;
    private readonly IPasskeyTokenScopes? _TokenScopes;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _Partages = new(StringComparer.Ordinal);
    private readonly Wilco.Api.Services.Connexion.MissingIdentitySignal? _MissingIdentity;
    private readonly ParolesCoeur _Paroles;
    private readonly ArmingService? _Desarmements;
    private readonly PbsModules? _PbsModules;

    public ProxmoxClientFactory(
        IProxmoxHttpHandlerFactory handlerFactory,
        IArmingService arming,
        ITokenArmingGrants tokenGrants,
        IDatacenterRepository datacenters,
        IPbsServerRepository pbsServers,
        ISettingsService settings,
        TimeProvider time,
        ILoggerFactory loggerFactory,
        IAuditService? audit = null,
        EntryAvoidance? avoidance = null,
        RegistrePortees? portees = null,
        IHttpClientFactory? http = null,
        Wilco.Api.Tunnel.ServiceEnrolement? enrolements = null,
        Wilco.Api.Tunnel.RegistreConnecteurs? distants = null,
        Wilco.Connecteur.Coffre.ICoffreSecrets? coffre = null,
        Wilco.Api.Tunnel.ClesCoeur? cles = null,
        IPasskeyTokenScopes? tokenScopes = null,
        Wilco.Api.Services.Prefetch.PrefetchStore? prefetch = null,
        Wilco.Api.Services.Connexion.MissingIdentitySignal? missingIdentity = null,
        Microsoft.Extensions.Options.IOptions<Wilco.Api.Configuration.WilcoOptions>? options = null,
        PbsModules? pbsModules = null)
    {
        _PbsModules = pbsModules;
        _MissingIdentity = missingIdentity;
        _Prefetch = prefetch;
        _Audit = audit;
        _Portees = portees;
        _TokenScopes = tokenScopes;
        _Settings = settings;
        _Time = time;
        _Enrolements = enrolements;
        _Distants = distants;
        _Logger = loggerFactory.CreateLogger<ProxmoxClient>();
        // Core key: in the vault, the same after a restart; in memory only for tests without it.
        _ClesANous = cles is null;
        _Cles = cles ?? Wilco.Api.Tunnel.ClesCoeur.ChargerOuCreer(null, time);
        _Trousseau = new TrousseauCles();
        _Trousseau.Ajouter(_Cles.Kid, _Cles.ClePublique);
        var armement = new ArmementCoeur(arming, tokenGrants, datacenters, pbsServers, audit, portees, settings, tokenScopes);
        _Connecteur = new ConnecteurLocal("local", _Trousseau, handlerFactory, armement, settings, time,
            loggerFactory.CreateLogger<ConnecteurLocal>(), avoidance, http, coffre, scriptsAuto: options?.Value.ScriptsAuto ?? false);
        _Armement = armement;
        _Validite = () => ConnecteurLocal.Secondes(settings.GetInteger(ZoneSettings.OrderExpirySeconds), TimeSpan.FromSeconds(120));
        _Emetteur = new EmetteurOrdres(_Connecteur.Id, _Cles.Signataire, armement, _Validite, time, AuditerJetonAsync);
        _Cles.Renouvelee += Renouvelee;
        _Paroles = new ParolesCoeur(arming, settings, time);
        if (distants is not null && (_Desarmements = arming as ArmingService) is not null)
            _Desarmements.Disarmed += RetirerParoles;
        if (portees is not null && distants is not null)
        {
            portees.Revoquees += Revoquees;
            // Revocations kept in the database: signed at reconnection even without a revocation raised since the restart.
            distants.SignerRevocation = SignerRevocation;
            distants.RevocationsActives = () => settings.GetBoolean(ZoneSettings.ProductionPasskey);
        }
    }

    /// <summary>
    ///     Scopes cancelled by the core: those that name a connector outside the stack are revoked there by an order signed with the current
    ///     key (kept and sent again at reconnection if the tunnel is down). "Production arming by passkey" setting off: nothing.
    /// </summary>
    private void Revoquees(IReadOnlyList<PorteePasskey> portees)
    {
        foreach (var portee in portees)
            RetirerParoles(portee.Oid, portee.Datacenter);
        if (_Distants is null || !_Settings.GetBoolean(ZoneSettings.ProductionPasskey))
            return;
        foreach (var parConnecteur in portees.Where(p => p.Connecteur != _Connecteur.Id).GroupBy(p => p.Connecteur, StringComparer.Ordinal))
        {
            var connecteur = parConnecteur.Key;
            _Distants.Obtenir(connecteur).Revoquer(parConnecteur.Select(p => new PorteeRevoquee(CleCompteur.De(p), p.Fin)),
                lot => SignerRevocation(connecteur, lot));
            _Logger.LogWarning("Audit : {Nombre} portée(s) passkey révoquée(s) au connecteur {Connecteur}", parConnecteur.Count(), connecteur);
        }
    }

    /// <summary>The person disarmed: the connectors that heard of their arming take it back, like a revoked scope.</summary>
    private void RetirerParoles(string qui, string datacenter)
    {
        foreach (var (connecteur, parole) in _Paroles.Retirer(qui, datacenter))
            _Distants!.Obtenir(connecteur).Revoquer([parole], lot => SignerRevocation(connecteur, lot));
    }

    private EnveloppeSignee SignerRevocation(string connecteur, IReadOnlyList<PorteeRevoquee> portees)
    {
        var emis = _Time.GetUtcNow();
        return _Cles.Signataire.Signer(new Ordre(VersionsContrat.Courante, NumeroOrdre.Nouveau(), emis, emis + _Validite(), connecteur, null,
            new Emetteur(null, null, NatureEmetteur.Systeme, null, null), null, new RevoquerPortees(portees)));
    }

    /// <summary>
    ///     Rotation of the core key: the in-memory connector receives the announcement like a remote one (same path, the old key accepted
    ///     during the overlap), then the orders are signed with the new one.
    /// </summary>
    private void Renouvelee(EnveloppeSignee annonce)
    {
        var issue = _Trousseau.Accepter(annonce, _Time.GetUtcNow(), out _);
        if (issue == IssueAnnonce.Refusee)
            _Logger.LogError("Annonce de la nouvelle clé du cœur refusée par le connecteur en mémoire");
        _Emetteur = new EmetteurOrdres(_Connecteur.Id, _Cles.Signataire, _Armement, _Validite, _Time, AuditerJetonAsync);
    }

    /// <summary>Identifier and public key (SPKI) of the core's current signing key, given to the connector at enrolment.</summary>
    public (string Kid, byte[] ClePublique) CleCoeur => (_Cles.Kid, _Cles.ClePublique);

    /// <summary>
    ///     Connector outside the stack that serves this datacenter (linked by "Add a production"), null otherwise: its reads and writes then go
    ///     through its tunnel, never through an HTTP client of the core.
    /// </summary>
    private (IConnecteurZone Connecteur, EmetteurOrdres Emetteur)? Distant(DatacenterRecord datacenter)
    {
        if (_Enrolements?.ConnecteurDe(datacenter.Id) is not { } id || _Distants is null)
            return null;
        return (_Distants.Obtenir(id), new EmetteurOrdres(id, _Cles.Signataire, _Armement, _Validite, _Time, AuditerJetonAsync, CompleterDistantAsync));
    }

    /// <summary>
    ///     Order to a remote connector completed with its proof (<see cref="PreuveDistanteAsync" />). Child job of a scheduled job
    ///     (schedule → maintenance): the order carries the parent's launch, counted only once over there under the signed number.
    /// </summary>
    internal async Task<OrdreComplet> CompleterDistantAsync(DatacenterRecord datacenter, AppUser user, Ordre ordre, CancellationToken ct)
    {
        if (_Distants?.Obtenir(ordre.Connecteur) is { Bonjour.Approbation: Approbations.Coeur } surParole)
            return await SurParoleAsync(datacenter, user, ordre, surParole, ct);
        if (await PreuveDistanteAsync(datacenter, user, ordre, ct) is not { } preuve)
            return new OrdreComplet(ordre);
        if (preuve.Job is { } reference && !reference.StartsWith(ArmementDistant.PrefixeJeton, StringComparison.Ordinal)
            && ordre.Emetteur.Job is { } job && _Portees?.LancementDe(job) is { } lancement && lancement != job)
            ordre = ordre with { Emetteur = ordre.Emetteur with { Job = lancement } };
        return new OrdreComplet(ordre with { Preuve = preuve });
    }

    /// <summary>
    ///     Order to a connector that takes the word of the core: judged here with the rules of the local connector, passkey included, then told that a person armed.
    ///     Over there, a test datacenter, a read and what wilco does by itself are judged without it, and the portal by its own setting.
    /// </summary>
    private async Task<OrdreComplet> SurParoleAsync(DatacenterRecord datacenter, AppUser user, Ordre ordre, IConnecteurZone distant, CancellationToken ct)
    {
        datacenter = await _Armement.ActuelAsync(datacenter, ct);
        if (datacenter.Protection == DatacenterProtection.Test || ordre.Emetteur.Nature == NatureEmetteur.Systeme || PortailZone.EstPortail(ordre.Emetteur)
            || EmetteurOrdres.EstLecture(ordre.Corps))
            return new OrdreComplet(ordre);
        ordre = await _Armement.NumeroterAsync(user, datacenter, ordre, null, ct, surParole: true);
        var lecture = new TransportDistant(datacenter, distant, new EmetteurOrdres(ordre.Connecteur, _Cles.Signataire, _Armement, _Validite, _Time));
        var (refus, fin) = await _Connecteur.JugerAsync(ordre, datacenter.Protection, lecture, ct);
        if (refus is not null)
            return new OrdreComplet(ordre, new Resultat(ordre.Id, StatutResultat.Refuse, refus.Code, null, refus.Cible, null, null, 0));
        return new OrdreComplet(_Armement.EstCouvert(user, datacenter, ordre) ? ordre with { Armement = _Paroles.Donner(user, datacenter, ordre) } : ordre, null, fin,
            resultat => _Connecteur.Suivre(ordre, resultat));
    }

    /// <summary>
    ///     Passkey proof to carry in an order to a remote connector (production under "Production arming by passkey"): that of the
    ///     API token that writes, otherwise that of the scope signed on screen that covers the order; null otherwise. The core counts nothing here: the
    ///     connector checks the signature again with its trusted keys and counts the signed number.
    /// </summary>
    private async Task<PreuvePasskey?> PreuveDistanteAsync(DatacenterRecord datacenter, AppUser user, Ordre ordre, CancellationToken ct)
    {
        if (!_Armement.PasskeyExigee(datacenter) || _Portees is null)
            return null;
        if (user.TokenId is { } tokenId)
            return _TokenScopes is null ? null : await _TokenScopes.ProofAsync(tokenId, datacenter.Id, ct);
        var ecriture = ordre.Corps is Ecriture e
            ? new ProxmoxWrite(new HttpMethod(e.Methode), e.Chemin, e.Formulaire.Select(c => new KeyValuePair<string, string?>(c.Nom, c.Valeur)))
            : CatalogueVm.Nettoyage(ordre);
        return _Portees.PreuvePour(ordre, ecriture)?.Contrat();
    }

    /// <summary>
    ///     Token audit: a write refused for lack of a ready Proxmox identity, every time; use of the datacenter token
    ///     (identities not active), once per datacenter and per startup. Never a secret; never fails.
    /// </summary>
    private async Task AuditerJetonAsync(DatacenterRecord datacenter, AppUser user, Resultat resultat)
    {
        var refus = resultat.Code == CodesVeto.IdentiteAbsente;
        // Account not yet created (new person, right just given): a pass creates it, the person tries again.
        if (refus)
            _MissingIdentity?.Raise(user);
        if (_Audit is null)
            return;
        if (!refus && (resultat.Jeton != nameof(SourceJeton.Datacenter) || datacenter.Kind == EndpointKind.Pbs || !_Partages.TryAdd(datacenter.Id, 0)))
            return;
        try
        {
            var context = new AuditContext
            {
                EntityName = datacenter.Name, Datacenter = datacenter, OperationNumber = OperationScope.Current,
                Detail = refus
                    ? AuditDetail.Of(nameof(Entities.Resources.Messages.AuditText_ProxmoxIdentity_Missing), user.Email)
                    : AuditDetail.Of(nameof(Entities.Resources.Messages.AuditText_ProxmoxIdentity_SharedToken))
            };
            await _Audit.LogAsync(user, refus ? AuditActions.ProxmoxIdentityRefuse : AuditActions.ProxmoxIdentityShared, AuditEntityTypes.Datacenter,
                datacenter.Id, refus ? context.Failed(null) : context);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _Logger.LogWarning("Audit du jeton de {Datacenter} non écrit ({Error})", datacenter.Name, ex.Message);
        }
    }

    public ProxmoxClient CreateReader(DatacenterRecord datacenter) => Reader(datacenter, transport => ByModule(datacenter, null, transport), Prefetched(datacenter));

    public ProxmoxClient CreateOwnTokenReader(DatacenterRecord server) => Reader(server, transport => transport, null);

    private ProxmoxClient Reader(DatacenterRecord datacenter, Func<IProxmoxTransport, IProxmoxTransport> before,
        Func<string, Task<System.Text.Json.JsonElement>?>? prefetched)
    {
        var connection = ProxmoxConnection.From(datacenter);
        if (Distant(datacenter) is var (distant, emetteurDistant))
            return new ProxmoxClient(connection, before(new TransportDistant(datacenter, distant, emetteurDistant)), new EntryFailover([connection.ApiUrl], _Time),
                _Logger, DefaultTimeout) { Prefetched = prefetched };
        var (lecture, entrees) = _Connecteur.Ouvrir(connection);
        return new ProxmoxClient(connection, before(lecture), entrees, _Logger, DefaultTimeout) { Prefetched = prefetched };
    }

    /// <summary>A PBS that was given to a module is read and changed through it, whoever asks for a client.</summary>
    private IProxmoxTransport ByModule(DatacenterRecord datacenter, AppUser? writer, IProxmoxTransport direct) =>
        datacenter.Kind == EndpointKind.Pbs && _PbsModules is { } modules ? modules.Before(datacenter, writer, direct) : direct;

    public async Task<T> ReadOnNewConnectionAsync<T>(DatacenterRecord datacenter, Func<ProxmoxClient, Task<T>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (Distant(datacenter) is not null)
            return await read(CreateReader(datacenter));
        var connection = ProxmoxConnection.From(datacenter);
        var (lecture, entrees, opened) = _Connecteur.OuvrirNeuf(connection);
        using (opened)
            return await read(new ProxmoxClient(connection, ByModule(datacenter, null, lecture), entrees, _Logger, DefaultTimeout));
    }

    private Func<string, Task<System.Text.Json.JsonElement>?>? Prefetched(DatacenterRecord datacenter) =>
        _Prefetch is { } store ? path => store.Take(datacenter.Id, path) : null;

    public ProxmoxClient CreateWriter(DatacenterRecord datacenter, AppUser user)
    {
        var connection = ProxmoxConnection.From(datacenter);
        if (Distant(datacenter) is var (distant, emetteurDistant))
            return new ProxmoxClient(connection, ByModule(datacenter, user, new ConnecteurTransport(datacenter, user, new TransportDistant(datacenter, distant, emetteurDistant),
                distant, emetteurDistant)), new EntryFailover([connection.ApiUrl], _Time), _Logger, DefaultTimeout) { Written = Written(datacenter) };
        var (lecture, entrees) = _Connecteur.Ouvrir(connection);
        return new ProxmoxClient(connection, ByModule(datacenter, user, new ConnecteurTransport(datacenter, user, lecture, _Connecteur, _Emetteur,
            () => _Connecteur.Ouvrir(connection))), entrees, _Logger, DefaultTimeout) { Written = Written(datacenter) };
    }

    private Action? Written(DatacenterRecord datacenter) => _Prefetch is { } store ? () => store.Forget(datacenter.Id) : null;

    public Task EnsureArmedAsync(DatacenterRecord datacenter, AppUser user, OperationCode? action, CancellationToken ct) =>
        AutoriserAsync(datacenter, user, new Geste(GestesVeto.Armement, []), ct, action);

    public Task EnsureNodeCommandArmedAsync(DatacenterRecord datacenter, AppUser user, NodeSshCommand command, CancellationToken ct) =>
        AutoriserAsync(datacenter, user, new CommandeNoeud(NodeSshRules.Wire(command), "", []), ct);

    /// <summary>Veto only for a change outside the Proxmox API (SSH, IPMI, Redfish): signed order, judged by the connector.</summary>
    private Task AutoriserAsync(DatacenterRecord datacenter, AppUser user, CorpsOrdre corps, CancellationToken ct, OperationCode? demande = null) =>
        Distant(datacenter) is var (distant, emetteurDistant)
            ? emetteurDistant.EnvoyerAsync(datacenter, user, corps, distant.AutoriserAsync, ct, demande)
            : _Emetteur.EnvoyerAsync(datacenter, user, corps, _Connecteur.AutoriserAsync, ct, demande);

    public async Task<System.Text.Json.JsonElement?> GesteVmAsync(DatacenterRecord datacenter, AppUser user, Geste geste, CancellationToken ct)
    {
        try
        {
            var resultat = Distant(datacenter) is var (distant, emetteurDistant)
                ? await emetteurDistant.EnvoyerAsync(datacenter, user, geste, (enveloppe, token) => distant.ExecuterAsync(enveloppe, null, token), ct)
                : await _Emetteur.EnvoyerAsync(datacenter, user, geste, (enveloppe, token) => _Connecteur.ExecuterAsync(enveloppe, null, token), ct);
            return resultat.Donnees;
        }
        catch (ProxmoxTransportException ex)
        {
            throw ProxmoxApiErrors.From(ex);
        }
    }

    public async Task<HostPowerState> IpmiPowerAsync(DatacenterRecord datacenter, IpmiCible cible, CancellationToken ct) =>
        Distant(datacenter) is var (distant, emetteurDistant)
            ? SortiesGestes.LireAlimentation((await LireCarteAsync(datacenter, distant, emetteurDistant,
                new LectureCarte(NatureLectureCarte.IpmiAlimentation, Catalogue.Ipmi(cible.Host, cible.Port)[0].Valeur), ct)).Donnees)
            : await _Connecteur.Ipmi.PowerAsync(cible, ct);

    public async Task<IReadOnlyList<HardwareEventDto>> IpmiEventsAsync(DatacenterRecord datacenter, IpmiCible cible, int count, CancellationToken ct) =>
        Distant(datacenter) is var (distant, emetteurDistant)
            ? SortiesGestes.LireEvenements((await LireCarteAsync(datacenter, distant, emetteurDistant,
                new LectureCarte(NatureLectureCarte.IpmiJournal, Catalogue.Ipmi(cible.Host, cible.Port)[0].Valeur, Nombre: count), ct)).Donnees)
            : await _Connecteur.Ipmi.EventsAsync(cible, count, ct);

    public async Task<RedfishEnvoi> RedfishGetAsync(DatacenterRecord datacenter, RedfishCible cible, Uri uri, CancellationToken ct) =>
        Distant(datacenter) is var (distant, emetteurDistant)
            ? SortiesGestes.LireEnvoi((await LireCarteAsync(datacenter, distant, emetteurDistant,
                new LectureCarte(NatureLectureCarte.Redfish, Catalogue.Redfish(cible.Root, uri, "")[0].Valeur, uri.PathAndQuery), ct)).Donnees)
            : await _Connecteur.Redfish.GetAsync(cible, uri, ct);

    /// <summary>
    ///     Card reading through the tunnel: signed system order, without scope (a read does not require one). An unreadable card gives back
    ///     the usual error (<see cref="IpmiException" />, <see cref="RedfishException" />), with its message for the screen.
    /// </summary>
    private static async Task<Resultat> LireCarteAsync(DatacenterRecord datacenter, IConnecteurZone distant, EmetteurOrdres emetteur, LectureCarte corps,
        CancellationToken ct)
    {
        Resultat? recu = null;
        try
        {
            return await emetteur.LireAsync(datacenter, corps, async (enveloppe, token) => recu = await distant.ExecuterAsync(enveloppe, null, token), ct);
        }
        catch (ApiException) when (recu is { Statut: StatutResultat.Erreur, Code: CodesCarte.Illisible or CodesCarte.Certificat } erreur)
        {
            var message = erreur.Raison ?? erreur.Code;
            if (corps.Nature == NatureLectureCarte.Redfish)
                throw new RedfishException(message) { CertificateChanged = erreur.Code == CodesCarte.Certificat, Presented = erreur.Details };
            throw new IpmiException(message);
        }
    }

    /// <summary>Refusal of an action that does not (yet) go through the tunnel: never a fallback to the local connector, which has no route to that production.</summary>
    internal static ApiException NonDisponibleADistance(DatacenterRecord datacenter) =>
        ApiException.Conflict(string.Format(CultureInfo.CurrentCulture, Entities.Resources.Messages.Error_Connecteur_NotAvailableRemotely, datacenter.Name));

    /// <summary>
    ///     Datacenter served by a connector outside the stack: the action goes through its tunnel, the target (address, key, password) is the one the
    ///     connector knows on its VM; the core only sends the node name or the designated card (never a secret).
    /// </summary>
    public Task IpmiAsync(DatacenterRecord datacenter, AppUser user, string geste, IpmiCible cible, CancellationToken ct) =>
        Distant(datacenter) is var (distant, emetteurDistant)
            ? emetteurDistant.EnvoyerAsync(datacenter, user, new Geste(geste, Catalogue.Ipmi(cible.Host, cible.Port)),
                (enveloppe, token) => distant.ExecuterAsync(enveloppe, null, token), ct)
            : _Emetteur.EnvoyerAsync(datacenter, user, new Geste(geste, Catalogue.Ipmi(cible.Host, cible.Port)),
                (enveloppe, token) => _Connecteur.ExecuterIpmiAsync(enveloppe, cible, token), ct);

    public async Task<RedfishEnvoi> RedfishAsync(DatacenterRecord datacenter, AppUser user, RedfishCible cible, Uri uri, string json, CancellationToken ct)
    {
        if (Distant(datacenter) is var (distant, emetteurDistant))
        {
            // The body travels with the order, bound by the signed hash of the arguments; the card password stays with the connector.
            var resultat = await emetteurDistant.EnvoyerAsync(datacenter, user,
                new Geste(GestesBmc.RedfishAction, Catalogue.Redfish(cible.Root, uri, json), json), (enveloppe, token) => distant.ExecuterAsync(enveloppe, null, token), ct);
            return SortiesGestes.LireEnvoi(resultat.Donnees);
        }

        RedfishEnvoi? reponse = null;
        await _Emetteur.EnvoyerAsync(datacenter, user, new Geste(GestesBmc.RedfishAction, Catalogue.Redfish(cible.Root, uri, json), json), async (enveloppe, token) =>
        {
            var (resultat, envoi) = await _Connecteur.ExecuterRedfishAsync(enveloppe, cible, uri, json, token);
            reponse = envoi;
            return resultat;
        }, ct);
        return reponse!;
    }

    /// <summary>
    ///     Wait for a node command through the tunnel: the maximum duration of an update (setting); "iso-move" (copy and checksum of an
    ///     ISO of several GB): the timeout of a move if it is longer.
    /// </summary>
    internal static int CommandeDistanteSecondes(ISettingsService settings, string? verb = null)
    {
        var minutes = Math.Max(1, settings.GetInteger(MaintenanceSettings.UpgradeMinutes));
        if (verb == NodeSshRules.Wire(NodeSshCommand.IsoMove))
            minutes = Math.Max(minutes, settings.GetInteger(IsoSettings.MoveMinutes));
        return (int)Math.Min(int.MaxValue / 60, minutes) * 60;
    }

    public async Task<NodeShellResult> NodeCommandAsync(DatacenterRecord datacenter, AppUser user, string node, string line, SshNodeTarget ssh,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var parts = line.Split(' ', 2);
        var corps = new CommandeNoeud(parts[0], node, parts.Length > 1 ? [parts[1]] : []);
        if (Distant(datacenter) is var (distant, emetteurDistant))
        {
            // The command runs to completion on the node: the core waits for it for the duration of an update, not only its validity (no. 49).
            corps = corps with
            {
                DelaiSecondes = CommandeDistanteSecondes(_Settings, parts[0]),
                // Only a connector that takes the word of the core reads the key; the others refuse an order that carries one.
                CleHote = distant is ConnecteurDistant { Bonjour.Approbation: Approbations.Coeur } ? ssh.ExpectedHostKey : null
            };
            // Standard input (root password of "join", configuration file): on a tunnel channel, never in the order
            // ; only the channel, the type and the length are signed.
            Func<HttpContent>? entree = null;
            if (ssh.Input is { } input)
            {
                var octets = System.Text.Encoding.UTF8.GetBytes(input);
                corps = corps with { Entree = new ContenuEnvoye(distant.ReserverCanal(), "text/plain; charset=utf-8", octets.Length) };
                entree = () => new ByteArrayContent(octets);
            }

            var resultat = await emetteurDistant.EnvoyerAsync(datacenter, user, corps, (enveloppe, token) => distant.ExecuterAsync(enveloppe, entree, token), ct);
            var (sortieDistante, lignes) = SortiesGestes.LireCommande(resultat.Donnees);
            if (lignes.Count > 0)
                await onLines(lignes);
            return sortieDistante;
        }

        NodeShellResult? sortie = null;
        await _Emetteur.EnvoyerAsync(datacenter, user, corps, async (enveloppe, token) =>
        {
            var (resultat, result) = await _Connecteur.ExecuterCommandeAsync(enveloppe, ssh, onLines, token);
            sortie = result;
            return resultat;
        }, ct);
        return sortie!;
    }

    public async Task<INodePty> OpenNodePtyAsync(DatacenterRecord datacenter, AppUser user, string node, SshNodeTarget ssh, int columns, int rows,
        CancellationToken ct)
    {
        if (Distant(datacenter) is not null)
            throw NonDisponibleADistance(datacenter);
        INodePty? terminal = null;
        await _Emetteur.EnvoyerAsync(datacenter, user, new CommandeNoeud(NodeSshRules.Wire(NodeSshCommand.Shell), node, []), async (enveloppe, token) =>
        {
            var (resultat, ouvert) = await _Connecteur.OuvrirShellAsync(enveloppe, ssh, columns, rows, token);
            terminal = ouvert;
            return resultat;
        }, ct);
        return terminal ?? throw new InvalidOperationException("Shell SSH : terminal absent après un ordre accepté.");
    }

    public async Task<System.Net.WebSockets.WebSocket> OpenSessionSocketAsync(DatacenterRecord datacenter, AppUser user, NatureFlux nature, string cible,
        CancellationToken ct)
    {
        // Datacenter served by a connector outside the stack: the socket goes through a channel of its tunnel, never through the local connector.
        if (Distant(datacenter) is var (distant, emetteurDistant))
            return (await emetteurDistant.OuvrirAsync(datacenter, user, new OuvrirFlux(nature, cible, distant.ReserverCanal()), distant.OuvrirFluxAsync, ct)).Socket!;
        _Connecteur.Ouvrir(ProxmoxConnection.From(datacenter));
        var flux = await _Emetteur.OuvrirAsync(datacenter, user, new OuvrirFlux(nature, cible, _Connecteur.ReserverCanal()), _Connecteur.OuvrirFluxAsync, ct);
        return flux.Socket!;
    }

    public ProxmoxClient CreateForTest(ProxmoxConnection connection, CertificateCapture capture, Func<System.Net.DnsEndPoint, CancellationToken, ValueTask<Stream>>? connect = null)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, Math.Min(_Settings.GetInteger(ProxmoxSettings.TestTimeoutSeconds),
            _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds))));
        var (lecture, entrees) = _Connecteur.OuvrirEssai(connection, capture, timeout, connect);
        return new ProxmoxClient(connection, lecture, entrees, _Logger, timeout);
    }

    public ProxmoxClient CreateForTokenBootstrap(ProxmoxConnection connection, Wilco.Connecteur.Identite.JetonInitialCible target, CertificateCapture? capture = null)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        var (transport, entrees) = _Connecteur.OuvrirJetonInitial(connection, target, capture ?? new CertificateCapture(), timeout);
        return new ProxmoxClient(connection, transport, entrees, _Logger, timeout);
    }

    /// <summary>Accounts of the datacenter with its provisioning token (connector of the zone, allowed paths only).</summary>
    /// <remarks>
    ///     Datacenter served by a connector outside the stack: refused (<see cref="NonDisponibleADistance" />), the whole pass is done in its
    ///     connector (<see cref="ProvisionRemoteAsync" />), never through a route of the core.
    /// </remarks>
    public IProxmoxAccess OpenProvisioning(DatacenterRecord datacenter, string tokenSecret, TimeSpan timeout) =>
        Distant(datacenter) is not null
            ? throw NonDisponibleADistance(datacenter)
            : _Connecteur.OuvrirProvisionnement(ProxmoxConnection.From(datacenter), (ProxmoxIdentityRules.ProvisioningTokenId, tokenSecret), timeout);

    public bool IsRemote(DatacenterRecord datacenter) => Distant(datacenter) is not null;

    /// <summary>Accounts of a PBS server with its creation token (connector of the stack; remotely, the pass is done in the VM).</summary>
    public IPbsIdentityAccess OpenPbsProvisioning(DatacenterRecord server, string tokenSecret, TimeSpan timeout) =>
        Distant(server) is not null
            ? throw NonDisponibleADistance(server)
            : _Connecteur.OuvrirProvisionnementPbs(ProxmoxConnection.From(server), tokenSecret, timeout);

    public async Task<BilanProvisionnement> ProvisionRemoteAsync(DatacenterRecord datacenter, IReadOnlyList<ProxmoxIdentityWish> wishes, int rotationDays,
        CancellationToken ct, string? mode = null)
    {
        if (Distant(datacenter) is not var (distant, emetteurDistant))
            throw new InvalidOperationException("Provisionnement par le tunnel : datacenter servi par le connecteur de la stack.");
        // A pass reads then writes each person: it lasts at most the duration of an update (setting), like a node command.
        var corps = new ProvisionnerZone(ProvisionnementDistant.Souhaits(wishes), rotationDays, CommandeDistanteSecondes(_Settings), mode);
        var resultat = await emetteurDistant.LireAsync(datacenter, corps, (enveloppe, token) => distant.ExecuterAsync(enveloppe, null, token), ct);
        return ProvisionnementDistant.LireBilan(resultat.Donnees);
    }

    public void Evict(string datacenterId) => _Connecteur.Oublier(datacenterId);

    public IReadOnlyList<EntryPointStatusDto> EntryPoints(DatacenterRecord datacenter) =>
        Distant(datacenter) is null ? _Connecteur.Entrees(ProxmoxConnection.From(datacenter)) : [];

    public void Dispose()
    {
        _Connecteur.Dispose();
        _Trousseau.Dispose();
        _Cles.Renouvelee -= Renouvelee;
        if (_Desarmements is not null)
            _Desarmements.Disarmed -= RetirerParoles;
        if (_ClesANous)
            _Cles.Dispose();
    }

    private TimeSpan DefaultTimeout => TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
}
