using System.Globalization;
using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Page of the "Task" window: object, function, datacenter and result of a task, read from its operation
///     number when it has one (launched here), otherwise from the Proxmox task (launched in Proxmox: scheduling, root@pam). Pure core.
/// </summary>
public static class TaskWindowRules
{
    /// <summary>Task that has a Proxmox log (UPID); an operation done by the guest agent has none.</summary>
    public static bool HasLog(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.Upid.StartsWith("UPID:", StringComparison.Ordinal);
    }

    /// <summary>"11 · VM dev-web-01 (101)"; without a number: "dev-web-01 (101)", the raw target, otherwise the node.</summary>
    public static string Object(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        var target = task.TargetName is { Length: > 0 } name
            ? task.TargetId is { Length: > 0 } id && id != name ? $"{name} ({id})" : name
            : task.TargetId is { Length: > 0 } raw ? raw : task.Node;
        return OperationNumber.TryParse(task.OperationNumber, out var number) && OperationCatalog.ObjectLabel(number.Code.Object) is { } label
            ? $"{number.Code.Object} · {label} {target}"
            : target;
    }

    /// <summary>"13 · restart"; without a number or label: the type in plain words and the raw type ("Backup (vzdump)").</summary>
    public static string Function(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (OperationNumber.TryParse(task.OperationNumber, out var number)
            && (OperationCatalog.FunctionLabel(number.Code) ?? OperationCatalog.FamilyLabel(number.Code)) is { } label)
            return $"{number.Code.Function} · {label}";
        return TaskDisplay.TypeLabel(task.Type) is { } typeLabel
            ? string.Format(CultureInfo.CurrentCulture, Messages.TaskWindow_TypeWithRaw, typeLabel, task.Type)
            : task.Type;
    }

    /// <summary>"1 · Paris DC1" (datacenter number read from that of the operation), otherwise the name alone.</summary>
    public static string Datacenter(TaskDto task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return OperationNumber.TryParse(task.OperationNumber, out var number) ? $"{number.Datacenter} · {task.DatacenterName}" : task.DatacenterName;
    }

    /// <summary>"running · 49 %", "Succeeded in 41 s", "Warnings in 3 s", "Failed after 4 s".</summary>
    public static string Result(TaskDto task, TaskState state, double? fraction, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        var duration = TaskDisplay.Duration(state == TaskState.Running ? task with { State = TaskState.Running } : task with { State = state }, now);
        return state switch
        {
            TaskState.Running => fraction is { } f
                ? string.Format(CultureInfo.CurrentCulture, Messages.TaskWindow_RunningPercent, (int)Math.Round(Math.Clamp(f, 0, 1) * 100))
                : Messages.TaskWindow_Running,
            TaskState.Ok => string.Format(CultureInfo.CurrentCulture, Messages.TaskWindow_Ok, duration),
            TaskState.Warning => string.Format(CultureInfo.CurrentCulture, Messages.TaskWindow_Warning, duration),
            _ => string.Format(CultureInfo.CurrentCulture, Messages.TaskWindow_Error, duration)
        };
    }
}
