using Entities.Models;

namespace Entities.Services;

/// <summary>State of a link in a client's access chain.</summary>
public enum ChainLinkState
{
    /// <summary>Not checked: nothing says that it works, nor that it is down (gray).</summary>
    Unchecked,

    /// <summary>Joignable (vert).</summary>
    Ok,

    /// <summary>Down (red dashed line, cross).</summary>
    Down,

    /// <summary>Degraded: works, but not always (VPN ping partly lost); orange dashed line, no cross.</summary>
    Degraded
}

/// <summary>A service of the application VM in the chain ("API ✕", "Web ✓").</summary>
public sealed record ChainService(string Label, bool Up);

/// <summary>
///     Access chain of a client (Checks tab): users → DNS → HTTPS → firewall → application VM; and, if it has a VPN, client
///     site → VPN → firewall.
/// </summary>
public sealed record ClientChain(
    ChainLinkState UsersToDns,
    ChainLinkState DnsToHttps,
    ChainLinkState HttpsToFirewall,
    ChainLinkState FirewallToApp,
    bool HasVpn,
    ChainLinkState Vpn,
    ClientVmDto? AppVm,
    IReadOnlyList<ChainService> AppServices);

/// <summary>
///     Access chain of a client (pure core), from the checks read in the background: DNS resolved, domain pointing to the client, valid
///     certificate, web services online, VPN tunnel established. A link without a reading stays "not checked".
/// </summary>
public static class ClientAccessChainRules
{
    public static ClientChain Build(ClientChecksDto checks, IReadOnlyList<ClientVmDto> vms)
    {
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(vms);
        var certificate = checks.Certificate;
        var dns = certificate.Host is null ? ChainLinkState.Unchecked
            : certificate.DnsAddresses.Count > 0 ? ChainLinkState.Ok
            : certificate.DnsMessage is not null ? ChainLinkState.Down
            : ChainLinkState.Unchecked;
        var pointing = certificate.DnsMatches switch
        {
            false => ChainLinkState.Down,
            true => ChainLinkState.Ok,
            _ => dns == ChainLinkState.Ok ? ChainLinkState.Ok : ChainLinkState.Unchecked
        };
        var https = certificate.DaysLeft is < 0 || certificate.Valid == false ? ChainLinkState.Down
            : certificate.DaysLeft is not null ? ChainLinkState.Ok
            : ChainLinkState.Unchecked;

        var services = checks.Services.State == ClientConnectorState.Ok ? checks.Services.Services : [];
        var appServices = services.GroupBy(s => s.Family ?? s.Name)
            .Select(g => new ChainService(g.Key, g.All(s => s.Status != UptimeStatus.Down)))
            .ToList();
        var web = services.Where(s => s.Family is null || !string.Equals(s.Family, "Base", StringComparison.OrdinalIgnoreCase)).ToList();
        var toApp = web.Count == 0 ? ChainLinkState.Unchecked
            : web.Any(s => s.Status == UptimeStatus.Up) ? ChainLinkState.Ok
            : web.All(s => s.Status == UptimeStatus.Down) ? ChainLinkState.Down
            : ChainLinkState.Unchecked;

        var hasVpn = ClientOperatorRules.HasVpn(checks);
        var vpn = checks.Vpn.State switch
        {
            ClientVpnState.Up => ChainLinkState.Ok,
            _ when ClientOperatorRules.VpnDown(checks.Vpn) => ChainLinkState.Down,
            _ when ClientOperatorRules.VpnPingPartlyLost(checks.Vpn) => ChainLinkState.Degraded,
            _ => ChainLinkState.Unchecked
        };
        var app = vms.FirstOrDefault(v => v.Role == ClientRules.ApplicationRole) ?? vms.FirstOrDefault(v => !ClientOperatorRules.IsDatabase(v.Role)) ?? (vms.Count > 0 ? vms[0] : null);
        return new ClientChain(dns, pointing, https, toApp, hasVpn, vpn, app, appServices);
    }
}
