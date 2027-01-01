namespace Entities.Services;

/// <summary>
///     "Run" a read command suggested by the AI: "run-readonly &lt;where&gt;,&lt;word&gt;,&lt;word&gt;…" runs again on the node
///     exactly the checks of <see cref="AiCommandRules.ReadOnlyTokens" /> (function <c>ro_check</c>) before running anything: strict
///     allowlist, every word checked, no shell (no eval, no sh -c: the words are passed as is). Where: "host" (the node),
///     "ct&lt;n&gt;" (pct exec in the container), "vm&lt;n&gt;" (qm guest exec, the QEMU agent of the VM). Bounded output (the
///     beginning, the end for dmesg), 20 s at most, then the line "wilco-exit=&lt;code&gt;": the script always answers 0 once the
///     command is accepted (2 remains the refusal). Messages in ASCII.
/// </summary>
public static partial class NodeSshRules
{
    /// <summary>First version of the script that knows "run-readonly".</summary>
    public const int AiReadOnlySince = 33;
}
