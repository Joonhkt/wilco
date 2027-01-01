using System.Globalization;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Logging;
using Wilco.Connecteur.Coffre;
using Wilco.Connecteur.Flux;
using Wilco.Connecteur.Identite;
using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Ssh;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;

namespace Wilco.Connecteur.Zone;

/// <summary>
///     All-in-one connector ("In memory and remote"): called inside the core process, through the same path as a
///     remote connector (order serialized, signed, verified, logged). Sole holder of the datacenters' HTTP clients (one per datacenter,
///     its own TLS policy, state of its entry nodes): the core keeps no <see cref="HttpClient" /> to Proxmox.
///     Also the only one to reach the nodes over SSH (maintenance key, <see cref="SshNodeShell" />) and the management boards (<see cref="IpmiTransport" />,
///     <see cref="RedfishTransport" />): a node command or a board action only goes out after the catalog (<see cref="Catalogue" />)
///     and the veto of a signed order.
/// </summary>
internal sealed class ConnecteurLocal : IConnecteurZone, IDisposable
{
    private static readonly HttpMethod[] _Lectures = [HttpMethod.Get, HttpMethod.Head];

    private readonly ConcurrentDictionary<string, ClientDatacenter> _Clients = new(StringComparer.Ordinal);
    private readonly Lock _Verrou = new();
    private readonly IProxmoxHttpHandlerFactory _Handlers;
    private readonly IConnecteurSettings _Settings;
    private readonly TimeProvider _Temps;
    private readonly EntryAvoidance? _Evitement;
    private readonly EntryMembers _Membres = new();
    private readonly ILogger _Logger;
    private readonly Veto _Veto;
    private readonly IArmementZone _Armement;
    private readonly InvitesCrees _Crees;
    private readonly SshNodeShell _Ssh;
    private readonly ICoffreSecrets? _Coffre;
    private readonly MiseAJour.DossierMiseAJour? _MiseAJour;
    private readonly ICiblesZone? _Cibles;
    private readonly Func<string, IReadOnlyCollection<string>>? _PoolsClients;

    /// <param name="id">Connector identifier (recipient of the orders).</param>
    /// <param name="trousseau">Accepted public keys of the core.</param>
    /// <param name="handlers">HTTP handler factory (TLS pinned per datacenter).</param>
    /// <param name="armement">Arming scopes.</param>
    /// <param name="settings">Settings (<see cref="ZoneSettings" />, <see cref="ProxmoxSettings" />).</param>
    /// <param name="temps">Clock.</param>
    /// <param name="logger">Log.</param>
    /// <param name="evitement">Entry nodes to avoid (maintenance), if any.</param>
    /// <param name="http">Named HTTP clients (Redfish board, <see cref="RedfishTransport.ClientName" />); null: a client owned by the connector.</param>
    /// <param name="coffre">
    ///     Vault of people's tokens, of the maintenance SSH key and of the board passwords; when absent, all writes
    ///     go out with the datacenter token, and SSH and registered boards are refused.
    /// </param>
    /// <param name="cibles">
    ///     Nodes and boards of the zone (out-of-stack connector): node commands and board actions received through the tunnel; when absent (all-in-one),
    ///     the core passes the target in memory and such an order received by <see cref="ExecuterAsync" /> is refused.
    /// </param>
    /// <param name="distant">
    ///     True for the connector in its VM: startup guard widened by the clock skew (no replay right after a restart);
    ///     false in the app, which resumes jobs when it starts.
    /// </param>
    /// <param name="miseAJour">Exchange folder with the VM's update tool; null in the app: the order is refused.</param>
    /// <param name="scriptsAuto">Consent of docker compose to updating the scripts at startup (app only; never in the VM).</param>
    /// <param name="poolsClients">
    ///     Pools that the client portal may act on, per datacenter, kept on the connector's machine (<see cref="PoolPermisAsync" />); null in the app,
    ///     which holds the list of the clients itself.
    /// </param>
    public ConnecteurLocal(string id, TrousseauCles trousseau, IProxmoxHttpHandlerFactory handlers, IArmementZone armement, IConnecteurSettings settings,
        TimeProvider temps, ILogger logger, EntryAvoidance? evitement = null, IHttpClientFactory? http = null,
        ICoffreSecrets? coffre = null, ICiblesZone? cibles = null, bool distant = false, MiseAJour.DossierMiseAJour? miseAJour = null, bool scriptsAuto = false,
        Func<string, IReadOnlyCollection<string>>? poolsClients = null)
    {
        _PoolsClients = poolsClients;
        _MiseAJour = miseAJour;
        _Coffre = coffre;
        _Cibles = cibles;
        // Maintenance SSH key and board passwords read from the vault by the connector itself: the order never carries any.
        _Ssh = new SshNodeShell(settings, coffre);
        Ipmi = new IpmiTransport(settings, logger, coffre);
        Redfish = new RedfishTransport(http ?? new ClientRedfish(), settings, temps, coffre);
        Id = id;
        _Handlers = handlers;
        _Settings = settings;
        _Temps = temps;
        _Evitement = evitement;
        _Logger = logger;
        _Armement = armement;
        _Crees = new InvitesCrees(temps);
        _Veto = new Veto(new VerificateurOrdres(id, trousseau, Options(settings, distant), temps), armement, settings, logger, scriptsAuto);
    }

    public string Id { get; }

    /// <summary>IPMI readings (power, log); a command goes through <see cref="ExecuterIpmiAsync" />.</summary>
    public IpmiTransport Ipmi { get; }

    /// <summary>Redfish readings; an action goes through <see cref="ExecuterRedfishAsync" />.</summary>
    public RedfishTransport Redfish { get; }

    /// <summary>Verifier options read from <see cref="ZoneSettings" /> (a missing value takes the design default).</summary>
    internal static OptionsVerification Options(IConnecteurSettings settings, bool distant = false)
    {
        var defaut = new OptionsVerification();
        return new OptionsVerification
        {
            ExpirationMax = Secondes(settings.GetInteger(ZoneSettings.OrderExpirySeconds), defaut.ExpirationMax),
            DecalageHorloge = settings.GetInteger(ZoneSettings.ClockSkewSeconds) is > 0 and <= 60 and var decalage
                ? TimeSpan.FromSeconds(decalage)
                : defaut.DecalageHorloge,
            TailleMaxCharge = settings.GetInteger(ZoneSettings.MaxPayloadKb) is > 0 and <= 4096 and var ko ? (int)ko * 1024 : defaut.TailleMaxCharge,
            CapaciteNumeros = settings.GetInteger(ZoneSettings.MaxOrderNumbers) is > 0 and <= 1_000_000 and var numeros ? (int)numeros : defaut.CapaciteNumeros,
            GardeDemarrageAvecDecalage = distant
        };
    }

    /// <summary>Validity of an order: the setting, capped at 120 s (default if absent).</summary>
    internal static TimeSpan Secondes(long valeur, TimeSpan defaut) => valeur is > 0 and <= 120 ? TimeSpan.FromSeconds(valeur) : defaut;

