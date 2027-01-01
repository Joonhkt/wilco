using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Portail.Annuaire;

namespace Wilco.Api.Services.Connexion;

/// <summary>
///     The team's "Connect to Entra ID" (Integrations): the operator signs in with a device code (Microsoft public
///     application, nothing to create in Azure), then wilco creates the "wilco" application, its principal, the admin consent for the Graph
///     permissions, a secret stored encrypted in the Entra ID provider, and tests that provider. Token in memory only, for the duration of
///     the work (never in the database, never in the log). Each step first checks what exists: running it again creates nothing twice.
/// </summary>
public interface IEntraAppProvisioner
{
    /// <summary>State of the steps; a pending device code is exchanged here for a token as soon as the operator has signed in.</summary>
    Task<EntraAppStateDto> StateAsync(CancellationToken ct);

    /// <summary>Waits for the end of the running step, then keeps any other from starting until the result is disposed ("Disconnect").</summary>
    Task<IDisposable> HoldAsync(CancellationToken ct);

    Task<EntraAppStateDto> StartSignInAsync(CancellationToken ct);

    /// <summary>
    ///     Performs the remaining steps in order, until the end, a sign-in to do or an error; <paramref name="relancer" /> ("Retry"):
    ///     the application is reapplied (redirect addresses, name) then tested, even if everything is done.
    /// </summary>
    /// <remarks>
    ///     <c>choix</c>: answer to the question "This Entra application is already used by …" (Share or Replace, address typed again); null: no
    ///     answer, the question is asked if the application is already used by another installation.
    /// </remarks>
    Task<EntraAppStateDto> RunAsync(AppUser user, bool relancer, ChoixPartageEntra? choix, CancellationToken ct);

    /// <summary>
    ///     Installation label (empty: the common application) saved; if changed, the application and the test must be redone
    ///     ("Retry" looks up or creates the one for the new label, without touching the other).
    /// </summary>
    Task<EntraAppStateDto> SetTagAsync(string? etiquette, CancellationToken ct);
}

/// <summary>Answer to "This Entra application is already used by …": share (add our address) or replace (remove the other's).</summary>
public enum ReponsePartageEntra
{
    Partager,
    Remplacer,
}

/// <summary>Operator's answer; <see cref="Confirmation" />: the other installation's address typed again (Replace).</summary>
public sealed record ChoixPartageEntra(ReponsePartageEntra Reponse, string? Confirmation = null);

/// <summary>Microsoft response: status and JSON body (null if empty or unreadable).</summary>
public sealed record EntraReponse(HttpStatusCode Statut, JsonNode? Corps);

/// <summary>Transport to Microsoft (login and Graph), carried by the connector's Graph client (fixed list of the core's HTTP clients).</summary>
public interface IEntraTransport
{
    Task<EntraReponse> SendAsync(HttpMethod method, string url, string? bearer, JsonObject? body, CancellationToken ct);
    Task<EntraReponse> PostFormAsync(string url, IReadOnlyList<KeyValuePair<string, string>> fields, CancellationToken ct);

    /// <summary>Microsoft page read without a token (probe of the redirect address): status, redirect destination, text (64 KB at most).</summary>
    Task<EntraPage> PageAsync(string url, CancellationToken ct);
}

/// <summary>Microsoft page: status, destination ("Location") and text; never logged.</summary>
public sealed record EntraPage(HttpStatusCode Statut, string? Destination, string? Texte);

/// <summary>State kept (no secret or token), separate for the tests.</summary>
public interface IEntraAppStateStore
{
    Task<EtatConnexionEntra> ReadAsync(CancellationToken ct);
    Task WriteAsync(EtatConnexionEntra etat, CancellationToken ct);
}

internal sealed class EntraAppStateStore(IDbContextFactory<WilcoDbContext> contexts, TimeProvider time) : IEntraAppStateStore
{
    internal const string StateRow = "systeme.connexion.entra.etat";

    public async Task<EtatConnexionEntra> ReadAsync(CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var texte = await db.AppSettings.AsNoTracking().Where(s => s.Key == StateRow).Select(s => s.Value).FirstOrDefaultAsync(ct);
        try
        {
            return string.IsNullOrWhiteSpace(texte) ? new EtatConnexionEntra() : JsonSerializer.Deserialize<EtatConnexionEntra>(texte) ?? new EtatConnexionEntra();
        }
        catch (JsonException)
        {
            return new EtatConnexionEntra();
        }
    }

    public async Task WriteAsync(EtatConnexionEntra etat, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var texte = JsonSerializer.Serialize(etat);
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == StateRow, ct);
        if (row is null)
            db.AppSettings.Add(new SettingRow { Key = StateRow, Value = texte, UpdatedAt = time.GetUtcNow(), UpdatedBy = "connexion-entra" });
        else
            (row.Value, row.UpdatedAt) = (texte, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
    }
}

