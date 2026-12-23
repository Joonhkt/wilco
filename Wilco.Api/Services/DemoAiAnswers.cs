using Entities.Resources;
using Entities.Services;

namespace Wilco.Api.Services;

/// <summary>Main families of alerts that the demo can explain, each with its simulated answer.</summary>
public enum DemoAiTopic
{
    Default,
    TaskFailed,
    Backup,
    Ceph,
    Capacity,
    NodeOffline,
    Certificate
}

/// <summary>
///     Pure core of the simulated "Explain" answers in the demo (no key): a specific answer for each main family of alert (failed
///     task, backup, Ceph, capacity and RAM, node offline, certificate), read from the check and the object type of the message sent
///     (<see cref="Entities.Services.AiExplainRules.UserPrompt" />); otherwise a general answer.
/// </summary>
internal static class DemoAiAnswers
{
    private const string CheckLine = "Vérification : ";
    private const string KindLine = "Type d'objet : ";

    /// <summary>
    ///     Simulated answer for the message sent to the model: the explanation of the family, then one or two solutions (the offered action
    ///     that fits, a read command); on "It doesn't work", other leads, never those already proposed.
    /// </summary>
    public static string For(string? userPrompt)
    {
        var (check, kind) = Parse(userPrompt);
        var topic = Topic(check, kind);
        if (userPrompt?.Contains(Messages.Ai_Fix_Tried, StringComparison.Ordinal) == true)
        {
            var next = _Retries.Where(r => !userPrompt.Contains(AiFixRules.Separator + r.Value, StringComparison.Ordinal)).Take(AiFixRules.MaxSolutions).ToList();
            return string.Join('\n', [Messages.Ai_Demo_Retry, .. next.Select(r => $"{r.Word}: {r.Title()}{AiFixRules.Separator}{r.Value}")]);
        }

        var lines = new List<string> { Text(topic) };
        // Offered action: the demo offers one for a failed power task, a stopped or locked VM of a client.
        if (Solution(topic, check, userPrompt) is { } action)
            lines.Add($"{AiFixRules.ActionWord}: {action}");
        var (title, command) = Command(topic, userPrompt);
        lines.Add($"{AiFixRules.CommandWord}: {title}{AiFixRules.Separator}{command}");
        return string.Join('\n', lines);
    }

    // Leads for "It doesn't work", in order: the first one not yet proposed.
    private static readonly (string Word, Func<string> Title, string Value)[] _Retries =
    [
        (AiFixRules.CommandWord, () => Messages.Ai_Demo_FixNodeStatus, "pvesh get /nodes/{noeud}/status"),
        (AiFixRules.LinkWord, () => Messages.Ai_Demo_FixHealth, "sante"),
        (AiFixRules.CommandWord, () => Messages.Ai_Demo_FixNodeTasks, "pvesh get /nodes/{noeud}/tasks --limit 10"),
        (AiFixRules.LinkWord, () => Messages.Ai_Demo_FixTasks, "taches"),
        (AiFixRules.CommandWord, () => Messages.Ai_Demo_FixJournal, "journalctl -n 50 --no-pager")
    ];

    /// <summary>Read command proposed for each family.</summary>
    private static (string Title, string Command) Command(DemoAiTopic topic, string? userPrompt) => topic switch
    {
        // The VM configuration only when the explanation targets one ("fiche-vm" screen offered).
        DemoAiTopic.TaskFailed when userPrompt?.Contains(AiFixRules.ScreenKeys[Entities.Models.AiScreen.Guest], StringComparison.Ordinal) == true =>
            (Messages.Ai_Demo_FixConfig, "qm config {vmid}"),
        DemoAiTopic.Backup or DemoAiTopic.Capacity => (Messages.Ai_Demo_FixStorage, "pvesm status"),
        DemoAiTopic.Ceph => (Messages.Ai_Demo_FixCeph, "ceph -s"),
        DemoAiTopic.NodeOffline => (Messages.Ai_Demo_FixCluster, "pvecm status"),
        DemoAiTopic.Certificate => (Messages.Ai_Demo_FixCert, "pvenode cert info"),
        _ => (Messages.Ai_Demo_FixJournal, "journalctl -n 50 --no-pager")
    };

    /// <summary>Family of an alert from its check ("tasks-failed", "ceph.pg_degraded"…) and its object type ("Task" of a job).</summary>
    public static DemoAiTopic Topic(string? check, string? kind)
    {
        var id = (check ?? "").Trim().ToLowerInvariant();
        if (id.StartsWith("tasks-", StringComparison.Ordinal) || string.Equals(kind?.Trim(), "Tâche", StringComparison.OrdinalIgnoreCase))
            return DemoAiTopic.TaskFailed;
        if (id.StartsWith("backups-", StringComparison.Ordinal) || id.StartsWith("pbs-", StringComparison.Ordinal)
            || id.StartsWith("replication-", StringComparison.Ordinal))
            return DemoAiTopic.Backup;
        if (id.StartsWith("ceph", StringComparison.Ordinal))
            return DemoAiTopic.Ceph;
        if (id.StartsWith("capacity-", StringComparison.Ordinal) || id is "storage-full" || id.StartsWith("node-ram", StringComparison.Ordinal)
            || id.StartsWith("node-peak", StringComparison.Ordinal) || id is "node-cpu")
            return DemoAiTopic.Capacity;
        if (id is "node-offline" or "dc-unreachable" or "dc-quorum" || id.StartsWith("quorum-", StringComparison.Ordinal))
            return DemoAiTopic.NodeOffline;
        return id is "certificate" ? DemoAiTopic.Certificate : DemoAiTopic.Default;
    }

