using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Localization;
using Entities.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;
using Wilco.Api.Tunnel;
using Wilco.Connecteur.Zone.Passkeys;
using Wilco.Contrats;
using static Entities.Localization.Text;

namespace Wilco.Api.Controllers;

/// <summary>
///     "Add a production": enrollment token, linking (code compared then the admin's passkey, or their arming when the passkey
///     setting is off), removal of a connector; and the VM's two anonymous calls (request, pickup), judged on the single-use token and the
///     pickup ticket.
/// </summary>
[ApiController]
[Route("api")]
[EnableRateLimiting("standard")]
[Authorize]
[Function(Capabilities.SettingsManage)]
public sealed class ConnecteursController(
    ServiceEnrolement enrolements,
    RegistreConnecteurs distants,
    ServicePasskeys passkeys,
    ClesCoeur cles,
    IProxmoxClientFactory clients,
    IDatacenterRepository datacenters,
    IArmingService arming,
    ISettingsService settings,
    IAuditService audit,
    Microsoft.Extensions.Options.IOptions<Wilco.Api.Configuration.WilcoOptions> options,
    ICurrentUserAccessor users) : ControllerBase
{
    private static readonly System.Text.Json.JsonSerializerOptions _Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpGet("connecteurs")]
    [ProducesResponseType(typeof(ApiResponse<ConnecteursDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<ConnecteursDto>> List() =>
        Ok(ApiResponse<ConnecteursDto>.Ok(new ConnecteursDto
        {
            Items = [.. enrolements.Tous.Select(Dto)], PasskeyRequise = settings.GetBoolean(ZoneSettings.ProductionPasskey),
            CleKid = cles.Kid, CleDepuis = cles.Depuis, RecouvrementHeures = Recouvrement()
        }));

    /// <summary>Configured core key overlap, bounded to 1-168 h.</summary>
    private int Recouvrement() => (int)Math.Clamp(settings.GetInteger(ZoneSettings.CoreKeyOverlapHours), 1, 168);

    /// <summary>Core key rotation refused: audited (failure), then the refusal.</summary>
    private async Task<ApiException> RefusCleCoeurAsync(string message, string raison, bool verrou = false)
    {
        await audit.LogAsync(users.Current, AuditActions.Update, AuditEntityTypes.Security, "cle-coeur", new AuditContext
        {
            EntityName = cles.Kid, Success = false, Code = Entities.Services.OperationCodes.CoreKeyRenew,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_CleCoeur_Refused), cles.Kid, raison)
        });
        return verrou ? ApiException.Locked(message, "cle-coeur") : ApiException.Forbidden(message);
    }

    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpPost("connecteurs")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<AjouterProdDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<AjouterProdDto>>> AddAsync([FromBody] AjouterProdRequest request, [FromQuery] string? coeur,
        CancellationToken ct)
    {
        var adresse = CommandeEnrolement.AdresseCoeur(coeur) ?? CommandeEnrolement.AdresseCoeur($"https://{Request.Host}")
            ?? throw ApiException.Validation(Messages.Error_Validation_Data);
        var noms = (await datacenters.GetAllAsync(ct)).ToDictionary(d => d.Id, d => d.Name, StringComparer.Ordinal);
        var choisis = (request.Datacenters ?? []).Where(noms.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
        if (enrolements.Creer(request.Nom ?? "", choisis, users.Current.Email, out var remplaces) is not var (enrolement, jeton))
            throw ApiException.Validation(Refus(choisis, noms));

        // Linking left pending (tab closed without "Cancel"): replaced, its token is no longer used; audited like a cancellation.
        foreach (var ancien in remplaces)
        {
            await audit.LogAsync(users.Current, AuditActions.Delete, AuditEntityTypes.Security, ancien.Id, new AuditContext
            {
                EntityName = ancien.Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_Connecteur_Replaced), ancien.Nom)
            });
        }

        await audit.LogAsync(users.Current, AuditActions.Create, AuditEntityTypes.Security, enrolement.Id, new AuditContext
        {
            EntityName = enrolement.Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_Connecteur_Added), enrolement.Nom)
        });
        var image = string.IsNullOrWhiteSpace(options.Value.ConnecteurImage)
            ? CommandeEnrolement.ImageParDefaut(typeof(ConnecteursController).Assembly.GetName().Version)
            : options.Value.ConnecteurImage.Trim();
        var surParole = !settings.GetBoolean(ZoneSettings.ProductionPasskey);
        return Ok(ApiResponse<AjouterProdDto>.Ok(new AjouterProdDto
        {
            Id = enrolement.Id, Expire = enrolement.Expire,
            Commande = CommandeEnrolement.Construire(image, adresse, jeton, enrolements.Ac.Empreinte, surParole),
            CommandeLxc = CommandeEnrolement.ConstruireLxc(settings.GetText(ZoneSettings.ConnecteurLxcScript), adresse, jeton, enrolements.Ac.Empreinte, surParole)
        }));
    }

    /// <summary>Real reason for an "Add a production" refusal: the datacenter already served and its production, otherwise no datacenter chosen.</summary>
    private string Refus(IReadOnlyList<string> choisis, IReadOnlyDictionary<string, string> noms) =>
        enrolements.ServiPar(choisis) is { } servi
            ? F(Messages.Error_Enrolement_DejaServi,
                servi.Datacenters.Where(choisis.Contains).Select(dc => noms.GetValueOrDefault(dc, dc)).First(), servi.Nom)
            : Messages.Error_Enrolement_Datacenters;

    /// <summary>Linking without passkey (setting off): the admin must be armed on each of this production's datacenters.</summary>
    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpPost("connecteurs/{id}/lier")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ConnecteurDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnecteurDto>>> LinkAsync(string id, CancellationToken ct)
    {
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey))
            throw ApiException.Forbidden(Messages.Error_Enrolement_PasskeyRequired);
        var enrolement = Attendu(id);
        await ExigerArmesAsync(enrolement.Datacenters, Messages.Error_Enrolement_Unarmed, ct);

        return Ok(ApiResponse<ConnecteurDto>.Ok(await LierAsync(enrolement.Id)));
    }

    /// <summary>Passkey linking challenge: signs the enrollment and the displayed link code.</summary>
    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpPost("connecteurs/{id}/lier/defi")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> LinkChallengeAsync(string id, CancellationToken ct)
    {
        var enrolement = Attendu(id);
        var defi = await passkeys.DefiLiaisonAsync(users.Current.Id, PasskeyService.IsAdmin(users.Current), enrolement.Id, enrolement.Code!, ct);
        return defi.Valeur is { } emis
            ? Ok(ApiResponse<PasskeyChallengeDto>.Ok(new PasskeyChallengeDto { ChallengeId = emis.Id, Options = emis.Options }))
            : throw ApiException.Forbidden(Messages.Error_Enrolement_Signature);
    }

    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpPost("connecteurs/{id}/lier/passkey")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ConnecteurDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnecteurDto>>> LinkPasskeyAsync(string id, [FromBody] PasskeyResponseRequest request, CancellationToken ct)
    {
        // The signed challenge carries the enrollment AND the code: a code changed since then (another request) links nothing.
        if (await passkeys.LierAsync(request.ChallengeId, request.Response, users.Current.Id, PasskeyService.IsAdmin(users.Current), ct) is not var (signe, code) || signe != id
            || Attendu(id).Code != code)
            throw ApiException.Forbidden(Messages.Error_Enrolement_Signature);
        return Ok(ApiResponse<ConnecteurDto>.Ok(await LierAsync(id)));
    }

    /// <summary>Cancels an enrollment in progress, or removes a linked connector: certificate revoked, tunnel closed.</summary>
    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpDelete("connecteurs/{id}")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<ConnecteurDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<ConnecteurDto>>> RemoveAsync(string id, CancellationToken ct)
    {
        // Removing a linked connector cuts off a production: arming required on each of its datacenters (passkey when the setting is on, n° 16).
        var lie = enrolements.Trouver(id) is { Etat: EtatEnrolement.Lie } trouve ? trouve : null;
        if (lie is not null)
            await ExigerArmesAsync(lie.Datacenters, Messages.Error_Enrolement_UnarmedRemove, ct);

        var fini = enrolements.Revoquer(id, lieAdmis: lie is not null);
        if (fini is null && lie is null && enrolements.Trouver(id) is { Etat: EtatEnrolement.Lie } lieDepuis)
        {
            // Linked since the check: a production now, with the same arming as any other.
            await ExigerArmesAsync(lieDepuis.Datacenters, Messages.Error_Enrolement_UnarmedRemove, ct);
            fini = enrolements.Revoquer(id);
        }

        if (fini is null)
            throw ApiException.NotFound(Messages.Error_Enrolement_NotPending);
        if (fini.Etat == EtatEnrolement.Revoque)
        {
            await distants.Obtenir(id).FermerAsync("Connecteur sorti");
            foreach (var dc in fini.Datacenters)
                clients.Evict(dc);
        }

        await audit.LogAsync(users.Current, AuditActions.Delete, AuditEntityTypes.Security, id, new AuditContext
        {
            EntityName = fini.Nom,
            Detail = AuditDetail.Of(fini.Etat == EtatEnrolement.Revoque ? nameof(Messages.AuditText_Connecteur_Removed) : nameof(Messages.AuditText_Connecteur_Cancelled),
                fini.Nom)
        });
        return Ok(ApiResponse<ConnecteurDto>.Ok(Dto(fini)));
    }

    /// <summary>
    ///     Core key rotation challenge (production arming by passkey): the next key is prepared, an admin passkey signs it;
    ///     nothing changes before <see cref="RenewCoreKeyAsync" />.
    /// </summary>
    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpPost("connecteurs/cle-coeur/defi")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<PasskeyChallengeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<PasskeyChallengeDto>>> RenewCoreKeyChallengeAsync(CancellationToken ct)
    {
        var (kid, clePublique) = cles.Preparer();
        var defi = await passkeys.DefiRotationAsync(users.Current.Id, PasskeyService.IsAdmin(users.Current), kid, clePublique, ct);
        return defi.Valeur is { } emis
            ? Ok(ApiResponse<PasskeyChallengeDto>.Ok(new PasskeyChallengeDto { ChallengeId = emis.Id, Options = emis.Options }))
            : throw await RefusCleCoeurAsync(Messages.Error_CleCoeur_PasskeyRequired, defi.Refus ?? "?");
    }

    /// <summary>
    ///     Asks a production's connector to update itself to the core version in its next maintenance window: arming required on
    ///     each of its datacenters, signed order, audited (successes and refusals). The connector only files the request; the tool on
    ///     its VM alone judges the image (pinned signature, never older, window, rollback if it does not report in).
    /// </summary>
    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpPost("connecteurs/{id}/mise-a-jour")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<OperationResult>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<OperationResult>>> RequestUpdateAsync(string id, CancellationToken ct)
    {
        var lie = enrolements.Trouver(id) is { Etat: EtatEnrolement.Lie } e ? e : throw ApiException.NotFound(Messages.Error_Enrolement_NotPending);
        var premier = await ExigerArmesAsync(lie.Datacenters, Messages.Error_Connecteur_UpdateUnarmed, ct);

        var distant = distants.Obtenir(id);
        if (!distant.Connecte)
            throw ApiException.ConnectorUnavailable(F(Messages.Error_Connecteur_UpdateOffline, lie.Nom));
        var version = ReglesVersion(typeof(ConnecteursController).Assembly.GetName().Version);
        var emis = TimeProvider.System.GetUtcNow();
        var validite = Wilco.Connecteur.Zone.ConnecteurLocal.Secondes(settings.GetInteger(ZoneSettings.OrderExpirySeconds), TimeSpan.FromSeconds(120));
        var ordre = new Wilco.Contrats.Ordre(Wilco.Contrats.VersionsContrat.Courante, Wilco.Contrats.NumeroOrdre.Nouveau(), emis, emis + validite, id, null,
            Wilco.Api.Proxmox.EmetteurOrdres.EmetteurDe(users.Current), null, new Wilco.Contrats.MiseAJourImage(version));
        var resultat = await distant.ExecuterAsync(cles.Signataire.Signer(ordre), null, ct);
        var ok = resultat.Statut == Wilco.Contrats.StatutResultat.Ok;
        await audit.LogAsync(users.Current, AuditActions.Update, AuditEntityTypes.Security, id, new AuditContext
        {
            EntityName = lie.Nom, Datacenter = premier, Success = ok, Code = Entities.Services.OperationCodes.ConnectorUpdate,
            Detail = ok
                ? AuditDetail.Of(nameof(Messages.AuditText_Connecteur_UpdateRequested), lie.Nom, version)
                : AuditDetail.Of(nameof(Messages.AuditText_Connecteur_UpdateRefused), lie.Nom, version, resultat.Code ?? resultat.Raison ?? "?")
        });
        if (!ok)
            throw RefusMiseAJour(resultat, lie.Nom);
        if (resultat.Donnees is { ValueKind: System.Text.Json.JsonValueKind.Object } donnees)
            distant.MiseAJour = System.Text.Json.JsonSerializer.Deserialize<Wilco.Contrats.EtatMiseAJour>(donnees, _Json);
        return Ok(ApiResponse<OperationResult>.Ok(new OperationResult()));
    }

    /// <summary>
    ///     Refusal of the update request: connector without the tool (400), exchange folder of the VM not writable (409), any other refusal
    ///     with its code or reason (403), never an empty parenthesis.
    /// </summary>
    internal static ApiException RefusMiseAJour(Wilco.Contrats.Resultat resultat, string nom) => resultat.Code switch
    {
        Wilco.Connecteur.Zone.CodesVeto.CorpsInattendu => ApiException.Validation(F(Messages.Error_Connecteur_UpdateUnsupported, nom)),
        Wilco.Connecteur.MiseAJour.CodesMiseAJour.DossierIllisible => ApiException.InvalidState(F(Messages.Error_Connecteur_UpdateFolderUnwritable, nom)),
        _ => ApiException.Forbidden(F(Messages.Error_Connecteur_Refused, resultat.Code ?? resultat.Raison ?? "?"))
    };

    /// <summary>Core version in three numbers ("1.0.0"), or four if the last one is not zero ("1.0.0.2").</summary>
    internal static string ReglesVersion(Version? version) => version is null ? "0.0.0"
        : version.Revision > 0 ? version.ToString(4) : version.ToString(3);

    /// <summary>
    ///     Renews the key that signs orders: the new one, announced signed by the old one, is sent right away to the open
    ///     connectors (the others receive it when they connect); the old one stays accepted during the configured overlap. Under "Production
    ///     arming by passkey", the rotation is signed by an admin passkey (challenge of <see cref="RenewCoreKeyChallengeAsync" />) and the
    ///     proof goes into the announcement: a remote connector refuses an announcement without it.
    /// </summary>
    [NotByToken]
    [Authorize(Roles = UserRoles.ManageSettings)]
    [HttpPost("connecteurs/cle-coeur")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<CleCoeurDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<ApiResponse<CleCoeurDto>>> RenewCoreKeyAsync([FromBody] PasskeyResponseRequest? request, CancellationToken ct)
    {
        var precedente = cles.Kid;
        var heures = Recouvrement();
        PreuvePasskey? preuve = null;
        if (settings.GetBoolean(ZoneSettings.ProductionPasskey))
        {
            if (request is null)
                throw await RefusCleCoeurAsync(Messages.Error_CleCoeur_PasskeyRequired, "sans passkey");
            preuve = (await passkeys.SignerRotationAsync(request.ChallengeId, request.Response, users.Current.Id, PasskeyService.IsAdmin(users.Current), ct))
                     ?.Contrat() ?? throw await RefusCleCoeurAsync(Messages.Error_CleCoeur_PasskeyRefused, "passkey refusée ou défi expiré");
        }
        // Without passkey (setting off): never with a single click, the admin must be armed on production (like Entra ID, the directory).
        else if (!await arming.IsArmedOnProductionAsync(datacenters, users.Current.ArmingId, ct))
        {
            throw await RefusCleCoeurAsync(Messages.Error_CleCoeur_Unarmed, "non armé", verrou: true);
        }

        EnveloppeSignee annonce;
        try
        {
            annonce = cles.Renouveler(TimeSpan.FromHours(heures), preuve);
        }
        catch (InvalidOperationException)
        {
            throw await RefusCleCoeurAsync(Messages.Error_CleCoeur_PasskeyRefused, "clé signée différente de la clé préparée");
        }
        var prevenus = 0;
        foreach (var distant in distants.Tous)
            if (await distant.AnnoncerAsync(annonce, ct))
                prevenus++;
        await audit.LogAsync(users.Current, AuditActions.Update, AuditEntityTypes.Security, "cle-coeur", new AuditContext
        {
            EntityName = cles.Kid, Code = Entities.Services.OperationCodes.CoreKeyRenew,
            Detail = AuditDetail.Of(nameof(Messages.AuditText_CleCoeur_Renewed), precedente, cles.Kid, heures)
        });
        return Ok(ApiResponse<CleCoeurDto>.Ok(new CleCoeurDto
        {
            Kid = cles.Kid, Precedente = precedente, FinPrecedente = cles.FinDe(precedente) ?? DateTimeOffset.MinValue, Prevenus = prevenus
        }));
    }

    private async Task<ConnecteurDto> LierAsync(string id)
    {
        var lie = enrolements.Lier(id, users.Current.Email) ?? throw ApiException.Validation(Messages.Error_Enrolement_NotPending);
        foreach (var dc in lie.Datacenters)
            clients.Evict(dc);
        await audit.LogAsync(users.Current, AuditActions.Update, AuditEntityTypes.Security, lie.Id, new AuditContext
        {
            EntityName = lie.Nom, Detail = AuditDetail.Of(nameof(Messages.AuditText_Connecteur_Linked), lie.Nom)
        });
        return Dto(lie);
    }

    /// <summary>Arming required on each known datacenter of the connector (423 at the first that is not); returns the first datacenter found.</summary>
    private async Task<DatacenterRecord?> ExigerArmesAsync(IReadOnlyList<string> ids, string message, CancellationToken ct)
    {
        DatacenterRecord? premier = null;
        foreach (var dcId in ids)
        {
            if (await datacenters.GetAsync(dcId, ct) is not { } datacenter)
                continue;
            premier ??= datacenter;
            if (!arming.IsArmed(users.Current.ArmingId, datacenter))
                throw ApiException.Locked(F(message, datacenter.Name), datacenter.Name);
        }

        return premier;
    }

    private EnrolementConnecteur Attendu(string id) =>
        enrolements.Trouver(id) is { Etat: EtatEnrolement.AttenteLiaison, Code: not null } e ? e : throw ApiException.Validation(Messages.Error_Enrolement_NotPending);

    private ConnecteurDto Dto(EnrolementConnecteur e)
    {
        var distant = e.Etat == EtatEnrolement.Lie ? distants.Obtenir(e.Id) : null;
        return new ConnecteurDto
        {
            Id = e.Id, Nom = e.Nom, Datacenters = e.Datacenters, Etat = e.Etat.ToString(), Code = e.Etat == EtatEnrolement.AttenteLiaison ? e.Code : null,
            Expire = e.Expire, FinCertificat = e.FinCertificat, Connecte = distant?.Connecte ?? false, DernierContact = distant?.DernierContact
        };
    }
}

