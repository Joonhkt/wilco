using System.Text.Json.Serialization;

namespace Entities.Models;

/// <summary>Mode of a VM or container console: graphical screen (noVNC) or terminal (termproxy, xterm.js).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ConsoleMode>))]
public enum ConsoleMode
{
    Vnc,
    Terminal
}

/// <summary>
///     Opening of a VNC console: single-use session (60 s to connect to it), and VNC password (Proxmox ticket) that the noVNC client presents
///     to the VM's VNC server.
/// </summary>
public sealed record ConsoleTicketDto
{
    public required string SessionId { get; init; }

    /// <summary>vncproxy ticket: VNC password of this session only. Empty for a terminal (the ticket stays in the API).</summary>
    public required string Password { get; init; }

    /// <summary>Mode opened: VNC, or terminal (relay /console/ws/{session} in xterm.js).</summary>
    public ConsoleMode Mode { get; init; }

    /// <summary>Time given to this mode to show its first image or first byte before switching (setting of the Settings page).</summary>
    public int OpenTimeoutSeconds { get; init; } = 8;

    public int VmId { get; init; }
    public string Name { get; init; } = "";
    public GuestType Type { get; init; }
    public string Node { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>The VNC ticket is never shown, not even in a log.</summary>
    public override string ToString() => $"{nameof(ConsoleTicketDto)} {{ VmId = {VmId}, Node = {Node}, Password = *** }}";
}
