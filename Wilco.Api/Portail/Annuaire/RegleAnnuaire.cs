using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Entities.Localization;
using Entities.Models;
using Wilco.Contrats;

namespace Wilco.Api.Portail.Annuaire;

/// <summary>Steps of the creation of the client directory, in order.</summary>
public enum EtapeAnnuaire
{
    /// <summary>Operator sign-in to Azure (device code, Microsoft public application).</summary>
    Connexion,

    /// <summary>Entra External ID tenant (ARM ciamDirectories) created and ready.</summary>
    Locataire,

    /// <summary>Microsoft Graph token obtained in the new tenant.</summary>
    ConnexionLocataire,

    /// <summary>One-time code by e-mail allowed for clients.</summary>
    Courriel,

    /// <summary>"Wilco Portail" application (web, /signin-oidc and /signout-callback-oidc returns, a single tenant).</summary>
    Application,

    /// <summary>Security groups in the identity token (client and partner access).</summary>
    Groupes,

    /// <summary>Service principal and admin consent (openid, profile, email).</summary>
    Principal,

    /// <summary>Application secret, stored in the vault, never shown.</summary>
    Secret,

    /// <summary>Sign-up and sign-in user flow (e-mail + code), linked to the application.</summary>
    Parcours,
}

public enum StatutEtape
{
    AFaire,
    EnCours,
    Faite,
    Erreur,
}

/// <summary>Status of a step for the screen: readable reason in case of error.</summary>
public sealed record EtatEtape(EtapeAnnuaire Etape, StatutEtape Statut, string? Raison);

/// <summary>
///     What wilco keeps of the directory ("systeme.portail.annuaire.etat" row, without any secret or token): created identifiers,
///     completed steps, last error. Replaying a step checks it first (idempotent).
/// </summary>
public sealed record EtatAnnuaire
{
    public string? TenantId { get; init; }
    public string? Domaine { get; init; }
    public string? ApplicationObjet { get; init; }
    public string? ApplicationId { get; init; }
    public string? PrincipalId { get; init; }
    public string? ParcoursId { get; init; }
    public string? SecretCle { get; init; }
    public DateTimeOffset? SecretFin { get; init; }
    public bool LocataireEnCours { get; init; }

    /// <summary>Directory name refused by Microsoft (already taken) at the last creation of the tenant.</summary>
    public bool NomPris { get; init; }

    /// <summary>Last error due to the Microsoft account (missing rights): the screen offers "Other account".</summary>
    public bool ErreurDroits { get; init; }

    /// <summary>Previous secret kept valid after a renewal, removed at <see cref="AncienRetrait" /> (without interruption).</summary>
    public string? AncienneCle { get; init; }

    public DateTimeOffset? AncienRetrait { get; init; }

    public IReadOnlyList<EtapeAnnuaire> Faites { get; init; } = [];
    public EtapeAnnuaire? EnErreur { get; init; }
    public string? Raison { get; init; }

    public EtatAnnuaire Faite(EtapeAnnuaire etape) => this with
    {
        Faites = [.. Faites.Where(e => e != etape), etape], EnErreur = EnErreur == etape ? null : EnErreur, Raison = EnErreur == etape ? null : Raison,
        NomPris = etape != EtapeAnnuaire.Locataire && NomPris, ErreurDroits = EnErreur != etape && ErreurDroits,
    };

    public EtatAnnuaire Echec(EtapeAnnuaire etape, string raison, bool droits = false, bool nomPris = false) =>
        this with { EnErreur = etape, Raison = raison, ErreurDroits = droits, NomPris = nomPris };
}

/// <summary>Settings read from the catalog to create the directory.</summary>
public sealed record ReglagesAnnuaire(string Abonnement, string Groupe, string Nom, string Region, string Pays, string Hote, int SecretJours, string ClientConnexion);