internal sealed class EntraAppProvisioner(
    IEntraAppStateStore store,
    ISignInMethodStore methods,
    ISignInService signIn,
    ISettingsService settings,
    Wilco.Api.Services.PublicAddress.IPublicAddress publicAddress,
    IEntraTransport transport,
    TimeProvider time,
    ILogger<EntraAppProvisioner> logger) : IEntraAppProvisioner, IDisposable
{
    private const string Login = "https://login.microsoftonline.com";

    /// <summary>Characters kept of an error of Microsoft.</summary>
    private const int RaisonMax = 300;

    private readonly SemaphoreSlim _Verrou = new(1, 1);
    private Jeton? _Graph;
    private CodeAppareil? _Code;
    private DateTimeOffset _ProchainEssai;
    private string? _ErreurConnexion;
    private DateTimeOffset _LuAzure;

    // "Retry": steps to redo even if done, removed one by one (in memory: the card stays "Connected" until then).
    private readonly HashSet<EtapeConnexionEntra> _ARefaire = [];

    // Operator's answer to the current action, and installations removed by "Replace" (under the lock, for the duration of a RunAsync).
    private ChoixPartageEntra? _Choix;
    private IReadOnlyList<string> _Retirees = [];

    public void Dispose() => _Verrou.Dispose();

    public async Task<IDisposable> HoldAsync(CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        return new Tour(_Verrou);
    }

    private sealed class Tour(SemaphoreSlim verrou) : IDisposable
    {
        private int _Rendu;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _Rendu, 1) == 0)
                verrou.Release();
        }
    }

    public async Task<EntraAppStateDto> StateAsync(CancellationToken ct)
    {
        await EssayerJetonAsync(ct);
        var etat = await store.ReadAsync(ct);
        // Signed in to Microsoft: the application is re-read (redirect addresses, name) at most every 30 s, to say what needs fixing.
        if (Valide(_Graph) && etat.ApplicationObjet is { } objet && time.GetUtcNow() - _LuAzure > TimeSpan.FromSeconds(30) && _Verrou.Wait(0, ct))
        {
            try
            {
                _LuAzure = time.GetUtcNow();
                var lue = await EnvoyerAsync(HttpMethod.Get, $"{RegleConnexionEntra.Graph}/applications/{objet}?$select=id,web,displayName", null, ct);
                if (lue is { Statut: HttpStatusCode.OK, Corps: { } corps })
                {
                    // Read again now that the turn is held: a run may have ended since, its state is not undone.
                    etat = await store.ReadAsync(ct);
                    if (etat.ApplicationObjet == objet)
                    {
                        etat = etat with { NomAzure = RegleConnexionEntra.Texte(corps["displayName"]), AdressesAzure = RegleConnexionEntra.AdressesInscrites(corps) };
                        await store.WriteAsync(etat, ct);
                    }
                }
            }
            finally
            {
                _Verrou.Release();
            }
        }

        return await DtoAsync(etat, ct);
    }

    public async Task<EntraAppStateDto> StartSignInAsync(CancellationToken ct)
    {
        var reponse = await PosterFormulaireAsync($"{Login}/organizations/oauth2/v2.0/devicecode",
            [new("client_id", Client()), new("scope", "https://graph.microsoft.com/.default offline_access")], ct);
        if (reponse.Statut != HttpStatusCode.OK || reponse.Corps is not { } corps || corps["device_code"] is null)
            throw ApiException.BadRequest(Messages.Error_EntraApp_SignIn, Raison(reponse));
        var code = new CodeAppareil(corps["device_code"]!.GetValue<string>(), corps["user_code"]!.GetValue<string>(), corps["verification_uri"]!.GetValue<string>(),
            time.GetUtcNow().AddSeconds(corps["expires_in"]?.GetValue<int>() ?? 900), Math.Max(1, corps["interval"]?.GetValue<int>() ?? 5));
        (_Code, _ErreurConnexion, _ProchainEssai) = (code, null, time.GetUtcNow().AddSeconds(code.Intervalle));
        return await DtoAsync(await store.ReadAsync(ct), ct);
    }

    public async Task<EntraAppStateDto> SetTagAsync(string? etiquette, CancellationToken ct)
    {
        if (EntraInstallationRules.Error(etiquette) is { } erreur)
            throw ApiException.Validation(erreur);
        await _Verrou.WaitAsync(ct);
        try
        {
            var etat = await store.ReadAsync(ct);
            var nouvelle = EntraInstallationRules.Normalize(etiquette);
            if (!string.Equals(nouvelle, etat.EtiquetteInstallation, StringComparison.Ordinal))
            {
                // Nothing at Microsoft here: the application (and the test) must be redone, the pending question is dropped.
                etat = etat with
                {
                    EtiquetteInstallation = nouvelle, PartageAvec = [],
                    Faites = [.. etat.Faites.Where(e => e is not (EtapeConnexionEntra.Application or EtapeConnexionEntra.Test))],
                };
                await store.WriteAsync(etat, ct);
            }

            return await DtoAsync(etat, ct);
        }
        finally
        {
            _Verrou.Release();
        }
    }

    public async Task<EntraAppStateDto> RunAsync(AppUser user, bool relancer, ChoixPartageEntra? choix, CancellationToken ct)
    {
        await _Verrou.WaitAsync(ct);
        try
        {
            _Choix = choix;
            _Retirees = [];
            switch (RegleConnexionEntra.Probleme(publicAddress.Url))
            {
                case ProblemeAdresse.Absente:
                    throw ApiException.Validation(Messages.Error_EntraApp_PublicUrl);
                case ProblemeAdresse.HttpsRequis:
                    throw ApiException.Validation(Messages.Error_EntraApp_Https);
            }

            await EssayerJetonAsync(ct);
            var etat = await store.ReadAsync(ct);
            // Replace without the other installation's address typed again: refused before any call to Microsoft.
            if (choix is { Reponse: ReponsePartageEntra.Remplacer } && !etat.PartageAvec.Any(r => EntraInstallationRules.ConfirmsRoot(choix.Confirmation, r)))
                throw ApiException.Validation(Messages.Error_EntraApp_ReplaceConfirm);
            if (relancer)
                _ARefaire.UnionWith([EtapeConnexionEntra.Application, EtapeConnexionEntra.Test]);
            while (RegleConnexionEntra.Prochaine(RegleConnexionEntra.Plan(PourPlan(etat), Valide(_Graph), await SecretAuFournisseurAsync(etat, ct))) is { } etape)
            {
                if (etape == EtapeConnexionEntra.Connexion)
                    break;
                try
                {
                    etat = await FaireAsync(etape, etat, user, ct);
                }
                catch (ErreurMicrosoft ex)
                {
                    etat = etat.Echec(etape, ex.Message, ex.Droits);
                }
                catch (ApiException ex)
                {
                    etat = etat.Echec(etape, ex.Message);
                }

                await store.WriteAsync(etat, ct);
                // Pending question (application of another installation): stop there, the step remains to be done.
                if (!etat.Faites.Contains(etape) || etat.EnErreur == etape || etat.PartageAvec.Count > 0)
                    break;
                _ARefaire.Remove(etape);
            }

            return await DtoAsync(etat, ct) with { RemovedInstallations = _Retirees };
        }
        finally
        {
            _Choix = null;
            _Verrou.Release();
        }
    }

    private async Task<EtatConnexionEntra> FaireAsync(EtapeConnexionEntra etape, EtatConnexionEntra etat, AppUser user, CancellationToken ct) => etape switch
    {
        EtapeConnexionEntra.Locataire => await LocataireAsync(etat, ct),
        EtapeConnexionEntra.Application => await ApplicationAsync(etat, user, ct),
        EtapeConnexionEntra.Principal => await PrincipalAsync(etat, ct),
        EtapeConnexionEntra.Consentement => await ConsentementAsync(etat, ct),
        EtapeConnexionEntra.Secret => await SecretAsync(etat, user, ct),
        EtapeConnexionEntra.Test => await TestAsync(etat, user, ct),
        _ => etat,
    };

    private async Task<EtatConnexionEntra> LocataireAsync(EtatConnexionEntra etat, CancellationToken ct)
    {
        var (id, domaine) = RegleConnexionEntra.Locataire(await GraphAsync(HttpMethod.Get, "/organization?$select=id,verifiedDomains", null, ct));
        if (id is null)
            throw new ErreurMicrosoft("organization: id absent");
        // A different tenant from last time: nothing from the old one is valid here.
        if (etat.TenantId is { } avant && !string.Equals(avant, id, StringComparison.OrdinalIgnoreCase))
            etat = etat.SansApplication() with { FournisseurId = null };
        return (etat with { TenantId = id, Domaine = domaine }).Faite(EtapeConnexionEntra.Locataire);
    }

    private async Task<EtatConnexionEntra> ApplicationAsync(EtatConnexionEntra etat, AppUser user, CancellationToken ct)
    {
        // Kept from before: verified (if deleted by hand at Microsoft, everything that depends on it is redone); its redirect addresses are re-read.
        var nom = await NomAsync(etat, ct);
        var voulue = EntraInstallationRules.AppTag(etat.EtiquetteInstallation);
        JsonNode? application = null;
        if (etat.ApplicationObjet is { } objet)
        {
            var lue = await EnvoyerAsync(HttpMethod.Get, $"{RegleConnexionEntra.Graph}/applications/{objet}?$select=id,web,displayName,tags", null, ct);
            if (lue.Statut == HttpStatusCode.NotFound)
                etat = etat.SansApplication();
            // Not read: nothing is written (without its redirect addresses, rewriting them would remove those of another installation).
            else if (lue.Statut != HttpStatusCode.OK || lue.Corps is null)
                throw new ErreurMicrosoft(Raison(lue), EstRefusDroits(lue));
            // Different label: the application of another installation, or the common one, is no longer ours; left as is
            // (no address, name or secret touched), the one for our label is found or created.
            else if (!EntraInstallationRules.KeepsApplication(RegleConnexionEntra.Etiquettes(lue.Corps), voulue))
                etat = etat.SansApplication() with { NouvelleApplication = true };
            else
                application = lue.Corps;
        }

        if (etat.ApplicationObjet is null)
        {
            // Exact label (letters, digits, hyphens: validated); never an application other than the one for our label.
            var filtre = Uri.EscapeDataString($"tags/any(t:t eq '{voulue}')");
            var existante = Liste(await GraphAsync(HttpMethod.Get, $"/applications?$filter={filtre}&$select=id,appId,web,tags", null, ct))
                            .FirstOrDefault(a => EntraInstallationRules.KeepsApplication(RegleConnexionEntra.Etiquettes(a), voulue))
                            ?? await GraphAsync(HttpMethod.Post, "/applications", RegleConnexionEntra.CorpsCreation(nom, voulue), ct);
            application = existante;
            etat = etat with { ApplicationObjet = RegleConnexionEntra.Texte(existante?["id"]), ApplicationId = RegleConnexionEntra.Texte(existante?["appId"]) };
            if (etat.ApplicationObjet is null)
                throw new ErreurMicrosoft("applications: id absent");
        }

        // Application already used by another installation: nothing is written without the operator's answer.
        var inscrites = RegleConnexionEntra.AdressesInscrites(application);
        var autres = EntraInstallationRules.OtherInstallations(inscrites, publicAddress.Url)
            .Where(r => !etat.PartageAccepte.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
        IReadOnlyList<string> retirees = [];
        if (autres.Count > 0)
        {
            switch (_Choix)
            {
                case { Reponse: ReponsePartageEntra.Partager }:
                    etat = etat with { PartageAccepte = [.. etat.PartageAccepte, .. autres] };
                    break;
                case { Reponse: ReponsePartageEntra.Remplacer } choix when autres.Any(r => EntraInstallationRules.ConfirmsRoot(choix.Confirmation, r)):
                    inscrites = EntraInstallationRules.WithoutInstallations(inscrites, autres);
                    retirees = autres;
                    break;
                default:
                    return etat with { PartageAvec = autres, AdressesAzure = inscrites, NomAzure = RegleConnexionEntra.Texte(application?["displayName"]) ?? etat.NomAzure };
            }
        }

        var graphe = Premier(await GraphAsync(HttpMethod.Get, $"/servicePrincipals?$filter={Uri.EscapeDataString($"appId eq '{RegleConnexionEntra.IdGraph}'")}&$select=id,appRoles", null, ct));
        var roles = RegleConnexionEntra.RolesGraph(graphe, SignInRules.GraphPermissions);
        // Always reapplied (name; addresses derived from the public address ADDED to the registered ones, never replaced except by a confirmed
        // "Replace"): running it again changes nothing if nothing has moved.
        var adresses = RegleConnexionEntra.AdressesFusionnees(inscrites, RegleConnexionEntra.AdressesRetour(publicAddress.Url, inscrites));
        await GraphAsync(HttpMethod.Patch, $"/applications/{etat.ApplicationObjet}", RegleConnexionEntra.CorpsApplication(adresses, roles, nom), ct);
        // Said (and audited) as removed only once Microsoft has accepted the change.
        if (retirees.Count > 0)
        {
            _Retirees = retirees;
            logger.LogWarning("Connexion à Entra ID : adresses de retour d'une autre installation retirées de l'application ({Installations})", string.Join(", ", retirees));
        }

        etat = etat with { NomAzure = nom, AdressesAzure = adresses, PartageAvec = [] };
        // The English address is registered: the already saved provider now sends it (the old one stays registered for one version).
        if (etat.FournisseurId is { } fournisseur && RegleConnexionEntra.AdressesRetour(publicAddress.Url).Count > 0)
            await methods.UseEnglishReturnPathAsync(fournisseur, user, ct);
        return (etat with { PrincipalGraph = RegleConnexionEntra.Texte(graphe?["id"]) }).Faite(EtapeConnexionEntra.Application);
    }

    private async Task<EtatConnexionEntra> PrincipalAsync(EtatConnexionEntra etat, CancellationToken ct)
    {
        var principal = RegleConnexionEntra.Texte(Premier(await GraphAsync(HttpMethod.Get, $"/servicePrincipals?$filter={Uri.EscapeDataString($"appId eq '{etat.ApplicationId}'")}&$select=id", null, ct))?["id"])
                        ?? RegleConnexionEntra.Texte((await GraphAsync(HttpMethod.Post, "/servicePrincipals", new JsonObject { ["appId"] = etat.ApplicationId }, ct))?["id"]);
        return principal is null ? throw new ErreurMicrosoft("servicePrincipals: id absent") : (etat with { PrincipalId = principal }).Faite(EtapeConnexionEntra.Principal);
    }

    private async Task<EtatConnexionEntra> ConsentementAsync(EtatConnexionEntra etat, CancellationToken ct)
    {
        var graphe = Premier(await GraphAsync(HttpMethod.Get, $"/servicePrincipals?$filter={Uri.EscapeDataString($"appId eq '{RegleConnexionEntra.IdGraph}'")}&$select=id,appRoles", null, ct));
        var grapheId = RegleConnexionEntra.Texte(graphe?["id"]) ?? throw new ErreurMicrosoft("Microsoft Graph: service principal absent");
        var accords = await GraphAsync(HttpMethod.Get,
            $"/oauth2PermissionGrants?$filter={Uri.EscapeDataString($"clientId eq '{etat.PrincipalId}' and resourceId eq '{grapheId}'")}", null, ct);
        if (Premier(accords) is null)
            await GraphAsync(HttpMethod.Post, "/oauth2PermissionGrants", new JsonObject
            {
                ["clientId"] = etat.PrincipalId, ["consentType"] = "AllPrincipals", ["resourceId"] = grapheId, ["scope"] = RegleConnexionEntra.PorteesDeleguees,
            }, ct);
        var voulus = RegleConnexionEntra.RolesGraph(graphe, SignInRules.GraphPermissions);
        var attributions = await GraphAsync(HttpMethod.Get, $"/servicePrincipals/{etat.PrincipalId}/appRoleAssignments", null, ct);
        foreach (var role in RegleConnexionEntra.RolesManquants(voulus, attributions, grapheId))
            await GraphAsync(HttpMethod.Post, $"/servicePrincipals/{etat.PrincipalId}/appRoleAssignments",
                new JsonObject { ["principalId"] = etat.PrincipalId, ["resourceId"] = grapheId, ["appRoleId"] = role }, ct);
        return (etat with { PrincipalGraph = grapheId }).Faite(EtapeConnexionEntra.Consentement);
    }

    /// <summary>New secret stored right away, encrypted, in the Entra ID provider (added or updated); the old one removed from the application.</summary>
    private async Task<EtatConnexionEntra> SecretAsync(EtatConnexionEntra etat, AppUser user, CancellationToken ct)
    {
        var cree = await GraphAsync(HttpMethod.Post, $"/applications/{etat.ApplicationObjet}/addPassword",
            RegleConnexionEntra.CorpsSecret(time.GetUtcNow(), (int)settings.GetInteger(ConnexionSettings.EntraAppSecretDays)), ct);
        var texte = RegleConnexionEntra.Texte(cree?["secretText"]) ?? throw new ErreurMicrosoft("addPassword: secretText absent");
        var fin = DateTimeOffset.TryParse(RegleConnexionEntra.Texte(cree?["endDateTime"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out var f) ? f : (DateTimeOffset?)null;
        // Application changed (different label): the previously filled provider is updated (same button, same people), never duplicated.
        var existant = await FournisseurAsync(etat, ct) ?? await FournisseurPrecedentAsync(etat, ct);
        var demande = new SignInProviderRequest
        {
            Kind = SignInProviderKind.Entra,
            ButtonName = existant?.ButtonName ?? SignInRules.DefaultButtonName(SignInProviderKind.Entra),
            Tenant = etat.Domaine ?? etat.TenantId,
            ClientId = etat.ApplicationId ?? "",
            Secret = texte,
            SecretExpiresOn = fin is { } date ? DateOnly.FromDateTime(date.UtcDateTime) : null,
            Scopes = existant?.Scopes ?? "",
            GroupsClaim = existant?.GroupsClaim is { Length: > 0 } claim ? claim : "groups",
            Enabled = existant?.Enabled ?? true,
            EnglishReturnPath = existant is null ? true : null,
        };
        var enregistre = existant is null ? await methods.AddProviderAsync(demande, user, ct) : await methods.UpdateProviderAsync(existant.Id, demande, user, ct);
        var nouvelle = RegleConnexionEntra.Texte(cree?["keyId"]);
        if (etat.SecretCle is { } ancienne && ancienne != nouvelle)
        {
            try
            {
                await GraphAsync(HttpMethod.Post, $"/applications/{etat.ApplicationObjet}/removePassword", new JsonObject { ["keyId"] = ancienne }, ct);
            }
            catch (ErreurMicrosoft ex)
            {
                logger.LogWarning("Connexion à Entra ID : ancien secret pas retiré de l'application ({Raison})", ex.Message);
            }
        }

        logger.LogInformation("Connexion à Entra ID : secret rangé dans le fournisseur {Fournisseur}", enregistre.Id);
        // New secret: the previous test is no longer valid.
        return (etat with { SecretCle = nouvelle, SecretFin = fin, FournisseurId = enregistre.Id, Faites = [.. etat.Faites.Where(e => e != EtapeConnexionEntra.Test)] })
            .Faite(EtapeConnexionEntra.Secret);
    }

    private async Task<EtatConnexionEntra> TestAsync(EtatConnexionEntra etat, AppUser user, CancellationToken ct)
    {
        var fournisseur = await FournisseurAsync(etat, ct) ?? throw new ErreurMicrosoft(Messages.Error_EntraApp_Provider);
        var demande = new SignInProviderTestRequest
        {
            ProviderId = fournisseur.Id,
            Provider = new SignInProviderRequest
            {
                Kind = fournisseur.Kind, ButtonName = fournisseur.ButtonName, Tenant = fournisseur.Tenant, Issuer = fournisseur.Issuer, ClientId = fournisseur.ClientId,
                SecretExpiresOn = fournisseur.SecretExpiresOn, Scopes = fournisseur.Scopes, GroupsClaim = fournisseur.GroupsClaim, Enabled = fournisseur.Enabled,
            },
        };
        // Secret (or application) just created: Microsoft refuses it for a few seconds, until it is known everywhere (1st test failed).
        var resultat = await signIn.TestProviderAsync(demande, user, ct);
        for (var essais = 1; RegleConnexionEntra.AttenteAvantNouvelEssai(essais, resultat) is { } attente; essais++)
        {
            await Task.Delay(attente, time, ct);
            resultat = await signIn.TestProviderAsync(demande, user, ct);
        }

        return resultat.Ok ? etat.Faite(EtapeConnexionEntra.Test) : etat.Echec(EtapeConnexionEntra.Test, resultat.Summary);
    }

    /// <summary>Entra ID provider of this application: the one filled before, otherwise the one that already has its identifier (never another).</summary>
    private async Task<SignInProviderDto?> FournisseurAsync(EtatConnexionEntra etat, CancellationToken ct)
    {
        if (etat.ApplicationId is null)
            return null;
        var fournisseurs = (await methods.GetAsync(ct)).Providers.Where(p => p is { Kind: SignInProviderKind.Entra, FromConfiguration: false }).ToList();
        return fournisseurs.FirstOrDefault(p => p.Id == etat.FournisseurId && string.Equals(p.ClientId, etat.ApplicationId, StringComparison.OrdinalIgnoreCase))
               ?? fournisseurs.FirstOrDefault(p => string.Equals(p.ClientId, etat.ApplicationId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Entra ID provider filled by this connection for the previous application (same identifier kept), null otherwise.</summary>
    private async Task<SignInProviderDto?> FournisseurPrecedentAsync(EtatConnexionEntra etat, CancellationToken ct) =>
        etat.FournisseurId is not { } id ? null
            : (await methods.GetAsync(ct)).Providers.FirstOrDefault(p => p is { Kind: SignInProviderKind.Entra, FromConfiguration: false } && p.Id == id);

    /// <summary>Name wanted in Azure: "wilco:" and the name of the provider filled by this connection, otherwise the brand.</summary>
    private async Task<string> NomAsync(EtatConnexionEntra etat, CancellationToken ct) =>
        RegleConnexionEntra.NomApplication((await FournisseurAsync(etat, ct))?.ButtonName);

    private async Task<bool> SecretAuFournisseurAsync(EtatConnexionEntra etat, CancellationToken ct) =>
        etat.Faites.Contains(EtapeConnexionEntra.Secret) && await FournisseurAsync(etat, ct) is { HasSecret: true };

    /// <summary>Pending device code: one attempt to exchange it for a token, at the pace requested by Microsoft.</summary>
    private async Task EssayerJetonAsync(CancellationToken ct)
    {
        if (_Code is not { } code)
            return;
        var maintenant = time.GetUtcNow();
        if (maintenant >= code.Fin)
        {
            (_Code, _ErreurConnexion) = (null, Messages.Error_EntraApp_CodeExpired);
            return;
        }

        if (maintenant < _ProchainEssai)
            return;
        _ProchainEssai = maintenant.AddSeconds(code.Intervalle);
        var reponse = await PosterFormulaireAsync($"{Login}/organizations/oauth2/v2.0/token",
            [new("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), new("client_id", Client()), new("device_code", code.Code)], ct);
        // Another code was asked for meanwhile: this answer is for the previous one.
        if (!ReferenceEquals(_Code, code))
            return;
        if (reponse.Statut == HttpStatusCode.OK && reponse.Corps?["access_token"]?.GetValue<string>() is { Length: > 0 } acces)
        {
            _Graph = new Jeton(acces, maintenant.AddSeconds((reponse.Corps["expires_in"]?.GetValue<int>() ?? 3600) - 60));
            _Code = null;
            logger.LogInformation("Connexion à Entra ID : opérateur connecté à Microsoft");
            return;
        }

        var erreur = RegleConnexionEntra.Texte(reponse.Corps?["error"]);
        if (erreur == "slow_down")
            _ProchainEssai = _ProchainEssai.AddSeconds(5);
        else if (erreur != "authorization_pending")
            (_Code, _ErreurConnexion) = (null, Raison(reponse));
    }

    private async Task<EntraAppStateDto> DtoAsync(EtatConnexionEntra etat, CancellationToken ct)
    {
        var plan = RegleConnexionEntra.Plan(PourPlan(etat), Valide(_Graph), await SecretAuFournisseurAsync(etat, ct));
        var nom = await NomAsync(etat, ct);
        var attendues = RegleConnexionEntra.AdressesRetour(publicAddress.Url);
        return new EntraAppStateDto
        {
            Steps =
            [
                .. plan.Select(e => new ClientDirectoryStepDto
                {
                    Step = e.Etape.ToString(), Status = e.Statut.ToString(), Reason = e.Raison, Rights = e.Statut == StatutEtape.Erreur && etat.ErreurDroits,
                })
            ],
            SignIn = _Code is { } c ? new ClientDirectorySignInDto { UserCode = c.CodeUtilisateur, VerificationUri = c.Adresse, ExpiresAt = c.Fin } : null,
            SignInError = _ErreurConnexion,
            SignedIn = Valide(_Graph),
            Tenant = etat.Domaine ?? etat.TenantId,
            ClientId = etat.ApplicationId,
            ProviderId = etat.FournisseurId,
            RedirectUris = attendues,
            AzureName = etat.NomAzure,
            MissingRedirectUris = RegleConnexionEntra.AdressesManquantes(attendues, etat.AdressesAzure),
            // Addresses of another installation (Lab, prod): already reported by OtherInstallations, never suggested "to remove".
            ExtraRedirectUris = EntraInstallationRules.WithoutInstallations(RegleConnexionEntra.AdressesEnTrop(attendues, etat.AdressesAzure),
                EntraInstallationRules.OtherInstallations(etat.AdressesAzure, publicAddress.Url).ToList()),
            NameToFix = RegleConnexionEntra.NomAChanger(etat.NomAzure, nom),
            ExpectedName = nom,
            AddressProblem = RegleConnexionEntra.Probleme(publicAddress.Url) switch
            {
                ProblemeAdresse.Absente => "missing",
                ProblemeAdresse.HttpsRequis => "https",
                _ => null,
            },
            Ready = RegleConnexionEntra.Pret(RegleConnexionEntra.Plan(PourPlan(etat), jeton: true, await SecretAuFournisseurAsync(etat, ct))),
            Started = etat.Faites.Count > 0 || etat.EnErreur is not null,
            InstallationTag = etat.EtiquetteInstallation,
            SuggestedTag = EntraInstallationRules.Suggest(publicAddress.Url),
            AppTag = EntraInstallationRules.AppTag(etat.EtiquetteInstallation),
            SharedWith = etat.PartageAvec,
            OtherInstallations = EntraInstallationRules.OtherInstallations(etat.AdressesAzure, publicAddress.Url),
            NewApplication = etat.NouvelleApplication,
        };
    }

    private EtatConnexionEntra PourPlan(EtatConnexionEntra etat) =>
        _ARefaire.Count == 0 ? etat : etat with { Faites = [.. etat.Faites.Where(e => !_ARefaire.Contains(e))] };

    /// <summary>First of a list of Microsoft; an answer that is not a list is refused: read as empty, it would make wilco create what already exists.</summary>
    private static JsonNode? Premier(JsonNode? liste) => Liste(liste).FirstOrDefault();

    private static JsonArray Liste(JsonNode? liste) =>
        liste is JsonObject objet && objet["value"] is JsonArray valeurs ? valeurs : throw new ErreurMicrosoft("Microsoft Graph: value absent");

    private string Client() => settings.GetText(PortailSettings.DirectorySignInClient).Trim();

    private bool Valide(Jeton? jeton) => jeton is not null && jeton.Fin > time.GetUtcNow();

    private async Task<JsonNode?> GraphAsync(HttpMethod methode, string chemin, JsonObject? corps, CancellationToken ct)
    {
        if (!Valide(_Graph))
            throw new ErreurMicrosoft(Messages.Error_EntraApp_SignIn);
        var reponse = await EnvoyerAsync(methode, RegleConnexionEntra.Graph + chemin, corps, ct);
        return (int)reponse.Statut is >= 200 and < 300 ? reponse.Corps : throw new ErreurMicrosoft(Raison(reponse), EstRefusDroits(reponse));
    }

    private Task<EntraReponse> EnvoyerAsync(HttpMethod methode, string url, JsonObject? corps, CancellationToken ct) =>
        transport.SendAsync(methode, url, _Graph?.Acces, corps, ct);

    private Task<EntraReponse> PosterFormulaireAsync(string url, KeyValuePair<string, string>[] champs, CancellationToken ct) =>
        transport.PostFormAsync(url, champs, ct);

    private static string? Code(EntraReponse reponse)
    {
        var erreur = reponse.Corps?["error"];
        return erreur is JsonObject o ? RegleConnexionEntra.Texte(o["code"]) : erreur?.GetValueKind() == JsonValueKind.String ? erreur.GetValue<string>() : null;
    }

    private static bool EstRefusDroits(EntraReponse reponse) =>
        reponse.Statut is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized || Code(reponse) is "Authorization_RequestDenied";

    /// <summary>Reason for a refusal: missing rights explained (tenant administrator account), otherwise Microsoft's code and message.</summary>
    private static string Raison(EntraReponse reponse)
    {
        if (EstRefusDroits(reponse))
            return Messages.Error_EntraApp_Rights;
        var erreur = reponse.Corps?["error"];
        var message = erreur is JsonObject o ? RegleConnexionEntra.Texte(o["message"]) : RegleConnexionEntra.Texte(reponse.Corps?["error_description"]);
        // Cut: kept in the state, whose column is bounded.
        var raison = $"HTTP {(int)reponse.Statut} {Code(reponse)}: {message}".Trim();
        return raison.Length <= RaisonMax ? raison : raison[..RaisonMax];
    }

    /// <summary>Access token in memory; never printed.</summary>
    private sealed record Jeton(string Acces, DateTimeOffset Fin)
    {
        public override string ToString() => "Jeton";
    }

    private sealed record CodeAppareil(string Code, string CodeUtilisateur, string Adresse, DateTimeOffset Fin, int Intervalle)
    {
        public override string ToString() => "CodeAppareil";
    }

    private sealed class ErreurMicrosoft(string message, bool droits = false) : Exception(message)
    {
        public bool Droits { get; } = droits;
    }
}

/// <summary>
///     "Disconnect": wilco forgets the connection to Entra ID (provider it created and its encrypted secret removed, state
///     erased); the application stays in Azure. With the accounts: the rights of the people who came through this provider are removed by the
///     Permissions path (audit, safeguard of one's own admin, removal of an admin to be confirmed by another), then those people are forgotten.
/// </summary>
public interface IEntraAppDisconnect
{
    Task<EntraAppDisconnectDto> DisconnectAsync(AppUser user, bool retirerComptes, CancellationToken ct);
}

internal sealed class EntraAppDisconnect(
    IEntraAppStateStore store,
    ISignInMethodStore methods,
    IExternalPeople people,
    IRightsService rights,
    IDbContextFactory<WilcoDbContext> contexts,
    SecretsIntegrations? secrets = null,
    TimeProvider? time = null,
    IAccessResolver? access = null,
    IEntraAppProvisioner? provisioner = null) : IEntraAppDisconnect
{
    public async Task<EntraAppDisconnectDto> DisconnectAsync(AppUser user, bool retirerComptes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(user);
        // A running step ends first: it would write its state back over the erased one.
        using var tour = provisioner is null ? null : await provisioner.HoldAsync(ct);
        var etat = await store.ReadAsync(ct);
        var dto = await methods.GetAsync(ct);
        if (!RegleConnexionEntra.PeutDeconnecter(dto.LocalAccountCount, dto.BreakGlassAccounts.Count))
            throw ApiException.Validation(Messages.Error_EntraApp_DisconnectLockout);
        var fournisseur = dto.Providers.FirstOrDefault(p => p is { Kind: SignInProviderKind.Entra, FromConfiguration: false }
                                                            && (p.Id == etat.FournisseurId || etat.ApplicationId is not null && string.Equals(p.ClientId, etat.ApplicationId, StringComparison.OrdinalIgnoreCase)));
        var comptes = retirerComptes ? RegleConnexionEntra.ComptesARetirer(await people.ListAsync(ct), fournisseur?.Id) : [];
        if (comptes.Contains(user.Id, StringComparer.Ordinal))
            throw ApiException.Validation(Messages.Error_EntraApp_DisconnectSelf);

        var (retires, enAttente) = (0, 0);
        if (comptes.Count > 0)
        {
            await using var db = await contexts.CreateDbContextAsync(ct);
            var affectations = await db.RoleAssignments.AsNoTracking().Where(a => a.PrincipalType == PrincipalType.User && comptes.Contains(a.PrincipalId))
                .Select(a => new { a.Id, a.PrincipalId }).ToListAsync(ct);
            var gardes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var affectation in affectations)
                if ((await rights.RevokeAsync(affectation.Id, user, ct)).Pending)
                    gardes.Add(affectation.PrincipalId);
            var oublies = comptes.Where(c => !gardes.Contains(c)).ToList();
            // Their API keys first: once the person is forgotten, nothing links them to their source any more to revoke them.
            var now = (time ?? TimeProvider.System).GetUtcNow();
            await db.ApiTokens.Where(t => oublies.Contains(t.OwnerId) && t.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
            retires = await db.ExternalPeople.Where(p => oublies.Contains(p.Id)).ExecuteDeleteAsync(ct);
            // Their webhooks (vault), bell choices and read marks do not remain.
            foreach (var oublie in oublies)
                await NotificationDestinations.ForgetAsync(db, secrets, oublie, ct);
            enAttente = gardes.Count;
            // The rights they had from their groups are cached.
            access?.Invalidate();
        }

        if (fournisseur is not null)
            await methods.DeleteProviderAsync(fournisseur.Id, user, ct);
        // The installation label stays (a setting of the installation, not of the connection).
        await store.WriteAsync(new EtatConnexionEntra { EtiquetteInstallation = etat.EtiquetteInstallation }, ct);
        return new EntraAppDisconnectDto { Removed = retires, Pending = enAttente };
    }
}
