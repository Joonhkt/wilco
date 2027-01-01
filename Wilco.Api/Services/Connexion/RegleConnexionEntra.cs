using System.Net;
using System.Text.RegularExpressions;
using Entities.Models;
using System.Text.Json;
using System.Text.Json.Nodes;
using Entities.Localization;
using Entities.Services;
using Wilco.Api.Portail.Annuaire;

namespace Wilco.Api.Services.Connexion;

/// <summary>Steps of "Connect to Entra ID" (team sign-in), in order.</summary>
public enum EtapeConnexionEntra
{
    /// <summary>Operator sign-in with a device code (Microsoft public application, nothing to create in Azure).</summary>
    Connexion,

    /// <summary>Team tenant read (identifier and initial domain).</summary>
    Locataire,

    /// <summary>"wilco" application (a label specific to wilco): redirect addresses, permissions, groups in the token.</summary>
    Application,

    /// <summary>Service principal of the application.</summary>
    Principal,

    /// <summary>Admin consent: openid, profile, email (delegated) and the Graph application permissions.</summary>
    Consentement,

    /// <summary>Application secret stored encrypted in the Entra ID provider, which is filled in (tenant, application).</summary>
    Secret,

    /// <summary>Test of the provider (that of "Add a provider").</summary>
    Test,
}

/// <summary>Status of a step for the screen.</summary>
public sealed record EtatEtapeEntra(EtapeConnexionEntra Etape, StatutEtape Statut, string? Raison);

/// <summary>
///     What wilco keeps of "Connect to Entra ID" (row "systeme.connexion.entra.etat"): created identifiers, steps done, last
///     error; never a secret or a token. Replaying a step first checks it (idempotent).
/// </summary>
public sealed record EtatConnexionEntra
{
    public string? TenantId { get; init; }
    public string? Domaine { get; init; }
    public string? ApplicationObjet { get; init; }
    public string? ApplicationId { get; init; }
    public string? PrincipalId { get; init; }
    public string? PrincipalGraph { get; init; }
    public string? SecretCle { get; init; }
    public DateTimeOffset? SecretFin { get; init; }
    public string? FournisseurId { get; init; }
    public bool ErreurDroits { get; init; }
    public IReadOnlyList<EtapeConnexionEntra> Faites { get; init; } = [];
    public EtapeConnexionEntra? EnErreur { get; init; }
    public string? Raison { get; init; }

    /// <summary>Application name read at Microsoft ("displayName") at the last read; null: never read.</summary>
    public string? NomAzure { get; init; }

    /// <summary>Redirect addresses read at Microsoft ("web.redirectUris") at the last read; null: never read.</summary>
    public IReadOnlyList<string>? AdressesAzure { get; init; }

    /// <summary>Installation label (optional): the Azure application carries "WilcoTeamSignIn-&lt;label&gt;".</summary>
    public string? EtiquetteInstallation { get; init; }

    /// <summary>Other installations for which "Share" was chosen for this application (roots): no more question for them.</summary>
    public IReadOnlyList<string> PartageAccepte { get; init; } = [];

    /// <summary>Pending question: the application is already used by these installations (roots); nothing is written before the answer.</summary>
    public IReadOnlyList<string> PartageAvec { get; init; } = [];

    /// <summary>The previous application (different label) left as is: this one was found or created for this installation.</summary>
    public bool NouvelleApplication { get; init; }

    public EtatConnexionEntra Faite(EtapeConnexionEntra etape) => this with
    {
        Faites = [.. Faites.Where(e => e != etape), etape],
        EnErreur = EnErreur == etape ? null : EnErreur,
        Raison = EnErreur == etape ? null : Raison,
        ErreurDroits = EnErreur != etape && ErreurDroits,
    };

    public EtatConnexionEntra Echec(EtapeConnexionEntra etape, string raison, bool droits = false) =>
        this with { EnErreur = etape, Raison = raison, ErreurDroits = droits };

    /// <summary>Application found missing at Microsoft (deleted by hand): everything that depends on it must be redone.</summary>
    public EtatConnexionEntra SansApplication() => this with
    {
        ApplicationObjet = null, ApplicationId = null, PrincipalId = null, SecretCle = null, SecretFin = null, AdressesAzure = null, NomAzure = null,
        PartageAccepte = [], PartageAvec = [],
        Faites = [.. Faites.Where(e => e is EtapeConnexionEntra.Connexion or EtapeConnexionEntra.Locataire)],
    };
}