/// <summary>Pure rules of the client directory: plan of the steps, checks of the settings, bodies of the ARM and Graph calls.</summary>
public static partial class RegleAnnuaire
{
    /// <summary>Version of the ARM API of External ID tenants (Microsoft.AzureActiveDirectory/ciamDirectories resource).</summary>
    public const string VersionApiCiam = "2023-05-17-preview";

    /// <summary>Name of the created application ("Wilco Portail" under the default name); then found again by its kept identifier.</summary>
    public static string NomApplication => AppIdentity.Name + " Portail";

    public static string NomParcours => NomApplication + " - sign up and sign in";
    public const string Arm = "https://management.azure.com";
    public const string Graph = "https://graph.microsoft.com/v1.0";
    public const string IdGraph = "00000003-0000-0000-c000-000000000000";

    // Steps done by Microsoft Graph in the new tenant (they require the tenant's token).
    private static readonly EtapeAnnuaire[] _EtapesGraph =
        [EtapeAnnuaire.Courriel, EtapeAnnuaire.Application, EtapeAnnuaire.Groupes, EtapeAnnuaire.Principal, EtapeAnnuaire.Secret, EtapeAnnuaire.Parcours];

    /// <summary>
    ///     Status of each step, according to the kept state, the tokens in memory and the vault. A sign-in is only "to do" if a step
    ///     that depends on it remains to be done; a secret missing from the vault becomes "to do" again (it will be recreated, the old one removed).
    /// </summary>
    public static IReadOnlyList<EtatEtape> Plan(EtatAnnuaire etat, bool jetonArm, bool jetonGraph, bool secretAuCoffre)
    {
        bool Faite(EtapeAnnuaire e) => etat.Faites.Contains(e) && (e != EtapeAnnuaire.Secret || secretAuCoffre);
        var locataireFait = Faite(EtapeAnnuaire.Locataire) && etat.TenantId is not null;
        var grapheFait = _EtapesGraph.All(Faite);
        var liste = new List<EtatEtape>();
        foreach (var etape in Enum.GetValues<EtapeAnnuaire>())
        {
            var statut = etape switch
            {
                EtapeAnnuaire.Connexion => jetonArm || locataireFait ? StatutEtape.Faite : StatutEtape.AFaire,
                EtapeAnnuaire.Locataire when locataireFait => StatutEtape.Faite,
                EtapeAnnuaire.Locataire when etat.LocataireEnCours => StatutEtape.EnCours,
                EtapeAnnuaire.ConnexionLocataire => jetonGraph || grapheFait ? StatutEtape.Faite : StatutEtape.AFaire,
                _ when Faite(etape) => StatutEtape.Faite,
                _ => StatutEtape.AFaire,
            };
            if (statut != StatutEtape.Faite && etat.EnErreur == etape)
                statut = StatutEtape.Erreur;
            liste.Add(new EtatEtape(etape, statut, statut == StatutEtape.Erreur ? etat.Raison : null));
        }

        return liste;
    }

    /// <summary>
    ///     Reason for a failure that the plan does not show: an already completed step (the secret of a renewal) that fails stays "done" in
    ///     the plan, so the failure must be reported otherwise; null if the plan already shows it or if there is no failure.
    /// </summary>
    public static string? EchecHorsPlan(EtatAnnuaire etat, IReadOnlyList<EtatEtape> plan) =>
        etat.EnErreur is { } etape && plan.Any(e => e.Etape == etape && e.Statut != StatutEtape.Erreur) ? etat.Raison : null;

    /// <summary>First step not done (null: everything is done).</summary>
    public static EtapeAnnuaire? Prochaine(IReadOnlyList<EtatEtape> plan) => plan.FirstOrDefault(e => e.Statut != StatutEtape.Faite)?.Etape;

    /// <summary>Directory ready to push to the portal: all steps done.</summary>
    public static bool Pret(IReadOnlyList<EtatEtape> plan) => plan.All(e => e.Statut == StatutEtape.Faite);

