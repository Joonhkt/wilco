using Entities.Resources;

namespace Entities.Services;

/// <summary>Why a node's shell does not go through the maintenance SSH key; <see cref="None" />: it does.</summary>
public enum NodeShellFallback
{
    None,
    Simulated,
    RemoteConnector,
    NoKey,
    HostUnknown,
    ScriptTooOld,
    PtyRefused,
    HostKeyChanged,
    SshFailed
}

/// <summary>State of the maintenance key for a node, read when its shell is opened.</summary>
/// <param name="HasKey">The maintenance SSH key exists.</param>
/// <param name="HostPinned">The fingerprint of the node's host key is stored and a person compared it (never a first connection through the shell).</param>
/// <param name="ScriptVersion">Script version read at the last contact (null: never read).</param>
/// <param name="PtyRefused">The node recently refused the pseudo-terminal (authorized_keys line without "pty").</param>
/// <param name="Remote">Datacenter served by a connector outside the stack (the SSH terminal does not go through the tunnel).</param>
/// <param name="Simulated">Demo (fake Proxmox): no SSH connection.</param>
public sealed record NodeShellRouteInputs(bool HasKey, bool HostPinned, int? ScriptVersion, bool PtyRefused, bool Remote, bool Simulated);

/// <summary>
///     Path of a node's shell (pure core): through the maintenance SSH key (root in a real pseudo-terminal, without a login screen)
///     only if the key exists, the node's fingerprint is stored, the script is at version <see cref="NodeSshRules.ShellSince" /> or
///     later, the pseudo-terminal has not been refused, the connector is that of the stack, and outside the demo; otherwise the
///     Proxmox prompt (termproxy), with a line saying why.
/// </summary>
public static class NodeShellRouteRules
{
    public static NodeShellFallback Choose(NodeShellRouteInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Simulated)
            return NodeShellFallback.Simulated;
        if (inputs.Remote)
            return NodeShellFallback.RemoteConnector;
        if (!inputs.HasKey)
            return NodeShellFallback.NoKey;
        if (!inputs.HostPinned)
            return NodeShellFallback.HostUnknown;
        if (inputs.ScriptVersion is not { } version || version < NodeSshRules.ShellSince)
            return NodeShellFallback.ScriptTooOld;
        return inputs.PtyRefused ? NodeShellFallback.PtyRefused : NodeShellFallback.None;
    }

    /// <summary>
    ///     The maintenance key is refused or damaged on the node (pseudo-terminal refused, host key changed, SSH connection failed,
    ///     script too old): the button of the line is called "Paste the key again"; the other reasons keep "SSH script".
    /// </summary>
    public static bool KeyRefused(NodeShellFallback fallback) =>
        fallback is NodeShellFallback.PtyRefused or NodeShellFallback.HostKeyChanged or NodeShellFallback.SshFailed or NodeShellFallback.ScriptTooOld;

    /// <summary>Line shown below the terminal; null: nothing to say (shell through the key, or demo).</summary>
    public static string? Note(NodeShellFallback fallback) => fallback switch
    {
        NodeShellFallback.RemoteConnector => Messages.NodeShell_Route_Remote,
        NodeShellFallback.NoKey => Messages.NodeShell_Route_NoKey,
        NodeShellFallback.HostUnknown => Messages.NodeShell_Route_HostUnknown,
        NodeShellFallback.ScriptTooOld => Messages.NodeShell_Route_ScriptOld,
        NodeShellFallback.PtyRefused => Messages.NodeShell_Route_PtyRefused,
        NodeShellFallback.HostKeyChanged => Messages.NodeShell_Route_HostKeyChanged,
        NodeShellFallback.SshFailed => Messages.NodeShell_Route_SshFailed,
        _ => null
    };
}
