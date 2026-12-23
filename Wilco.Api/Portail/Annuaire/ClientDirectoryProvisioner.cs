using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Contrats;
using static Entities.Localization.Text;

namespace Wilco.Api.Portail.Annuaire;

/// <summary>
///     Portal client directory (Entra External ID) created by wilco: the operator signs in with a device code (Microsoft public
///     application, nothing to create in Azure), then wilco creates the tenant (ARM), the "Wilco Portail" application, its principal,
///     its secret (in the vault, never shown), the sign-in user flow and the groups in the token. Tokens in memory only, for the duration
///     of the work (never in the database, never in the log). Each step first checks what exists: running it again creates nothing twice.
/// </summary>
public interface IClientDirectoryProvisioner
{
    Task<ClientDirectoryStateDto> StateAsync(CancellationToken ct);

    /// <summary>Starts a device code sign-in: Azure (before the tenant) or the new tenant (Graph).</summary>
    Task<ClientDirectoryStateDto> StartSignInAsync(CancellationToken ct);

    /// <summary>Performs the remaining steps in order, until the end, a wait (tenant being created, sign-in) or an error.</summary>
    Task<ClientDirectoryStateDto> RunAsync(CancellationToken ct);

    /// <summary>New secret in the vault, the old one removed from the application.</summary>
    Task<ClientDirectoryStateDto> RotateSecretAsync(CancellationToken ct);

    /// <summary>Configuration pushed to the portal, or null as long as the directory is not ready.</summary>
    Task<ConfigAnnuaire?> ConfigAsync(CancellationToken ct);

    /// <summary>Active subscriptions of the account signed in to Azure (empty without sign-in).</summary>
    Task<IReadOnlyList<ClientDirectorySubscriptionDto>> SubscriptionsAsync(CancellationToken ct);

    /// <summary>
    ///     Groups of the client directory read through Graph (name starting with the text, or the pasted identifier), with at most 20 members
    ///     each; null as long as the operator does not have a valid Graph token of the tenant (read-only).
    /// </summary>
    Task<IReadOnlyList<ClientDirectoryGroupDto>?> GroupsAsync(string text, CancellationToken ct);

    /// <summary>Graph token of the clients' tenant valid: the groups are read by their name.</summary>
    bool GroupsReadable { get; }

    /// <summary>Members of a group (identifier → name), null without a Graph token; a group not found: empty.</summary>
    Task<IReadOnlyDictionary<string, string>?> MembersAsync(string groupId, CancellationToken ct);
}

