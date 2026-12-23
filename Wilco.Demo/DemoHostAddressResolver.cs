using System.Net;
using System.Net.Sockets;
using Wilco.Api.Services;

namespace Wilco.Demo;

/// <summary>
///     DNS resolution of the demo: the clients' domains point to their public IP ("the client's domain points
///     to their VM" check of the page), Citadelle, being migrated, elsewhere. Replaces the <c>extra_hosts</c> the demo compose used to carry;
///     any other name goes through the system DNS.
/// </summary>
public sealed class DemoHostAddressResolver : IHostAddressResolver
{
    private static readonly Dictionary<string, string> _Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["app.acme.example"] = "203.0.113.10",
        ["app.boreal.example"] = "203.0.113.11",
        ["app.citadel.example"] = "198.51.100.250",
        ["app.delta.example"] = "203.0.113.13",
        ["app.eole.example"] = "203.0.113.14",
        ["app.fjord.example"] = "203.0.113.15",
        ["app.granit.example"] = "203.0.113.16",
        ["app.horizon.example"] = "203.0.113.17",
        ["app.iris.example"] = "203.0.113.18",
        ["app.ondine.example"] = "203.0.113.19",
        ["app.sirocco.example"] = "203.0.113.20",
        ["app.mistral.example"] = "203.0.113.21",
        ["app.opale.example"] = "203.0.113.22",
        ["app.pleiade.example"] = "203.0.113.23",
        ["app.kappa.example"] = "203.0.113.24",
        ["app.lumiere.example"] = "203.0.113.25"
    };

    public async Task<IReadOnlyList<string>> ResolveAsync(string host, CancellationToken ct)
    {
        if (_Hosts.TryGetValue(host, out var address))
            return [address];
        return
        [
            .. (await Dns.GetHostAddressesAsync(host, ct)).OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4().ToString() : a.ToString()).Distinct(StringComparer.Ordinal)
        ];
    }
}
