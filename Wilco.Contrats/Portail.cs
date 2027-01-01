using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Wilco.Contrats;

/// <summary>
///     Core → portal synchronization link. One way: the core opens the connection
///     (WebSocket HTTPS mTLS on <see cref="RegleSync.Port" />, path <see cref="RegleSync.Chemin" />) and keeps it open; to each message
///     from the core, the portal answers with its new requests. The portal never opens a connection inwards.
/// </summary>
public interface IPortailSync
{
    /// <summary>Sends a message from the core and returns the portal's answer (its requests not yet transmitted, often none).</summary>
    Task<DemandesPortail> EnvoyerAsync(MessageSync message, CancellationToken ct);
}

/// <summary>State of a server shown to the client (nothing finer than what they need to see).</summary>
public enum EtatServeur
{
    Allume,
    Eteint,
    Suspendu,
    Inconnu,
}

/// <summary>Closed list of the actions a client can request from the portal.</summary>
public enum GestePortail
{
    Demarrer,
    Arreter,
    Redemarrer,

    /// <summary>Restart the application's service on the server (catalog action "vm.redemarrer-service" of the connector).</summary>
    RedemarrerService,

    /// <summary>Restore a backup of the server: the request then carries a <see cref="Restauration" />, the others never do.</summary>
    Restaurer,
}

/// <summary>Where a restore goes: as a copy alongside (the server does not move, default) or over the server, with no way back.</summary>
public enum ModeRestauration
{
    ACote,
    SurPlace,
}

/// <summary>Backup shown to the client: opaque identifier (never the Proxmox volume), date, size.</summary>
public sealed record SauvegardeClient(string Id, DateTimeOffset Creee, long? Taille);

/// <summary>
///     What the client asks for a restore: a backup from the pushed list (opaque identifier), the mode, whether to start the
///     copy (older portal: the core refuses it), and for "in place" the server name typed again (the core compares it with the real name).
///     No free field of any other sort.
/// </summary>
public sealed record Restauration(string Sauvegarde, ModeRestauration Mode, bool Demarrer, string? Confirmation = null);

/// <summary>
///     Server of a client, only the planned fields: opaque identifier (neither VM number nor datacenter), name, state,
///     CPU load and memory in %, time since boot, its latest backups (newest first; absent: older core).
///     <c>SauvegardesMasquees</c>: how many backups of this server exist but are not shown for lack of proof of ownership (unknown
///     creation date, snapshot seen in another datacenter); absent or 0: nothing hidden, "none" means none.
/// </summary>
public sealed record ServeurClient(string Id, string Nom, EtatServeur Etat, double? Cpu, double? Memoire, long? DemarreDepuisSecondes,
    IReadOnlyList<SauvegardeClient>? Sauvegardes = null, EnvironnementServeur? Environnement = null, RoleServeur? Role = null,
    CapaciteServeur? Capacite = null, int? SauvegardesMasquees = null);

/// <summary>Environment of a server, sorted in the core; absent: not sorted yet.</summary>
public enum EnvironnementServeur
{
    Production = 1,
    Test = 2,
    Staging = 3,
}

/// <summary>Role of a server (the portal sorts servers by role); absent: unknown.</summary>
public enum RoleServeur
{
    Application = 1,
    BaseDeDonnees = 2,
    PareFeu = 3,
}

/// <summary>
///     Capacity of a server, computed by the core and kept in cache (no Proxmox reading per portal view): disk used and
///     total in bytes (agent), max CPU and max RAM in % over the last 24 h and the last 30 days.
/// </summary>
/// <remarks>
///     Detail curves: max CPU and RAM per half hour over 24 h (at most <see cref="RegleSync.Points24hMax" />) and per day
///     over 30 days (at most <see cref="RegleSync.Points30jMax" />); absent: older core or nothing read.
/// </remarks>
public sealed record CapaciteServeur(long? DisqueUtilise, long? DisqueTotal, double? CpuMax24h, double? RamMax24h, double? CpuMax30j, double? RamMax30j,
    IReadOnlyList<PointCapacite>? Points24h = null, IReadOnlyList<PointCapacite>? Points30j = null);

