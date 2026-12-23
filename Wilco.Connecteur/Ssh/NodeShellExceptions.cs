namespace Wilco.Connecteur.Ssh;

/// <summary>The node does not present the retained host key: nothing was run.</summary>
internal sealed class NodeShellHostKeyException(string seen) : Exception(seen)
{
    public string Seen { get; } = seen;
}

/// <summary>Connection to the node impossible (network, key refused): nothing was run.</summary>
internal sealed class NodeShellUnreachableException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Host key seen before the refusal (account, key or password refused), otherwise null (host unreachable).</summary>
    public string? HostKey { get; init; }

    /// <summary>Connected, but the node refuses the pseudo-terminal (authorized_keys line without "pty", key to paste again).</summary>
    public bool PtyRefused { get; init; }
}

/// <summary>Connection lost during the command (network, node restarted): the command was run, its outcome is unknown.</summary>
internal sealed class NodeShellInterruptedException(string message, Exception? inner = null) : Exception(message, inner);
