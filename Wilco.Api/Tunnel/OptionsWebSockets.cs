namespace Wilco.Api.Tunnel;

/// <summary>
///     WebSockets of the core (connector tunnel, consoles): a ping every 30 s, and a peer that no longer answers within 30 s is closed
///     (no. 62); without this delay, a frozen connector stayed "Online" and received orders into the void until the TCP timeout.
/// </summary>
public static class OptionsWebSockets
{
    public static WebSocketOptions Creer() => new()
    {
        KeepAliveInterval = TimeSpan.FromSeconds(30),
        KeepAliveTimeout = TimeSpan.FromSeconds(30)
    };
}