    public static string Text(DemoAiTopic topic) => topic switch
    {
        DemoAiTopic.TaskFailed => Messages.Ai_Demo_TaskFailed,
        DemoAiTopic.Backup => Messages.Ai_Demo_Backup,
        DemoAiTopic.Ceph => Messages.Ai_Demo_Ceph,
        DemoAiTopic.Capacity => Messages.Ai_Demo_Capacity,
        DemoAiTopic.NodeOffline => Messages.Ai_Demo_NodeOffline,
        DemoAiTopic.Certificate => Messages.Ai_Demo_Certificate,
        _ => Messages.Ai_Demo_Default
    };

    /// <summary>
    ///     Simulated action (a word of <see cref="Entities.Services.AiSolutionRules.Keys" />): run a failed power task again
    ///     (start: start; shutdown: force stop; reboot: reboot), start a stopped VM of a client, unlock a
    ///     locked VM from Health, if the message offers actions; null otherwise.
    /// </summary>
    public static string? Solution(DemoAiTopic topic, string? check, string? userPrompt)
    {
        if (userPrompt?.Contains($"{AiFixRules.ActionWord}: <", StringComparison.Ordinal) != true)
            return null;
        var type = (check ?? "").Trim();
        // Alert of a VM (Health, client page): stopped VM of a client → start; locked VM → unlock.
        if (topic != DemoAiTopic.TaskFailed && type is not ("client-vm-stopped" or "vm-locked"))
            return null;
        string? key = type switch
        {
            "client-vm-stopped" => "demarrer",
            "vm-locked" => "debloquer",
            "qmstart" or "vzstart" => "demarrer",
            "qmshutdown" or "vzshutdown" => "forcer-arret",
            "qmreboot" or "vzreboot" => "redemarrer",
            _ => null
        };
        return key is not null && userPrompt.Contains(key, StringComparison.Ordinal) ? key : null;
    }

    private static (string? Check, string? Kind) Parse(string? userPrompt)
    {
        string? check = null, kind = null;
        foreach (var line in (userPrompt ?? "").Split('\n'))
        {
            if (line.StartsWith(CheckLine, StringComparison.Ordinal))
                check = line[CheckLine.Length..];
            else if (line.StartsWith(KindLine, StringComparison.Ordinal))
                kind = line[KindLine.Length..];
        }

        return (check, kind);
    }

    /// <summary>
    ///     Simulated answer to "Ask the AI" of the Load report: a few leads per requested axis, in the expected format ("## Axis"
    ///     then "- "). The aliases (dc-1, node-1, vm-1) are restored as for a real answer.
    /// </summary>
    public static string LoadAdvice(IReadOnlyList<Entities.Models.LoadRecAxis> axes) => string.Join("\n\n", axes.Distinct().Order().Select(axis =>
        $"## {axis}\n" + string.Join('\n', LoadAdviceLines(axis).Select(line => "- " + line))));

    /// <summary>Simulated answer to "Ask the AI" of a capacity tile: a few lines on the requested axis, in the interface language.</summary>
    public static string CapacityAdvice(Entities.Models.LoadAxis axis) => axis switch
    {
        Entities.Models.LoadAxis.Cpu => $"- {Messages.Ai_Demo_CapacityAdvice_Cpu_1}\n- {Messages.Ai_Demo_CapacityAdvice_Cpu_2}",
        Entities.Models.LoadAxis.Ram => $"- {Messages.Ai_Demo_CapacityAdvice_Ram_1}\n- {Messages.Ai_Demo_CapacityAdvice_Ram_2}",
        Entities.Models.LoadAxis.Storage => $"- {Messages.Ai_Demo_CapacityAdvice_Storage_1}\n- {Messages.Ai_Demo_CapacityAdvice_Storage_2}",
        _ => $"- {Messages.Ai_Demo_CapacityAdvice_Io_1}\n- {Messages.Ai_Demo_CapacityAdvice_Io_2}"
    };

    // Read at each call: the language of the person asking, not that of startup.
    private static string[] LoadAdviceLines(Entities.Models.LoadRecAxis axis) => axis switch
    {
        Entities.Models.LoadRecAxis.Configuration => [Messages.Ai_Demo_LoadAdvice_Configuration_1, Messages.Ai_Demo_LoadAdvice_Configuration_2],
        Entities.Models.LoadRecAxis.Cpu => [Messages.Ai_Demo_LoadAdvice_Cpu_1, Messages.Ai_Demo_LoadAdvice_Cpu_2],
        Entities.Models.LoadRecAxis.Ram => [Messages.Ai_Demo_LoadAdvice_Ram_1, Messages.Ai_Demo_LoadAdvice_Ram_2],
        Entities.Models.LoadRecAxis.Storage => [Messages.Ai_Demo_LoadAdvice_Storage_1, Messages.Ai_Demo_LoadAdvice_Storage_2],
        Entities.Models.LoadRecAxis.Network => [Messages.Ai_Demo_LoadAdvice_Network_1, Messages.Ai_Demo_LoadAdvice_Network_2],
        Entities.Models.LoadRecAxis.Hardware => [Messages.Ai_Demo_LoadAdvice_Hardware_1, Messages.Ai_Demo_LoadAdvice_Hardware_2],
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, null)
    };
}
