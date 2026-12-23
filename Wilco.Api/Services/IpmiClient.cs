using Wilco.Connecteur.Bmc;
using Wilco.Connecteur.Coffre;
using Entities.Models;
using Wilco.Connecteur.Zone;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Proxmox;

namespace Wilco.Api.Services;

/// <summary>IPMI card to reach: datacenter and node (arming, messages), UDP host and port, account and decrypted password.</summary>
internal sealed record IpmiTarget(DatacenterRecord Datacenter, string Node, string Host, int Port, string Username, MotDePasseCarte Password)
{
    /// <summary>Never the password, not even in a log.</summary>
    public override string ToString() => $"{nameof(IpmiTarget)} {{ Node = {Node}, Host = {Host}:{Port}, Username = {Username}, Password = *** }}";

    /// <summary>What the connector receives: the card and its account, without the datacenter.</summary>
    public IpmiCible Cible => new(Node, Host, Port, Username, Password);
}

/// <summary>
///     Only path to an IPMI card (old server without Redfish): power read (Get Chassis Status) and commanded (Chassis Control),
///     each command first going through the datacenter's arming veto. Firmware cannot be read over IPMI.
/// </summary>
internal interface IIpmiClient
{
    /// <summary>Power of the host; never any write.</summary>
    Task<HostPowerState> PowerAsync(IpmiTarget target, CancellationToken ct);

    /// <summary>Starts the host (power up) or shuts it down cleanly (soft, ACPI), under the arming veto; never redone on its own.</summary>
    Task ControlAsync(IpmiTarget target, bool powerUp, AppUser user, CancellationToken ct);

    /// <summary>Cold restarts the powered-on host (Chassis Control "power cycle"), under the arming veto; never redone on its own.</summary>
    Task CycleAsync(IpmiTarget target, AppUser user, CancellationToken ct);

    /// <summary>Last entries of the event log (SEL), most recent first, <paramref name="count" /> at most; never any write.</summary>
    Task<IReadOnlyList<HardwareEventDto>> EventsAsync(IpmiTarget target, int count, CancellationToken ct);
}

/// <summary>
///     IPMI client of the core: readings and commands go through the connector (<see cref="IpmiTransport" />), a command
///     as a signed order judged by its catalog and its arming veto (<see cref="IProxmoxClientFactory.IpmiAsync" />). The core opens no
///     socket to a card.
/// </summary>
internal sealed class IpmiClient(IProxmoxClientFactory clients, ILogger<IpmiClient> logger) : IIpmiClient
{
    public Task<HostPowerState> PowerAsync(IpmiTarget target, CancellationToken ct)
    {
        return clients.IpmiPowerAsync(target.Datacenter, target.Cible, ct);
    }

    public async Task ControlAsync(IpmiTarget target, bool powerUp, AppUser user, CancellationToken ct)
    {
        logger.LogInformation("Commande IPMI {Command} sur la carte de {Node} ({Host}:{Port}) par {User}", powerUp ? "power up" : "soft", target.Node, target.Host,
            target.Port, user.Email);
        await clients.IpmiAsync(target.Datacenter, user, powerUp ? GestesBmc.IpmiDemarrer : GestesBmc.IpmiArreter, target.Cible, ct);
    }

    public async Task CycleAsync(IpmiTarget target, AppUser user, CancellationToken ct)
    {
        logger.LogInformation("Commande IPMI power cycle sur la carte de {Node} ({Host}:{Port}) par {User}", target.Node, target.Host, target.Port, user.Email);
        await clients.IpmiAsync(target.Datacenter, user, GestesBmc.IpmiCouper, target.Cible, ct);
    }

    public Task<IReadOnlyList<HardwareEventDto>> EventsAsync(IpmiTarget target, int count, CancellationToken ct)
    {
        return clients.IpmiEventsAsync(target.Datacenter, target.Cible, count, ct);
    }
}
