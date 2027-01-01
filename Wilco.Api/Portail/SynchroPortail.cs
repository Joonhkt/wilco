using System.Globalization;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Connecteur.Proxmox;
using Wilco.Connecteur.Zone;
using Wilco.Contrats;

namespace Wilco.Api.Portail;

/// <summary>Execution of an accepted portal action: returns null if it is done, otherwise the refusal or failure code; also traces the core's refusals.</summary>
public interface IExecuteurGestesPortail
{
    Task<string?> ExecuterAsync(DemandePortail demande, CibleClient cible, Geste geste, CancellationToken ct);

    /// <summary>Audit of a request refused by the core (format, client, server, action, freshness).</summary>
    Task NoterRefusAsync(DemandePortail demande, CibleClient? cible, string code, CancellationToken ct);
}

/// <summary>
///     Execution of the portal actions: the settings, the client and the VM are re-read right before (its turn may come long after the
///     judgement; the VM may have changed node or pool), then the
///     action goes out as a signed <see cref="Geste" /> (never as a write) to the only connector of the VM's production, in the name of the
///     portal's service account (<see cref="PortailZone.Principal" />: without human arming, bounded by the core's setting then by the
///     connector's one). Each request is audited (accepted, refused, executed, failed) with the client and the portal person.
/// </summary>
internal sealed class ExecuteurGestesPortail(
    IInventoryService inventaire,
    IProxmoxClientFactory clients,
    IAuditService audit,
    ILogger<ExecuteurGestesPortail> journal,
    ISettingsService? reglages = null,
    TimeProvider? horloge = null,
    IClientRegistry? registre = null,
    OriginesSauvegardes? origines = null) : IExecuteurGestesPortail
{
    // "Alongside" restores of a same datacenter one after the other, from the free number up to the creation; last number given kept (otherwise
    // two copies would read the same cluster/nextid).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _Numeros = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _Donnes = new(StringComparer.Ordinal);

    /// <summary>Number of the copy: that of <c>cluster/nextid</c>, unless it has already been given (creation not yet visible): the one after the last given.</summary>
    internal static int NumeroLibre(int lu, int? dernierDonne) => dernierDonne is { } d && d >= lu ? d + 1 : lu;

    /// <summary>
    ///     Portal service account, the person and the client of the portal in the label (connector log, audit); the client code goes
    ///     into the signed order: the connector acts with the Proxmox account of THIS client, limited to its pool.
    /// </summary>
    internal static AppUser Compte(DemandePortail demande) =>
        new(PortailZone.Principal, $"portail {demande.Client}/{demande.Personne}", [], null, null) { PortalClient = demande.Client };

    public async Task<string?> ExecuterAsync(DemandePortail demande, CibleClient cible, Geste geste, CancellationToken ct)
    {
        if (await RefusDuMomentAsync(demande, cible, ct) is { } change)
        {
            await NoterRefusAsync(demande, cible, change, ct);
            return change;
        }

        GuestContext contexte;
        try
        {
            contexte = await inventaire.FindFreshGuestAsync(cible.DatacenterId, cible.VmId, ct);
        }
        catch (ApiException)
        {
            await NoterRefusAsync(demande, cible, CodesDemande.Indisponible, ct);
            return CodesDemande.Indisponible;
        }

        var invite = contexte.Guest;
        // Catalog actions target a QEMU VM; a container or a template does not get any, nor a VM that left the client's pool since the view.
        if (invite.Type != GuestType.Qemu || invite.IsTemplate || (cible.Pool is not null && !string.Equals(invite.Pool, cible.Pool, StringComparison.Ordinal)))
        {
            await NoterAsync(demande, contexte, nameof(Messages.Portail_Audit_Refusee), CodesDemande.Indisponible, false);
            return CodesDemande.Indisponible;
        }

        // Backup of a storage shared with another datacenter: its origin is proven again now, before any shutdown (the view may be a little old).
        if (geste.Nom == GestesVm.Restaurer && origines is not null
            && !await origines.EstSienneAsync(contexte, geste.Arguments.FirstOrDefault(a => a.Nom == GestesVm.Archive)?.Valeur ?? "", ct))
        {
            await NoterAsync(demande, contexte, nameof(Messages.Portail_Audit_Refusee), CodesDemande.SauvegardeInconnue, false);
            return CodesDemande.SauvegardeInconnue;
        }

        // The client of the target (registry code, rechecked by the judge): its Proxmox account will perform the action.
        var compte = Compte(demande) with { PortalClient = cible.Client };
        await NoterAsync(demande, contexte, nameof(Messages.Portail_Audit_Acceptee), null, true);
        var verrou = geste.Nom == GestesVm.Restaurer && geste.Arguments.Any(a => a is { Nom: GestesVm.Force, Valeur: "0" })
            ? _Numeros.GetOrAdd(contexte.Datacenter.Id, _ => new SemaphoreSlim(1, 1))
            : null;
        if (verrou is not null)
            await verrou.WaitAsync(ct);
        try
        {
            if (geste.Nom == GestesVm.Restaurer)
                geste = await PreparerRestaurationAsync(contexte, compte, geste, ct);
            await clients.GesteVmAsync(contexte.Datacenter, compte, JugeDemandes.AvecNoeud(geste, invite.Node), ct);
        }
        catch (Exception ex) when (ex is ApiException or ProxmoxApiException or ProxmoxTransportException or HttpRequestException or TimeoutException
                                       or InvalidOperationException)
        {
            journal.LogWarning("Portail : geste {Geste} du client {Client} en échec sur la VM {VmId} ({Message})", geste.Nom, demande.Client, invite.VmId,
                ex.Message);
            await NoterAsync(demande, contexte, nameof(Messages.Portail_Audit_Echouee), ex.Message, false);
            return CodesDemande.Echec;
        }
        finally
        {
            verrou?.Release();
        }

        journal.LogInformation("Portail : geste {Geste} du client {Client} exécuté sur la VM {VmId}", geste.Nom, demande.Client, invite.VmId);
        try
        {
            await NoterAsync(demande, contexte, nameof(Messages.Portail_Audit_Executee), null, true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The action has taken place: the failure of the following audit is logged, the client sees the success.
            journal.LogError(ex, "Portail : audit du geste {Geste} du client {Client} en échec après son exécution sur la VM {VmId}", geste.Nom, demande.Client, invite.VmId);
        }

        return null;
    }

    /// <summary>What changed since the request was judged: action turned off, request too old by now, client disabled, destroyed or moved; null if nothing did.</summary>
    private async Task<string?> RefusDuMomentAsync(DemandePortail demande, CibleClient cible, CancellationToken ct)
    {
        if (reglages is not null)
        {
            if (!JugeDemandes.Permis(reglages.GetText(PortailSettings.AllowedGestures)).Contains(demande.Geste))
                return CodesDemande.GesteInterdit;
            if ((horloge ?? TimeProvider.System).GetUtcNow() - demande.Emise > TimeSpan.FromMinutes(reglages.GetInteger(PortailSettings.RequestValidityMinutes)))
                return CodesDemande.Expiree;
        }

        if (registre is null)
            return null;
        return await registre.FindAsync(cible.Client, ct) is { Active: true, DestroyedAt: null } client && client.DatacenterId == cible.DatacenterId
               && (cible.Pool is null || string.Equals(client.Pool, cible.Pool, StringComparison.Ordinal))
            ? null
            : CodesDemande.ClientInconnu;
    }

    /// <summary>
    ///     Before a restore: alongside, the number of the copy is the next free number of the cluster (Proxmox refuses a taken number anyway, without
    ///     <c>force</c>); in place, the server is first shut down cleanly by the catalog action and we wait until it is (setting), otherwise
    ///     nothing is restored.
    /// </summary>
    private async Task<Geste> PreparerRestaurationAsync(GuestContext contexte, AppUser compte, Geste geste, CancellationToken ct)
    {
        var lecteur = clients.CreateReader(contexte.Datacenter);
        var invite = contexte.Guest;
        if (geste.Arguments.Any(a => a is { Nom: GestesVm.Force, Valeur: "0" }))
        {
            var suivant = await lecteur.GetAsync<System.Text.Json.JsonElement>("cluster/nextid", ct: ct);
            var numero = suivant.ValueKind == System.Text.Json.JsonValueKind.Number ? suivant.GetInt32().ToString(CultureInfo.InvariantCulture) : suivant.GetString();
            if (!int.TryParse(numero, NumberStyles.None, CultureInfo.InvariantCulture, out var lu) || lu < 100)
                throw new InvalidOperationException("cluster/nextid illisible");
            var libre = NumeroLibre(lu, _Donnes.TryGetValue(contexte.Datacenter.Id, out var donne) ? donne : null);
            _Donnes[contexte.Datacenter.Id] = libre;
            var texte = libre.ToString(CultureInfo.InvariantCulture);
            return geste with { Arguments = [.. geste.Arguments.Select(a => a.Nom == GestesVm.VmId ? a with { Valeur = texte } : a)] };
        }

        var chemin = $"nodes/{invite.Node}/qemu/{invite.VmId.ToString(CultureInfo.InvariantCulture)}/status/current";
        if (await EstArreteAsync(lecteur, chemin, ct))
            return geste;
        await clients.GesteVmAsync(contexte.Datacenter, compte, JugeDemandes.AvecNoeud(
            new Geste(GestesVm.Arreter, [new ChampFormulaire(GestesVm.VmId, invite.VmId.ToString(CultureInfo.InvariantCulture))]), invite.Node), ct);
        var temps = horloge ?? TimeProvider.System;
        var limite = temps.GetUtcNow() + TimeSpan.FromSeconds(reglages?.GetInteger(PortailSettings.RestoreStopSeconds) ?? 120);
        while (temps.GetUtcNow() < limite)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), temps, ct);
            if (await EstArreteAsync(lecteur, chemin, ct))
                return geste;
        }

        throw new InvalidOperationException("serveur toujours en marche : restauration sur place abandonnée");
    }

    private static async Task<bool> EstArreteAsync(ProxmoxClient lecteur, string chemin, CancellationToken ct)
    {
        var etat = await lecteur.GetAsync<System.Text.Json.JsonElement>(chemin, ct: ct);
        return etat.ValueKind == System.Text.Json.JsonValueKind.Object && etat.TryGetProperty("status", out var statut) && statut.GetString() == "stopped";
    }

    public async Task NoterRefusAsync(DemandePortail demande, CibleClient? cible, string code, CancellationToken ct)
    {
        var detail = AuditDetail.Of(nameof(Messages.Portail_Audit_Refusee), demande.Client, demande.Personne, code);
        await audit.LogAsync(Compte(demande), Action(demande.Geste), cible is null ? AuditEntityTypes.Client : AuditEntityTypes.VirtualMachine,
            cible is null ? demande.Client : cible.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext { Success = false, Detail = detail });
    }

    private Task<string?> NoterAsync(DemandePortail demande, GuestContext contexte, string cle, string? raison, bool succes)
    {
        var detail = AuditDetail.Of(cle, demande.Client, demande.Personne, raison ?? "");
        return audit.LogAsync(Compte(demande), Action(demande.Geste), AuditEntityTypes.FromGuest(contexte.Guest.Type),
            contexte.Guest.VmId.ToString(CultureInfo.InvariantCulture), new AuditContext
            {
                EntityName = contexte.Guest.Name, Datacenter = contexte.Datacenter, Success = succes,
                Detail = succes || raison is null ? detail : AuditDetail.Failure(detail, raison)
            });
    }

    /// <summary>Audit action of the action (and so its operation code: 1111, 1112, 1113, 1119).</summary>
    internal static string Action(GestePortail geste) => geste switch
    {
        GestePortail.Demarrer => AuditActions.Start,
        GestePortail.Arreter => AuditActions.Shutdown,
        GestePortail.Redemarrer => AuditActions.Reboot,
        GestePortail.Restaurer => AuditActions.Restore,
        _ => AuditActions.GuestRestartService,
    };
}