/// <summary>One point of a curve: time of the highest reading of the period, max CPU and max RAM in % (0..100).</summary>
public sealed record PointCapacite(DateTimeOffset T, double? Cpu, double? Ram);

/// <summary>
///     Color thresholds of the measures (orange, red, in %), the Health ones already set in the core: disk of a client VM, CPU and RAM of a
///     node; the portal has no thresholds of its own.
/// </summary>
public sealed record SeuilsCapacite(int DisqueOrange, int DisqueRouge, int CpuOrange, int CpuRouge, int RamOrange, int RamRouge);

/// <summary>
///     View of a client: their servers only, and the actions they can request (core setting; optional field, absent: start,
///     stop, restart); their partner (code, at most one; absent: none).
/// </summary>
/// <remarks>
///     Partner name (header of the partner portal) and color thresholds of the measures: optional, absent = older core.
///     <see cref="LueLe" />: datacenter unreachable, the view is the last one read at that time (not up to date); absent: fresh view.
/// </remarks>
public sealed record VueClient(string Client, string Nom, IReadOnlyList<ServeurClient> Serveurs, IReadOnlyList<GestePortail>? Gestes = null,
    string? Partenaire = null, string? NomPartenaire = null, SeuilsCapacite? Seuils = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? LueLe = null);

/// <summary>Request of a client: an action of the closed list on an opaque identifier; only a restore carries parameters, bounded.</summary>
public sealed record DemandePortail(string Id, string Client, string Serveur, GestePortail Geste, string Personne, DateTimeOffset Emise,
    Restauration? Restauration = null);

/// <summary>Outcome of a request, judged by the core.</summary>
public enum StatutDemande
{
    Acceptee,
    Refusee,
}

/// <summary>Outcome of a request: <see cref="Code" /> says why it is refused (<see cref="CodesDemande" />).</summary>
public sealed record IssueDemande(string Id, StatutDemande Statut, string? Code);

/// <summary>Message exchanged on the synchronization link.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(PousseeVues), "vues")]
[JsonDerivedType(typeof(IssuesDemandes), "issues")]
[JsonDerivedType(typeof(DemandesPortail), "demandes")]
public abstract record MessageSync;

/// <summary>
///     Core → portal: all the views (an absent client no longer has a view) and, when the client directory is ready, its configuration
///     (<see cref="Annuaire" /> absent: no sign-in through the directory; the portal never calls the core to fetch it).
/// </summary>
/// <remarks>
///     View too big for one message: split by clients into <see cref="Parties" /> pages with the same
///     <see cref="Emise" />, sent in order (<see cref="Partie" /> from 1 to <see cref="Parties" />, the directory on the first one); the portal
///     only replaces its views at the last one. Absent (not written): whole message.
/// </remarks>
public sealed record PousseeVues(int V, DateTimeOffset Emise, IReadOnlyList<VueClient> Vues, ConfigAnnuaire? Annuaire = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Partie = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Parties = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThemePortail? Theme = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ReglagesEcransPortail? Reglages = null) : MessageSync;

/// <summary>Split push: pages to send in order, slimmed clients (curves, then backups removed) and clients left out (too big on their own).</summary>
public sealed record Decoupage(IReadOnlyList<PousseeVues> Pages, IReadOnlyList<string> Allegees, IReadOnlyList<string> Ecartees);

/// <summary>
///     Splitting of a push into messages of at most <c>tailleMax</c> bytes (pure core): by whole clients; a
///     client too big on their own loses their curves, then their backups beyond the latest one; if they still do not fit, or if the directory
///     alone exceeds it, they are left out and named (wilco status alert, never silently).
/// </summary>
public static class DecoupageSync
{
    /// <summary>Maximum pages per push (the portal refuses beyond that).</summary>
    public const int PagesMax = 256;

