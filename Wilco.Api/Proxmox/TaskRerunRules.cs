using System.Globalization;

namespace Wilco.Api.Proxmox;

/// <summary>What "Retry" redoes for a failed task (Health).</summary>
public enum TaskRerunKind
{
    Backup,
    Start,
    Replication
}

/// <summary>Retryable task: the action, the targeted VM and, for a replication, the job.</summary>
public sealed record TaskRerun(TaskRerunKind Kind, int VmId, string? JobId = null);

/// <summary>
///     Failed tasks Health knows how to redo (pure core): backup of a VM (<c>vzdump</c>), start (<c>qmstart</c>, <c>vzstart</c>),
///     replication (<c>pvesr</c>, id "vm-job"). A migration is not one of them: its target is not in the task.
/// </summary>
public static class TaskRerunRules
{
    public static TaskRerun? Of(string? type, string? id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        if (type == "pvesr")
        {
            var dash = id.IndexOf('-', StringComparison.Ordinal);
            return dash > 0 && int.TryParse(id.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out var vm)
                ? new TaskRerun(TaskRerunKind.Replication, vm, id)
                : null;
        }

        if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var vmId))
            return null;
        return type switch
        {
            "vzdump" => new TaskRerun(TaskRerunKind.Backup, vmId),
            "qmstart" or "vzstart" => new TaskRerun(TaskRerunKind.Start, vmId),
            _ => null
        };
    }
}
