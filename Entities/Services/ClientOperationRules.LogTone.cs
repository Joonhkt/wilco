using Entities.Models;

namespace Entities.Services;

// Tone of the Ansible log lines of a task launched for a client.
public static partial class ClientOperationRules
{
    /// <summary>
    ///     Tone of an Ansible log line: "PLAY [...]", "TASK [...]", "PLAY RECAP" (title), "ok:", "changed:", "fatal:" or
    ///     "failed:" (failure), "skipping:"; the rest as is.
    /// </summary>
    public static ClientLogTone LogTone(string? line)
    {
        var text = (line ?? "").TrimStart();
        if (text.StartsWith("TASK [", StringComparison.Ordinal) || text.StartsWith("PLAY [", StringComparison.Ordinal)
                                                                 || text.StartsWith("PLAY RECAP", StringComparison.Ordinal)
                                                                 || text.StartsWith("RUNNING HANDLER [", StringComparison.Ordinal))
            return ClientLogTone.Task;
        if (text.StartsWith("ok:", StringComparison.Ordinal))
            return ClientLogTone.Ok;
        if (text.StartsWith("changed:", StringComparison.Ordinal))
            return ClientLogTone.Changed;
        if (text.StartsWith("fatal:", StringComparison.Ordinal) || text.StartsWith("failed:", StringComparison.Ordinal)
                                                               || text.StartsWith("ERROR!", StringComparison.Ordinal))
            return ClientLogTone.Failed;
        return text.StartsWith("skipping:", StringComparison.Ordinal) ? ClientLogTone.Skipped : ClientLogTone.Plain;
    }
}