    /// <summary>Missing or malformed settings (catalog keys), empty if everything is fine.</summary>
    public static IReadOnlyList<string> Manquants(ReglagesAnnuaire r)
    {
        var manquants = new List<string>();
        if (!Guid.TryParse(r.Abonnement, out _))
            manquants.Add("securite.portail.annuaire.abonnement");
        if (!GroupeRessources().IsMatch(r.Groupe))
            manquants.Add("securite.portail.annuaire.groupe");
        if (!NomLocataire().IsMatch(r.Nom))
            manquants.Add("securite.portail.annuaire.nom");
        if (!Pays().IsMatch(r.Pays))
            manquants.Add("securite.portail.annuaire.pays");
        if (Uri.CheckHostName(r.Hote) != UriHostNameType.Dns || !r.Hote.Contains('.', StringComparison.Ordinal))
            manquants.Add("securite.portail.annuaire.hote");
        if (!Guid.TryParse(r.ClientConnexion, out _))
            manquants.Add("securite.portail.annuaire.client-connexion");
        return manquants;
    }

    /// <summary>OpenID authority of the portal: https://&lt;nom&gt;.ciamlogin.com/&lt;id du locataire&gt;/v2.0.</summary>
    public static string Autorite(string nom, string tenantId) => $"https://{nom}.ciamlogin.com/{tenantId}/v2.0";

    public static string UrlLocataire(ReglagesAnnuaire r) =>
        $"{Arm}/subscriptions/{r.Abonnement}/resourceGroups/{Uri.EscapeDataString(r.Groupe)}/providers/Microsoft.AzureActiveDirectory/ciamDirectories/{r.Nom}?api-version={VersionApiCiam}";

    /// <summary>Resource group of the directory (created by wilco if missing, rg-wilco-clients by default).</summary>
    public static string UrlGroupe(ReglagesAnnuaire r) =>
        $"{Arm}/subscriptions/{r.Abonnement}/resourcegroups/{Uri.EscapeDataString(r.Groupe)}?api-version=2021-04-01";

    /// <summary>Subscriptions visible to the signed-in account (ARM).</summary>
    public const string UrlAbonnements = Arm + "/subscriptions?api-version=2020-01-01";

    /// <summary>
    ///     Azure region of the resource group, based on the directory's data location ("Europe" is not an ARM region): the
    ///     group only carries the directory's resource, its data stays where the directory says.
    /// </summary>
    public static string RegionGroupe(string emplacement) => emplacement switch
    {
        "United States" => "eastus", "Asia Pacific" => "southeastasia", "Australia" => "australiaeast", _ => "westeurope",
    };

    public static JsonObject CorpsGroupe(ReglagesAnnuaire r) => new() { ["location"] = RegionGroupe(r.Region) };

    /// <summary>Active subscriptions (Enabled, Warned) read from the ARM response, sorted by name; a disabled subscription is of no use.</summary>
    public static IReadOnlyList<ClientDirectorySubscriptionDto> LireAbonnements(JsonNode? corps) =>
    [
        .. (corps?["value"]?.AsArray() ?? [])
            .Where(a => a?["subscriptionId"]?.GetValue<string>() is { Length: > 0 } && a["state"]?.GetValue<string>() is null or "Enabled" or "Warned")
            .Select(a => new ClientDirectorySubscriptionDto
            {
                Id = a!["subscriptionId"]!.GetValue<string>(), Name = a["displayName"]?.GetValue<string>() ?? a["subscriptionId"]!.GetValue<string>(),
            })
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
    ];

    /// <summary>
    ///     Resource group present, created if missing (read first: a PUT on an existing group of another region would be refused).
    ///     Returns true if it was created; a response other than 200/404 on the read, or a refusal on creation, throws Microsoft's error.
    /// </summary>
    public static async Task<bool> AssurerGroupeAsync(ReglagesAnnuaire r, Func<HttpMethod, string, JsonObject?, Task<(int Statut, JsonNode? Corps)>> envoyer)
    {
        ArgumentNullException.ThrowIfNull(envoyer);
        var lu = await envoyer(HttpMethod.Get, UrlGroupe(r), null);
        if (lu.Statut is >= 200 and < 300)
            return false;
        if (lu.Statut != 404)
            throw new InvalidOperationException($"HTTP {lu.Statut}");
        var cree = await envoyer(HttpMethod.Put, UrlGroupe(r), CorpsGroupe(r));
        return cree.Statut is >= 200 and < 300 ? true : throw new InvalidOperationException($"HTTP {cree.Statut}");
    }