    /// <summary>Directory too big for one message: named like this among the left out.</summary>
    public const string AnnuaireEcarte = "annuaire";

    /// <summary>Theme too big for one message: named like this among the left out (the portal then keeps the one it has).</summary>
    public const string ThemeEcarte = "theme";

    public static Decoupage Decouper(PousseeVues poussee, int tailleMax)
    {
        ArgumentNullException.ThrowIfNull(poussee);
        if (SerialisationSync.Ecrire(poussee).Length <= tailleMax)
            return new Decoupage([poussee], [], []);
        // Envelope of a page (numbers included, at their longest); each view costs its size plus a comma.
        var enveloppe = SerialisationSync.Ecrire(poussee with { Vues = [], Annuaire = null, Theme = null, Reglages = null, Partie = PagesMax, Parties = PagesMax }).Length;
        var annuaire = poussee.Annuaire;
        var ecartees = new List<string>();
        var coutAnnuaire = annuaire is null ? 0 : SerialisationSync.Ecrire(poussee with { Vues = [], Theme = null, Reglages = null }).Length - SerialisationSync.Ecrire(poussee with { Vues = [], Annuaire = null, Theme = null, Reglages = null }).Length;
        var theme = poussee.Theme;
        var coutTheme = theme is null ? 0 : SerialisationSync.Ecrire(poussee with { Vues = [], Annuaire = null, Reglages = null }).Length - SerialisationSync.Ecrire(poussee with { Vues = [], Annuaire = null, Theme = null, Reglages = null }).Length;
        // Screen settings: a few dozen bytes, on the first page with the directory and the theme (reserved before them).
        var coutReglages = poussee.Reglages is null ? 0 : SerialisationSync.Ecrire(poussee with { Vues = [], Annuaire = null, Theme = null }).Length - SerialisationSync.Ecrire(poussee with { Vues = [], Annuaire = null, Theme = null, Reglages = null }).Length;
        // The theme goes with the directory on the first page, but gives way before it.
        if (theme is not null && enveloppe + coutAnnuaire + coutTheme + coutReglages > tailleMax)
        {
            ecartees.Add(ThemeEcarte);
            theme = null;
            coutTheme = 0;
        }

        if (enveloppe + coutAnnuaire + coutReglages > tailleMax)
        {
            ecartees.Add(AnnuaireEcarte);
            annuaire = null;
            coutAnnuaire = 0;
        }

        var allegees = new List<string>();
        var pages = new List<List<VueClient>> { new() };
        var place = tailleMax - enveloppe - coutAnnuaire - coutTheme - coutReglages;
        foreach (var vue in poussee.Vues)
        {
            var (tenue, taille, allegee) = Tenir(vue, tailleMax - enveloppe);
            if (tenue is null)
            {
                ecartees.Add(vue.Client);
                continue;
            }

            if (allegee)
                allegees.Add(vue.Client);
            // Page 1 empty but loaded (directory, theme, settings): the view that does not fit in it opens page 2.
            if (taille + 1 > place && (pages[^1].Count > 0 || place < tailleMax - enveloppe))
            {
                pages.Add([]);
                place = tailleMax - enveloppe;
            }

            pages[^1].Add(tenue);
            place -= taille + 1;
        }

        if (pages.Count > PagesMax)
        {
            ecartees.AddRange(pages.Skip(PagesMax).SelectMany(p => p).Select(v => v.Client));
            pages = [.. pages.Take(PagesMax)];
        }

        return new Decoupage([.. pages.Select((vues, i) => poussee with
        {
            Vues = vues, Annuaire = i == 0 ? annuaire : null, Theme = i == 0 ? theme : null, Reglages = i == 0 ? poussee.Reglages : null, Partie = i + 1, Parties = pages.Count
        })], allegees, ecartees);
    }

