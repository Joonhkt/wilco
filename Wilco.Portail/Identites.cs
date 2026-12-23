using System.Collections.ObjectModel;
using System.Security.Claims;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>
///     Logged-in person: their identity, the ONLY open client (never read from a request) OR the only open partner (all the clients the
///     core attaches to it; <see cref="Client" /> is then empty), and their role (exploitation by default for the demo; through the
///     directory: that of the group).
/// </summary>
/// <remarks><see cref="Liens" />: fingerprints of the directory groups that opened access (never the groups themselves); null in demo.</remarks>
public sealed record IdentitePortail(string Personne, string Nom, string Client, RolePortail Role = RolePortail.Exploitation, string? Partenaire = null,
    string? Liens = null);

/// <summary>
///     Identity provider of the client. Only the demo's dummy provider exists for now; the client's one (OIDC) will take its place
///     without changing the screens: it returns the person and their client code.
/// </summary>
public interface IFournisseurIdentite
{
    /// <summary>Identities offered at login (demo: closed list); empty when the provider handles input itself.</summary>
    IReadOnlyList<IdentitePortail> Proposer();
}

/// <summary>
///     Dummy provider of the demo: closed list read from the configuration ("personne|Nom affiché|client", or
///     "personne|Nom affiché|partenaire:code" for a partner).
/// </summary>
public sealed class FournisseurDemo : IFournisseurIdentite
{
    private readonly ReadOnlyCollection<IdentitePortail> _Identites;

    public FournisseurDemo(IEnumerable<string?> lignes)
    {
        var liste = new List<IdentitePortail>();
        foreach (var ligne in lignes)
        {
            var parties = (ligne ?? "").Split('|', StringSplitOptions.TrimEntries);
            if (parties is [var p, var n, var c] && c.StartsWith(PrefixePartenaire, StringComparison.Ordinal)
                && RegleSync.EstCodeClient(c[PrefixePartenaire.Length..]) && !string.IsNullOrWhiteSpace(n) && RevendicationsPortail.EstPersonne(p))
                liste.Add(new IdentitePortail(p, n, "", RolePortail.Exploitation, c[PrefixePartenaire.Length..]));
            else if (parties is [var personne, var nom, var client]
                && RegleSync.EstCodeClient(client) && !string.IsNullOrWhiteSpace(nom) && RevendicationsPortail.EstPersonne(personne))
                liste.Add(new IdentitePortail(personne, nom, client));
        }

        _Identites = liste.AsReadOnly();
    }

    public IReadOnlyList<IdentitePortail> Proposer() => _Identites;

    private const string PrefixePartenaire = "partenaire:";
}

/// <summary>
///     Claim names of an external provider (client directory: Azure AD B2C or Entra External ID), read from the
///     "Portail:Identite:Revendications" configuration. By default: <c>sub</c> (the person), <c>name</c> (their name),
///     <c>extension_client</c> (their client code).
/// </summary>
public sealed record OptionsRevendications(string Personne = "sub", string Nom = "name", string Client = "extension_client")
{
    public static OptionsRevendications Lire(IConfiguration config)
    {
        var valeur = (string cle, string defaut) => string.IsNullOrWhiteSpace(config[cle]) ? defaut : config[cle]!.Trim();
        return new OptionsRevendications(valeur("Personne", "sub"), valeur("Nom", "name"), valeur("Client", "extension_client"));
    }
}

/// <summary>
///     Seam between an identity provider and the portal session (pure core). An OIDC provider plugs in by calling <see cref="Depuis" />
///     on the validated claims of its token, then <see cref="Principal" /> to open the session: the client code comes from a claim of the
///     client directory, never from a request, and a staff role is never accepted on the portal (any role or group claim gets the person
///     refused). The session only carries person, name and client.
/// </summary>
public static class RevendicationsPortail
{
    public const string Client = "client";
    public const string Nom = "nom";
    public const string Acces = "acces";

