using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;

namespace Wilco.Portail;

/// <summary>
///     Limit of the login pages (/signin…) when Portail:ProxysDeConfiance is not set. Behind an unknown reverse proxy, all requests come
///     from its address: a per-address limit became a limit for everyone, and 10 reads per minute from a single visitor blocked all
///     clients' login. The portal still starts without the setting; it then counts each visitor separately, and a common cap bounds
///     the whole.
/// </summary>
public static class LimiteConnexion
{
    /// <summary>Reads allowed per visitor and per minute.</summary>
    public const int ParVisiteur = 10;

    /// <summary>Address where the directory sends the person back.</summary>
    public const string RetourAnnuaire = "/signin-oidc";

    /// <summary>Common per-minute cap of the login pages, without a trusted proxy set (forwarded header not verified).</summary>
    public const int Commune = 300;

    /// <summary>At least one readable trusted proxy in the setting.</summary>
    public static bool ProxysRegles(string? liste)
    {
        var (options, _) = ProxysPortail.Lire(liste);
        return !string.IsNullOrWhiteSpace(liste) && (options.KnownProxies.Any(p => !IPAddress.IsLoopback(p)) || options.KnownIPNetworks.Any(n => !IPAddress.IsLoopback(n.BaseAddress)));
    }

    /// <summary>Login pages (/signin, /signin/choose).</summary>
    public static bool EstConnexion(string? chemin) =>
        chemin is not null && (chemin.Equals("/signin", StringComparison.OrdinalIgnoreCase) || chemin.StartsWith("/signin/", StringComparison.OrdinalIgnoreCase));

    /// <summary>Return from the directory: each call can make the portal call the directory.</summary>
    public static bool EstRetour(string? chemin) => string.Equals(chemin, RetourAnnuaire, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     Limiter of the whole login: per visitor first, then the common cap (without a trusted proxy set). In this order, the refused requests
    ///     of one visitor do not use up the cap of the others. The return from the directory is counted apart: a login goes through both.
    /// </summary>
    public static PartitionedRateLimiter<HttpContext> Limiteur(string? proxysDeConfiance)
    {
        var proxysRegles = ProxysRegles(proxysDeConfiance);
        var parVisiteur = Fenetre(ParVisiteur, http => Cle(http.Connection.RemoteIpAddress, http.Request.Headers["X-Forwarded-For"].ToString(), proxysRegles));
        return proxysRegles ? parVisiteur : PartitionedRateLimiter.CreateChained(parVisiteur, Fenetre(Commune, _ => "commune"));
    }

    private static PartitionedRateLimiter<HttpContext> Fenetre(int limite, Func<HttpContext, string> cle) =>
        PartitionedRateLimiter.Create<HttpContext, string>(http =>
        {
            var retour = EstRetour(http.Request.Path.Value);
            return retour || EstConnexion(http.Request.Path.Value)
                ? RateLimitPartition.GetFixedWindowLimiter((retour ? "retour " : "connexion ") + cle(http),
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = limite, Window = TimeSpan.FromMinutes(1) })
                : RateLimitPartition.GetNoLimiter("libre");
        });

    /// <summary>
    ///     Visitor key. Proxies set, or public source: the connection address (already replaced by the forwarded address if the source is a
    ///     trusted proxy). Without a proxy set and with a private source (a reverse proxy): that source and the last forwarded address; the
    ///     header is not verified, hence the common cap <see cref="Commune" />.
    /// </summary>
    public static string Cle(IPAddress? source, string? transmise, bool proxysRegles)
    {
        var adresse = source is null ? "inconnue" : Comptee(source);
        if (proxysRegles || source is null || !Privee(source))
            return adresse;
        var derniere = (transmise ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
        return derniere is null || !IPAddress.TryParse(derniere, out var visiteur) ? adresse : $"{adresse}>{Comptee(visiteur)}";
    }

    /// <summary>One visitor for the limits: the address in IPv4, its /64 in IPv6 (a subscriber has a whole one).</summary>
    public static string Comptee(IPAddress adresse)
    {
        var ip = adresse.IsIPv4MappedToIPv6 ? adresse.MapToIPv4() : adresse;
        if (ip.AddressFamily != AddressFamily.InterNetworkV6 || IPAddress.IsLoopback(ip))
            return ip.ToString();
        var octets = ip.GetAddressBytes();
        octets.AsSpan(8).Clear();
        return new IPAddress(octets) + "/64";
    }

    /// <summary>Loopback, private network (10/8, 172.16/12, 192.168/16), shared (100.64/10) or ULA (fc00::/7).</summary>
    internal static bool Privee(IPAddress adresse)
    {
        var ip = adresse.IsIPv4MappedToIPv6 ? adresse.MapToIPv4() : adresse;
        if (IPAddress.IsLoopback(ip))
            return true;
        var b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            return (b[0] & 0xFE) == 0xFC;
        return b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && (b[1] & 0xC0) == 64);
    }
}