internal sealed class ClientDirectoryProvisioner(
    IDbContextFactory<WilcoDbContext> contexts,
    SecretsIntegrations secrets,
    ISettingsService settings,
    IClientDirectoryGroups groupes,
    IHttpClientFactory http,
    TimeProvider time,
    ILogger<ClientDirectoryProvisioner> logger) : IClientDirectoryProvisioner, IClientDirectoryToken, IDisposable
{
    public const string HttpClientName = "annuaire-clients";
    internal const string StateRow = "systeme.portail.annuaire.etat";
    internal const string SecretRow = "systeme.portail.annuaire.secret";
    private const string Login = "https://login.microsoftonline.com";

    private readonly SemaphoreSlim _Verrou = new(1, 1);
    private Jeton? _Arm;
    private Jeton? _Graph;
    private CodeAppareil? _Code;
    private string? _ErreurConnexion;
    private CancellationTokenSource? _Retrait;

    public void Dispose()
    {
        _Retrait?.Cancel();
        _Retrait?.Dispose();
        _Verrou.Dispose();
    }

    public async Task<IReadOnlyList<ClientDirectorySubscriptionDto>> SubscriptionsAsync(CancellationToken ct)
    {
        if (!Valide(_Arm))
            return [];
        var lu = await EnvoyerAsync(HttpMethod.Get, RegleAnnuaire.UrlAbonnements, _Arm!, null, ct);
        return lu.Statut == HttpStatusCode.OK ? RegleAnnuaire.LireAbonnements(lu.Corps) : throw ApiException.BadRequest(Messages.Error_PortailAnnuaire_SignIn, Raison(lu));
    }

    public async Task<ClientDirectoryStateDto> StateAsync(CancellationToken ct) => Dto(await LireEtatAsync(ct), await SecretAsync(ct) is not null);

    public async Task<ClientDirectoryStateDto> StartSignInAsync(CancellationToken ct)
    {
        var etat = await LireEtatAsync(ct);
        var r = Reglages();
        var graphe = etat.TenantId is not null && etat.Faites.Contains(EtapeAnnuaire.Locataire);
        var locataire = graphe ? etat.TenantId! : "organizations";
        var portee = (graphe ? "https://graph.microsoft.com" : RegleAnnuaire.Arm) + "/.default offline_access";
        var reponse = await PosterFormulaireAsync($"{Login}/{locataire}/oauth2/v2.0/devicecode", [new("client_id", r.ClientConnexion), new("scope", portee)], ct);
        if (reponse.Statut != HttpStatusCode.OK || reponse.Corps is not { } corps)
            throw ApiException.BadRequest(Messages.Error_PortailAnnuaire_SignIn, Raison(reponse));
        var code = new CodeAppareil(graphe, locataire, corps["device_code"]!.GetValue<string>(), corps["user_code"]!.GetValue<string>(),
            corps["verification_uri"]!.GetValue<string>(), time.GetUtcNow().AddSeconds(corps["expires_in"]?.GetValue<int>() ?? 900),
            Math.Max(1, corps["interval"]?.GetValue<int>() ?? 5));
        _Code = code;
        _ErreurConnexion = null;
        // Waiting for the operator as a background task: the token stays in the memory of this service only.
        _ = Task.Run(() => AttendreAsync(code, r.ClientConnexion), CancellationToken.None);
        return Dto(etat, await SecretAsync(ct) is not null);
    }

    public async Task<ClientDirectoryStateDto> RunAsync(CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            var r = Reglages();
            if (RegleAnnuaire.Manquants(r) is { Count: > 0 } manquants)
                throw ApiException.Validation(F(Messages.Error_PortailAnnuaire_Settings, ObjectList.Block(manquants)));
            var etat = await RetirerAncienSiDuAsync(await LireEtatAsync(ct), ct);
            while (RegleAnnuaire.Prochaine(RegleAnnuaire.Plan(etat, Valide(_Arm), Valide(_Graph), await SecretAsync(ct) is not null)) is { } etape)
            {
                try
                {
                    etat = await FaireAsync(etape, etat, r, ct);
                }
                catch (ErreurAzure ex)
                {
                    etat = etat.Echec(etape, ex.Message, ex.Droits, ex.NomPris);
                }

                await EcrireEtatAsync(etat, ct);
                // Wait (sign-in, tenant being created) or error: we stop, the screen retries later.
                var avance = etat.Faites.Contains(etape) || (etape == EtapeAnnuaire.ConnexionLocataire && Valide(_Graph));
                if (!avance || etat.EnErreur == etape)
                    break;
            }

            return Dto(etat, await SecretAsync(ct) is not null);
        }
        finally
        {
            _Verrou.Release();
        }
    }

    public async Task<ClientDirectoryStateDto> RotateSecretAsync(CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            var etat = await LireEtatAsync(ct);
            if (etat.ApplicationObjet is null || !Valide(_Graph))
                throw ApiException.InvalidState(Messages.Error_PortailAnnuaire_SignIn);
            ErreurAzure? refus = null;
            try
            {
                etat = await NouveauSecretAsync(await RetirerAncienSiDuAsync(etat, ct), ct);
            }
            catch (ErreurAzure ex)
            {
                refus = ex;
                etat = etat.Echec(EtapeAnnuaire.Secret, ex.Message, ex.Droits);
            }

            await EcrireEtatAsync(etat, ct);
            var secretAuCoffre = await SecretAsync(ct) is not null;
            // The secret already made stays "done" in the plan: Graph's refusal is reported by an error, never taken for a success.
            if (refus is not null && RegleAnnuaire.EchecHorsPlan(etat, RegleAnnuaire.Plan(etat, Valide(_Arm), Valide(_Graph), secretAuCoffre)) is { } raison)
                throw ApiException.InvalidState(raison);
            return Dto(etat, secretAuCoffre);
        }
        finally
        {
            _Verrou.Release();
        }
    }

    public async Task<ConfigAnnuaire?> ConfigAsync(CancellationToken ct)
    {
        var etat = await LireEtatAsync(ct);
        var secret = await SecretAsync(ct);
        if (secret is null || etat.TenantId is null || etat.ApplicationId is null
            || !RegleAnnuaire.Pret(RegleAnnuaire.Plan(etat, jetonArm: true, jetonGraph: true, secretAuCoffre: true)))
            return null;
        var config = new ConfigAnnuaire(RegleAnnuaire.Autorite(Reglages().Nom, etat.TenantId), etat.ApplicationId, secret,
            await groupes.AccesAsync(ct));
        return config.EstBienFormee() ? config : null;
    }

    public bool GroupsReadable => Valide(_Graph);

    /// <summary>Operator's Graph token for the actions on a client's portal account; never in the log or the database.</summary>
    public string? GraphToken => Valide(_Graph) ? _Graph!.Acces : null;

    public async Task<IReadOnlyList<ClientDirectoryGroupDto>?> GroupsAsync(string text, CancellationToken ct)
    {
        if (!Valide(_Graph))
            return null;
        var texte = text.Trim();
        const string Champs = "$select=id,displayName&$expand=members($select=id,displayName)";
        var reponse = ClientDirectoryGroupRules.IsGroupId(texte)
            ? await EnvoyerAsync(HttpMethod.Get, $"{RegleAnnuaire.Graph}/groups/{texte}?{Champs}", _Graph!, null, ct)
            : await EnvoyerAsync(HttpMethod.Get,
                $"{RegleAnnuaire.Graph}/groups?$filter={Uri.EscapeDataString($"startswith(displayName,'{texte.Replace("'", "''", StringComparison.Ordinal)}')")}&$top=10&{Champs}",
                _Graph!, null, ct);
        if (reponse.Statut == HttpStatusCode.NotFound)
            return [];
        if ((int)reponse.Statut is < 200 or >= 300)
            throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph, Raison(reponse));
        var groupes = reponse.Corps?["value"] is JsonArray liste ? liste : new JsonArray(reponse.Corps?.DeepClone());
        return [.. groupes.OfType<JsonObject>().Select(g =>
        {
            var membres = g["members"] is JsonArray m ? m.OfType<JsonObject>().Select(x => x["displayName"]?.GetValue<string>() ?? "").Where(n => n.Length > 0).ToList() : [];
            return new ClientDirectoryGroupDto(g["id"]?.GetValue<string>() ?? "", g["displayName"]?.GetValue<string>(), membres.Count, membres);
        }).Where(g => ClientDirectoryGroupRules.IsGroupId(g.Id))];
    }

    public async Task<IReadOnlyDictionary<string, string>?> MembersAsync(string groupId, CancellationToken ct)
    {
        if (!Valide(_Graph) || !ClientDirectoryGroupRules.IsGroupId(groupId))
            return Valide(_Graph) ? new Dictionary<string, string>() : null;
        var reponse = await EnvoyerAsync(HttpMethod.Get, $"{RegleAnnuaire.Graph}/groups/{groupId}/members?$select=id,displayName&$top=999", _Graph!, null, ct);
        if (reponse.Statut == HttpStatusCode.NotFound)
            return new Dictionary<string, string>();
        if ((int)reponse.Statut is < 200 or >= 300)
            throw ApiException.BadRequest(Messages.Error_ClientGroup_Graph, Raison(reponse));
        var membres = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in (reponse.Corps?["value"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (m["id"]?.GetValue<string>() is { } id)
                membres[id] = m["displayName"]?.GetValue<string>() ?? id;
        }

        return membres;
    }

    private async Task<EtatAnnuaire> FaireAsync(EtapeAnnuaire etape, EtatAnnuaire etat, ReglagesAnnuaire r, CancellationToken ct)
    {
        switch (etape)
        {
            case EtapeAnnuaire.Connexion:
                return etat;
            case EtapeAnnuaire.Locataire:
                return await LocataireAsync(etat, r, ct);
            case EtapeAnnuaire.ConnexionLocataire:
                // The Azure token is used first (refresh token exchange); otherwise the screen starts a new sign-in to the tenant.
                if (_Arm?.Rafraichir is { } rafraichir && await EchangerAsync(etat.TenantId!, rafraichir, r.ClientConnexion, ct) is { } graphe)
                    _Graph = graphe;
                return etat;
            case EtapeAnnuaire.Courriel:
                await GraphAsync(HttpMethod.Patch, "/policies/authenticationMethodsPolicy/authenticationMethodConfigurations/email", RegleAnnuaire.CorpsCourriel(), ct);
                return etat.Faite(etape);
            case EtapeAnnuaire.Application:
                return await ApplicationAsync(etat, r, ct);
            case EtapeAnnuaire.Groupes:
                await GraphAsync(HttpMethod.Patch, $"/applications/{etat.ApplicationObjet}", RegleAnnuaire.CorpsGroupes(), ct);
                return etat.Faite(etape);
            case EtapeAnnuaire.Principal:
                return await PrincipalAsync(etat, ct);
            case EtapeAnnuaire.Secret:
                return await NouveauSecretAsync(etat, ct);
            case EtapeAnnuaire.Parcours:
                return await ParcoursAsync(etat, ct);
            default:
                return etat;
        }
    }

    private async Task<EtatAnnuaire> LocataireAsync(EtatAnnuaire etat, ReglagesAnnuaire r, CancellationToken ct)
    {
        if (!Valide(_Arm))
            return etat;
        if (!etat.LocataireEnCours)
            await AssurerGroupeAsync(r, ct);
        var lu = await EnvoyerAsync(HttpMethod.Get, RegleAnnuaire.UrlLocataire(r), _Arm!, null, ct);
        if (lu.Statut == HttpStatusCode.NotFound)
        {
            await Exiger(EnvoyerAsync(HttpMethod.Post, RegleAnnuaire.UrlFournisseur(r), _Arm!, null, ct));
            var cree = await EnvoyerAsync(HttpMethod.Put, RegleAnnuaire.UrlLocataire(r), _Arm!, RegleAnnuaire.CorpsLocataire(r), ct);
            if (RegleAnnuaire.EstNomPris((int)cree.Statut, Code(cree)))
                throw new ErreurAzure(F(Messages.Error_PortailAnnuaire_NameTaken, r.Nom), nomPris: true);
            await Exiger(Task.FromResult(cree));
            return etat with { LocataireEnCours = true, EnErreur = null, Raison = null, NomPris = false, ErreurDroits = false };
        }

        var proprietes = (await Exiger(Task.FromResult(lu)))?["properties"];
        var tenant = proprietes?["tenantId"]?.GetValue<string>();
        return proprietes?["provisioningState"]?.GetValue<string>() is "Succeeded" && tenant is not null
            ? (etat with { TenantId = tenant, Domaine = proprietes["domainName"]?.GetValue<string>(), LocataireEnCours = false }).Faite(EtapeAnnuaire.Locataire)
            : etat with { LocataireEnCours = true };
    }

    /// <summary>Resource group of the directory created if missing (idempotent: read first).</summary>
    private async Task AssurerGroupeAsync(ReglagesAnnuaire r, CancellationToken ct)
    {
        Reponse? refus = null;
        try
        {
            if (await RegleAnnuaire.AssurerGroupeAsync(r, async (methode, url, corps) =>
                {
                    var reponse = await EnvoyerAsync(methode, url, _Arm!, corps, ct);
                    refus = reponse;
                    return ((int)reponse.Statut, reponse.Corps);
                }))
                logger.LogInformation("Annuaire des clients : groupe de ressources {Groupe} créé", r.Groupe);
        }
        catch (InvalidOperationException)
        {
            throw refus is null ? new ErreurAzure("resource group") : Refus(refus);
        }
    }

    private async Task<EtatAnnuaire> ApplicationAsync(EtatAnnuaire etat, ReglagesAnnuaire r, CancellationToken ct)
    {
        if (etat.ApplicationObjet is null)
        {
            var filtre = Uri.EscapeDataString($"displayName eq '{RegleAnnuaire.NomApplication}'");
            var existante = (await GraphAsync(HttpMethod.Get, $"/applications?$filter={filtre}&$select=id,appId", null, ct))?["value"]?.AsArray().FirstOrDefault()
                            ?? await GraphAsync(HttpMethod.Post, "/applications", new JsonObject { ["displayName"] = RegleAnnuaire.NomApplication }, ct);
            etat = etat with { ApplicationObjet = existante?["id"]?.GetValue<string>(), ApplicationId = existante?["appId"]?.GetValue<string>() };
        }

        // Always reapplied (return addresses based on the configured host, ADDED to the registered ones, never replaced): running it again
        // changes nothing if nothing moved. Read first: a refused read stops the step, nothing is written blindly.
        var inscrites = Wilco.Api.Services.Connexion.RegleConnexionEntra.AdressesInscrites(
            await GraphAsync(HttpMethod.Get, $"/applications/{etat.ApplicationObjet}?$select=id,web", null, ct));
        await GraphAsync(HttpMethod.Patch, $"/applications/{etat.ApplicationObjet}", RegleAnnuaire.CorpsApplication(r.Hote, inscrites), ct);
        return etat.Faite(EtapeAnnuaire.Application);
    }

    private async Task<EtatAnnuaire> PrincipalAsync(EtatAnnuaire etat, CancellationToken ct)
    {
        string? Premier(JsonNode? n) => n?["value"]?.AsArray().FirstOrDefault()?["id"]?.GetValue<string>();
        var principal = Premier(await GraphAsync(HttpMethod.Get, $"/servicePrincipals?$filter={Uri.EscapeDataString($"appId eq '{etat.ApplicationId}'")}&$select=id", null, ct))
                        ?? (await GraphAsync(HttpMethod.Post, "/servicePrincipals", new JsonObject { ["appId"] = etat.ApplicationId }, ct))?["id"]?.GetValue<string>();
        var graphe = Premier(await GraphAsync(HttpMethod.Get, $"/servicePrincipals?$filter={Uri.EscapeDataString($"appId eq '{RegleAnnuaire.IdGraph}'")}&$select=id", null, ct));
        var accords = await GraphAsync(HttpMethod.Get, $"/oauth2PermissionGrants?$filter={Uri.EscapeDataString($"clientId eq '{principal}' and resourceId eq '{graphe}'")}", null, ct);
        if (Premier(accords) is null)
            await GraphAsync(HttpMethod.Post, "/oauth2PermissionGrants", new JsonObject
            {
                ["clientId"] = principal, ["consentType"] = "AllPrincipals", ["resourceId"] = graphe, ["scope"] = "openid profile email",
            }, ct);
        return (etat with { PrincipalId = principal }).Faite(EtapeAnnuaire.Principal);
    }

    private async Task<EtatAnnuaire> NouveauSecretAsync(EtatAnnuaire etat, CancellationToken ct)
    {
        // An old one already awaiting removal goes first (at most one old one kept): refusal or outage, nothing is created and the error is reported,
        // no key is forgotten; already absent on the directory side, the new secret is created anyway.
        if (etat.AncienneCle is { } attente && attente != etat.SecretCle)
            await RetirerCleAsync(etat.ApplicationObjet!, attente, ct);
        var cree = await GraphAsync(HttpMethod.Post, $"/applications/{etat.ApplicationObjet}/addPassword",
            RegleAnnuaire.CorpsSecret(time.GetUtcNow(), (int)settings.GetInteger(PortailSettings.DirectorySecretDays)), ct);
        var texte = cree?["secretText"]?.GetValue<string>() ?? throw new ErreurAzure("addPassword: secretText absent");
        await RangerSecretAsync(texte, ct);
        var ancienne = etat.SecretCle;
        var garde = ancienne is not null && ancienne != cree["keyId"]?.GetValue<string>();
        etat = (etat with
        {
            SecretCle = cree["keyId"]?.GetValue<string>(),
            SecretFin = DateTimeOffset.TryParse(cree["endDateTime"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var fin) ? fin : null,
            // The old one stays valid while the portal receives the new one (without interruption), then it is removed.
            AncienneCle = garde ? ancienne : null,
            AncienRetrait = garde ? time.GetUtcNow().AddHours(settings.GetInteger(PortailSettings.DirectoryOldSecretHours)) : null,
        }).Faite(EtapeAnnuaire.Secret);
        if (garde)
            PlanifierRetrait(etat.AncienRetrait!.Value);
        return etat;
    }

    /// <summary>Removal of a key of the application; already absent on the directory side: nothing to do (noted); any other refusal propagates.</summary>
    private async Task RetirerCleAsync(string application, string cle, CancellationToken ct)
    {
        if (!Valide(_Graph))
            throw new ErreurAzure(Messages.Error_PortailAnnuaire_SignIn);
        var reponse = await EnvoyerAsync(HttpMethod.Post, RegleAnnuaire.Graph + $"/applications/{application}/removePassword", _Graph!,
            new JsonObject { ["keyId"] = cle }, ct);
        if ((int)reponse.Statut is >= 200 and < 300)
            return;
        if (!RegleAnnuaire.CleAbsente((int)reponse.Statut, reponse.Corps?.ToJsonString()))
            throw Refus(reponse);
        logger.LogWarning("Annuaire des clients : ancienne clé {Cle} déjà absente de l'application, rien à retirer", cle);
    }

    /// <summary>Old secret removed if it is time and the tenant token is there; otherwise kept for later.</summary>
    private async Task<EtatAnnuaire> RetirerAncienSiDuAsync(EtatAnnuaire etat, CancellationToken ct)
    {
        if (!RegleAnnuaire.AncienARetirer(etat, time.GetUtcNow()) || !Valide(_Graph) || etat.ApplicationObjet is null)
            return etat;
        try
        {
            await GraphAsync(HttpMethod.Post, $"/applications/{etat.ApplicationObjet}/removePassword", new JsonObject { ["keyId"] = etat.AncienneCle }, ct);
        }
        catch (ErreurAzure ex)
        {
            logger.LogWarning("Annuaire des clients : ancien secret pas retiré ({Raison}), nouvel essai plus tard", ex.Message);
            return etat;
        }

        etat = etat with { AncienneCle = null, AncienRetrait = null };
        await EcrireEtatAsync(etat, ct);
        logger.LogInformation("Annuaire des clients : ancien secret retiré");
        return etat;
    }

    /// <summary>
    ///     Removal of the old secret at its time, using the tenant's refresh token kept in memory (never in the database); wilco
    ///     restarted in the meantime: removed at the operator's next sign-in.
    /// </summary>
    private void PlanifierRetrait(DateTimeOffset quand)
    {
        _Retrait?.Cancel();
        _Retrait?.Dispose();
        var annulation = _Retrait = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                var attente = quand - time.GetUtcNow();
                if (attente > TimeSpan.Zero)
                    await Task.Delay(attente, time, annulation.Token);
                await _Verrou.WaitAsync(annulation.Token);
                try
                {
                    var etat = await LireEtatAsync(annulation.Token);
                    if (!Valide(_Graph) && _Graph?.Rafraichir is { } rafraichir && etat.TenantId is not null)
                        _Graph = await EchangerAsync(etat.TenantId, rafraichir, Reglages().ClientConnexion, annulation.Token) ?? _Graph;
                    await RetirerAncienSiDuAsync(etat, annulation.Token);
                }
                finally
                {
                    _Verrou.Release();
                }
            }
            catch (OperationCanceledException)
            {
                // Renewed once more, or service stopped.
            }
            catch (Exception ex) when (ex is HttpRequestException or DbUpdateException)
            {
                logger.LogWarning("Annuaire des clients : retrait de l'ancien secret remis à plus tard ({Message})", ex.Message);
            }
        }, CancellationToken.None);
    }

    private async Task<EtatAnnuaire> ParcoursAsync(EtatAnnuaire etat, CancellationToken ct)
    {
        var id = etat.ParcoursId;
        if (id is null)
        {
            var flux = (await GraphAsync(HttpMethod.Get, "/identity/authenticationEventsFlows", null, ct))?["value"]?.AsArray();
            id = flux?.FirstOrDefault(f => f?["displayName"]?.GetValue<string>() == RegleAnnuaire.NomParcours)?["id"]?.GetValue<string>()
                 ?? (await GraphAsync(HttpMethod.Post, "/identity/authenticationEventsFlows", RegleAnnuaire.CorpsParcours(), ct))?["id"]?.GetValue<string>();
        }

        var chemin = $"/identity/authenticationEventsFlows/{id}/conditions/applications/includeApplications";
        var reliees = (await GraphAsync(HttpMethod.Get, chemin, null, ct))?["value"]?.AsArray();
        if (reliees?.Any(a => a?["appId"]?.GetValue<string>() == etat.ApplicationId) != true)
            await GraphAsync(HttpMethod.Post, chemin, new JsonObject { ["@odata.type"] = "#microsoft.graph.authenticationConditionApplication", ["appId"] = etat.ApplicationId }, ct);
        return (etat with { ParcoursId = id }).Faite(EtapeAnnuaire.Parcours);
    }

    private async Task<JsonNode?> GraphAsync(HttpMethod methode, string chemin, JsonObject? corps, CancellationToken ct) =>
        Valide(_Graph) ? await Exiger(EnvoyerAsync(methode, RegleAnnuaire.Graph + chemin, _Graph!, corps, ct)) : throw new ErreurAzure(Messages.Error_PortailAnnuaire_SignIn);

    private static async Task<JsonNode?> Exiger(Task<Reponse> appel)
    {
        var reponse = await appel;
        return (int)reponse.Statut is >= 200 and < 300 ? reponse.Corps : throw Refus(reponse);
    }

    private static ErreurAzure Refus(Reponse reponse) => new(Raison(reponse), droits: EstRefusDroits(reponse));

    private static string? Code(Reponse reponse)
    {
        var erreur = reponse.Corps?["error"];
        return erreur is JsonObject o ? o["code"]?.GetValue<string>() : erreur?.GetValueKind() == JsonValueKind.String ? erreur.GetValue<string>() : null;
    }

    private static bool EstRefusDroits(Reponse reponse) =>
        reponse.Statut is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized || Code(reponse) is "AuthorizationFailed" or "Authorization_RequestDenied" or "LinkedAuthorizationFailed";

    /// <summary>Reason for a refusal: lack of rights explained to the operator, otherwise Microsoft's code and message.</summary>
    private static string Raison(Reponse reponse)
    {
        var erreur = reponse.Corps?["error"];
        var code = Code(reponse);
        var message = erreur is JsonObject o2 ? o2["message"]?.GetValue<string>() : reponse.Corps?["error_description"]?.GetValue<string>();
        if (EstRefusDroits(reponse))
            return Messages.Error_PortailAnnuaire_Rights;
        return $"HTTP {(int)reponse.Statut} {code}: {message}".Trim();
    }

    private async Task<Reponse> EnvoyerAsync(HttpMethod methode, string url, Jeton jeton, JsonObject? corps, CancellationToken ct)
    {
        using var requete = new HttpRequestMessage(methode, url);
        requete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jeton.Acces);
        if (corps is not null || methode == HttpMethod.Post)
            requete.Content = new StringContent(corps?.ToJsonString() ?? "{}", Encoding.UTF8, "application/json");
        using var reponse = await http.CreateClient(HttpClientName).SendAsync(requete, ct);
        return new Reponse(reponse.StatusCode, await LireAsync(reponse, ct));
    }

    private async Task<Reponse> PosterFormulaireAsync(string url, KeyValuePair<string, string>[] champs, CancellationToken ct)
    {
        using var contenu = new FormUrlEncodedContent(champs);
        using var reponse = await http.CreateClient(HttpClientName).PostAsync(url, contenu, ct);
        return new Reponse(reponse.StatusCode, await LireAsync(reponse, ct));
    }

    private static async Task<JsonNode?> LireAsync(HttpResponseMessage reponse, CancellationToken ct)
    {
        var texte = await reponse.Content.ReadAsStringAsync(ct);
        try
        {
            return string.IsNullOrWhiteSpace(texte) ? null : JsonNode.Parse(texte);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task AttendreAsync(CodeAppareil code, string client)
    {
        try
        {
            await AttendreJetonAsync(code, client);
        }
        catch (Exception ex)
        {
            // Background task: never a lost exception, the screen does not stay on "code pending".
            logger.LogWarning(ex, "Annuaire des clients : attente de la connexion de l'opérateur interrompue");
            if (_Code == code)
            {
                _ErreurConnexion = ex.Message;
                _Code = null;
            }
        }
    }

    private async Task AttendreJetonAsync(CodeAppareil code, string client)
    {
        while (_Code == code && time.GetUtcNow() < code.Fin)
        {
            await Task.Delay(TimeSpan.FromSeconds(code.Intervalle), time);
            Reponse reponse;
            try
            {
                reponse = await PosterFormulaireAsync($"{Login}/{code.Locataire}/oauth2/v2.0/token",
                    [new("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), new("client_id", client), new("device_code", code.Code)], CancellationToken.None);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                // Passing network outage: we ask again at the next interval, until the code expires.
                logger.LogInformation("Annuaire des clients : jeton pas encore lu ({Message}), nouvel essai", ex.Message);
                continue;
            }

            if (Lire(reponse) is { } jeton)
            {
                if (code.Graphe)
                    _Graph = jeton;
                else
                    _Arm = jeton;
                _Code = null;
                logger.LogInformation("Annuaire des clients : opérateur connecté ({Cible})", code.Graphe ? "locataire" : "Azure");
                return;
            }

            var erreur = reponse.Corps?["error"] is System.Text.Json.Nodes.JsonValue valeur && valeur.TryGetValue<string>(out var texte) ? texte : null;
            if (erreur is "authorization_pending" or "slow_down")
                continue;
            _ErreurConnexion = Raison(reponse);
            break;
        }

        if (_Code == code)
            _Code = null;
    }

    private async Task<Jeton?> EchangerAsync(string locataire, string rafraichir, string client, CancellationToken ct) =>
        Lire(await PosterFormulaireAsync($"{Login}/{locataire}/oauth2/v2.0/token",
            [new("grant_type", "refresh_token"), new("client_id", client), new("refresh_token", rafraichir), new("scope", "https://graph.microsoft.com/.default offline_access")], ct));

    private Jeton? Lire(Reponse reponse) =>
        reponse.Statut == HttpStatusCode.OK && reponse.Corps?["access_token"]?.GetValue<string>() is { Length: > 0 } acces
            ? new Jeton(acces, reponse.Corps["refresh_token"]?.GetValue<string>(), time.GetUtcNow().AddSeconds((reponse.Corps["expires_in"]?.GetValue<int>() ?? 3600) - 60))
            : null;

    private bool Valide(Jeton? jeton) => jeton is not null && jeton.Fin > time.GetUtcNow();

    private ReglagesAnnuaire Reglages() => new(
        settings.GetText(PortailSettings.DirectorySubscription).Trim(), settings.GetText(PortailSettings.DirectoryResourceGroup).Trim(),
        settings.GetText(PortailSettings.DirectoryName).Trim(), settings.GetText(PortailSettings.DirectoryLocation).Trim(),
        settings.GetText(PortailSettings.DirectoryCountry).Trim(), settings.GetText(PortailSettings.DirectoryPortalHost).Trim(),
        (int)settings.GetInteger(PortailSettings.DirectorySecretDays), settings.GetText(PortailSettings.DirectorySignInClient).Trim());

    private ClientDirectoryStateDto Dto(EtatAnnuaire etat, bool secret)
    {
        var plan = RegleAnnuaire.Plan(etat, Valide(_Arm), Valide(_Graph), secret);
        var r = Reglages();
        return new ClientDirectoryStateDto
        {
            Steps =
            [
                .. plan.Select(e => new ClientDirectoryStepDto
                {
                    Step = e.Etape.ToString(), Status = e.Statut.ToString(), Reason = e.Raison, Rights = e.Statut == StatutEtape.Erreur && etat.ErreurDroits,
                })
            ],
            SignIn = _Code is { } c ? new ClientDirectorySignInDto { UserCode = c.CodeUtilisateur, VerificationUri = c.Adresse, ExpiresAt = c.Fin, Tenant = c.Graphe } : null,
            SignInError = _ErreurConnexion,
            SignedIn = Valide(_Arm),
            SignedInTenant = Valide(_Graph),
            TenantId = etat.TenantId,
            Domain = etat.Domaine,
            Authority = etat.TenantId is null ? null : RegleAnnuaire.Autorite(r.Nom, etat.TenantId),
            ClientId = etat.ApplicationId,
            HasClientSecret = secret,
            SecretExpiresAt = etat.SecretFin,
            // The operator's sign-ins no longer count once everything is created.
            Ready = RegleAnnuaire.Pret(RegleAnnuaire.Plan(etat, jetonArm: true, jetonGraph: true, secret)),
            MissingSettings = RegleAnnuaire.Manquants(r),
            NameTaken = etat.NomPris && etat.EnErreur == EtapeAnnuaire.Locataire,
            OldSecretRemovalAt = etat.AncienneCle is null ? null : etat.AncienRetrait,
        };
    }

    private async Task<EtatAnnuaire> LireEtatAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var texte = await db.ValueAsync(StateRow, ct);
        try
        {
            return string.IsNullOrWhiteSpace(texte) ? new EtatAnnuaire() : JsonSerializer.Deserialize<EtatAnnuaire>(texte) ?? new EtatAnnuaire();
        }
        catch (JsonException)
        {
            return new EtatAnnuaire();
        }
    }

    private async Task EcrireEtatAsync(EtatAnnuaire etat, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.UpsertAsync(StateRow, JsonSerializer.Serialize(etat), time, "annuaire", ct);
    }

    private async Task<string?> SecretAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var stored = await db.ValueAsync(SecretRow, ct);
        try
        {
            return stored is null ? null : secrets.Lire(SecretsIntegrations.Settings, SecretRow, stored) is { Length: > 0 } s ? s : null;
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or FormatException or InvalidOperationException or ArgumentException)
        {
            logger.LogWarning("Secret de l'annuaire des clients illisible (clé maître changée ?) : ignoré");
            return null;
        }
    }

    private async Task RangerSecretAsync(string secret, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        await db.UpsertAsync(SecretRow, secrets.Ranger(SecretsIntegrations.Settings, SecretRow, secret), time, "annuaire", ct);
    }

    private sealed record Reponse(HttpStatusCode Statut, JsonNode? Corps);

    /// <summary>Access token in memory; never printed (<see cref="ToString" />).</summary>
    private sealed record Jeton(string Acces, string? Rafraichir, DateTimeOffset Fin)
    {
        public override string ToString() => "Jeton";
    }

    private sealed record CodeAppareil(bool Graphe, string Locataire, string Code, string CodeUtilisateur, string Adresse, DateTimeOffset Fin, int Intervalle)
    {
        public override string ToString() => "CodeAppareil";
    }

    private sealed class ErreurAzure(string message, bool droits = false, bool nomPris = false) : Exception(message)
    {
        public bool Droits { get; } = droits;
        public bool NomPris { get; } = nomPris;
    }
}