    /// <summary>Fingerprints of the group → client links that opened the session (directory), rechecked on every request.</summary>
    public const string Liens = "liens";

    /// <summary>Session opening (Unix seconds): bounds the absolute lifetime, which cookie sliding does not extend.</summary>
    public const string Debut = "debut";

    /// <summary>Random session id: logout closes it on the portal side (a cookie replayed afterwards no longer opens anything).</summary>
    public const string Session = "session";

    /// <summary>Session id of the cookie; absent or malformed: null (the session is then refused).</summary>
    public static string? SessionDe(ClaimsPrincipal utilisateur) =>
        utilisateur.FindFirstValue(Session) is { Length: 32 } id && id.All(char.IsAsciiHexDigit) ? id : null;

    /// <summary>Open partner (session of a partner: no client, all those the core attaches to it).</summary>
    public const string Partenaire = "partenaire";

    /// <summary>Partner choice not yet closed: "partner|role".</summary>
    public const string ChoixPartenaire = "choix-partenaire";

    /// <summary>Choice of a directory login not yet closed: "client|role", one per client open to the person.</summary>
    public const string Choix = "choix";

    // Claims that carry roles or groups: none has a place on the portal (neither Wilco.* nor an Entra application role).
    private static readonly string[] _Roles = ["roles", "role", "groups", "wids", ClaimTypes.Role];

    // Client directory: groups are read (access pushed by the core), a staff role never.
    private static readonly string[] _RolesPersonnel = ["roles", "role", "wids", ClaimTypes.Role];

    /// <summary>Person from an external provider, or null (refused): client absent or malformed, unreadable person, or any role at all.</summary>
    public static IdentitePortail? Depuis(IEnumerable<Claim> revendications, OptionsRevendications options)
    {
        var liste = revendications.ToList();
        if (liste.Any(r => _Roles.Contains(r.Type, StringComparer.OrdinalIgnoreCase)))
            return null;
        var personne = Une(liste, options.Personne);
        var client = Une(liste, options.Client);
        if (personne is null || !RegleSync.EstPersonne(personne) || !RegleSync.EstCodeClient(client))
            return null;
        var nom = Une(liste, options.Nom);
        return new IdentitePortail(personne, string.IsNullOrWhiteSpace(nom) || nom.Length > 128 ? personne : nom, client!);
    }

