using Entities.Services;

namespace Wilco.Services;

/// <summary>Command to type in a terminal (ready terminal): the shell of a node, or the terminal of a VM or container.</summary>
public sealed record AiTerminalRequest(string DatacenterId, string? Node, int? VmId, string Command, long? ConversationId, DateTimeOffset At);

/// <summary>
///     Ready terminal: the "Explain" card hands over the command proposed by the AI, then opens the existing terminal page (node
///     page, Console tab of the VM); that page picks it up only once and writes it into the terminal after connecting, without Enter. A
///     command with a control character is never handed over (<see cref="AiCommandRules.CanType" />); a request more than
///     two minutes old or for another terminal is forgotten.
/// </summary>
public sealed class AiTerminalHandoff(TimeProvider time)
{
    private static readonly TimeSpan _Life = TimeSpan.FromMinutes(2);
    private AiTerminalRequest? _Pending;

    /// <summary>Hands over the command; false if it cannot be typed as is.</summary>
    public bool Offer(string datacenterId, string? node, int? vmId, string command, long? conversationId)
    {
        if (!AiCommandRules.CanType(command))
            return false;
        _Pending = new AiTerminalRequest(datacenterId, node, vmId, command, conversationId, time.GetUtcNow());
        return true;
    }

    /// <summary>Command handed over for the shell of this node (removed), or null.</summary>
    public AiTerminalRequest? TakeShell(string datacenterId, string node) =>
        Take(p => p.VmId is null && p.DatacenterId == datacenterId && string.Equals(p.Node, node, StringComparison.Ordinal));

    /// <summary>Command handed over for the terminal of this VM or container (removed), or null.</summary>
    public AiTerminalRequest? TakeGuest(string datacenterId, int vmId) => Take(p => p.VmId == vmId && p.DatacenterId == datacenterId);

    private AiTerminalRequest? Take(Func<AiTerminalRequest, bool> matches)
    {
        if (_Pending is not { } pending || !matches(pending))
            return null;
        _Pending = null;
        return time.GetUtcNow() - pending.At <= _Life && AiCommandRules.CanType(pending.Command) ? pending : null;
    }
}