    // The view as is, otherwise without curves, otherwise with only the latest backup; null: too big on its own.
    private static (VueClient? Vue, int Taille, bool Allegee) Tenir(VueClient vue, int place)
    {
        var essais = new[]
        {
            vue,
            vue with { Serveurs = [.. vue.Serveurs.Select(s => s with { Capacite = s.Capacite is null ? null : s.Capacite with { Points24h = null, Points30j = null } })] },
            vue with
            {
                Serveurs = [.. vue.Serveurs.Select(s => s with
                {
                    Capacite = s.Capacite is null ? null : s.Capacite with { Points24h = null, Points30j = null },
                    Sauvegardes = s.Sauvegardes is null ? null : [.. s.Sauvegardes.OrderByDescending(b => b.Creee).Take(1)],
                    // The removed backups still exist: they count among those "not shown".
                    SauvegardesMasquees = s.Sauvegardes is { Count: > 1 } ? (s.SauvegardesMasquees ?? 0) + s.Sauvegardes.Count - 1 : s.SauvegardesMasquees
                })]
            },
        };
        for (var i = 0; i < essais.Length; i++)
        {
            var taille = Taille(essais[i]);
            if (taille <= place)
                return (essais[i], taille, i > 0);
        }

        return (null, 0, false);
    }

    private static int Taille(VueClient vue) => JsonSerializer.SerializeToUtf8Bytes(vue, ContratJsonContext.Default.VueClient).Length;
}

/// <summary>Role of a person on the portal: consultation (view only) or operation (request the allowed actions).</summary>
public enum RolePortail
{
    Consultation,
    Exploitation,
}

/// <summary>
///     Access given by a group of the client directory (Entra External ID): group identifier → client code, role, and the
///     partner that has it if there is one. A group can open several clients (a partner: one line per client).
/// </summary>
public sealed record AccesAnnuaire(string Groupe, string Client, RolePortail Role, string? Partenaire = null);

/// <summary>
///     Client directory pushed by the core (one way): OpenID authority, portal application, its secret (kept in memory by the
///     portal, never written to its disk) and the accesses per group. <see cref="ToString" /> never shows the secret.
/// </summary>
public sealed record ConfigAnnuaire(string Autorite, string ClientId, string Secret, IReadOnlyList<AccesAnnuaire> Acces)
{
    public override string ToString() => $"ConfigAnnuaire {{ Autorite = {Autorite}, ClientId = {ClientId}, Acces = {Acces.Count} }}";

    /// <summary>Format only: https authority on ciamlogin.com, GUID identifiers, valid client codes.</summary>
    public bool EstBienFormee() =>
        Uri.TryCreate(Autorite, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.EndsWith(".ciamlogin.com", StringComparison.OrdinalIgnoreCase)
        && Guid.TryParse(ClientId, out _) && Secret.Length is > 0 and <= 512 && Acces.Count <= 10000
        && Acces.All(a => Guid.TryParse(a.Groupe, out _) && RegleSync.EstCodeClient(a.Client) && Enum.IsDefined(a.Role)
                          && (a.Partenaire is null || RegleSync.EstCodeClient(a.Partenaire)));
}

/// <summary>
///     Core → portal: outcomes of the requests received; without an outcome, the core only confirms that the last pushed view is still the right one.
///     <see cref="V" /> absent (older core) = current version; another version is refused as for <see cref="PousseeVues" />.
/// </summary>
public sealed record IssuesDemandes(IReadOnlyList<IssueDemande> Issues, int V = RegleSync.Version) : MessageSync;

/// <summary>Portal → core, in answer to each message: requests never transmitted yet.</summary>
public sealed record DemandesPortail(IReadOnlyList<DemandePortail> Demandes) : MessageSync;

/// <summary>Refusal codes of a request.</summary>
public static class CodesDemande
{
    public const string Format = "format";
    public const string ClientInconnu = "client-inconnu";
    public const string ServeurInconnu = "serveur-inconnu";
    public const string GesteInterdit = "geste-interdit";
    public const string Expiree = "expiree";
    public const string DejaVue = "deja-vue";
    public const string Indisponible = "indisponible";