    /// <summary>The portal session: the only place that builds it (demo as well as external provider).</summary>
    public static ClaimsPrincipal Principal(IdentitePortail id, string schema, DateTimeOffset debut, string? session = null) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, id.Personne), new Claim(Nom, id.Nom),
            new Claim(Session, session ?? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))),
            id.Partenaire is { } p ? new Claim(Partenaire, p) : new Claim(Client, id.Client), new Claim(Acces, id.Role.ToString()),
            new Claim(Debut, debut.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)),
            .. id.Liens is { Length: > 0 } liens ? [new Claim(Liens, liens)] : Array.Empty<Claim>()], schema));

    /// <summary>Fingerprint of a directory group (HMAC without secret, 128 bits): the cookie never carries the group id.</summary>
    public static string Lien(string groupe) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes("wilco-portail-lien\n" + groupe.Trim().ToLowerInvariant())), 0, 16)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Empreintes(IEnumerable<AccesAnnuaire> acces) =>
        string.Join('.', acces.Select(a => Lien(a.Groupe)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    /// <summary>
    ///     Recheck of a session on every request: absolute lifetime exceeded, unreadable opening, login mode changed, or no link pushed by
    ///     the core any more (group → this client or this partner): refused. The role follows the current links (a lowered role applied right
    ///     away): <c>Remplacant</c> then carries the rewritten session, same opening.
    /// </summary>
    public static (bool Valable, ClaimsPrincipal? Remplacant) Revalider(ClaimsPrincipal utilisateur, ModeConnexion mode, IReadOnlyList<AccesAnnuaire> acces,
        DateTimeOffset maintenant, TimeSpan dureeMax)
    {
        if (!long.TryParse(utilisateur.FindFirstValue(Debut), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var secondes)
            || secondes is <= 0 or > 253402300799)
            return (false, null);
        var debut = DateTimeOffset.FromUnixTimeSeconds(secondes);
        if (debut > maintenant + TimeSpan.FromMinutes(5) || maintenant - debut > dureeMax)
            return (false, null);
        var id = Lire(utilisateur);
        if (id.Liens is null)
            return (mode == ModeConnexion.Demo, null);
        if (mode != ModeConnexion.Annuaire)
            return (false, null);
        var siens = id.Liens.Split('.').ToHashSet(StringComparer.Ordinal);
        var courants = acces.Where(a => siens.Contains(Lien(a.Groupe))
                                        && (id.Partenaire is { } p ? a.Partenaire == p : a.Partenaire is null && a.Client == id.Client)).ToList();
        if (courants.Count == 0)
            return (false, null);
        var role = courants.Max(a => a.Role);
        var liens = Empreintes(courants);
        return role == id.Role && liens == id.Liens
            ? (true, null)
            : (true, Principal(id with { Role = role, Liens = liens }, utilisateur.Identity?.AuthenticationType ?? "", debut, SessionDe(utilisateur)));
    }

    /// <summary>Person of an open session (empty if the session is incomplete; absent or unknown role: consultation).</summary>
    public static IdentitePortail Lire(ClaimsPrincipal utilisateur) => new(
        utilisateur.FindFirstValue(ClaimTypes.NameIdentifier) ?? "", utilisateur.FindFirstValue(Nom) ?? "", utilisateur.FindFirstValue(Client) ?? "",
        Enum.TryParse<RolePortail>(utilisateur.FindFirstValue(Acces), false, out var role) && Enum.IsDefined(role) ? role : RolePortail.Consultation,
        utilisateur.FindFirstValue(Partenaire), utilisateur.FindFirstValue(Liens));

    /// <summary>
    ///     Person of the client directory (Entra External ID) and the clients their groups open to them, according to the access pushed by
    ///     the core; null (refused) if a staff role is present (roles, wids…) or if the person is unreadable. Groups only serve to find the
    ///     access: they never enter the session. A client opened by two groups keeps the strongest role.
    /// </summary>
    public static PersonneAnnuaire? DepuisAnnuaire(IEnumerable<Claim> revendications, OptionsRevendications options, IReadOnlyList<AccesAnnuaire> acces)
    {
        var liste = revendications.ToList();
        if (liste.Any(r => _RolesPersonnel.Contains(r.Type, StringComparer.OrdinalIgnoreCase)))
            return null;
        var personne = Une(liste, options.Personne);
        if (personne is null || !RegleSync.EstPersonne(personne))
            return null;
        var nom = Une(liste, options.Nom) ?? Une(liste, "email") ?? Une(liste, "preferred_username");
        var groupes = liste.Where(r => r.Type == "groups" && Guid.TryParse(r.Value, out _)).Select(r => Guid.Parse(r.Value)).ToHashSet();
        var siens = acces.Where(a => Guid.TryParse(a.Groupe, out var g) && groupes.Contains(g) && RegleSync.EstCodeClient(a.Client)).ToList();
        // Line with a partner: it opens the partner (all its clients according to the core), never a single client apart.
        var ouverts = siens.Where(a => a.Partenaire is null)
            .GroupBy(a => a.Client, StringComparer.Ordinal)
            .Select(g => new ClientOuvert(g.Key, g.Max(a => a.Role)) { Liens = Empreintes(g) })
            .OrderBy(c => c.Client, StringComparer.Ordinal).ToList();
        var partenaires = siens.Where(a => RegleSync.EstCodeClient(a.Partenaire))
            .GroupBy(a => a.Partenaire!, StringComparer.Ordinal)
            .Select(g => new ClientOuvert(g.Key, g.Max(a => a.Role), true) { Liens = Empreintes(g) })
            .OrderBy(c => c.Client, StringComparer.Ordinal);
        return new PersonneAnnuaire(personne, string.IsNullOrWhiteSpace(nom) || nom.Length > 128 ? personne : nom, [.. partenaires, .. ouverts]);
    }

    /// <summary>Short cookie of the choice: person, name and open clients ("client|role|link fingerprints"); neither group nor directory token.</summary>
    public static ClaimsPrincipal PrincipalChoix(PersonneAnnuaire personne, string schema) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, personne.Personne), new Claim(Nom, personne.Nom),
            .. personne.Clients.Select(c => new Claim(c.Partenaire ? ChoixPartenaire : Choix, c.Client + "|" + c.Role + "|" + c.Liens))], schema));

    /// <summary>Choice in progress, or null if the cookie is incomplete; a malformed "client|role" is ignored.</summary>
    public static PersonneAnnuaire? LireChoix(ClaimsPrincipal principal)
    {
        var personne = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (personne is null || !RegleSync.EstPersonne(personne))
            return null;
        var clients = principal.Claims.Where(c => c.Type is Choix or ChoixPartenaire).Select(c => (Partenaire: c.Type == ChoixPartenaire, Parties: c.Value.Split('|')))
            .Where(p => p.Parties.Length == 3 && RegleSync.EstCodeClient(p.Parties[0]) && Enum.TryParse<RolePortail>(p.Parties[1], false, out var r) && Enum.IsDefined(r)
                        && p.Parties[2].Length > 0)
            .Select(p => new ClientOuvert(p.Parties[0], Enum.Parse<RolePortail>(p.Parties[1]), p.Partenaire) { Liens = p.Parties[2] }).ToList();
        return new PersonneAnnuaire(personne, principal.FindFirstValue(Nom) ?? personne, clients);
    }

    /// <summary>A valid session has a person, a well-formed client, and no role claim (forged or old cookie refused).</summary>
    /// <remarks>Partner: a well-formed code and NO client (never both at once).</remarks>
    public static bool SessionValable(ClaimsPrincipal utilisateur) =>
        Lire(utilisateur) is { Personne.Length: > 0 } id
        && (id.Partenaire is null ? RegleSync.EstCodeClient(id.Client) : RegleSync.EstCodeClient(id.Partenaire) && utilisateur.FindFirst(Client) is null)
        && !utilisateur.Claims.Any(c => _Roles.Contains(c.Type, StringComparer.OrdinalIgnoreCase));

    /// <summary>Valid person id (same format as the contract).</summary>
    public static bool EstPersonne(string? valeur) => RegleSync.EstPersonne(valeur);

    // A single value per claim: two different values (client "alpha" and "beta") = refused, never "the first one".
    private static string? Une(List<Claim> liste, string type) =>
        liste.Where(r => r.Type == type).Select(r => r.Value.Trim()).Distinct(StringComparer.Ordinal).ToList() is [var seule] ? seule : null;
}

/// <summary>Client open to a person of the directory, with their role; <see cref="Partenaire" />: <see cref="Client" /> is a partner code.</summary>
/// <remarks><see cref="Liens" />: fingerprints of the groups that open it (<see cref="RevendicationsPortail.Lien" />), excluded from equality.</remarks>
public sealed record ClientOuvert(string Client, RolePortail Role, bool Partenaire = false)
{
    public string Liens { get; init; } = "";

    public bool Equals(ClientOuvert? other) => other is not null && Client == other.Client && Role == other.Role && Partenaire == other.Partenaire;

    public override int GetHashCode() => HashCode.Combine(Client, Role, Partenaire);
}

/// <summary>Person read from a client directory token: no open client = "no access yet".</summary>
public sealed record PersonneAnnuaire(string Personne, string Nom, IReadOnlyList<ClientOuvert> Clients);
