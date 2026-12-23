using Microsoft.Extensions.Logging;
using Wilco.Api.Proxmox;
using Wilco.Connecteur.Proxmox;

namespace Wilco.Api.Tests.Support;

/// <summary>Proxmox client on a direct HTTP transport (trials of the client itself, without the factory's connector or veto).</summary>
internal static class DirectProxmox
{
    public static ProxmoxClient Client(ProxmoxConnection connection, HttpClient http, EntryFailover entries, Func<ProxmoxWrite, CancellationToken, Task> guard,
        ILogger logger, TimeSpan timeout) =>
        new(connection, new HttpProxmoxTransport(connection, http, entries, guard, logger), entries, logger, timeout);
}
