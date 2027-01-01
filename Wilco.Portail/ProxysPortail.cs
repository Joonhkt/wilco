using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Wilco.Portail;

/// <summary>
///     Proxies whose forwarded address (X-Forwarded-For) the portal believes, like the core: the login limit then counts the person, not
///     the proxy. Empty list: loopback only. Any other source keeps its own address, header or not (no spoofing).
/// </summary>
public static class ProxysPortail
{
    /// <summary>
    ///     Addresses that speak for many people (<see cref="ConnexionsParAdresse" />): the trusted proxies, or without any set, every private
    ///     source (a reverse proxy, as in <see cref="LimiteConnexion.Cle" />).
    /// </summary>
    public static Func<IPAddress, bool> Partagee(string? liste)
    {
        if (!LimiteConnexion.ProxysRegles(liste))
            return LimiteConnexion.Privee;
        var (options, _) = Lire(liste);
        return adresse =>
        {
            var ip = adresse.IsIPv4MappedToIPv6 ? adresse.MapToIPv4() : adresse;
            return options.KnownProxies.Contains(ip) || options.KnownIPNetworks.Any(r => r.Contains(ip));
        };
    }

    /// <summary>Options of the X-Forwarded-For filter for the list (IP addresses or CIDR networks, commas); unreadable entries are returned separately.</summary>
    public static (ForwardedHeadersOptions Options, IReadOnlyList<string> Illisibles) Lire(string? liste)
    {
        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = 1 };
        var reseaux = new List<System.Net.IPNetwork>();
        var adresses = new List<IPAddress>();
        var illisibles = new List<string>();
        foreach (var entree in (liste ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (entree.Contains('/', StringComparison.Ordinal) && System.Net.IPNetwork.TryParse(entree, out var reseau))
                reseaux.Add(reseau);
            else if (!entree.Contains('/', StringComparison.Ordinal) && IPAddress.TryParse(entree, out var adresse))
                adresses.Add(adresse);
            else
                illisibles.Add(entree);
        }

        // Nothing readable: the filter's default values (loopback only).
        if (reseaux.Count == 0 && adresses.Count == 0)
            return (options, illisibles);
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        reseaux.ForEach(options.KnownIPNetworks.Add);
        adresses.ForEach(options.KnownProxies.Add);
        return (options, illisibles);
    }
}
