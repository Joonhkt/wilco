using System.Globalization;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Entities.Settings;
using Wilco.Services;

namespace Wilco.Shared.Components.Proxmox;

/// <summary>
///     Log of a task shown on screen (log window, panel of the task timeline): reading, re-reading while the task
///     runs (setting "Refresh of a running task's log"), right of the token to stop a PBS task started by another
///     identity, text copied for a ticket and interruption (confirmation with the target datacenter and its arming). The component that
///     shows it passes its <c>InvokeAsync</c> (re-reading on the render thread) and its refresh.
/// </summary>
internal sealed class TaskLogSession(
    IProxmoxApiClient api,
    IDialogService dialogs,
    IToastService toasts,
    PublicSettingsState settings,
    AccessState access,
    Func<Func<Task>, Task> dispatch,
    Action changed) : IDisposable
{
    private Timer? _Timer;
    private bool _Disposed;

    public TaskDto? Task { get; private set; }
    public TaskLogDto? Log { get; private set; }
    public ErrorDetail? Error { get; private set; }

    /// <summary>PBS task of another identity than the token, which lacks Sys.Modify on /system/tasks (rights diagnostic): stop refused.</summary>
    public PbsPrivilegeCheckDto? StopMissing { get; private set; }

    /// <summary>Progress of a running task read from its log (phase, percentage, speed); null once finished.</summary>
    public TaskProgress? Progress => Log is { State: TaskState.Running } log && Task is { } task
        ? TaskProgressParser.Read(log, DateTimeOffset.UtcNow - task.StartedAt)
        : null;

    /// <summary>Task that Proxmox no longer knows (log erased, old link): the window says "Task not found".</summary>
    public bool Missing => Error?.Code == ApiErrorCodes.TaskNotFound;

    /// <summary>State read from the log (fresher than the list), otherwise that of the task.</summary>
    public TaskState State => Log?.State ?? Task?.State ?? TaskState.Running;

    /// <summary>Stop is offered: task running according to its log, outside "view as".</summary>
    public bool CanStop => Log?.State == TaskState.Running && Task is not null && !access.IsViewingAs;

    /// <summary>Roles that allow stopping: "Operate the PBS servers" for a PBS task, otherwise "Stop tasks".</summary>
    public string StopRoles => Task is { } task ? StopRolesOf(task) : UserRoles.StopTasks;

    /// <summary>Roles that allow stopping this task (log, timeline, "Stop" button of My tasks).</summary>
    public static string StopRolesOf(TaskDto task) => task.EndpointKind == EndpointKind.Pbs ? UserRoles.OperatePbs : UserRoles.StopTasks;

    /// <summary>Title of the Stop button (reason of the refusal of a PBS task started outside the application).</summary>
    public string StopTitle => StopMissing is { } missing && Task is not null
        ? string.Format(CultureInfo.CurrentCulture, Messages.Ui_TaskStop_PbsRefused, Task.ProxmoxUser, missing.Privilege, missing.Path)
        : Messages.Ui_TaskStop_Hint;

    /// <summary>Shows the log of <paramref name="task" /> and reads it again while it runs.</summary>
    public async Task OpenAsync(TaskDto task)
    {
        StopTimer();
        Task = task;
        Log = null;
        Error = null;
        StopMissing = null;
        changed();
        await System.Threading.Tasks.Task.WhenAll(LoadAsync(), LoadStopRightAsync(task));
        var period = TimeSpan.FromSeconds(Math.Max(1, await settings.GetIntegerAsync(TasksSettings.LogRefreshSeconds)));
        // Window closed, other task opened or component destroyed during these readings: no orphan timer (never stopped).
        if (_Disposed || !ReferenceEquals(Task, task))
            return;
        StopTimer();
        _Timer = new Timer(_ => _ = dispatch(async () =>
        {
            if (ShouldReload)
                await LoadAsync();
        }), null, period, period);
    }

    /// <summary>
    ///     Read again on each round: task running according to its log, or log never read yet after a temporary outage (the API was restarting);
    ///     never on a definitive refusal (right, task unknown to Proxmox).
    /// </summary>
    internal bool ShouldReload => Log?.State == TaskState.Running || (Log is null && Error?.Code is null or ApiErrorCodes.TransportError or ApiErrorCodes.InternalError or ApiErrorCodes.DatabaseUnavailable);

    /// <summary>Operation without a Proxmox task (file written by the guest agent): the page alone, nothing to read again.</summary>
    public Task ShowWithoutLogAsync(TaskDto task)
    {
        StopTimer();
        Task = task;
        Log = null;
        Error = null;
        StopMissing = null;
        changed();
        return System.Threading.Tasks.Task.CompletedTask;
    }

    /// <summary>No more re-reading (window closed, other task chosen).</summary>
    public void Close()
    {
        StopTimer();
        Task = null;
        Log = null;
        Error = null;
        StopMissing = null;
    }

    /// <summary>Task header then its log, computed on click: the log of a running task grows with each re-reading.</summary>
    public string CopyText() => Task is null ? "" : ClipboardText.TaskLog(Task, Log);

    public async Task StopAsync()
    {
        if (Task is { } task && await StopTaskAsync(api, dialogs, toasts, task))
            await LoadAsync();
    }

    /// <summary>
    ///     Stops a task: confirmation with the target datacenter and its arming, then the stop (audited by the API). The same action from the
    ///     log, the timeline and My tasks; true if the task was stopped.
    /// </summary>
    public static async Task<bool> StopTaskAsync(IProxmoxApiClient api, IDialogService dialogs, IToastService toasts, TaskDto task)
    {
        var kind = task.EndpointKind;
        var endpoint = kind == EndpointKind.Pbs ? await api.GetPbsServerAsync(task.DatacenterId) : await api.GetDatacenterAsync(task.DatacenterId);
        var protection = endpoint.Data?.Protection ?? DatacenterProtection.Production;
        var confirmed = await dialogs.ConfirmAsync(new ConfirmDialogRequest(Messages.Ui_TaskStop_Title,
            string.Format(CultureInfo.CurrentCulture, Messages.Ui_TaskStop_Message, TaskDisplay.Title(task)), Messages.Ui_TaskStop_Confirm, Danger: true,
            Target: new OperationTarget(new DatacenterRef(task.DatacenterId, task.DatacenterName, protection), TaskDisplay.Title(task), kind, Passkey: PasskeyPlan.ForCode(OperationCodes.ForStopTask(task.Type, task.TargetId, kind))), Icon: CommandIcons.Interrupt));
        if (!confirmed)
            return false;

        var response = await api.StopTaskAsync(task.DatacenterId, task.Upid);
        if (response.Success)
            return true;
        toasts.ShowError(response.Error, Messages.Ui_TaskStop_Failed);
        return false;
    }

    public void Dispose()
    {
        _Disposed = true;
        StopTimer();
    }

    private async Task LoadAsync()
    {
        if (Task is not { } task)
            return;
        var response = await api.GetTaskLogAsync(task.DatacenterId, task.Upid);
        if (Task?.Upid != task.Upid)
            return;
        if (response.Success)
        {
            Log = response.Data;
            Error = null;
        }
        else
            Error = response.Error;
        changed();
    }

    /// <summary>
    ///     Running PBS task: the diagnostic of the token's rights (kept a few minutes by the API) says whether it can stop it. Unreadable:
    ///     button active, PBS will decide.
    /// </summary>
    private async Task LoadStopRightAsync(TaskDto task)
    {
        if (task is not { EndpointKind: EndpointKind.Pbs, State: TaskState.Running } || access.IsViewingAs)
            return;
        var rights = await api.GetPbsAccessAsync(task.DatacenterId);
        if (Task?.Upid != task.Upid)
            return;
        StopMissing = rights.Success ? PbsPrivileges.MissingTaskStop(rights.Data, task.ProxmoxUser) : null;
        changed();
    }

    private void StopTimer()
    {
        _Timer?.Dispose();
        _Timer = null;
    }
}