    /// <summary>Microsoft's refusal for an already taken directory name (conflict or name availability code).</summary>
    public static bool EstNomPris(int statut, string? code) =>
        statut == 409 || (code is not null && (code.Contains("NameNotAvailable", StringComparison.OrdinalIgnoreCase)
                                               || code.Contains("AlreadyExist", StringComparison.OrdinalIgnoreCase)
                                               || code.Contains("DomainName", StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    ///     Removal of a key refused because it no longer exists on the directory side (404, or 400 "No password credential"): nothing to remove; any
    ///     other refusal (rights, outage) leaves the key to be removed.
    /// </summary>
    public static bool CleAbsente(int statut, string? corps) =>
        statut == 404 || statut == 400 && (corps ?? "").Contains("No password credential", StringComparison.OrdinalIgnoreCase);

    /// <summary>Old secret to remove now: kept until its removal time (renewal without interruption).</summary>
    public static bool AncienARetirer(EtatAnnuaire etat, DateTimeOffset maintenant) =>
        etat.AncienneCle is not null && etat.AncienRetrait is { } retrait && retrait <= maintenant;

    public static string UrlFournisseur(ReglagesAnnuaire r) =>
        $"{Arm}/subscriptions/{r.Abonnement}/providers/Microsoft.AzureActiveDirectory/register?api-version=2021-04-01";

    public static JsonObject CorpsLocataire(ReglagesAnnuaire r) => new()
    {
        ["location"] = r.Region,
        ["sku"] = new JsonObject { ["name"] = "Standard", ["tier"] = "A0" },
        ["properties"] = new JsonObject
        {
            ["createTenantProperties"] = new JsonObject { ["displayName"] = AppIdentity.Name + " clients " + r.Nom, ["countryCode"] = r.Pays.ToUpperInvariant() },
        },
    };

    /// <summary>
    ///     Web application of the portal: English returns added to those already registered (<paramref name="inscrites" />, never removed), a single
    ///     tenant, no implicit token (the code is enough, with PKCE).
    /// </summary>
    public static JsonObject CorpsApplication(string hote, IReadOnlyList<string>? inscrites = null) => new()
    {
        ["signInAudience"] = "AzureADMyOrg",
        ["web"] = new JsonObject
        {
            ["redirectUris"] = new JsonArray([.. Wilco.Api.Services.Connexion.RegleConnexionEntra.AdressesFusionnees(inscrites,
                [$"https://{hote}/signin-oidc", $"https://{hote}/signout-callback-oidc"]).Select(a => (JsonNode?)JsonValue.Create(a))]),
            ["implicitGrantSettings"] = new JsonObject { ["enableIdTokenIssuance"] = false, ["enableAccessTokenIssuance"] = false },
        },
        ["requiredResourceAccess"] = new JsonArray(new JsonObject
        {
            ["resourceAppId"] = IdGraph,
            ["resourceAccess"] = new JsonArray(
                Portee("37f7f235-527c-4136-accd-4a02d197296e"), Portee("14dad69e-099b-42c9-810b-d002981feec1"), Portee("64a6cdd6-aab1-4aaf-94b8-3cc8405e90d0")),
        }),
    };

    /// <summary>Security groups of the person (identifiers) in the identity token.</summary>
    public static JsonObject CorpsGroupes() => new()
    {
        ["groupMembershipClaims"] = "SecurityGroup",
        ["optionalClaims"] = new JsonObject { ["idToken"] = new JsonArray(new JsonObject { ["name"] = "groups", ["essential"] = false }) },
    };

    public static JsonObject CorpsCourriel() => new()
    {
        ["@odata.type"] = "#microsoft.graph.emailAuthenticationMethodConfiguration",
        ["state"] = "enabled",
        ["allowExternalIdToUseEmailOtp"] = "enabled",
    };

    public static JsonObject CorpsSecret(DateTimeOffset maintenant, int jours) => new()
    {
        ["passwordCredential"] = new JsonObject
        {
            ["displayName"] = AppIdentity.Name + " " + maintenant.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["endDateTime"] = maintenant.AddDays(jours).ToString("o", CultureInfo.InvariantCulture),
        },
    };

    /// <summary>"Sign-up and sign-in" user flow: e-mail and one-time code, display name asked at sign-up.</summary>
    public static JsonObject CorpsParcours() => new()
    {
        ["@odata.type"] = "#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow",
        ["displayName"] = NomParcours,
        ["onInteractiveAuthFlowStart"] = new JsonObject
        {
            ["@odata.type"] = "#microsoft.graph.onInteractiveAuthFlowStartExternalUsersSelfServiceSignUp", ["isSignUpAllowed"] = true,
        },
        ["onAuthenticationMethodLoadStart"] = new JsonObject
        {
            ["@odata.type"] = "#microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp",
            ["identityProviders"] = new JsonArray(new JsonObject { ["id"] = "EmailOtpSignup-OAUTH" }),
        },
        ["onAttributeCollection"] = new JsonObject
        {
            ["@odata.type"] = "#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",
            ["attributes"] = new JsonArray(new JsonObject { ["id"] = "email" }, new JsonObject { ["id"] = "displayName" }),
            ["attributeCollectionPage"] = new JsonObject
            {
                ["views"] = new JsonArray(new JsonObject
                {
                    ["inputs"] = new JsonArray(
                        Champ("email", "Email Address", "email", false, true),
                        Champ("displayName", "Display Name", "text", true, false)),
                }),
            },
        },
    };

    /// <summary>
    ///     Group access, from the "securite.portail.annuaire.acces" setting: "groupe=client:rôle[:partenaire]" per line or separated by
    ///     ";"; a malformed line is ignored (never a guessed access).
    /// </summary>
    public static IReadOnlyList<AccesAnnuaire> LireAcces(string? texte)
    {
        var acces = new List<AccesAnnuaire>();
        foreach (var ligne in (texte ?? "").Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var (groupe, reste) = ligne.Split('=', 2, StringSplitOptions.TrimEntries) is [var g, var r] ? (g, r) : ("", "");
            var parties = reste.Split(':', StringSplitOptions.TrimEntries);
            if (!Guid.TryParse(groupe, out var id) || parties.Length is < 2 or > 3 || !RegleSync.EstCodeClient(parties[0]))
                continue;
            RolePortail? role = parties[1].ToLowerInvariant() switch { "consultation" => RolePortail.Consultation, "exploitation" => RolePortail.Exploitation, _ => null };
            var partenaire = parties.Length == 3 ? parties[2] : null;
            if (role is { } r2 && (partenaire is null || RegleSync.EstCodeClient(partenaire)))
                acces.Add(new AccesAnnuaire(id.ToString("D"), parties[0], r2, partenaire));
        }

        return acces;
    }

    private static JsonObject Portee(string id) => new() { ["id"] = id, ["type"] = "Scope" };

    private static JsonObject Champ(string attribut, string libelle, string type, bool modifiable, bool requis) => new()
    {
        ["attribute"] = attribut, ["label"] = libelle, ["inputType"] = type, ["editable"] = modifiable, ["required"] = requis, ["hidden"] = false,
        ["writeToDirectory"] = true, ["validationRegEx"] = "^.*", ["options"] = new JsonArray(),
    };

    [GeneratedRegex("^[-\\w._()]{1,90}\\z")]
    private static partial Regex GroupeRessources();

    [GeneratedRegex("^[a-z0-9]{1,26}\\z")]
    private static partial Regex NomLocataire();

    [GeneratedRegex("^[A-Za-z]{2}\\z")]
    private static partial Regex Pays();
}
