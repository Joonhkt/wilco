using System.Globalization;
using Wilco.Contrats;

namespace Wilco.Portail;

/// <summary>A server and the view of the client it belongs to (the client of a request always comes from here, never from the request).</summary>
public sealed record ServeurVu(VueClient Vue, ServeurClient Serveur);

/// <summary>Filters of the partner home: checked clients and environments; empty = all.</summary>
public sealed record FiltrePortail(IReadOnlyList<string> Clients, IReadOnlyList<EnvironnementServeur> Environnements)
{
    public static FiltrePortail Aucun { get; } = new([], []);

    public bool Actif => Clients.Count > 0 || Environnements.Count > 0;
}

/// <summary>Servers of an environment (null: without environment), sorted by role.</summary>
public sealed record GroupeEnvironnement(EnvironnementServeur? Environnement, IReadOnlyList<ServeurClient> Serveurs);

/// <summary>Colour of a metric at the Health thresholds pushed by the core; none without a threshold or without a value.</summary>
public enum TonMesure
{
    Aucun,
    Ok,
    Orange,
    Rouge,
}

/// <summary>
///     Pure core of the scope: a client only sees its view, a partner those the core attaches to it, and nothing else;
///     filters, grouping by environment then by role, colours at the Health thresholds.
/// </summary>
public static class RegleVues
{
    public static IReadOnlyList<EnvironnementServeur> Environnements { get; } =
        [EnvironnementServeur.Production, EnvironnementServeur.Test, EnvironnementServeur.Staging];

    /// <summary>
    ///     Views allowed to the person among <paramref name="vues" />: the single one of their client, or those whose partner is theirs; a
    ///     partner never sees a client without a partner nor that of another, a client never another client.
    /// </summary>
    public static IReadOnlyList<VueClient> Permises(IdentitePortail identite, IEnumerable<VueClient> vues) => identite.Partenaire is { } p
        ? [.. vues.Where(v => string.Equals(v.Partenaire, p, StringComparison.Ordinal)).OrderBy(v => v.Nom, StringComparer.CurrentCulture)]
        : [.. vues.Where(v => identite.Client.Length > 0 && string.Equals(v.Client, identite.Client, StringComparison.Ordinal)).Take(1)];

    /// <summary>Server with id <paramref name="id" /> in the allowed views, with its view; null otherwise.</summary>
    public static ServeurVu? Trouver(IReadOnlyList<VueClient> vues, string id) =>
        vues.SelectMany(v => v.Serveurs.Where(s => s.Id == id).Select(s => new ServeurVu(v, s))).FirstOrDefault();

    /// <summary>Filter read from the request: only clients of the allowed views and known environments (the rest is ignored).</summary>
    public static FiltrePortail Lire(IEnumerable<string?> clients, IEnumerable<string?> environnements, IReadOnlyList<VueClient> vues)
    {
        var connus = vues.Select(v => v.Client).ToHashSet(StringComparer.Ordinal);
        return new FiltrePortail(
            [.. clients.OfType<string>().Where(connus.Contains).Distinct(StringComparer.Ordinal)],
            [.. Environnements.Where(e => environnements.Any(x => string.Equals(x, CodeEnvironnement(e), StringComparison.Ordinal)))]);
    }

    /// <summary>Views after filtering: the checked clients (all if no box), their servers of the checked environments; an emptied client disappears.</summary>
    public static IReadOnlyList<VueClient> Appliquer(IReadOnlyList<VueClient> vues, FiltrePortail filtre) =>
    [
        .. vues.Where(v => filtre.Clients.Count == 0 || filtre.Clients.Contains(v.Client))
            .Select(v => filtre.Environnements.Count == 0
                ? v
                : v with { Serveurs = [.. v.Serveurs.Where(s => s.Environnement is { } e && filtre.Environnements.Contains(e))] })
            .Where(v => v.Serveurs.Count > 0 || !filtre.Actif)
    ];

    /// <summary>Blocks by environment (Production, Test, Staging, then without environment, never hidden), servers sorted by role then name.</summary>
    public static IReadOnlyList<GroupeEnvironnement> Groupes(IReadOnlyList<ServeurClient> serveurs)
    {
        var groupes = new List<GroupeEnvironnement>();
        foreach (var env in Environnements.Cast<EnvironnementServeur?>().Append(null))
        {
            var dedans = serveurs.Where(s => s.Environnement == env).OrderBy(s => OrdreRole(s.Role)).ThenBy(s => s.Nom, StringComparer.Ordinal).ToList();
            if (dedans.Count > 0)
                groupes.Add(new GroupeEnvironnement(env, dedans));
        }

        return groupes;
    }

    /// <summary>Order of roles: Application, Database, Firewall, then without a role.</summary>
    public static int OrdreRole(RoleServeur? role) => role switch
    {
        RoleServeur.Application => 0,
        RoleServeur.BaseDeDonnees => 1,
        RoleServeur.PareFeu => 2,
        _ => 3,
    };

    public static string? LibelleRole(RoleServeur? role) => role switch
    {
        RoleServeur.Application => "Application",
        RoleServeur.BaseDeDonnees => "Base de données",
        RoleServeur.PareFeu => "Pare-feu",
        _ => null,
    };

    public static string LibelleEnvironnement(EnvironnementServeur? env) => env switch
    {
        EnvironnementServeur.Production => "Production",
        EnvironnementServeur.Test => "Test",
        EnvironnementServeur.Staging => "Staging",
        _ => "Sans environnement",
    };

    /// <summary>Value of an environment in the address ("env=production").</summary>
    public static string CodeEnvironnement(EnvironnementServeur env) => env.ToString().ToLowerInvariant();

    public static TonMesure Ton(double? pourcent, int? orange, int? rouge) => pourcent is not { } p || orange is not { } o || rouge is not { } r
        ? TonMesure.Aucun
        : p >= r ? TonMesure.Rouge : p >= o ? TonMesure.Orange : TonMesure.Ok;

    /// <summary>Used disk in % (null without a reading or with a zero total).</summary>
    public static double? DisquePourcent(CapaciteServeur? c) =>
        c is { DisqueUtilise: { } u, DisqueTotal: { } t } && t > 0 ? Math.Round(100.0 * u / t, 1) : null;

    /// <summary>No metric: the whole block says "no measurement yet" (never "0%").</summary>
    public static bool SansMesure(CapaciteServeur? c) =>
        c is null || (DisquePourcent(c) is null && c.CpuMax24h is null && c.CpuMax30j is null && c.RamMax24h is null && c.RamMax30j is null);

    /// <summary>Rounded gigabytes ("456").</summary>
    public static string Go(long octets) => Math.Round(octets / (double)(1L << 30)).ToString("0", CultureInfo.InvariantCulture);
}