/// <summary>Pure rules of "Connect to Entra ID": step plan, redirect addresses, bodies of the Graph calls.</summary>
public static partial class RegleConnexionEntra
{
    public const string Graph = "https://graph.microsoft.com/v1.0";
    public const string IdGraph = "00000003-0000-0000-c000-000000000000";

    /// <summary>Label set on the created application: that is how wilco finds it again (never by its name, which may change).</summary>
    public const string Etiquette = EntraInstallationRules.CommonTag;

    /// <summary>Delegated scopes granted for everyone (admin consent): the OpenID sign-in itself.</summary>
    public const string PorteesDeleguees = "openid profile email";

    /// <summary>
    ///     Application name in Azure: "wilco:" then the name given to the configuration (name of the Entra ID provider, unless it is the
    ///     default one), otherwise the configured application name (brand): "wilco: Authentification wilco".
    /// </summary>
    public static string NomApplication(string? nomConfigure)
    {
        var nom = string.IsNullOrWhiteSpace(nomConfigure) || nomConfigure.Trim() == SignInRules.DefaultButtonName(SignInProviderKind.Entra)
            ? AppIdentity.Name : nomConfigure.Trim();
        return AppIdentity.DefaultName.ToLowerInvariant() + ": " + nom;
    }

    // Fixed identifiers of the Microsoft Graph delegated scopes openid, profile and email.
    private static readonly string[] _PorteesOpenId =
        ["37f7f235-527c-4136-accd-4a02d197296e", "14dad69e-099b-42c9-810b-d002981feec1", "64a6cdd6-aab1-4aaf-94b8-3cc8405e90d0"];

    /// <summary>
    ///     Status of each step from the kept state, the token in memory and the provider: the sign-in is only "to do" if a step
    ///     that needs Microsoft remains; a secret missing from the provider becomes "to do" again (it will be recreated, the old one removed).
    /// </summary>
    public static IReadOnlyList<EtatEtapeEntra> Plan(EtatConnexionEntra etat, bool jeton, bool secretAuFournisseur)
    {
        ArgumentNullException.ThrowIfNull(etat);
        bool Faite(EtapeConnexionEntra e) => etat.Faites.Contains(e) && (e != EtapeConnexionEntra.Secret || secretAuFournisseur);
        var resteMicrosoft = Enum.GetValues<EtapeConnexionEntra>().Any(e => e is not (EtapeConnexionEntra.Connexion or EtapeConnexionEntra.Test) && !Faite(e));
        var liste = new List<EtatEtapeEntra>();
        foreach (var etape in Enum.GetValues<EtapeConnexionEntra>())
        {
            var statut = etape switch
            {
                EtapeConnexionEntra.Connexion => jeton || !resteMicrosoft ? StatutEtape.Faite : StatutEtape.AFaire,
                _ when Faite(etape) => StatutEtape.Faite,
                _ => StatutEtape.AFaire,
            };
            if (statut != StatutEtape.Faite && etat.EnErreur == etape)
                statut = StatutEtape.Erreur;
            liste.Add(new EtatEtapeEntra(etape, statut, statut == StatutEtape.Erreur ? etat.Raison : null));
        }

        return liste;
    }

    /// <summary>First step not done (null: everything is done).</summary>
    public static EtapeConnexionEntra? Prochaine(IReadOnlyList<EtatEtapeEntra> plan) => plan.FirstOrDefault(e => e.Statut != StatutEtape.Faite)?.Etape;

    public static bool Pret(IReadOnlyList<EtatEtapeEntra> plan) => plan.All(e => e.Statut == StatutEtape.Faite);

