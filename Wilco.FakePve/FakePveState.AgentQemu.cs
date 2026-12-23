namespace Wilco.FakePve;

/// <summary>
///     QEMU agent in new VMs (SSH key script): "snippet-agent &lt;stockage&gt;" puts the agent snippet on a
///     storage that takes the "snippets" content (code 3 otherwise, like the script); a cloud-init image regenerated with a "cicustom"
///     whose snippet is missing fails (500), like Proxmox.
/// </summary>
public sealed partial class FakePveState
{
    /// <summary>File put by the script (NodeSshRules.AgentSnippetFile).</summary>
    private const string AgentSnippetFile = "wilco-agent.yaml";

    /// <summary>Snippets put in place: "node|storage" ("*|storage" for a shared storage).</summary>
    private readonly HashSet<string> _AgentSnippets = new(StringComparer.Ordinal);

    /// <summary>"snippet-agent &lt;stockage&gt;", or null if it is not this command.</summary>
    internal FakeShellAnswer? SnippetSsh(string node, string? command)
    {
        if (command is null || !command.StartsWith("snippet-agent", StringComparison.Ordinal))
            return null;
        var parts = command.Split(' ');
        if (Shell(node).Version < 28 || parts is not [_, var id] || !StorageIdRegex().IsMatch(id))
            return Refused(command);
        lock (_Lock)
        {
            var storage = _Storages.FirstOrDefault(s => s.Id == id && s.IsOn(node));
            if (storage is null || !storage.Accepts("snippets"))
                return new FakeShellAnswer(3, []) { Errors = [$"storage {id}: no snippets content on {node}"] };
            _AgentSnippets.Add($"{(storage.Shared ? "*" : node)}|{id}");
        }

        return new FakeShellAnswer(0, [$"snippet={id}:snippets/{AgentSnippetFile}"]);
    }

    /// <summary>Is the agent snippet in place on this storage, as seen from the node?</summary>
    internal bool HasAgentSnippet(string node, string storage)
    {
        lock (_Lock)
            return _AgentSnippets.Contains($"{node}|{storage}") || _AgentSnippets.Contains($"*|{storage}");
    }

    /// <summary>Snippets referenced by "cicustom" (user=, vendor=…) missing from the VM's node: the Proxmox error, null otherwise.</summary>
    private string? MissingSnippet(FakeGuest g)
    {
        foreach (var part in (g.Config.GetValueOrDefault("cicustom") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var volume = part.Split('=', 2) is [_, var v] ? v : part;
            if (volume.Split(':', 2) is [var storage, var path]
                && !(path == $"snippets/{AgentSnippetFile}" && HasAgentSnippet(g.Node, storage))
                && !(path == $"snippets/wilco-{g.VmId}-user.yaml" && UserDataOf(g.Node, storage, g.VmId) is not null))
                return $"volume '{volume}' does not exist";
        }

        return null;
    }
}