    public async Task<Resultat> ExecuterAsync(EnveloppeSignee enveloppe, Func<HttpContent>? flux, CancellationToken ct)
    {
        var chrono = Stopwatch.StartNew();
        var verification = _Veto.Verifier(enveloppe);
        if (verification.Ordre is not { } ordre)
            return Refus("", verification.Refus.ToString()!, "", chrono);
        if (ordre.Corps is Lecture lecture)
            return await LireAsync(ordre, lecture, chrono, ct);
        if (ordre.Corps is Geste geste && CatalogueVm.EstGesteVm(geste))
            return await GesteVmAsync(ordre, geste, chrono, ct);
        if (ordre.Corps is CommandeNoeud or Geste)
            return await GesteDistantAsync(ordre, flux, chrono, ct);
        if (ordre.Corps is LectureCarte carte)
            return await LireCarteAsync(ordre, carte, chrono, ct);
        if (ordre.Corps is ProvisionnerZone provisionnement)
            return await ProvisionnerAsync(ordre, provisionnement, chrono, ct);
        if (ordre.Corps is MiseAJourImage maj)
            return DemanderMiseAJour(ordre, maj, chrono);
        // Scope revocation: a system order without a datacenter, applied by the arming of the remote connector only.
        if (ordre.Corps is RevoquerPortees revocation)
            return ordre.Emetteur.Nature == NatureEmetteur.Systeme && ordre.Datacenter is null && revocation.Portees.Count <= RevocationsPortees.ParOrdreMax
                   && await _Armement.RevoquerAsync(revocation.Portees, ct)
                ? Ok(ordre.Id, chrono)
                : Refus(ordre.Id, CodesVeto.CorpsInattendu, "", chrono);
        if (ordre.Corps is not Ecriture ecriture || _Lectures.Any(m => string.Equals(m.Method, ecriture.Methode, StringComparison.OrdinalIgnoreCase)))
            return Refus(ordre.Id, CodesVeto.CorpsInattendu, ordre.Datacenter ?? "", chrono);
        if (ordre.Datacenter is null || !_Clients.TryGetValue(ordre.Datacenter, out var client))
            return Refus(ordre.Id, CodesVeto.DatacenterInconnu, ordre.Datacenter ?? "", chrono);

        // Token of the order's person (or their !auto, or the assumed account of a system order) when provisioning is active on
        // this datacenter; otherwise the datacenter token. Without a ready identity: refused, never a fallback to the shared token.
        var (jeton, connexion) = ConnexionDe(client.Connexion, ordre.Emetteur, ecriture.Cible == CibleEcriture.Pbs);
        if (connexion is null)
        {
            _Logger.LogWarning("Ordre {Id} refusé : pas d'identité Proxmox prête pour {Who} sur {Datacenter}", ordre.Id, ordre.Emetteur.Oid, ordre.Datacenter);
            return Refus(ordre.Id, CodesVeto.IdentiteAbsente, ordre.Datacenter, chrono) with { Jeton = jeton.ToString() };
        }

        var methode = new HttpMethod(ecriture.Methode.ToUpperInvariant());
        var formulaire = ecriture.Formulaire.Select(c => new KeyValuePair<string, string?>(c.Nom, c.Valeur)).ToList();
        // Guard re-evaluated before each attempt (the arming may expire between two entry nodes); a refusal stops the sending.
        var transport = new HttpProxmoxTransport(connexion, client.Http, client.Entrees, async (w, t) =>
        {
            if (await _Veto.EcritureAsync(ordre, await SituerAsync(ordre, w, LectureDe(client), t), t, client.Connexion.Protection) is not { } refus)
                return;
            _Crees.Rendre(ordre);
            throw new RefusVetoException(refus);
        }, _Logger, AppelLent);
        try
        {
            var delai = Delai(ecriture.DelaiSecondes, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds), envoi: ecriture.Contenu is not null || flux is not null);
            var donnees = HttpProxmoxTransport.DataOf(await transport.SendAsync(methode, ecriture.Chemin, formulaire, flux, delai, ct));
            var upid = donnees.ValueKind == JsonValueKind.String && donnees.GetString() is { } texte && texte.StartsWith("UPID:", StringComparison.Ordinal)
                ? texte
                : null;
            _Crees.Acceptee(ordre, upid);
            _Logger.LogDebug("Ordre {Id} exécuté : {Method} {Path} sur {Datacenter} ({Token})", ordre.Id, methode, ecriture.Chemin, ordre.Datacenter, jeton);
            return new Resultat(ordre.Id, StatutResultat.Ok, null, null, null, donnees.ValueKind == JsonValueKind.Undefined ? null : donnees.Clone(), upid,
                chrono.ElapsedMilliseconds) { Jeton = jeton.ToString() };
        }
        catch (RefusVetoException refus)
        {
            return Refus(ordre.Id, refus.Refus.Code, refus.Refus.Cible, chrono);
        }
    }

    /// <summary>The write with what its operation did before: whether it created the guest, whether it already sent such an order.</summary>
    private async Task<ProxmoxWrite> SituerAsync(Ordre ordre, ProxmoxWrite ecriture, IProxmoxTransport lecture, CancellationToken ct) => ecriture with
    {
        Origine = await _Crees.OrigineAsync(ordre, ecriture, upid => FinTacheAsync(lecture, upid, ct)),
        DejaEnvoyee = _Crees.DejaEnvoyee(ordre, ecriture)
    };

    private TransportLecture LectureDe(ClientDatacenter client) =>
        new(new HttpProxmoxTransport(client.Connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent));

    /// <summary>
    ///     Judges an order that a connector elsewhere carries out on the word of the core, with the rules of an order carried out here. Null: allowed; <c>Fin</c>:
    ///     end of the signature of a screen. <paramref name="lecture" />: reads of its datacenter.
    /// </summary>
    internal async Task<(RefusArmement? Refus, DateTimeOffset? Fin)> JugerAsync(Ordre ordre, DatacenterProtection protection, IProxmoxTransport lecture,
        CancellationToken ct)
    {
        if (ordre.Corps is OuvrirFlux flux)
            return await _Veto.FluxAsync(ordre, flux.Nature, protection, ct);
        var refus = await RefusAsync();
        if (refus is not null)
            _Crees.Rendre(ordre);
        return (refus, null);

        async Task<RefusArmement?> RefusAsync()
        {
            switch (ordre.Corps)
            {
                case Ecriture e:
                    var ecriture = new ProxmoxWrite(new HttpMethod(e.Methode.ToUpperInvariant()), e.Chemin,
                        e.Formulaire.Select(c => new KeyValuePair<string, string?>(c.Nom, c.Valeur))) { StreamedBody = e.Contenu is not null };
                    return await _Veto.EcritureAsync(ordre, await SituerAsync(ordre, ecriture, lecture, ct), ct, protection);
                // The path does not depend on what the connector reads itself (system, age of the guest): it judges the real request again.
                case Geste geste when CatalogueVm.EstGesteVm(geste) && CatalogueVm.Ecriture(geste, false, ServicesVm.Lire(_Settings.GetText(ZoneSettings.VmServices)),
                    DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(_Settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds))) is { } traduite:
                    return await _Veto.GesteVmAsync(ordre, traduite, ct);
                case Geste geste when geste.Nom == GestesVeto.Armement || Catalogue.GesteBmc(geste):
                    return await _Veto.CommandeAsync(ordre, null, ct);
                case CommandeNoeud corps when Catalogue.Commande(corps) is { } commande:
                    return await _Veto.CommandeAsync(ordre, commande, ct,
                        CatalogueVm.Nettoyage(ordre) is { } brut ? await SituerAsync(ordre, brut, lecture, ct) : null);
                default:
                    return new RefusArmement(CodesVeto.HorsCatalogue, ordre.Datacenter ?? "");
            }
        }
    }

    /// <summary>What became of an order that <see cref="JugerAsync" /> allowed.</summary>
    internal void Suivre(Ordre ordre, Resultat resultat)
    {
        if (resultat.Statut == StatutResultat.Ok)
            _Crees.Acceptee(ordre, resultat.Upid);
        else if (resultat.Statut == StatutResultat.Refuse)
            _Crees.Rendre(ordre);
    }

    /// <summary>Exit status of a finished task, read from Proxmox; null while it runs or if it cannot be read (the write that waits for it is refused).</summary>
    private async Task<string?> FinTacheAsync(IProxmoxTransport lecture, string upid, CancellationToken ct)
    {
        if (upid.Split(':') is not ["UPID", var noeud, ..])
            return null;
        try
        {
            var etat = HttpProxmoxTransport.DataOf(await lecture.SendAsync(HttpMethod.Get, $"nodes/{noeud}/tasks/{Uri.EscapeDataString(upid)}/status", null, null,
                Delai(null, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)), ct));
            return etat.ValueKind == JsonValueKind.Object && etat.TryGetProperty("exitstatus", out var fin) && fin.ValueKind == JsonValueKind.String ? fin.GetString() : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _Logger.LogWarning("Fin de la tâche {Upid} illisible ({Message})", upid, ex.Message);
            return null;
        }
    }

    /// <summary>
    ///     Action inside a VM (<see cref="CatalogueVm" />): the system comes from the configuration read here (never from the order), the
    ///     catalog translates the action into a write (separate arguments, no shell), the veto judges it (safe path, scope), then it goes out.
    /// </summary>
    private async Task<Resultat> GesteVmAsync(Ordre ordre, Geste geste, Stopwatch chrono, CancellationToken ct)
    {
        if (ordre.Datacenter is null || !_Clients.TryGetValue(ordre.Datacenter, out var client))
            return Refus(ordre.Id, CodesVeto.DatacenterInconnu, ordre.Datacenter ?? "", chrono);
        if (CatalogueVm.Cible(geste) is not { } cible)
            return Refus(ordre.Id, CodesVeto.HorsCatalogue, ordre.Datacenter, chrono);

        var (noeud, vmid) = cible;
        var delai = TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        if (_PoolsClients is not null && PortailZone.EstPortail(ordre.Emetteur) && !await PoolPermisAsync(client, _PoolsClients(ordre.Datacenter), geste, vmid, delai, ct))
        {
            _Logger.LogWarning("Geste {Id} du portail refusé : la VM {VmId} n'est pas dans un pool client de ce connecteur (PoolsClients)", ordre.Id, vmid);
            return Refus(ordre.Id, CodesVeto.PortailRefuse, ordre.Datacenter, chrono);
        }

        var windows = false;
        if (geste.Nom == GestesVm.RedemarrerService)
        {
            var lecture = new TransportLecture(new HttpProxmoxTransport(client.Connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent));
            var config = HttpProxmoxTransport.DataOf(await lecture.SendAsync(HttpMethod.Get,
                string.Create(CultureInfo.InvariantCulture, $"nodes/{noeud}/qemu/{vmid}/config"), null, null, delai, ct));
            windows = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("ostype", out var os) && os.ValueKind == JsonValueKind.String
                      && CatalogueVm.EstWindows(os.GetString());
        }

        // Restore: creation date of the original VM ("meta: ctime") re-read here, never taken on trust; an earlier backup (reused number) is
        // refused. Unreadable: no date, refused.
        DateTimeOffset? creeeLe = null;
        if (geste.Nom == GestesVm.Restaurer
            && int.TryParse(CatalogueVm.Argument(geste, GestesVm.Origine), NumberStyles.None, CultureInfo.InvariantCulture, out var origine))
        {
            var lecture = new TransportLecture(new HttpProxmoxTransport(client.Connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent));
            try
            {
                var config = HttpProxmoxTransport.DataOf(await lecture.SendAsync(HttpMethod.Get,
                    string.Create(CultureInfo.InvariantCulture, $"nodes/{noeud}/qemu/{origine}/config"), null, null, delai, ct));
                creeeLe = config.ValueKind == JsonValueKind.Object && config.TryGetProperty("meta", out var meta) && meta.ValueKind == JsonValueKind.String
                    ? CatalogueVm.CreationDeMeta(meta.GetString())
                    : null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _Logger.LogWarning("Geste {Id} : configuration de la VM {VmId} illisible ({Message})", ordre.Id, origine, ex.Message);
            }
        }

        if (CatalogueVm.Ecriture(geste, windows, ServicesVm.Lire(_Settings.GetText(ZoneSettings.VmServices)), creeeLe,
                TimeSpan.FromSeconds(_Settings.GetInteger(PbsSettings.EarlierGuestMarginSeconds))) is not { } ecriture)
            return Refus(ordre.Id, CodesVeto.HorsCatalogue, ordre.Datacenter, chrono);
        // Like a write: the person's token if identities are active on this datacenter, otherwise the datacenter token; portal action:
        // account of THEIR client only; without a ready identity, refused, never a fallback to the shared token.
        var (jeton, connexion) = ConnexionDe(client.Connexion, ordre.Emetteur, false);
        if (connexion is null)
        {
            _Logger.LogWarning("Geste {Id} refusé : pas d'identité Proxmox prête pour {Who} sur {Datacenter}", ordre.Id, ordre.Emetteur.Oid, ordre.Datacenter);
            return Refus(ordre.Id, CodesVeto.IdentiteAbsente, ordre.Datacenter, chrono) with { Jeton = jeton.ToString() };
        }

        var transport = new HttpProxmoxTransport(connexion, client.Http, client.Entrees, async (w, t) =>
        {
            // Nothing other than the write translated by the catalog goes out under this action.
            if (w.Method != ecriture.Method || !string.Equals(w.Path.TrimStart('/'), ecriture.Path, StringComparison.Ordinal))
                throw new RefusVetoException(new RefusArmement(CodesVeto.HorsCatalogue, ordre.Datacenter));
            if (await _Veto.GesteVmAsync(ordre, w, t) is { } refus)
                throw new RefusVetoException(refus);
        }, _Logger, AppelLent);
        try
        {
            // Read-only action (file read by the agent, no. 13): the transport only judges modifications, so the veto runs before sending.
            if ((ecriture.Method == HttpMethod.Get || ecriture.Method == HttpMethod.Head) && await _Veto.GesteVmAsync(ordre, ecriture, ct) is { } refusLecture)
                return Refus(ordre.Id, refusLecture.Code, refusLecture.Cible, chrono);
            var donnees = HttpProxmoxTransport.DataOf(await transport.SendAsync(ecriture.Method, ecriture.Path, ecriture.Form, null, delai, ct));
            _Logger.LogDebug("Geste {Geste} exécuté sur la VM {VmId} de {Datacenter}", geste.Nom, vmid, ordre.Datacenter);
            _Crees.Acceptee(ordre, null);
            var upid = donnees.ValueKind == JsonValueKind.String && donnees.GetString() is { } texte && texte.StartsWith("UPID:", StringComparison.Ordinal)
                ? texte
                : null;
            return new Resultat(ordre.Id, StatutResultat.Ok, null, null, null, donnees.ValueKind == JsonValueKind.Undefined ? null : donnees.Clone(), upid,
                chrono.ElapsedMilliseconds) { Jeton = jeton.ToString() };
        }
        catch (RefusVetoException refus)
        {
            return Refus(ordre.Id, refus.Refus.Code, refus.Refus.Cible, chrono);
        }
    }

    /// <summary>
    ///     Portal action on a remote connector: the VM (and the one a backup comes from) is in a pool written in the configuration of this machine. The
    ///     pool is read from Proxmox now, never taken from the order; a VM not found is only accepted for a copy placed in one of these pools.
    /// </summary>
    private async Task<bool> PoolPermisAsync(ClientDatacenter client, IReadOnlyCollection<string> permis, Geste geste, int vmid, TimeSpan delai, CancellationToken ct)
    {
        if (permis.Count == 0)
            return false;
        var lecture = new TransportLecture(new HttpProxmoxTransport(client.Connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent));
        var donnees = HttpProxmoxTransport.DataOf(await lecture.SendAsync(HttpMethod.Get, "cluster/resources?type=vm", null, null, delai, ct));
        if (donnees.ValueKind != JsonValueKind.Array)
            return false;
        var pools = new Dictionary<int, string?>();
        foreach (var vm in donnees.EnumerateArray())
            if (vm.TryGetProperty("vmid", out var numero) && numero.TryGetInt32(out var n))
                pools[n] = vm.TryGetProperty("pool", out var pool) && pool.ValueKind == JsonValueKind.String ? pool.GetString() : null;
        bool Permis(string? pool) => pool is not null && permis.Contains(pool, StringComparer.Ordinal);
        if (geste.Nom != GestesVm.Restaurer)
            return pools.TryGetValue(vmid, out var sien) && Permis(sien);
        return int.TryParse(CatalogueVm.Argument(geste, GestesVm.Origine), NumberStyles.None, CultureInfo.InvariantCulture, out var origine)
               && pools.TryGetValue(origine, out var source) && Permis(source)
               && (pools.TryGetValue(vmid, out var cible) ? Permis(cible) : Permis(CatalogueVm.Argument(geste, GestesVm.Pool)));
    }

    /// <summary>Longest timeout a received order may request (the core already caps it under 1 h; the connector does not rely on that).</summary>
    internal const int DelaiMaxSecondes = 3600;

    /// <summary>Longest timeout of a file upload (ISO): the maximum of the "ISO: upload timeout" setting (600 min).</summary>
    internal const int DelaiEnvoiMaxSecondes = 600 * 60;

    /// <summary>
    ///     Timeout of a call: the one requested by the order or the setting, between 1 s and 1 h; a file upload up to
    ///     <see cref="DelaiEnvoiMaxSecondes" /> (otherwise the ISO setting beyond 60 min has no effect).
    /// </summary>
    /// <summary>Call to Proxmox logged as a warning beyond this delay (setting read at each transport).</summary>
    private TimeSpan AppelLent => TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.SlowCallSeconds)));

    internal static TimeSpan Delai(int? demande, long reglage, bool envoi = false) =>
        TimeSpan.FromSeconds(Math.Clamp(demande ?? reglage, 1, envoi ? DelaiEnvoiMaxSecondes : DelaiMaxSecondes));

    /// <summary>
    ///     Tunnel reading allowed: safe path and whitelist judged WITH its query (the fields of <c>access/…</c> are filtered), like
    ///     an all-in-one reading.
    /// </summary>
    internal static bool LectureAutorisee(Lecture lecture)
    {
        var complet = lecture.Requete.Count == 0
            ? lecture.Chemin
            : lecture.Chemin + (lecture.Chemin.Contains('?', StringComparison.Ordinal) ? "&" : "?")
                             + string.Join('&', lecture.Requete.Select(c => Uri.EscapeDataString(c.Nom) + "=" + Uri.EscapeDataString(c.Valeur)));
        return ProxmoxPaths.IsSafePath(complet) && LecturesAutorisees.Autorise(HttpMethod.Get, complet);
    }

    /// <summary>
    ///     Reading received through the tunnel (out-of-stack connector): GET only, whitelisted, on a datacenter of the
    ///     zone; the raw <c>data</c> goes back to the core.
    /// </summary>
    private async Task<Resultat> LireAsync(Ordre ordre, Lecture lecture, Stopwatch chrono, CancellationToken ct)
    {
        if (ordre.Datacenter is null || !_Clients.TryGetValue(ordre.Datacenter, out var client))
            return Refus(ordre.Id, CodesVeto.DatacenterInconnu, ordre.Datacenter ?? "", chrono);
        if (!LectureAutorisee(lecture))
            return Refus(ordre.Id, CodesVeto.CheminRefuse, ordre.Datacenter, chrono);

        var transport = new TransportLecture(new HttpProxmoxTransport(client.Connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent));
        var delai = Delai(lecture.DelaiSecondes, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds));
        var requete = lecture.Requete.Select(c => new KeyValuePair<string, string?>(c.Nom, c.Valeur)).ToList();
        var donnees = HttpProxmoxTransport.DataOf(await transport.SendAsync(HttpMethod.Get, lecture.Chemin, requete.Count > 0 ? requete : null, null, delai, ct));
        return new Resultat(ordre.Id, StatutResultat.Ok, null, null, null, donnees.ValueKind == JsonValueKind.Undefined ? null : donnees.Clone(), null,
            chrono.ElapsedMilliseconds);
    }

    /// <summary>
    ///     Connection of a write: the datacenter's one with the token chosen by <see cref="JetonEcriture" /> (the secret does not leave the
    ///     connector). Null if the identity is not ready (refused). PBS: the person's PBS account when PBS identities are
    ///     active on this server (<see cref="JetonEcriturePbs" />), never a fallback to the server token.
    /// </summary>
    internal (ChoixJeton Jeton, ProxmoxConnection? Connexion) ConnexionDe(ProxmoxConnection connexion, Emetteur emetteur, bool pbs)
    {
        var (choix, secret) = pbs || connexion.Kind == EndpointKind.Pbs
            ? JetonEcriturePbs.Resoudre(_Coffre, connexion.DatacenterId, emetteur)
            : JetonEcriture.Resoudre(_Coffre, connexion.DatacenterId, emetteur);
        return choix.Source switch
        {
            SourceJeton.Datacenter => (choix, connexion),
            SourceJeton.Refus => (choix, null),
            // Checked after the secret was read: made for other addresses than those of this connection, it does not leave.
            _ when choix.TokenId is { } id && secret is { Length: > 0 }
                   && AdressesJetons.Permises(_Coffre!, connexion.DatacenterId, connexion.EnteredUrls) => (choix, connexion with { TokenId = id, TokenSecret = secret }),
            _ => (choix with { Source = SourceJeton.Refus }, null)
        };
    }

    public async Task<Resultat> AutoriserAsync(EnveloppeSignee enveloppe, CancellationToken ct)
    {
        var chrono = Stopwatch.StartNew();
        var verification = _Veto.Verifier(enveloppe);
        if (verification.Ordre is not { } ordre)
            return Refus("", verification.Refus.ToString()!, "", chrono);

        RefusArmement? refus;
        switch (ordre.Corps)
        {
            case CommandeNoeud commande when Catalogue.Commande(commande) is { } nommee:
                refus = await _Veto.CommandeAsync(ordre, nommee, ct);
                break;
            case Geste { Nom: GestesVeto.Armement }:
                refus = await _Veto.CommandeAsync(ordre, null, ct);
                break;
            case CommandeNoeud:
                return Refus(ordre.Id, CodesVeto.HorsCatalogue, ordre.Datacenter ?? "", chrono);
            default:
                return Refus(ordre.Id, CodesVeto.CorpsInattendu, ordre.Datacenter ?? "", chrono);
        }

        return refus is null
            ? new Resultat(ordre.Id, StatutResultat.Ok, null, null, null, null, null, chrono.ElapsedMilliseconds)
            : Refus(ordre.Id, refus.Code, refus.Cible, chrono);
    }

    public uint ReserverCanal() => 0;

    public async Task<FluxOuvert> OuvrirFluxAsync(EnveloppeSignee enveloppe, CancellationToken ct)
    {
        var chrono = Stopwatch.StartNew();
        var verification = _Veto.Verifier(enveloppe);
        if (verification.Ordre is not { } ordre)
            return new FluxOuvert(Refus("", verification.Refus.ToString()!, "", chrono));
        if (ordre.Corps is not OuvrirFlux flux)
            return new FluxOuvert(Refus(ordre.Id, CodesVeto.CorpsInattendu, ordre.Datacenter ?? "", chrono));
        if (!ReglesFlux.Valide(flux))
            return new FluxOuvert(Refus(ordre.Id, CodesVeto.FluxRefuse, ordre.Datacenter ?? "", chrono));
        if (ordre.Datacenter is null || !_Clients.TryGetValue(ordre.Datacenter, out var client))
            return new FluxOuvert(Refus(ordre.Id, CodesVeto.DatacenterInconnu, ordre.Datacenter ?? "", chrono));
        var (refus, fin) = await _Veto.FluxAsync(ordre, flux.Nature, client.Connexion.Protection, ct);
        if (refus is not null)
            return new FluxOuvert(Refus(ordre.Id, refus.Code, refus.Cible, chrono));

        var ok = new Resultat(ordre.Id, StatutResultat.Ok, null, null, null, null, null, chrono.ElapsedMilliseconds);
        if (ReglesFlux.EstSocket(flux.Nature))
        {
            // Same token as the vncproxy / termproxy that gave the ticket: the person's one when
            // identities are active; without a ready identity, refused, never a fallback to the shared token.
            var (jeton, connexion) = ConnexionDe(client.Connexion, ordre.Emetteur, false);
            if (connexion is null)
            {
                _Logger.LogWarning("Flux {Id} refusé : pas d'identité Proxmox prête pour {Who} sur {Datacenter}", ordre.Id, ordre.Emetteur.Oid, ordre.Datacenter);
                return new FluxOuvert(Refus(ordre.Id, CodesVeto.IdentiteAbsente, ordre.Datacenter, chrono) with { Jeton = jeton.ToString() });
            }

            // Same entry node as the requests (hence as the vncproxy/termproxy POST that gave the ticket), same TLS policy as the datacenter client.
            var uri = new Uri(ProxmoxConnection.BaseAddressOf(client.Entrees.ActiveUrl), flux.Cible);
            uri = new UriBuilder(uri) { Scheme = uri.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" }.Uri;
            _Logger.LogDebug("Flux {Id} ouvert sur {Datacenter} ({Token})", ordre.Id, ordre.Datacenter, jeton);
            var socket = await _Handlers.ConnectWebSocketAsync(connexion, uri, ct);
            return new FluxOuvert(ok with { Jeton = jeton.ToString() }, fin is { } limite ? new SocketSigne(socket, limite, _Temps) : socket);
        }

        var delai = Delai(flux.DelaiSecondes, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds));
        var transport = new HttpProxmoxTransport(client.Connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent);
        return new FluxOuvert(ok, null, await transport.DownloadAsync(flux.Cible, null, delai, ct));
    }

    /// <summary>
    ///     Command of the maintenance SSH key (body <see cref="CommandeNoeud" />): catalog (named command, node, bounded argument), veto
    ///     (free reading, exemption, arming), then the catalog line sent to the node's forced script, without a shell. Returns the result and the
    ///     output (null if refused).
    /// </summary>
    internal async Task<(Resultat Resultat, NodeShellResult? Sortie)> ExecuterCommandeAsync(EnveloppeSignee enveloppe, SshNodeTarget cible,
        Func<IReadOnlyList<string>, Task> onLines, CancellationToken ct)
    {
        var chrono = Stopwatch.StartNew();
        var verification = _Veto.Verifier(enveloppe);
        if (verification.Ordre is not { } ordre)
            return (Refus("", verification.Refus.ToString()!, "", chrono), null);
        return await CommandeAsync(ordre, cible, onLines, chrono, ct);
    }

    private async Task<(Resultat Resultat, NodeShellResult? Sortie)> CommandeAsync(Ordre ordre, SshNodeTarget cible, Func<IReadOnlyList<string>, Task> onLines,
        Stopwatch chrono, CancellationToken ct, string? cleVm = null)
    {
        // "shell": only through OuvrirShellAsync (pseudo-terminal), never as a command.
        if (ordre.Corps is not CommandeNoeud corps || corps.Noeud.Length == 0 || Catalogue.Commande(corps) is not { } commande || commande == NodeSshCommand.Shell)
            return (Refus(ordre.Id, CodesVeto.HorsCatalogue, ordre.Datacenter ?? "", chrono), null);
        var nettoyage = CatalogueVm.Nettoyage(ordre) is { } brut && ordre.Datacenter is { } datacenter && _Clients.TryGetValue(datacenter, out var client)
            ? await SituerAsync(ordre, brut, LectureDe(client), ct)
            : null;
        if (await _Veto.CommandeAsync(ordre, commande, ct, nettoyage) is { } refus)
        {
            _Crees.Rendre(ordre);
            return (Refus(ordre.Id, refus.Code, refus.Cible, chrono), null);
        }

        // A command that modifies is never the first contact with a node: a reading keeps its host key first.
        if (cible.ExpectedHostKey is null && NodeSshRules.Modifies(commande))
        {
            _Crees.Rendre(ordre);
            return (Refus(ordre.Id, CodesTunnel.PremierContact, corps.Noeud, chrono), null);
        }

        var sortie = await _Ssh.ExecuteAsync(cible, Catalogue.Ligne(corps), onLines, ct, cleVm);
        return (Ok(ordre.Id, chrono), sortie);
    }

    /// <summary>
    ///     Root shell of a node through the maintenance key: "shell" order without argument (catalog), arming veto like any
    ///     command that modifies, retained host fingerprint required, then the terminal (null if refused). Stack connector only.
    /// </summary>
    internal async Task<(Resultat Resultat, INodePty? Terminal)> OuvrirShellAsync(EnveloppeSignee enveloppe, SshNodeTarget cible, int colonnes, int lignes,
        CancellationToken ct)
    {
        var chrono = Stopwatch.StartNew();
        var verification = _Veto.Verifier(enveloppe);
        if (verification.Ordre is not { } ordre)
            return (Refus("", verification.Refus.ToString()!, "", chrono), null);
        if (ordre.Corps is not CommandeNoeud { Arguments.Count: 0 } corps || corps.Noeud.Length == 0 || Catalogue.Commande(corps) != NodeSshCommand.Shell
            || cible.ExpectedHostKey is null || cible.Input is not null)
            return (Refus(ordre.Id, CodesVeto.HorsCatalogue, ordre.Datacenter ?? "", chrono), null);
        if (await _Veto.CommandeAsync(ordre, NodeSshCommand.Shell, ct) is { } refus)
            return (Refus(ordre.Id, refus.Code, refus.Cible, chrono), null);
        return (Ok(ordre.Id, chrono), await _Ssh.OpenPtyAsync(cible, colonnes, lignes, ct));
    }

    /// <summary>
    ///     IPMI command (power on, shut down, power off): catalog action bound to this board, arming veto, then the command (never retried).
    /// </summary>
    internal async Task<Resultat> ExecuterIpmiAsync(EnveloppeSignee enveloppe, IpmiCible cible, CancellationToken ct)
    {
        var chrono = Stopwatch.StartNew();
        var verification = _Veto.Verifier(enveloppe);
        return verification.Ordre is { } ordre
            ? await IpmiAsync(ordre, cible, chrono, ct)
            : Refus("", verification.Refus.ToString()!, "", chrono);
    }

    private async Task<Resultat> IpmiAsync(Ordre ordre, IpmiCible cible, Stopwatch chrono, CancellationToken ct)
    {
        if (ordre.Corps is not Geste geste || !Catalogue.GesteBmc(geste) || geste.Nom == GestesBmc.RedfishAction
            || Catalogue.Argument(geste, GestesBmc.Hote) != Catalogue.Ipmi(cible.Host, cible.Port)[0].Valeur)
            return Refus(ordre.Id, CodesVeto.HorsCatalogue, ordre.Datacenter ?? "", chrono);
        if (await _Veto.CommandeAsync(ordre, null, ct) is { } refus)
            return Refus(ordre.Id, refus.Code, refus.Cible, chrono);

        if (geste.Nom == GestesBmc.IpmiCouper)
            await Ipmi.CycleAsync(cible, ct);
        else
            await Ipmi.ControlAsync(cible, geste.Nom == GestesBmc.IpmiDemarrer, ct);
        return Ok(ordre.Id, chrono);
    }

    /// <summary>
    ///     Redfish action (POST): catalog action bound to this board, to this path (under the root) and to this body (fingerprint), arming veto,
    ///     then the action (never retried). Returns the result and the board's response (null if refused).
    /// </summary>
    internal async Task<(Resultat Resultat, RedfishEnvoi? Reponse)> ExecuterRedfishAsync(EnveloppeSignee enveloppe, RedfishCible cible, Uri uri, string json,
        CancellationToken ct)
    {
        var chrono = Stopwatch.StartNew();
        var verification = _Veto.Verifier(enveloppe);
        return verification.Ordre is { } ordre
            ? await RedfishAsync(ordre, cible, uri, json, chrono, ct)
            : (Refus("", verification.Refus.ToString()!, "", chrono), null);
    }

    private async Task<(Resultat Resultat, RedfishEnvoi? Reponse)> RedfishAsync(Ordre ordre, RedfishCible cible, Uri uri, string json, Stopwatch chrono,
        CancellationToken ct)
    {
        var attendus = Catalogue.Redfish(cible.Root, uri, json);
        if (ordre.Corps is not Geste { Nom: GestesBmc.RedfishAction } geste || !Catalogue.GesteBmc(geste)
            || NodeHardwareRules.Resolve(cible.Root, uri.ToString()) != uri
            || !NodeHardwareRules.IsCatalogueAction(uri.AbsolutePath)
            || attendus.Any(a => Catalogue.Argument(geste, a.Nom) != a.Valeur))
            return (Refus(ordre.Id, CodesVeto.HorsCatalogue, ordre.Datacenter ?? "", chrono), null);
        if (await _Veto.CommandeAsync(ordre, null, ct) is { } refus)
            return (Refus(ordre.Id, refus.Code, refus.Cible, chrono), null);

        return (Ok(ordre.Id, chrono), await Redfish.PostAsync(cible, uri, json, ct));
    }

    /// <summary>
    ///     Node command or board action received through the tunnel (out-of-stack connector): the target (address, key, password) comes from the
    ///     <see cref="ICiblesZone" /> of the VM, never from the order; then the same path as in memory (catalog, veto, execution). The output
    ///     goes back to the core in the data (<see cref="SortiesGestes" />). Without a known target: refusal <see cref="CodeRefus.NonDisponibleADistance" />.
    /// </summary>
    private async Task<Resultat> GesteDistantAsync(Ordre ordre, Func<HttpContent>? flux, Stopwatch chrono, CancellationToken ct)
    {
        var datacenter = ordre.Datacenter ?? "";
        var indisponible = Refus(ordre.Id, nameof(CodeRefus.NonDisponibleADistance), datacenter, chrono);
        if (_Cibles is null || datacenter.Length == 0)
            return indisponible;
        switch (ordre.Corps)
        {
            case CommandeNoeud commande:
                if (_Cibles.Ssh(datacenter, commande.Noeud) is not { } ssh)
                    return indisponible;
                // Standard input (root password for "join"): arrives on the signed channel, never in the order.
                var cibleSsh = ssh.Cible;
                if (commande.Entree is not null || flux is not null)
                {
                    if (commande.Entree is null || flux is null || Catalogue.Commande(commande) is not { } nature || !Catalogue.PrendEntree(nature)
                        || await EntreeAsync(flux, commande.Entree, EntreeMax(nature), ct) is not { } entree)
                        return Refus(ordre.Id, CodesVeto.HorsCatalogue, datacenter, chrono);
                    cibleSsh = cibleSsh with { Input = entree };
                }

                // Only the end goes back to the core: the lines before it are dropped as they come, an endless output never fills the memory.
                var lignes = new List<string>();
                var total = 0L;
                var (resultat, sortie) = await CommandeAsync(ordre, cibleSsh, recues =>
                {
                    lignes.AddRange(recues);
                    total += recues.Sum(l => (long)l.Length + 1);
                    if (total > 4L * SortiesGestes.MaxCaracteres)
                        total = SortiesGestes.Alleger(lignes);
                    return Task.CompletedTask;
                }, chrono, ct, ssh.Cle);
                return sortie is null ? resultat : resultat with { Donnees = SortiesGestes.Commande(sortie, lignes) };
            case Geste { Nom: GestesBmc.RedfishAction } geste:
                if (geste.Contenu is not { } json || Catalogue.Argument(geste, GestesBmc.Chemin) is not { } chemin
                    || Catalogue.Argument(geste, GestesBmc.Hote) is not { } hote || _Cibles.Redfish(datacenter, hote) is not { } carte
                    || !Uri.TryCreate(carte.Root, chemin, out var uri))
                    return indisponible;
                var (envoye, reponse) = await RedfishAsync(ordre, carte, uri, json, chrono, ct);
                return reponse is null ? envoye : envoye with { Donnees = SortiesGestes.Envoi(reponse) };
            case Geste geste when GestesBmc.Tous.Contains(geste.Nom):
                return Catalogue.Argument(geste, GestesBmc.Hote) is { } carteIpmi && _Cibles.Ipmi(datacenter, carteIpmi) is { } ipmi
                    ? await IpmiAsync(ordre, ipmi, chrono, ct)
                    : indisponible;
            default:
                return Refus(ordre.Id, CodesVeto.HorsCatalogue, datacenter, chrono);
        }
    }

    /// <summary>Maximum size in bytes of a standard input received through the tunnel: a node configuration file, a password; more for the maintenance script.</summary>
    internal static int EntreeMax(NodeSshCommand commande) => commande == NodeSshCommand.SelfUpdate ? 1024 * 1024 : 256 * 1024;

    /// <summary>Input read on its channel: the signed length must be the one received, otherwise null (nothing is executed).</summary>
    internal static async Task<string?> EntreeAsync(Func<HttpContent> flux, ContenuEnvoye annonce, int max, CancellationToken ct)
    {
        if (annonce.Longueur is not { } attendue || attendue < 0 || attendue > max)
            return null;
        using var contenu = flux();
        await using var lecture = await contenu.ReadAsStreamAsync(ct);
        var tampon = new byte[attendue + 1];
        var lus = 0;
        while (lus < tampon.Length && await lecture.ReadAsync(tampon.AsMemory(lus), ct) is > 0 and var n)
            lus += n;
        return lus == attendue ? System.Text.Encoding.UTF8.GetString(tampon, 0, lus) : null;
    }

    /// <summary>
    ///     Board reading received through the tunnel (out-of-stack connector): board and password re-read on the VM, never in the order;
    ///     read only (a board command is an action under the veto). Without a known board: refusal <see cref="CodeRefus.NonDisponibleADistance" />.
    /// </summary>
    private async Task<Resultat> LireCarteAsync(Ordre ordre, LectureCarte lecture, Stopwatch chrono, CancellationToken ct)
    {
        var datacenter = ordre.Datacenter ?? "";
        var indisponible = Refus(ordre.Id, nameof(CodeRefus.NonDisponibleADistance), datacenter, chrono);
        if (_Cibles is null || datacenter.Length == 0)
            return indisponible;
        try
        {
            return await LireCarteAsync(ordre, lecture, _Cibles, datacenter, indisponible, chrono, ct);
        }
        catch (IpmiException ex)
        {
            return Erreur(ordre.Id, CodesCarte.Illisible, ex.Message, null, chrono);
        }
        catch (RedfishException ex)
        {
            // Message for the screen (never a secret); certificate presented by the board (public) so that trust can be granted again.
            return Erreur(ordre.Id, ex.CertificateChanged ? CodesCarte.Certificat : CodesCarte.Illisible, ex.Message, ex.Presented, chrono);
        }
    }

    private async Task<Resultat> LireCarteAsync(Ordre ordre, LectureCarte lecture, ICiblesZone cibles, string datacenter, Resultat indisponible, Stopwatch chrono,
        CancellationToken ct)
    {
        switch (lecture.Nature)
        {
            case NatureLectureCarte.IpmiAlimentation when lecture.Chemin is null && lecture.Nombre is null:
                return cibles.Ipmi(datacenter, lecture.Hote) is { } ipmi
                    ? Ok(ordre.Id, chrono) with { Donnees = SortiesGestes.Alimentation(await Ipmi.PowerAsync(ipmi, ct)) }
                    : indisponible;
            case NatureLectureCarte.IpmiJournal when lecture.Chemin is null && lecture.Nombre is > 0 and <= 1000:
                return cibles.Ipmi(datacenter, lecture.Hote) is { } carteIpmi
                    ? Ok(ordre.Id, chrono) with { Donnees = SortiesGestes.Evenements(await Ipmi.EventsAsync(carteIpmi, lecture.Nombre.Value, ct)) }
                    : indisponible;
            case NatureLectureCarte.Redfish when lecture.Chemin is { } chemin && lecture.Nombre is null:
                if (cibles.Redfish(datacenter, lecture.Hote) is not { } carte)
                    return indisponible;
                // Path under the board's root only (never another address).
                if (!Uri.TryCreate(carte.Root, chemin, out var uri) || NodeHardwareRules.Resolve(carte.Root, uri.ToString()) != uri)
                    return Refus(ordre.Id, CodesVeto.CheminRefuse, datacenter, chrono);
                return Ok(ordre.Id, chrono) with { Donnees = SortiesGestes.Envoi(await Redfish.GetAsync(carte, uri, ct)) };
            default:
                return Refus(ordre.Id, CodesVeto.HorsCatalogue, datacenter, chrono);
        }
    }

    /// <summary>
    ///     Provisioning pass received through the tunnel (out-of-stack connector): provisioning token, created tokens and people's
    ///     links read and written in the VM's vault, never in the order nor the result; allowed paths
    ///     only. Without a provisioning token in the vault: inactive report, nothing is read.
    /// </summary>
    private async Task<Resultat> ProvisionnerAsync(Ordre ordre, ProvisionnerZone corps, Stopwatch chrono, CancellationToken ct)
    {
        var datacenter = ordre.Datacenter ?? "";
        if (_Cibles is null || _Coffre is null || datacenter.Length == 0)
            return Refus(ordre.Id, nameof(CodeRefus.NonDisponibleADistance), datacenter, chrono);
        if (ordre.Emetteur.Nature != NatureEmetteur.Systeme || ProvisionnementDistant.Lire(corps.Souhaits) is not { } souhaits
            || corps.RotationJours is < 1 or > 3650)
            return Refus(ordre.Id, CodesVeto.HorsCatalogue, datacenter, chrono);
        if (!_Clients.TryGetValue(datacenter, out var client))
            return Refus(ordre.Id, CodesVeto.DatacenterInconnu, datacenter, chrono);
        if (_Coffre.Lire(CleSecret.DuProvisionnement(datacenter)) is not { Length: > 0 } secret)
            return Ok(ordre.Id, chrono) with { Donnees = ProvisionnementDistant.Ecrire(BilanProvisionnement.Inactif) };

        // Rollback: "stop" only removes the token (accounts kept, people's tokens have no effect since writes go back
        // to the datacenter token); "purge" first removes all accounts, then the token if nothing failed.
        if (corps.Mode == ModeProvisionnement.Arret)
        {
            _Coffre.Effacer(CleSecret.DuProvisionnement(datacenter));
            return Ok(ordre.Id, chrono) with { Donnees = ProvisionnementDistant.Ecrire(new BilanProvisionnement(false, null, [], [], true)) };
        }

        if (corps.Mode is not (null or ModeProvisionnement.Purge))
            return Refus(ordre.Id, CodesVeto.HorsCatalogue, datacenter, chrono);
        var purge = corps.Mode == ModeProvisionnement.Purge;
        if (purge && souhaits.Count > 0)
            return Refus(ordre.Id, CodesVeto.HorsCatalogue, datacenter, chrono);

        var collecte = new CollecteProvisionnement();
        var delai = TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        // PBS server: same wishes, PBS rights in the "profile" field, pass on the accounts then on the ACLs.
        var rapport = client.Connexion.Kind == EndpointKind.Pbs
            ? await new PbsIdentityProvisioner(_Coffre, collecte, _Temps, _Logger, purge ? null : collecte)
                .RunAsync(datacenter, OuvrirProvisionnementPbs(client.Connexion, secret, delai), souhaits, corps.RotationJours, ct, purge)
            : await new ProxmoxIdentityProvisioner(_Coffre, collecte, _Temps, _Logger, purge ? null : collecte)
                .RunAsync(datacenter, OuvrirProvisionnement(client.Connexion, (ProxmoxIdentityRules.ProvisioningTokenId, secret), delai), souhaits,
                    corps.RotationJours, ct, purge);
        var arrete = purge && rapport is { Ran: true, Failed: 0, Skipped: 0 } && _Coffre.Effacer(CleSecret.DuProvisionnement(datacenter));
        return Ok(ordre.Id, chrono) with
        {
            Donnees = ProvisionnementDistant.Ecrire(new BilanProvisionnement(true, rapport, collecte.Audit, purge ? [] : collecte.Departs, arrete))
        };
    }

    /// <summary>
    ///     Reading of a datacenter: read-only transport (whitelist of readings; any modification is a programming
    ///     error) and the state of its entry nodes. Retains the connection: signed writes for this datacenter use it.
    /// </summary>
    internal (IProxmoxTransport Lecture, EntryFailover Entrees) Ouvrir(ProxmoxConnection connexion)
    {
        var client = Client(connexion);
        return (new TransportLecture(new HttpProxmoxTransport(connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent)), client.Entrees);
    }

    /// <summary>
    ///     Reads of a datacenter on a connection of their own, to be disposed (<c>Connexion</c>): a new firewall rule lets the connections already
    ///     open go on, only a new one proves that the access still works.
    /// </summary>
    internal (IProxmoxTransport Lecture, EntryFailover Entrees, IDisposable Connexion) OuvrirNeuf(ProxmoxConnection saisie)
    {
        var (connexion, _) = AvecMembres(saisie);
        var http = new HttpClient(_Handlers.Create(connexion), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        var entrees = NouvellesEntrees(connexion);
        return (new TransportLecture(new HttpProxmoxTransport(connexion, http, entrees, RefusEcriture, _Logger, AppelLent)), entrees, http);
    }

    /// <summary>
    ///     Accounts of a datacenter with the provisioning token (<paramref name="jeton" />: identifier and secret), on the datacenter's HTTP
    ///     client. The token is only used for the paths of <see cref="ProvisionnementPaths" />; the connection retained for
    ///     signed writes remains the datacenter's one, never this one.
    /// </summary>
    internal IProxmoxAccess OuvrirProvisionnement(ProxmoxConnection connexion, (string Id, string Secret) jeton, TimeSpan delai)
    {
        var client = ClientProvisionnement(connexion);
        var provisionnement = connexion with { TokenId = jeton.Id, TokenSecret = jeton.Secret };
        var http = new HttpProxmoxTransport(provisionnement, client.Http, client.Entrees,
            (ecriture, _) => ProvisionnementPaths.Autorise(ecriture.Method, ecriture.Path, ecriture.Form)
                ? Task.CompletedTask
                : throw new InvalidOperationException("Le jeton de provisionnement n'a pas ce droit."), _Logger, AppelLent);
        return new ProxmoxAccess(new TransportProvisionnement(http), delai);
    }

    /// <summary>
    ///     Accounts of a PBS server with its creation token: paths of <see cref="PbsProvisionnementPaths" /> only, checked
    ///     twice (transport and write guard); the connection of signed writes remains the server's one.
    /// </summary>
    internal IPbsIdentityAccess OuvrirProvisionnementPbs(ProxmoxConnection connexion, string secret, TimeSpan delai)
    {
        var client = ClientProvisionnement(connexion);
        var provisionnement = connexion with { TokenId = PbsIdentityRules.ProvisioningTokenId, TokenSecret = secret };
        var http = new HttpProxmoxTransport(provisionnement, client.Http, client.Entrees,
            (ecriture, _) => PbsProvisionnementPaths.Autorise(ecriture.Method, ecriture.Path, ecriture.Form)
                ? Task.CompletedTask
                : throw new InvalidOperationException("Le jeton de création PBS n'a pas ce droit."), _Logger, AppelLent);
        return new PbsIdentityAccess(new TransportProvisionnementPbs(http), delai);
    }

    /// <summary>
    ///     Client of a pass over the accounts. Its token was typed, or kept, for the addresses of <paramref name="connexion" />: refused if the datacenter is
    ///     now reached at another one (record read before the change).
    /// </summary>
    private ClientDatacenter ClientProvisionnement(ProxmoxConnection connexion)
    {
        var client = Client(connexion);
        return AdressesJetons.Contenues(client.Connexion.EnteredUrls, connexion.EnteredUrls)
               && (_Coffre is null || AdressesJetons.Permises(_Coffre, connexion.DatacenterId, connexion.EnteredUrls))
            ? client
            : throw new InvalidOperationException("Adresse du datacenter changée : passage à relancer.");
    }

    /// <summary>
    ///     "wilco creates the token" ("New datacenter" wizard): short-lived client of the main URL of a cluster not yet
    ///     registered, which captures the presented certificate. Every request, reading included, goes through <see cref="JetonInitialPaths" /> for
    ///     this target; never a "Do not verify" policy (no password sent to an unverified certificate).
    /// </summary>
    internal (IProxmoxTransport Transport, EntryFailover Entrees) OuvrirJetonInitial(ProxmoxConnection connexion, JetonInitialCible cible, CertificateCapture capture,
        TimeSpan delai)
    {
        if (!connexion.VerifyTls)
            throw new InvalidOperationException("Jeton initial : certificat non vérifié, aucun mot de passe envoyé.");
        var http = new HttpClient(_Handlers.Create(connexion, capture), disposeHandler: true) { Timeout = delai };
        var entrees = NouvellesEntrees(connexion);
        return (TransportJetonInitial(connexion, http, entrees, cible, _Logger), entrees);
    }

    /// <summary>Transport of "wilco creates the token" on a given HTTP client (tests: test server of the fake Proxmox).</summary>
    internal static IProxmoxTransport TransportJetonInitial(ProxmoxConnection connexion, HttpClient http, EntryFailover entrees, JetonInitialCible cible, ILogger logger)
    {
        if (!connexion.VerifyTls || connexion.FallbackUrls.Count > 0)
            throw new InvalidOperationException("Jeton initial : certificat non vérifié ou URL de secours, aucun mot de passe envoyé.");
        var guard = (ProxmoxWrite ecriture, CancellationToken _) => JetonInitialPaths.Autorise(cible, ecriture.Method, ecriture.Path, ecriture.Form)
            ? Task.CompletedTask
            : throw new InvalidOperationException("Jeton initial : requête hors des commandes du jeton.");
        return new TransportJetonInitial(cible, new HttpProxmoxTransport(connexion, http, entrees, guard, logger));
    }

    /// <summary>
    ///     Short-lived client of an unregistered configuration (read only), which captures the presented certificate; <paramref name="connexionTcp" />:
    ///     guarded opening of each connection (address typed by a person), otherwise the system's one.
    /// </summary>
    internal (IProxmoxTransport Lecture, EntryFailover Entrees) OuvrirEssai(ProxmoxConnection connexion, CertificateCapture capture, TimeSpan delai,
        Func<System.Net.DnsEndPoint, CancellationToken, ValueTask<Stream>>? connexionTcp = null)
    {
        var http = new HttpClient(_Handlers.Create(connexion, capture, connexionTcp), disposeHandler: true) { Timeout = delai };
        var entrees = NouvellesEntrees(connexion);
        return (new TransportLecture(new HttpProxmoxTransport(connexion, http, entrees, RefusEcriture, _Logger, AppelLent)), entrees);
    }

    /// <summary>Releases the HTTP client of a datacenter (modified or deleted).</summary>
    internal void Oublier(string datacenterId)
    {
        if (_Clients.TryRemove(datacenterId, out var client))
            client.Http.Dispose();
    }

    /// <summary>Entry nodes as the requests see them (nothing known before the first one: the main one is active).</summary>
    internal IReadOnlyList<EntryPointStatusDto> Entrees(ProxmoxConnection connexion)
    {
        // Same choice as Client: the state shown is that of the client serving the requests, even for an older record.
        var (effective, cle) = AvecMembres(connexion);
        return _Clients.TryGetValue(connexion.DatacenterId, out var client) && Sert(client, cle, connexion)
            ? client.Entrees.Snapshot()
            : NouvellesEntrees(effective).Snapshot();
    }

    public void Dispose()
    {
        foreach (var client in _Clients.Values)
            client.Http.Dispose();
        _Clients.Clear();
    }

    /// <summary>Command named by its wire word (<see cref="NodeSshRules.Wire(NodeSshCommand)" />), null if unknown.</summary>
    internal static NodeSshCommand? Commande(string filaire) => Catalogue.Nommee(filaire);

    private static Resultat Erreur(string ordre, string code, string raison, string? details, Stopwatch chrono) =>
        new(ordre, StatutResultat.Erreur, code, null, raison, null, null, chrono.ElapsedMilliseconds) { Details = details };

    private static Resultat Ok(string ordre, Stopwatch chrono) => new(ordre, StatutResultat.Ok, null, null, null, null, null, chrono.ElapsedMilliseconds);

    /// <summary>
    ///     Update requested by the core: dropped in the exchange folder for the VM's tool, which alone judges the image (pinned
    ///     signature, version, window). Refused without the tool (stack connector, LXC), from an automation or for a malformed version.
    /// </summary>
    private Resultat DemanderMiseAJour(Ordre ordre, MiseAJourImage maj, Stopwatch chrono)
    {
        if (_MiseAJour?.Etat() is null || ordre.Emetteur.Nature != NatureEmetteur.Personne || !MiseAJour.ReglesMiseAJour.VersionValide(maj.Version))
            return Refus(ordre.Id, CodesVeto.CorpsInattendu, "", chrono);
        try
        {
            _MiseAJour!.Demander(new MiseAJour.DemandeMiseAJour(maj.Version, _Temps.GetUtcNow(), ordre.Emetteur.Upn, ordre.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _Logger.LogWarning("Mise à jour : demande non posée dans {Dossier} ({Message})", _MiseAJour!.Chemin, ex.Message);
            return new Resultat(ordre.Id, StatutResultat.Erreur, MiseAJour.CodesMiseAJour.DossierIllisible, null, "Dossier de mise à jour illisible", null, null,
                chrono.ElapsedMilliseconds);
        }

        _Logger.LogInformation("Mise à jour vers {Version} demandée par {Upn} (ordre {Ordre})", maj.Version, ordre.Emetteur.Upn, ordre.Id);
        var etat = JsonSerializer.SerializeToElement(_MiseAJour!.Etat());
        return new Resultat(ordre.Id, StatutResultat.Ok, null, null, null, etat, null, chrono.ElapsedMilliseconds);
    }

    private static Resultat Refus(string ordre, string code, string cible, Stopwatch chrono) =>
        new(ordre, StatutResultat.Refuse, code, null, cible, null, null, chrono.ElapsedMilliseconds);

    private ClientDatacenter Client(ProxmoxConnection saisie)
    {
        // Entry doors typed in, plus the other cluster members learned: one more member (or a learned fingerprint) rebuilds the client.
        var (connexion, cle) = AvecMembres(saisie);
        if (_Clients.TryGetValue(connexion.DatacenterId, out var client) && Sert(client, cle, saisie))
            return client;

        lock (_Verrou)
        {
            // A long job keeps the datacenter record from when it started: its connection never replaces that of a more recent record
            // (token, address, fingerprint from before the change), it uses it.
            if (_Clients.TryGetValue(connexion.DatacenterId, out client) && Sert(client, cle, saisie))
                return client;

            LierJetons(saisie);
            // The old client (stale configuration) is not released here: a request may still be using it. The garbage
            // collector will do it; its connections expire with PooledConnectionLifetime. No base address nor own timeout: each
            // request targets the chosen entry URL, with the timeout of its call.
            client = new ClientDatacenter(cle, connexion,
                new HttpClient(_Handlers.Create(connexion), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan }, NouvellesEntrees(connexion));
            _Clients[connexion.DatacenterId] = client;
            return client;
        }
    }

    /// <summary>
    ///     Before the first request to these addresses: the tokens of the people made for others are erased. In the core, a mark then refuses the writes
    ///     until the creation token is typed again; on a VM, its administrator changes the address and types the token there.
    /// </summary>
    private void LierJetons(ProxmoxConnection saisie)
    {
        if (_Coffre is null)
            return;
        try
        {
            if (AdressesJetons.Lier(_Coffre, saisie.DatacenterId, saisie.EnteredUrls, Ticks(saisie.CacheKey) ?? 0, marquer: _Cibles is null))
                _Logger.LogWarning("Proxmox {Datacenter} : adresse changée, jetons des personnes et jeton de création effacés", saisie.DatacenterName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not erased, but the note still names the former addresses: these tokens do not leave for the new ones.
            _Logger.LogError(ex, "Proxmox {Datacenter} : adresses des jetons non notées dans le coffre", saisie.DatacenterName);
        }
    }

    /// <summary>Does the known client serve this record: same key, or a record newer than the given one (never replaced by an older one).</summary>
    private static bool Sert(ClientDatacenter client, string cle, ProxmoxConnection saisie) =>
        client.Cle == cle || PlusRecente(client.Connexion.CacheKey, saisie.CacheKey);

    /// <summary>
    ///     Does the known connection come from a record newer than the given one? Keys "id|ticks of the change"
    ///     (<c>ProxmoxConnectionRecords</c>); a key of another shape never counts as newer.
    /// </summary>
    internal static bool PlusRecente(string connue, string donnee) =>
        Ticks(connue) is { } a && Ticks(donnee) is { } b && a > b
        && string.Equals(connue[..connue.LastIndexOf('|')], donnee[..donnee.LastIndexOf('|')], StringComparison.Ordinal);

    private static long? Ticks(string cle) =>
        cle.LastIndexOf('|') is > 0 and var barre
        && long.TryParse(cle.AsSpan(barre + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks)
            ? ticks
            : null;

    // Delays re-read at each URL choice: a change on the Settings page applies immediately, without recreating the client.
    private EntryFailover NouvellesEntrees(ProxmoxConnection connexion) => new(connexion.EntryUrls, _Temps, () => new EntryFailoverDelays(
        TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.EntryCooldownSeconds))),
        TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.PrimaryRetrySeconds)))),
        () => _Evitement?.Current(connexion.DatacenterId) ?? [])
    {
        Observer = (chemin, reponse) => Observer(connexion, chemin, reponse)
    };

    /// <summary>
    ///     Effective connection of a datacenter: the doors typed in, then the other cluster members whose certificate verifies
    ///     (<see cref="EntryDoorRules.MemberUrls" />), with their learned fingerprints; and the key of the matching HTTP client.
    /// </summary>
    private (ProxmoxConnection Connexion, string Cle) AvecMembres(ProxmoxConnection connexion)
    {
        var (membres, empreintes) = _Membres.Get(connexion.DatacenterId, connexion.EnteredUrls);
        if (membres.Count == 0 || connexion.Kind != EndpointKind.Pve)
            return (connexion, connexion.CacheKey);
        var portes = EntryDoorRules.MemberUrls(connexion.ApiUrl, connexion.EntryUrls, membres, !string.IsNullOrWhiteSpace(connexion.TlsCaCertificate),
            !string.IsNullOrEmpty(connexion.TlsFingerprint), empreintes);
        if (portes.Count == 0)
            return (connexion, connexion.CacheKey);
        // Only the fingerprints of members added automatically: the main door and the typed URLs keep the pinned fingerprint.
        var hotes = portes.Select(p => EntryDoorRules.BareHost(EntryDoorRules.HostOf(p) ?? "")).ToHashSet(StringComparer.Ordinal);
        var utiles = empreintes.Where(e => hotes.Contains(e.Key)).ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        var cle = string.Join('|', [connexion.CacheKey, .. portes, .. utiles.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Key + "=" + e.Value)]);
        return (connexion with
        {
            EnteredUrls = connexion.EnteredUrls, FallbackUrls = [.. connexion.FallbackUrls, .. portes], MemberFingerprints = utiles
        }, cle);
    }

    /// <summary>
    ///     Successful reading of a datacenter: learns its members; in "pinned fingerprint" mode, then asks (in the background, through the doors
    ///     already verified) for the fingerprint of the members that have none, at most once per spacing delay of a failing door.
    /// </summary>
    private void Observer(ProxmoxConnection connexion, string chemin, JsonElement reponse)
    {
        if (_Membres.Observe(connexion.DatacenterId, connexion.EnteredUrls, chemin, reponse))
            _Logger.LogInformation("Proxmox {Datacenter} : membres du cluster appris ({Chemin}) : portes d'entrée de secours mises à jour",
                connexion.DatacenterName, chemin);
        if (string.IsNullOrEmpty(connexion.TlsFingerprint) || chemin.Trim('/') != "cluster/status")
            return;
        var noms = _Membres.FingerprintsToLearn(connexion.DatacenterId, connexion.EnteredUrls, _Temps.GetUtcNow(),
            TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.EntryCooldownSeconds))));
        if (noms.Count == 0 || !_Clients.TryGetValue(connexion.DatacenterId, out var client))
            return;
        var lecture = new HttpProxmoxTransport(client.Connexion, client.Http, client.Entrees, RefusEcriture, _Logger, AppelLent);
        var delai = TimeSpan.FromSeconds(Math.Max(1, _Settings.GetInteger(ProxmoxSettings.CallTimeoutSeconds)));
        _ = Task.Run(async () =>
        {
            foreach (var nom in noms)
            {
                try
                {
                    await lecture.SendAsync(HttpMethod.Get, $"nodes/{Uri.EscapeDataString(nom)}/certificates/info", null, null, delai,
                        CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _Logger.LogDebug("Proxmox {Datacenter} : empreinte de {Node} non lue ({Message})", connexion.DatacenterName, nom, ex.Message);
                }
            }
        });
    }

    private const string LectureSeule = "Client Proxmox en lecture seule : utiliser CreateWriter pour modifier un datacenter.";

    private static Task RefusEcriture(ProxmoxWrite _, CancellationToken __) => throw new InvalidOperationException(LectureSeule);

    /// <summary>Redfish client owned by the connector (outside the web host): a single one, with the handler of <see cref="RedfishTransport" />.</summary>
    private sealed class ClientRedfish : IHttpClientFactory
    {
        private readonly HttpMessageHandler _Handler = RedfishTransport.CreateHandler();

        public HttpClient CreateClient(string name) => new(_Handler, disposeHandler: false);
    }

    /// <summary>HTTP client of a datacenter and state of its entry nodes, valid for one configuration (<see cref="Cle" />).</summary>
    private sealed record ClientDatacenter(string Cle, ProxmoxConnection Connexion, HttpClient Http, EntryFailover Entrees);

    /// <summary>Veto refusal during a send (before an attempt): stops the send, returned as a "refused" result.</summary>
    private sealed class RefusVetoException(RefusArmement refus) : Exception(refus.Code)
    {
        public RefusArmement Refus { get; } = refus;
    }

    /// <summary>Readings only, whitelisted; a modification is a programming error.</summary>
    private sealed class TransportLecture(IProxmoxTransport http) : IProxmoxTransport
    {
        public Task<JsonElement> SendAsync(HttpMethod method, string path, IEnumerable<KeyValuePair<string, string?>>? form, Func<HttpContent>? body,
            TimeSpan timeout, CancellationToken ct)
        {
            if (!_Lectures.Contains(method))
                throw new InvalidOperationException(LectureSeule);
            if (!ProxmoxPaths.IsSafePath(path) || !LecturesAutorisees.Autorise(method, path))
                throw ProxmoxTransportException.UnsafePath(Messages.Error_Validation_Data);
            return http.SendAsync(method, path, form, body, timeout, ct);
        }

        public Task<ProxmoxDownload> DownloadAsync(string path, IReadOnlyDictionary<string, string?>? query, TimeSpan timeout, CancellationToken ct) =>
            LecturesAutorisees.Autorise(HttpMethod.Get, ProxmoxPaths.WithQuery(path, query))
                ? http.DownloadAsync(path, query, timeout, ct)
                : throw ProxmoxTransportException.UnsafePath(Messages.Error_Validation_Data);

        public Task<IReadOnlyList<EntryPointProbe>> ProbeEntryPointsAsync(TimeSpan timeout, CancellationToken ct) => http.ProbeEntryPointsAsync(timeout, ct);
    }
}