    /// <summary>
    ///     Redirect addresses in English, from the public address of wilco: that of the providers (<see cref="SignInRules.ReturnPath" />),
    ///     then /signin-oidc and /signout-callback-oidc (server Entra mode). The old one (<see cref="SignInRules.LegacyReturnPath" />) is
    ///     kept for one version if the application already has it (<paramref name="inscrites" />: addresses read at Microsoft), never added.
    ///     Empty without a valid public address.
    /// </summary>
    public static IReadOnlyList<string> AdressesRetour(string? adressePublique, IReadOnlyList<string>? inscrites = null)
    {
        if (!Uri.TryCreate(adressePublique?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return [];
        var racine = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        List<string> adresses = [racine + SignInRules.ReturnPath, racine + "/signin-oidc", racine + "/signout-callback-oidc"];
        var ancienne = racine + SignInRules.LegacyReturnPath;
        if (inscrites?.Contains(ancienne, StringComparer.OrdinalIgnoreCase) == true)
            adresses.Add(ancienne);
        return adresses;
    }

    /// <summary>
    ///     Redirect addresses to write on the application: those already registered, all kept in their order (another installation of
    ///     wilco, test or production, may share the application; an address added by hand stays), then the expected ones that are missing.
    ///     wilco never removes one; running again changes nothing if everything is there.
    /// </summary>
    public static IReadOnlyList<string> AdressesFusionnees(IReadOnlyList<string>? inscrites, IReadOnlyList<string> attendues)
    {
        ArgumentNullException.ThrowIfNull(attendues);
        var liste = new List<string>();
        foreach (var adresse in (inscrites ?? []).Concat(attendues))
            if (!string.IsNullOrWhiteSpace(adresse) && !liste.Contains(adresse, StringComparer.OrdinalIgnoreCase))
                liste.Add(adresse);
        return liste;
    }

    /// <summary>Redirect addresses already registered on the application ("web.redirectUris" read at Microsoft).</summary>
    public static IReadOnlyList<string> AdressesInscrites(JsonNode? application) =>
        [.. (application?["web"]?["redirectUris"] as JsonArray ?? []).Select(a => a?.GetValueKind() == JsonValueKind.String ? a.GetValue<string>() : null).OfType<string>()];

    /// <summary>Problem with the public address that prevents creating the application (null: it is fine).</summary>
    public static ProblemeAdresse? Probleme(string? adressePublique)
    {
        var adresses = AdressesRetour(adressePublique);
        if (adresses.Count == 0)
            return ProblemeAdresse.Absente;
        return SignInRules.RedirectNeedsHttps(adresses[0]) ? ProblemeAdresse.HttpsRequis : null;
    }

    /// <summary>Identifiers of the wanted Graph application roles (<see cref="SignInRules.GraphPermissions" />), read in its appRoles.</summary>
    public static IReadOnlyList<string> RolesGraph(JsonNode? principalGraph, IReadOnlyList<string> voulues)
    {
        ArgumentNullException.ThrowIfNull(voulues);
        var roles = (principalGraph?["appRoles"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        return
        [
            .. voulues.Select(v => roles.FirstOrDefault(r => string.Equals(Texte(r["value"]), v, StringComparison.Ordinal)) is { } role ? Texte(role["id"]) : null)
                .OfType<string>()
        ];
    }

    /// <summary>Roles not yet granted to the principal (read in its appRoleAssignments on Graph).</summary>
    public static IReadOnlyList<string> RolesManquants(IReadOnlyList<string> voulus, JsonNode? attributions, string principalGraph)
    {
        ArgumentNullException.ThrowIfNull(voulus);
        var accordes = (attributions?["value"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(a => string.Equals(Texte(a["resourceId"]), principalGraph, StringComparison.OrdinalIgnoreCase))
            .Select(a => Texte(a["appRoleId"])).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. voulus.Where(v => !accordes.Contains(v))];
    }

    /// <summary>Creation of the application: name, wilco label (common one, or that of the installation), single tenant.</summary>
    public static JsonObject CorpsCreation(string nom, string etiquette = Etiquette) => new()
    {
        ["displayName"] = nom, ["tags"] = new JsonArray(etiquette), ["signInAudience"] = "AzureADMyOrg",
    };

    /// <summary>Application labels read at Microsoft ("tags"); null: not read.</summary>
    public static IReadOnlyList<string>? Etiquettes(JsonNode? application) =>
        application?["tags"] is JsonArray tags ? [.. tags.Select(t => t?.GetValueKind() == JsonValueKind.String ? t.GetValue<string>() : null).OfType<string>()] : null;

    /// <summary>
    ///     Application settings, always reapplied: redirect addresses (already merged with the registered ones, <see cref="AdressesFusionnees" />), no implicit token, security groups in the token
    ///     ("groups"), openid, profile, email scopes and the Graph application permissions.
    /// </summary>
    public static JsonObject CorpsApplication(IReadOnlyList<string> adresses, IReadOnlyList<string> rolesGraph, string nom)
    {
        ArgumentNullException.ThrowIfNull(adresses);
        ArgumentNullException.ThrowIfNull(rolesGraph);
        var acces = new JsonArray();
        foreach (var portee in _PorteesOpenId)
            acces.Add(new JsonObject { ["id"] = portee, ["type"] = "Scope" });
        foreach (var role in rolesGraph)
            acces.Add(new JsonObject { ["id"] = role, ["type"] = "Role" });
        return new JsonObject
        {
            ["displayName"] = nom,
            ["web"] = new JsonObject
            {
                ["redirectUris"] = new JsonArray([.. adresses.Select(a => (JsonNode?)JsonValue.Create(a))]),
                ["implicitGrantSettings"] = new JsonObject { ["enableIdTokenIssuance"] = false, ["enableAccessTokenIssuance"] = false },
            },
            ["groupMembershipClaims"] = "SecurityGroup",
            ["optionalClaims"] = new JsonObject { ["idToken"] = new JsonArray(new JsonObject { ["name"] = "groups", ["essential"] = false }) },
            ["requiredResourceAccess"] = new JsonArray(new JsonObject { ["resourceAppId"] = IdGraph, ["resourceAccess"] = acces }),
        };
    }

    /// <summary>Body of a new application secret: the same as that of the client directory.</summary>
    public static JsonObject CorpsSecret(DateTimeOffset maintenant, int jours) => RegleAnnuaire.CorpsSecret(maintenant, jours);

    /// <summary>Expected addresses not registered at Microsoft (empty: never read or all there).</summary>
    public static IReadOnlyList<string> AdressesManquantes(IReadOnlyList<string> attendues, IReadOnlyList<string>? inscrites)
    {
        ArgumentNullException.ThrowIfNull(attendues);
        return inscrites is null ? [] : [.. attendues.Where(a => !inscrites.Contains(a, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>Addresses registered at Microsoft that wilco does not know: to be reported, never removed automatically (empty: never read or none extra).</summary>
    public static IReadOnlyList<string> AdressesEnTrop(IReadOnlyList<string> attendues, IReadOnlyList<string>? inscrites)
    {
        ArgumentNullException.ThrowIfNull(attendues);
        return inscrites is null ? [] : [.. inscrites.Where(a => !string.IsNullOrWhiteSpace(a) && !attendues.Contains(a, StringComparer.OrdinalIgnoreCase))];
    }

    /// <summary>Name read in Azure when it differs from that of the application (null: same or never read).</summary>
    public static string? NomAChanger(string? nomAzure, string attendu) =>
        string.IsNullOrWhiteSpace(nomAzure) || string.Equals(nomAzure.Trim(), attendu, StringComparison.Ordinal) ? null : nomAzure.Trim();

    /// <summary>
    ///     Redirect address sent to the provider: with a public address, on its host (the one registered at Microsoft), request path
    ///     kept; request coming from another host: the browser is first redirected to the public address (<c>Relancer</c>), so that
    ///     the state cookies live on the right host, unless it has already been redirected there (never a loop). Without a public address: the request.
    /// </summary>
    public static (string? Relancer, string? Adresse) RetourEnvoye(string? demande, string? adressePublique, bool dejaRenvoye = false)
    {
        if (!Uri.TryCreate(adressePublique?.Trim(), UriKind.Absolute, out var publique) || publique.Scheme is not ("http" or "https") || publique.Host.Length == 0
            || !Uri.TryCreate(demande, UriKind.Absolute, out var recue))
            return (null, demande);
        var racine = publique.GetLeftPart(UriPartial.Authority);
        if (!PublicAddressRules.SameHost(demande, racine) && !dejaRenvoye)
            return (racine, null);
        return (null, racine + recue.PathAndQuery);
    }

    /// <summary>Address of the "Test" probe: the authorization page, without a session (prompt=none), response as a form (no redirect).</summary>
    public static string AdresseSonde(string pageAutorisation, string clientId, string retour)
    {
        ArgumentNullException.ThrowIfNull(pageAutorisation);
        var separateur = pageAutorisation.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return pageAutorisation + separateur + string.Join('&', new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["redirect_uri"] = retour, ["response_type"] = "code", ["scope"] = "openid", ["response_mode"] = "form_post",
            ["prompt"] = "none", ["state"] = "probe",
        }.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));
    }

    /// <summary>
    ///     Probe response: redirect (302 whose destination, or form whose action, starts with the expected address) = registered;
    ///     AADSTS50011 = not registered; AADSTS50058 kept at Microsoft (no session, and no redirect to the address: Microsoft only
    ///     returns an error to a registered address) = not registered; otherwise unknown (application still
    ///     unknown, page changed).
    /// </summary>
    public static SondeRetour LireSonde(HttpStatusCode statut, string? destination, string? page, string attendue)
    {
        ArgumentNullException.ThrowIfNull(attendue);
        bool Commence(string? adresse) => adresse is not null && WebUtility.HtmlDecode(adresse).Trim().StartsWith(attendue, StringComparison.OrdinalIgnoreCase);
        if ((int)statut is >= 300 and < 400 && Commence(destination))
            return SondeRetour.Inscrite;
        if (page?.Contains("AADSTS50011", StringComparison.Ordinal) == true)
            return SondeRetour.NonInscrite;
        if (page is not null && ActionFormulaire().Matches(page).Any(m => Commence(m.Groups[1].Value)))
            return SondeRetour.Inscrite;
        // "No session" error displayed at Microsoft instead of being returned to the address: it is not registered there.
        return page?.Contains("AADSTS50058", StringComparison.Ordinal) == true ? SondeRetour.NonInscrite : SondeRetour.Inconnue;
    }

    // Microsoft codes for a secret or an application just created, not yet known to all its servers.
    private static readonly string[] _CodesPropagation = ["AADSTS7000215", "AADSTS700016"];

    private static readonly int[] _AttentesPropagation = [5, 10, 15, 15, 15];

    /// <summary>
    ///     Wait before a new attempt of the test (null: do not retry): only on a Microsoft propagation refusal (secret or
    ///     application just created), 60 s in total at most.
    /// </summary>
    public static TimeSpan? AttenteAvantNouvelEssai(int essaisFaits, SignInTestResultDto resultat)
    {
        ArgumentNullException.ThrowIfNull(resultat);
        if (resultat.Ok || essaisFaits < 1 || essaisFaits > _AttentesPropagation.Length
            || !resultat.Checks.Any(c => !c.Ok && _CodesPropagation.Any(code => c.Detail.Contains(code, StringComparison.Ordinal))))
            return null;
        return TimeSpan.FromSeconds(_AttentesPropagation[essaisFaits - 1]);
    }

    /// <summary>"Disconnect" leaves a way to get in as admin: a local account or an emergency account.</summary>
    public static bool PeutDeconnecter(int comptesLocaux, int comptesSecours) => comptesLocaux + comptesSecours > 0;

    /// <summary>Accounts that came through this provider (never a local or emergency account: those are not external people).</summary>
    public static IReadOnlyList<string> ComptesARetirer(IEnumerable<ExternalPersonDto> personnes, string? fournisseurId) =>
        fournisseurId is null ? [] : [.. personnes.Where(p => string.Equals(p.Source, fournisseurId, StringComparison.Ordinal)).Select(p => p.Id)];

    [GeneratedRegex("<form[^>]*\\baction=\"([^\"]*)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ActionFormulaire();

    /// <summary>Provider tenant: the initial domain (*.onmicrosoft.com, never renamed), otherwise the identifier.</summary>
    public static (string? Id, string? Domaine) Locataire(JsonNode? organisations)
    {
        var org = (organisations?["value"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault();
        var domaines = (org?["verifiedDomains"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var initial = domaines.FirstOrDefault(d => Vrai(d["isInitial"])) ?? domaines.FirstOrDefault(d => Vrai(d["isDefault"]));
        return (Texte(org?["id"]), Texte(initial?["name"]));
    }

    /// <summary>Text of an answer of Microsoft; null if it is absent or of another type.</summary>
    internal static string? Texte(JsonNode? noeud) => noeud?.GetValueKind() == JsonValueKind.String ? noeud.GetValue<string>() : null;

    private static bool Vrai(JsonNode? noeud) => noeud?.GetValueKind() == JsonValueKind.True;
}

/// <summary>wilco public address unusable for Entra ID.</summary>
public enum ProblemeAdresse
{
    Absente,
    HttpsRequis,
}

/// <summary>Redirect address seen by the "Test" probe.</summary>
public enum SondeRetour
{
    Inconnue,
    Inscrite,
    NonInscrite,
}