    /// <summary>Restore of a backup that is not in this server's list.</summary>
    public const string SauvegardeInconnue = "sauvegarde-inconnue";

    /// <summary>In-place restore whose typed name is not the server's one.</summary>
    public const string Confirmation = "confirmation";

    /// <summary>Action accepted then refused by the connector or failed on Proxmox.</summary>
    public const string Echec = "echec";

    /// <summary>A copy is never started beside its server: it has the same addresses.</summary>
    public const string CopieDemarree = "copie-demarree";

    /// <summary>Request issued before the start of the core, which no longer knows whether it was done (Rust core): to be asked again.</summary>
    public const string AvantDemarrage = "avant-demarrage";

    /// <summary>Beyond a ceiling of the core (Rust core).</summary>
    public const string TropDeDemandes = "trop-de-demandes";
}

/// <summary>Common rules of the link (bounded formats, port, path).</summary>
public static partial class RegleSync
{
    public const int Version = 1;
    public const int Port = 7424;
    public const string Chemin = "/sync";

    /// <summary>Maximum size of a message on the link (a bigger message closes the connection).</summary>
    public const int TailleMax = 4 * 1024 * 1024;

    /// <summary>Points of a 24 h curve (half an hour each) and of a 30-day one (one day each); the portal ignores the surplus.</summary>
    public const int Points24hMax = 48;

    public const int Points30jMax = 30;

    /// <summary>Opaque identifier of a server: 22 base64url characters (128 bits).</summary>
    public static bool EstIdServeur(string? valeur) => valeur is not null && IdServeur().IsMatch(valeur);

    /// <summary>Code of a client (lowercase letters, digits, hyphen, dot, underscore).</summary>
    public static bool EstCodeClient(string? valeur) => valeur is not null && CodeClient().IsMatch(valeur);

    /// <summary>Identifier of a person (letters, digits, dot, underscore, at sign, hyphen; 128 at most).</summary>
    public static bool EstPersonne(string? valeur) => valeur is not null && Personne().IsMatch(valeur);

    /// <summary>Format only of a request (the core then judges client, right and server).</summary>
    public static bool EstBienFormee(DemandePortail demande) =>
        Guid.TryParseExact(demande.Id, "D", out _) && EstCodeClient(demande.Client) && EstIdServeur(demande.Serveur)
        && Enum.IsDefined(demande.Geste) && Personne().IsMatch(demande.Personne) && RestaurationBienFormee(demande);

    /// <summary>A restore carries its parameters (opaque backup, known mode, bounded confirmation name); any other action carries none.</summary>
    private static bool RestaurationBienFormee(DemandePortail demande) => demande.Geste == GestePortail.Restaurer
        ? demande.Restauration is { } r && EstIdServeur(r.Sauvegarde) && Enum.IsDefined(r.Mode)
          && (r.Confirmation is null || NomServeur().IsMatch(r.Confirmation)) && (r.Mode == ModeRestauration.SurPlace || r.Confirmation is null)
        : demande.Restauration is null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,62}\z")]
    private static partial Regex NomServeur();

    [GeneratedRegex("^[A-Za-z0-9_-]{22}\\z")]
    private static partial Regex IdServeur();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}\\z")]
    private static partial Regex CodeClient();

    [GeneratedRegex("^[A-Za-z0-9._@-]{1,128}\\z")]
    private static partial Regex Personne();
}

/// <summary>Strict reading of the link messages: unknown field (hence any free field), unknown type or missing field = refused.</summary>
public static class SerialisationSync
{
    public static byte[] Ecrire(MessageSync message) => JsonSerializer.SerializeToUtf8Bytes(message, ContratJsonContext.Default.MessageSync);

    /// <summary>Message read, or null if it is malformed or too big.</summary>
    public static MessageSync? Lire(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > RegleSync.TailleMax)
            return null;
        return SerialisationContrat.Lire(utf8, ContratJsonContext.Default.MessageSync);
    }
}