/// <summary>
///     Core-side processing of the requests sent up: each request is only judged once (number already seen = same outcome, never replayed),
///     then rechecked (<see cref="JugeDemandes" />) and entrusted to the executor. The numbers already seen are in memory: a request issued
///     before the start is refused, nobody knows any more whether it was done; the client asks again.
/// </summary>
public sealed class CoeurSync(IExecuteurGestesPortail executeur, TimeProvider horloge, ILogger<CoeurSync> journal)
{
    private const int NumerosRetenus = 10_000;
    private readonly Dictionary<string, IssueDemande> _Vues = new(StringComparer.Ordinal);
    private readonly Queue<string> _Ordre = new();
    private readonly DateTimeOffset _Depart = horloge.GetUtcNow();

    // Last action of each VM: the next one waits for it, from one message to the next too. Behind a background one, it is in the background as well.
    private readonly Dictionary<(string DatacenterId, int VmId), (Task Tache, bool EnFond)> _DerniereParVm = [];

    // In-place restores (shutdown awaited up to the setting): outside the exchange round, their outcome goes out at the next round.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _EnFond = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentQueue<IssueDemande> _Finies = new();

    /// <summary>An action that waits for the server to shut down: the in-place restore.</summary>
    internal static bool EnFond(Geste geste) => geste.Nom == GestesVm.Restaurer && geste.Arguments.Any(a => a is { Nom: GestesVm.Force, Valeur: "1" });

