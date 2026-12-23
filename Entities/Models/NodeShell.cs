using Entities.Services;

namespace Entities.Models;

/// <summary>
///     Shell of a node opened by wilco (termproxy): single-use session, to connect by WebSocket on
///     /node-shell/ws/{SessionId} before <see cref="ExpiresAt" />. The Proxmox ticket stays in the API.
/// </summary>
public sealed record NodeShellSessionDto
{
    public required string SessionId { get; init; }
    public string Node { get; init; } = "";
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Shell opened through the maintenance SSH key (root, no login screen); false: through the Proxmox prompt (termproxy).</summary>
    public bool Ssh { get; init; }

    /// <summary>Why the shell goes through the Proxmox prompt, in one line; null: shell through the key, or demo.</summary>
    public string? Note { get; init; }

    /// <summary>Why the shell does not go through the key (to "Paste the key again" when it is refused); <see cref="NodeShellFallback.None" /> otherwise.</summary>
    public NodeShellFallback Fallback { get; init; }

    /// <summary>The session identifier (which opens it) is not displayed, not even in a log.</summary>
    public override string ToString() => $"{nameof(NodeShellSessionDto)} {{ Node = {Node}, SessionId = *** }}";
}
