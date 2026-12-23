using System.Text.RegularExpressions;

namespace Entities.Services;

/// <summary>
///     Old addresses in French ("/vms?dc=…&amp;vue=cote", "/labo/demandes"…) → current address, for a
///     permanent redirect (bookmarks, links of old mails); pure core, tested. Path, parameter names and view values
///     translated, the rest of the address kept.
/// </summary>
public static partial class LegacyAddressRules
{
    /// <summary>Renamed path starts, the longest first ("/labo/nouveau" before "/labo").</summary>
    private static readonly (string Old, string New)[] _Paths =
    [
        ("/parametres/configuration-des-notifications", "/settings/notifications"),
        ("/parametres/mail-de-rapport", "/settings/report-mail"),
        ("/labo/environnements", "/lab/environments"),
        ("/compte/mot-de-passe", "/account/password"),
        ("/clients/nouveau", "/clients/new"),
        ("/clients/alertes", "/clients/alerts"),
        ("/clients/catalogue", "/clients/catalog"),
        ("/clients/registre", "/clients/registry"),
        ("/labo/nouveau", "/lab/new"),
        ("/labo/tous", "/lab/all"),
        ("/labo/demandes", "/lab/requests"),
        ("/labo/reglages", "/lab/settings"),
        ("/sans-acces", "/no-access"),
        ("/certificats", "/certificates"),
        ("/parametres", "/settings"),
        ("/armement", "/arming"),
        ("/compte", "/account"),
        ("/droits", "/rights"),
        ("/labo", "/lab"),
        ("/aide", "/help"),
        ("/mur", "/wall"),
        ("/vms", "/inventory")
    ];

    private static readonly Dictionary<string, string> _Keys = new(StringComparer.Ordinal)
    {
        ["mdp"] = "password", ["reponse"] = "answer", ["lien"] = "link", ["cible"] = "target", ["echecs"] = "failures", ["jours"] = "days",
        ["etat"] = "state", ["canal"] = "channel", ["lecture"] = "reading", ["onglet"] = "tab", ["regle"] = "rule", ["vue"] = "view",
        ["gravite"] = "severity", ["nom"] = "name", ["somme"] = "checksum", ["objet"] = "object", ["attente-masquer"] = "hide-awaiting",
        ["retrait"] = "removal", ["compte"] = "account", ["jour"] = "day", ["heure"] = "hour"
    };

    /// <summary>Renamed view and tab values ("vue=cote" → "view=side").</summary>
    private static readonly Dictionary<string, string> _Values = new(StringComparer.Ordinal)
    {
        ["cote"] = "side", ["liste"] = "list", ["panneau"] = "panel", ["hote"] = "host", ["piles"] = "stacks", ["lecture"] = "reading",
        ["liens"] = "links", ["capacite"] = "capacity", ["journaux"] = "logs", ["reseau"] = "network", ["historique"] = "history",
        ["failles"] = "vulnerabilities"
    };

    /// <summary>
    ///     Current address of an old address (<paramref name="query" /> with or without "?"); null if the path has not changed its name
    ///     (nothing to redirect).
    /// </summary>
    public static string? Redirect(string? path, string? query)
    {
        if (string.IsNullOrEmpty(path) || NewPath(path) is not { } target || OffSite(target))
            return null;
        var pairs = (query ?? "").TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(Pair).ToList();
        return pairs.Count == 0 ? target : target + "?" + string.Join('&', pairs);
    }

    /// <summary>Words of a readable datacenter address ("/labo/host/pve1"): never an old address of the Lab area.</summary>
    private static readonly string[] _DatacenterWords = ["vm", "host", "inventory", "vms"];

    private static string? NewPath(string path)
    {
        // A datacenter named "Labo": "/labo/host/pve1/stats" remains the readable address of the datacenter, not the old "/labo" area.
        var words = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (words is ["labo", var word, ..] && _DatacenterWords.Contains(word, StringComparer.OrdinalIgnoreCase))
            return words is [_, var vms] && vms.Equals("vms", StringComparison.OrdinalIgnoreCase) ? "/labo/inventory" : null;

        foreach (var (old, renamed) in _Paths)
        {
            if (path.Equals(old, StringComparison.Ordinal) || path.StartsWith(old + "/", StringComparison.Ordinal))
                return renamed + path[old.Length..];
        }

        // "/{Dc}/vms": the Inventory of a datacenter.
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // "/lab/vms" is not a datacenter: the lab VMs are on "My lab".
        if (segments is not [var dc, "vms"] || !DatacenterId().IsMatch(dc))
            return null;
        return dc.Equals("lab", StringComparison.OrdinalIgnoreCase) ? "/lab" : $"/{dc}/inventory";
    }

    /// <summary>"//host" or "/\host": read by the browser as the address of another site, never returned.</summary>
    private static bool OffSite(string target) => target.Length > 1 && target[0] == '/' && target[1] is '/' or '\\';

    /// <summary>Datacenter identifier: letters, digits, "_" and "-".</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatacenterId();

    private static string Pair(string pair)
    {
        var at = pair.IndexOf('=', StringComparison.Ordinal);
        var key = at < 0 ? pair : pair[..at];
        var value = at < 0 ? null : pair[(at + 1)..];
        var newKey = _Keys.GetValueOrDefault(key, key);
        if (value is not null && newKey is "view" or "tab" && _Values.TryGetValue(value, out var newValue))
            value = newValue;
        return value is null ? newKey : $"{newKey}={value}";
    }
}