    /// <summary>Outcomes that did not leave (link cut, end of the round): sent with the next ones.</summary>
    public void Garder(IssuesDemandes issues)
    {
        foreach (var issue in issues.Issues)
            _Finies.Enqueue(issue);
    }

    /// <summary>Outcomes of the actions finished in the background since the last call (kept like the others) and those that did not leave, or null if there are none.</summary>
    public IssuesDemandes? Terminees()
    {
        var issues = new List<IssueDemande>();
        while (_Finies.TryDequeue(out var issue))
        {
            Retenir(issue.Id, issue);
            _EnFond.TryRemove(issue.Id, out _);
            issues.Add(issue);
        }

        return issues.Count == 0 ? null : new IssuesDemandes(issues);
    }

    private async Task TerminerEnFondAsync(DemandePortail demande, Task<IssueDemande> tache)
    {
        IssueDemande issue;
        try
        {
            issue = await tache;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            journal.LogWarning("Portail : demande {Id} du client {Client} en échec ({Message})", demande.Id, demande.Client, ex.Message);
            issue = new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.Echec);
        }
        catch (OperationCanceledException)
        {
            _EnFond.TryRemove(demande.Id, out _);
            return;
        }

        _Finies.Enqueue(issue);
    }

    public async Task<IssuesDemandes> TraiterAsync(DemandesPortail demandes, IReadOnlyDictionary<string, CibleClient> carte,
        IReadOnlySet<GestePortail> permis, TimeSpan validite, CancellationToken ct)
    {
        // Requests are judged in order; actions of different VMs go together (a slow connector no longer freezes the others),
        // those of a same VM one after the other, in the order received.
        var taches = new List<(DemandePortail Demande, Task<IssueDemande> Issue)>();
        foreach (var finie in _DerniereParVm.Where(d => d.Value.Tache.IsCompleted).Select(d => d.Key).ToList())
            _DerniereParVm.Remove(finie);
        var dansLeLot = new Dictionary<string, Task<IssueDemande>>(StringComparer.Ordinal);
        foreach (var demande in demandes.Demandes)
        {
            if (_Vues.TryGetValue(demande.Id, out var deja))
            {
                taches.Add((demande, Task.FromResult(deja)));
                continue;
            }

            // Already in progress in the background: its outcome will go out when the action ends.
            if (_EnFond.ContainsKey(demande.Id))
                continue;

            if (dansLeLot.TryGetValue(demande.Id, out var jumelle))
            {
                taches.Add((demande, jumelle));
                continue;
            }

            var jugement = JugeDemandes.Juger(demande, carte, permis, horloge.GetUtcNow(), validite);
            if (jugement.Geste is not null && demande.Emise < _Depart)
                jugement = new Jugement(new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.Expiree), null, null);
            Task<IssueDemande> tache;
            if (jugement is { Cible: { } cible, Geste: { } geste })
            {
                var vm = (cible.DatacenterId, cible.VmId);
                var avant = _DerniereParVm.TryGetValue(vm, out var derniere) ? derniere : (Tache: Task.CompletedTask, EnFond: false);
                tache = ExecuterApresAsync(avant.Tache, demande, cible, geste, jugement.Issue, ct);
                var enFond = EnFond(geste) || avant.EnFond;
                _DerniereParVm[vm] = (tache, enFond);
                if (enFond)
                {
                    // No outcome in this round: the next push goes out without waiting for the server to shut down.
                    _EnFond[demande.Id] = 0;
                    _ = TerminerEnFondAsync(demande, tache);
                    continue;
                }
            }
            else
            {
                // The client, the server and the action did not pass the recheck: audit of the refusal, nothing goes out.
                tache = RefuserAsync(demande, carte, jugement.Issue, ct);
            }

            dansLeLot[demande.Id] = tache;
            taches.Add((demande, tache));
        }

        var issues = new List<IssueDemande>();
        foreach (var (demande, tache) in taches)
        {
            IssueDemande issue;
            try
            {
                issue = await tache;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The action may have gone out: its outcome is "échec", kept (never replayed), and the other actions of the batch are reported all the same.
                journal.LogError(ex, "Portail : demande {Id} du client {Client} en échec imprévu", demande.Id, demande.Client);
                issue = new IssueDemande(demande.Id, StatutDemande.Refusee, CodesDemande.Echec);
            }

            if (_Vues.ContainsKey(demande.Id))
            {
                issues.Add(issue);
                continue;
            }

            if (issue.Statut == StatutDemande.Refusee)
                journal.LogWarning("Portail : demande {Id} du client {Client} refusée ({Code})", demande.Id, demande.Client, issue.Code);
            Retenir(demande.Id, issue);
            issues.Add(issue);
        }

        return new IssuesDemandes(issues);
    }

    private async Task<IssueDemande> ExecuterApresAsync(Task avant, DemandePortail demande, CibleClient cible, Geste geste, IssueDemande issue, CancellationToken ct)
    {
        try
        {
            await avant;
        }
        catch (Exception)
        {
            // The failure of the previous action on this VM is reported to its own request; this one goes out all the same.
        }

        var refus = await executeur.ExecuterAsync(demande, cible, geste, ct);
        return refus is null ? issue : new IssueDemande(demande.Id, StatutDemande.Refusee, refus);
    }

    private async Task<IssueDemande> RefuserAsync(DemandePortail demande, IReadOnlyDictionary<string, CibleClient> carte, IssueDemande issue, CancellationToken ct)
    {
        await executeur.NoterRefusAsync(demande, carte.TryGetValue(demande.Serveur ?? "", out var visee) && visee.Client == demande.Client ? visee : null,
            issue.Code ?? CodesDemande.Format, ct);
        return issue;
    }

    private void Retenir(string id, IssueDemande issue)
    {
        if (!Guid.TryParseExact(id, "D", out _))
            return;
        if (_Vues.TryAdd(id, issue))
            _Ordre.Enqueue(id);
        while (_Ordre.Count > NumerosRetenus)
            _Vues.Remove(_Ordre.Dequeue());
    }
}