/// <summary>
///     The VM's two calls (<c>enroler</c> command), relayed by the UI under its technical token (the only API path reachable
///     from a production): judged on the single-use enrollment token, then on the pickup ticket.
/// </summary>
[ApiController]
[Route("api")]
[EnableRateLimiting("strict")]
[Authorize(Roles = UserRoles.WilcoWeb)]
[AnyAuthenticated]
public sealed class EnrolementController(ServiceEnrolement enrolements, IProxmoxClientFactory clients, OptionsTunnel tunnel) : ControllerBase
{
    /// <summary>Request from the VM (<c>enroler</c> command): single-use token and CSR; refusal without a detailed reason.</summary>
    [HttpPost("enrolement/demande")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<EnrolementDemandeDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<EnrolementDemandeDto>> Submit([FromBody] EnrolementDemandeRequest request) =>
        enrolements.Demander(request.Jeton, request.Demande) is { } reponse
            ? Ok(ApiResponse<EnrolementDemandeDto>.Ok(new EnrolementDemandeDto { Retrait = reponse.Retrait, Ac = reponse.Ac }))
            : throw ApiException.Forbidden(Messages.Error_Enrolement_NotPending);

    /// <summary>Certificate pickup by the VM: pending, then once ready (certificate, CA, tunnel, core public key).</summary>
    [HttpPost("enrolement/retrait")]
    [EnableRateLimiting("strict")]
    [ProducesResponseType(typeof(ApiResponse<EnrolementRetraitDto>), StatusCodes.Status200OK)]
    public ActionResult<ApiResponse<EnrolementRetraitDto>> Collect([FromBody] EnrolementRetraitRequest request)
    {
        var retrait = enrolements.Retirer(request.Retrait);
        if (retrait.Etat != ReponseRetrait.Pret)
            return Ok(ApiResponse<EnrolementRetraitDto>.Ok(new EnrolementRetraitDto { Etat = retrait.Etat }));
        var cle = (clients as ProxmoxClientFactory)?.CleCoeur;
        return Ok(ApiResponse<EnrolementRetraitDto>.Ok(new EnrolementRetraitDto
        {
            Etat = retrait.Etat, Certificat = retrait.Certificat, Ac = retrait.Ac, Tunnel = tunnel.Adresse, KidCoeur = cle?.Kid,
            CleCoeur = cle is { } c ? Convert.ToBase64String(c.ClePublique) : null
        }));
    }

}