/// <summary>Deployment settings of the link (address and certificates, not thresholds): <c>Portail</c> section; fingerprint read at each start of the link.</summary>
public sealed record OptionsLienPortail(Uri Adresse, string Certificat, string Cle, IReadOnlyList<string> EmpreintesPortail, int KeepAliveSecondes = 20,
    int KeepAliveTimeoutSecondes = 60)
{
    /// <summary>
    ///     Link options: <c>Portail</c> section, the address and fingerprint of the Settings ("Portal on another host") taking precedence when
    ///     they are given; <paramref name="reglages" /> null: section only.
    /// </summary>
    public static OptionsLienPortail? Lire(IConfiguration configuration, ISettingsService? reglages = null)
    {
        var section = configuration.GetSection("Portail");
        var distante = reglages?.GetText(PortailSettings.RemoteAddress)?.Trim();
        if (!Uri.TryCreate(string.IsNullOrEmpty(distante) ? section["Adresse"] : distante, UriKind.Absolute, out var adresse) || adresse.Scheme != "wss")
            return null;
        // Fingerprint(s) given in the Settings or by hand, otherwise the one that automatic issuance stored (portail.empreinte).
        var texte = reglages?.GetText(PortailSettings.RemoteFingerprint) is { Length: > 0 } reglee ? reglee : section["EmpreintesPortail"];
        if (string.IsNullOrWhiteSpace(texte) && section["Pki:DossierCoeur"] is { Length: > 0 } dossier
            && Path.Combine(dossier, OptionsPkiPortail.FichierEmpreintePortail) is var fichier && File.Exists(fichier))
            texte = File.ReadAllText(fichier);
        var empreintes = (texte ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return section["Certificat"] is { Length: > 0 } cert && section["Cle"] is { Length: > 0 } cle && empreintes.Length > 0
            ? new OptionsLienPortail(adresse, cert, cle, empreintes, Secondes(section["KeepAliveSecondes"], 20), Secondes(section["KeepAliveTimeoutSecondes"], 60))
            : null;
    }

    /// <summary>Same link: address, certificate files and accepted fingerprints.</summary>
    public bool EstLeMemeLien(OptionsLienPortail? autre) =>
        autre is not null && Adresse == autre.Adresse && Certificat == autre.Certificat && Cle == autre.Cle && EmpreintesPortail.SequenceEqual(autre.EmpreintesPortail, StringComparer.Ordinal);

    private static int Secondes(string? texte, int defaut) =>
        int.TryParse(texte, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 3600 ? n : defaut;
}

/// <summary>
///     Avoids sending the portal a view identical to the one already pushed on this link: the message becomes a simple confirmation (no
///     outcome), which keeps the link alive, resets the age of the data and lets the portal answer with its requests. The first
///     push of a link is always complete (a restarted portal starts from a whole view). Even identical, the whole view goes out again at
///     the latest after <paramref name="vueCompleteMax" /> ("Full view to the portal" setting): "On since" does not freeze.
/// </summary>
public sealed class FiltrePoussee(Func<TimeSpan>? vueCompleteMax = null)
{
    private string? _Derniere;
    private DateTimeOffset _DerniereComplete;

    public MessageSync Choisir(PousseeVues poussee)
    {
        // The issue time and the time since startup change on each round: they do not count in the comparison.
        var comparee = poussee with
        {
            Emise = default,
            Vues = [.. poussee.Vues.Select(v => v with { Serveurs = [.. v.Serveurs.Select(s => s with { DemarreDepuisSecondes = null })] })],
        };
        var empreinte = Convert.ToHexString(SHA256.HashData(SerialisationSync.Ecrire(comparee)));
        if (empreinte == _Derniere && (vueCompleteMax is null || poussee.Emise - _DerniereComplete < vueCompleteMax()))
            return new IssuesDemandes([]);
        _Derniere = empreinte;
        _DerniereComplete = poussee.Emise;
        return poussee;
    }
}

/// <summary>
///     mTLS WebSocket link opened by the core to the portal (the only allowed direction). A message without an answer within
///     <paramref name="patience" /> ends the link: a portal that only answers the pings does not hold it.
/// </summary>
internal sealed class PortailSyncWebSocket(WebSocket socket, DateTimeOffset? echeancePortail = null, TimeSpan? patience = null) : IPortailSync, IDisposable
{
    /// <summary>End of the certificate that the portal presented (pinned by fingerprint): used for the alert of the wilco Status page.</summary>
    public DateTimeOffset? EcheancePortail { get; } = echeancePortail;

    public static async Task<PortailSyncWebSocket> OuvrirAsync(OptionsLienPortail options, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        try
        {
            DateTimeOffset? echeance = null;
            socket.Options.ClientCertificates = [X509Certificate2.CreateFromPemFile(options.Certificat, options.Cle)];
            // Frozen portal (network cut without closing): the socket is abandoned after the timeout and the link reopens, instead of waiting for the TCP timeout.
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(options.KeepAliveSecondes);
            socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(options.KeepAliveTimeoutSecondes);
            socket.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            {
                var epingle = cert is not null
                    && options.EmpreintesPortail.Any(e => string.Equals(e.Replace(":", "", StringComparison.Ordinal), cert.GetCertHashString(HashAlgorithmName.SHA256),
                        StringComparison.OrdinalIgnoreCase));
                if (epingle)
                    echeance = cert is X509Certificate2 complet ? complet.NotAfter.ToUniversalTime() : new X509Certificate2(cert!).NotAfter.ToUniversalTime();
                return epingle;
            };
            await socket.ConnectAsync(options.Adresse, ct);
            return new PortailSyncWebSocket(socket, echeance, TimeSpan.FromSeconds(options.KeepAliveSecondes + options.KeepAliveTimeoutSecondes));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<DemandesPortail> EnvoyerAsync(MessageSync message, CancellationToken ct)
    {
        using var delai = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (patience is { } duree)
            delai.CancelAfter(duree);
        await socket.SendAsync(SerialisationSync.Ecrire(message), WebSocketMessageType.Binary, true, delai.Token);
        using var tampon = new MemoryStream();
        var morceau = new byte[64 * 1024];
        ValueWebSocketReceiveResult recu;
        do
        {
            recu = await socket.ReceiveAsync(morceau.AsMemory(), delai.Token);
            if (recu.MessageType == WebSocketMessageType.Close)
                throw new WebSocketException("Lien /sync fermé par le portail");
            tampon.Write(morceau, 0, recu.Count);
            if (tampon.Length > RegleSync.TailleMax)
                throw new WebSocketException("Réponse du portail trop grosse");
        } while (!recu.EndOfMessage);

        return SerialisationSync.Lire(tampon.ToArray()) as DemandesPortail ?? throw new WebSocketException("Réponse du portail refusée");
    }

    public void Dispose() => socket.Dispose();
}

/// <summary>
///     Push to the portal: the core opens the link and keeps it open; every N s (setting), view filtered per client, then
///     requests sent up processed and their outcomes sent back. Link cut: reconnection from 1 to 60 s. Without a configured address: nothing.
/// </summary>
internal sealed class SynchroPortail(IConfiguration configuration, IClientRegistry clients, IDatacenterRepository datacenters,
    IInventoryService inventaire, ISettingsService reglages, CoeurSync coeur, TimeProvider horloge, ILogger<SynchroPortail> journal,
    IClientState etatClients, EtatLienPortail? etat = null, Annuaire.IClientDirectoryProvisioner? annuaire = null,
    IPartnersService? partenaires = null, CapaciteServeurs? capacites = null, ClientChecksStore? controles = null,
    CreationsServeurs? creations = null, IThemePortailSource? theme = null, OriginesSauvegardes? origines = null) : BackgroundService
{
    /// <summary>Last server list read per datacenter: pushed, marked "not up to date", when the datacenter no longer answers.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (IReadOnlyList<GuestSummary> Invites, DateTimeOffset Lue)> _DerniersInvites =
        new(StringComparer.Ordinal);

    /// <summary>Opening of the link (the real mTLS WebSocket; replaced by the tests).</summary>
    internal Func<OptionsLienPortail, CancellationToken, Task<PortailSyncWebSocket>> Ouvrir { get; init; } = PortailSyncWebSocket.OuvrirAsync;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (OptionsLienPortail.Lire(configuration, reglages) is null || configuration["Encryption:MasterKey"] is not { Length: > 0 } maitresse)
            return;
        var ids = IdentifiantsOpaques.DepuisCleMaitresse(Convert.FromBase64String(maitresse));
        var attente = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Re-read at each opening: a reissued certificate (fingerprint and files) is picked up without a restart. Taken away: nothing is
                // opened any more, neither to the previous address.
                if (OptionsLienPortail.Lire(configuration, reglages) is { } options)
                {
                    etat?.Configurer(options.Adresse.Host);
                    using var lien = await Ouvrir(options, stoppingToken);
                    journal.LogInformation("Portail : lien /sync ouvert vers {Hote}", options.Adresse.Host);
                    attente = TimeSpan.FromSeconds(1);
                    etat?.Ouvert(lien.EcheancePortail);
                    await PousserEnBoucleAsync(lien, options, ids, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or HttpRequestException or CryptographicException)
            {
                journal.LogWarning("Portail : lien /sync coupé ({Message}), nouvel essai dans {Secondes} s", ex.Message, attente.TotalSeconds);
            }
            catch (OperationCanceledException ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Timeout exceeded or socket abandoned (keep-alive) while the host is running: link cut, never a shutdown of the API.
                journal.LogWarning("Portail : lien /sync coupé (délai : {Message}), nouvel essai dans {Secondes} s", ex.Message, attente.TotalSeconds);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Any other error (datacenter unreachable, database, audit): never a shutdown of the API host, the link is reopened.
                journal.LogError(ex, "Portail : synchronisation interrompue par une erreur, nouvel essai dans {Secondes} s", attente.TotalSeconds);
            }

            etat?.Coupe();

            await Task.Delay(attente, horloge, stoppingToken);
            attente = TimeSpan.FromSeconds(Math.Min(60, attente.TotalSeconds * 2));
        }
    }

    private async Task PousserEnBoucleAsync(IPortailSync lien, OptionsLienPortail options, IdentifiantsOpaques ids, CancellationToken ct)
    {
        var filtre = new FiltrePoussee(() => TimeSpan.FromMinutes(reglages.GetInteger(PortailSettings.FullPushMinutes)));
        while (!ct.IsCancellationRequested)
        {
            // Another address or fingerprint since the opening: this portal gets nothing more, the link reopens to the one of the settings.
            if (!options.EstLeMemeLien(OptionsLienPortail.Lire(configuration, reglages)))
                throw new WebSocketException("réglages du lien changés");
            var permis = JugeDemandes.Permis(reglages.GetText(PortailSettings.AllowedGestures));
            var (poussee, carte) = VuesPortail.Construire(await LireClientsAsync(ct), ids, horloge.GetUtcNow(), permis,
                (int)reglages.GetInteger(PortailSettings.BackupsShown), Seuils(reglages), TimeSpan.FromSeconds(reglages.GetInteger(PbsSettings.EarlierGuestMarginSeconds)),
                reglages.GetText(ClientsSettings.ApplicationTag));
            // Client directory ready: its configuration goes with the view (one way; the portal never asks the core for anything).
            if (annuaire is not null)
                poussee = poussee with { Annuaire = await annuaire.ConfigAsync(ct) };
            // Active theme of the Settings: the portal dresses like the UI (missing: it keeps the one it has).
            if (theme is not null)
                poussee = poussee with { Theme = await theme.CourantAsync(ct) };
            // Settings of the screens (Settings › Security and support link of the brand): the portal has no environment file.
            poussee = poussee with { Reglages = ReglagesEcrans(reglages) };
            var depart = horloge.GetTimestamp();
            await EchangerAsync(lien, poussee, carte, coeur, permis,
                TimeSpan.FromMinutes(reglages.GetInteger(PortailSettings.RequestValidityMinutes)), ct, filtre,
                (int)Math.Min(RegleSync.TailleMax, reglages.GetInteger(PortailSettings.MessageKilobytes) * 1024), etat, journal);
            etat?.Echange(horloge.GetElapsedTime(depart));
            await Task.Delay(TimeSpan.FromSeconds(reglages.GetInteger(PortailSettings.PushIntervalSeconds)), horloge, ct);
        }
    }

    /// <summary>Messages of outcomes in one round: the portal does not choose when it ends, the pause of the setting follows.</summary>
    internal const int IssuesParTourMax = 10;

    /// <summary>
    ///     One round: the view goes out (in pages if it exceeds <paramref name="tailleMax" />, <see cref="DecoupageSync" />), then as long as the portal
    ///     answers with requests, their outcomes go back, up to <see cref="IssuesParTourMax" /> messages: the last requests are processed all the
    ///     same (the portal does not ask twice), their outcomes leave in the next round, like those that a cut kept here. A client slimmed down or
    ///     set aside is noted for the wilco Status page.
    /// </summary>
    internal static async Task EchangerAsync(IPortailSync lien, PousseeVues poussee, IReadOnlyDictionary<string, CibleClient> carte, CoeurSync coeur,
        IReadOnlySet<GestePortail> permis, TimeSpan validite, CancellationToken ct, FiltrePoussee? filtre = null, int tailleMax = RegleSync.TailleMax,
        EtatLienPortail? etat = null, ILogger? journal = null)
    {
        var message = filtre is null ? poussee : filtre.Choisir(poussee);
        IReadOnlyList<MessageSync> pages = [message];
        if (message is PousseeVues entiere)
        {
            var decoupage = DecoupageSync.Decouper(entiere, tailleMax);
            etat?.Poussee(decoupage.Pages.Count, decoupage.Allegees, decoupage.Ecartees);
            if (decoupage.Allegees.Count > 0 || decoupage.Ecartees.Count > 0)
                journal?.LogWarning("Portail : vue trop grosse, clients allégés {Allegees}, écartés {Ecartees}", string.Join(", ", decoupage.Allegees),
                    string.Join(", ", decoupage.Ecartees));
            pages = decoupage.Pages;
        }

        var reste = IssuesParTourMax;
        async Task<DemandesPortail> RendreAsync(IssuesDemandes issues)
        {
            reste--;
            try
            {
                return await lien.EnvoyerAsync(issues, ct);
            }
            catch
            {
                coeur.Garder(issues);
                throw;
            }
        }

        async Task SuivreAsync(DemandesPortail reponse)
        {
            while (reponse.Demandes.Count > 0)
            {
                var issues = await coeur.TraiterAsync(reponse, carte, permis, validite, ct);
                if (reste <= 0)
                {
                    coeur.Garder(issues);
                    return;
                }

                reponse = await RendreAsync(issues);
            }
        }

        // Outcomes finished in the background or kept since the previous round: after the view.
        var finies = coeur.Terminees();
        try
        {
            foreach (var page in pages)
                await SuivreAsync(await lien.EnvoyerAsync(page, ct));
        }
        catch when (finies is not null)
        {
            coeur.Garder(finies);
            throw;
        }

        if (finies is not null)
            await SuivreAsync(await RendreAsync(finies));
    }

    /// <summary>Color thresholds of the portal measurements: those of Health (disk of a client VM, CPU and RAM of a node; red CPU: 100 %).</summary>
    /// <summary>Settings of the portal screens, as the Settings give them (support contact: the brand's support link).</summary>
    internal static ReglagesEcransPortail ReglagesEcrans(ISettingsService reglages) => new(
        (int)reglages.GetInteger(PortailSettings.ScreenAlertPercent), (int)reglages.GetInteger(PortailSettings.ScreenStaleSeconds),
        reglages.GetText(IdentitySettings.SupportUrl) is { Length: > 0 } support ? support.Trim() : null);

    internal static SeuilsCapacite Seuils(ISettingsService reglages)
    {
        int Lu(SettingDefinition d) => (int)reglages.GetInteger(d);
        var cpu = Lu(HealthSettings.NodeCpuPercent);
        return new SeuilsCapacite(Lu(ClientChecksSettings.DiskWarningPercent), Lu(ClientChecksSettings.DiskCriticalPercent), cpu, Math.Max(cpu, 100),
            Lu(HealthSettings.NodeRamPercent), Lu(HealthSettings.NodeRamCriticalPercent));
    }

    internal async Task<IReadOnlyList<ClientPortail>> LireClientsAsync(CancellationToken ct)
    {
        var liste = new List<ClientPortail>();
        var partenaireDe = partenaires is null ? null : await partenaires.PartnerByClientAsync(ct);
        var nomsPartenaires = partenaires is null ? null : (await partenaires.GetAllAsync(ct)).ToDictionary(p => p.Code, p => p.Name, StringComparer.Ordinal);
        foreach (var groupe in (await clients.GetAllAsync(ct)).Where(c => c.Active).GroupBy(c => c.DatacenterId))
        {
            if (await datacenters.GetAsync(groupe.Key, ct) is not { } datacenter)
                continue;
            IReadOnlyList<GuestSummary> invites;
            try
            {
                invites = await inventaire.GetGuestsAsync(datacenter, ct);
                _DerniersInvites[datacenter.Id] = (invites, horloge.GetUtcNow());
            }
            catch (ApiException ex)
            {
                // An unreachable datacenter does not stop the push of the others: its clients keep the last list, marked
                // "not up to date"; never read since startup: empty view marked, the portal does not erase it.
                journal.LogWarning("Portail : datacenter {Datacenter} injoignable ({Message}), dernière vue gardée", datacenter.Id, ex.Message);
                (IReadOnlyList<GuestSummary> Invites, DateTimeOffset Lue) dernier =
                    _DerniersInvites.TryGetValue(datacenter.Id, out var connu) ? connu : ([], DateTimeOffset.UnixEpoch);
                liste.AddRange(groupe.Select(c => new ClientPortail(c, dernier.Invites, null, null,
                    capacites is null ? null : vm => capacites.Lue(datacenter.Id, vm), partenaireDe?.GetValueOrDefault(c.Code),
                    partenaireDe?.GetValueOrDefault(c.Code) is { } code ? nomsPartenaires?.GetValueOrDefault(code) : null) { LueLe = dernier.Lue }));
                continue;
            }

            // Backups: shared and kept read (setting of the Clients area), never a Proxmox read on each push; unreadable: nothing.
            IReadOnlyList<BackupCopyDto>? copies = null;
            try
            {
                copies = await etatClients.GetCopiesAsync(datacenter, false, ct);
            }
            catch (ApiException ex)
            {
                journal.LogInformation("Portail : sauvegardes de {Datacenter} illisibles ({Message})", datacenter.Id, ex.Message);
            }

            // Environment, role and capacity: classification read from the database, capacity re-read in the background at the setting's pace, never per view.
            var classes = partenaires is null ? null : await partenaires.GetClassesAsync(datacenter.Id, ct);
            var pools = groupe.Select(c => c.Pool).ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<GuestSummary> duGroupe = [.. invites.Where(g => g.Pool is { } p && pools.Contains(p))];
            if (capacites is not null)
            {
                var disques = groupe.SelectMany(c => controles?.Get(c.Code)?.Disks.Disks ?? []).ToLookup(d => d.VmId);
                await capacites.RafraichirAsync(datacenter, duGroupe, vm => disques[vm], ct);
            }

            // Creation date of the client servers (reused number): without it, no backup is offered.
            var nees = creations is null ? null : await creations.LireAsync(datacenter, duGroupe, ct);
            var nonProuvees = origines is null || copies is null ? null : await origines.NonProuveesAsync(datacenter, duGroupe, copies, ct);
            liste.AddRange(groupe.Select(c => new ClientPortail(c, invites, copies, classes,
                capacites is null ? null : vm => capacites.Lue(datacenter.Id, vm), partenaireDe?.GetValueOrDefault(c.Code),
                partenaireDe?.GetValueOrDefault(c.Code) is { } code ? nomsPartenaires?.GetValueOrDefault(code) : null)
                { Creations = nees, NonProuvees = nonProuvees }));
        }

        // PBS snapshot also read by another datacenter (datastore shared without a namespace): ambiguous origin, never offered.
        var lus = liste.Select(c => c.Client.DatacenterId).ToHashSet(StringComparer.Ordinal);
        var toutes = liste.DistinctBy(c => c.Client.DatacenterId).SelectMany(c => c.Copies ?? []).ToList();
        foreach (var autre in (await datacenters.GetAllAsync(ct)).Where(d => !lus.Contains(d.Id)))
        {
            try
            {
                toutes.AddRange(await etatClients.GetCopiesAsync(autre, false, ct));
            }
            catch (ApiException ex)
            {
                journal.LogInformation("Portail : sauvegardes de {Datacenter} illisibles ({Message})", autre.Id, ex.Message);
            }
        }

        var partagees = SauvegardesServeur.Partagees(toutes);
        return [.. liste.Select(c => c with { Partagees = partagees })];
    }
}
