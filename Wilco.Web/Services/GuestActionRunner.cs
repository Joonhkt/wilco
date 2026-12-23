using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;

namespace Wilco.Services;

/// <summary>
///     Runs an operation: confirmation (targeted datacenter recalled, arming offered if it is locked),
///     API call, toast, task tracking in the banner. The only door from the pages to a modification.
///     In "view as", nothing is run (read-only): the pages grey their buttons, this covers those that would remain.
/// </summary>
internal sealed class GuestActionRunner(IDialogService dialogs, IToastService toasts, HubService hub, AccessState access, ArmingGate gate)
{
    /// <summary>Delay and forced power-off chosen in the last validated "Shut down" confirmation; null without a choice. To be read within the call.</summary>
    public ShutdownOptions? ChosenShutdown => dialogs.Shutdown;

    /// <summary>Returns the result if the operation was started, null if it was cancelled or refused.</summary>
    public async Task<OperationResult?> RunAsync(ConfirmDialogRequest confirm, Func<Task<ApiResponse<OperationResult>>> call, string label)
    {
        if (RefusedWhileViewingAs() || !await dialogs.ConfirmAsync(confirm))
            return null;
        return await ExecuteAsync(call, label, retry: () => RunAsync(confirm, call, label));
    }

    /// <summary>
    ///     Like <see cref="RunAsync(ConfirmDialogRequest, Func{Task{ApiResponse{OperationResult}}}, string)" />, with the success message
    ///     of a modification without a task and its title ("Resources changed": compta2 is stopped, everything is taken into account).
    /// </summary>
    /// <remarks>
    ///     <paramref name="doneLink" />: an action offered in this message ("Restart now" after the QEMU agent changed on a running
    ///     VM), which opens its own window through the address of the VM page, after this one.
    /// </remarks>
    public async Task<OperationResult?> RunAsync(ConfirmDialogRequest confirm, Func<Task<ApiResponse<OperationResult>>> call, string label, string done,
        string doneTitle, ToastLink? doneLink = null)
    {
        if (RefusedWhileViewingAs() || !await dialogs.ConfirmAsync(confirm))
            return null;
        return await ExecuteAsync(call, label, done: done, doneTitle: doneTitle, doneLink: doneLink,
            retry: () => RunAsync(confirm, call, label, done, doneTitle, doneLink));
    }

    /// <summary>
    ///     Action run from a form that already carries the target and the arming (OperationTargetCard): no confirmation on top
    ///     ("only one window per action"), then call, toast and tracking like <see cref="RunAsync(ConfirmDialogRequest, Func{Task{ApiResponse{OperationResult}}}, string)" />.
    /// </summary>
    public Task<OperationResult?> RunInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label) =>
        InFormAsync(call, label);

    /// <summary>
    ///     Like <see cref="RunInFormAsync(Func{Task{ApiResponse{OperationResult}}}, string)" />, but a busy VM is handed back to the form
    ///     (<paramref name="onBusy" />: what it is running), which offers "Add after" in its footer, without a window on top.
    /// </summary>
    public Task<OperationResult?> RunInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, Action<string> onBusy) =>
        InFormAsync(call, label, onBusy: Required(onBusy));

    /// <summary>Like <see cref="RunInFormAsync(Func{Task{ApiResponse{OperationResult}}}, string)" />, with the given success message ("compta2 renamed to compta3").</summary>
    public Task<OperationResult?> RunInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, string done) =>
        InFormAsync(call, label, done);

    /// <summary>
    ///     Like <see cref="RunInFormAsync(Func{Task{ApiResponse{OperationResult}}}, string, string)" />, but a refusal is handed back to the form
    ///     (<paramref name="onError" />, shown in the window with its details) instead of a toast that the open window covers (its
    ///     "Details" button could not be clicked).
    /// </summary>
    public Task<OperationResult?> RunInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, string done, Action<ErrorDetail?> onError) =>
        InFormAsync(call, label, done, onError: Required(onError));

    /// <summary>
    ///     Like <see cref="RunInFormAsync(Func{Task{ApiResponse{OperationResult}}}, string)" />, but a refusal is handed back to the form
    ///     (<paramref name="onError" />, in the window with its details) instead of a toast that the open window covers.
    /// </summary>
    public Task<OperationResult?> RunInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, Action<ErrorDetail?> onError) =>
        InFormAsync(call, label, onError: Required(onError));

    /// <summary>Like <see cref="RunInFormAsync(Func{Task{ApiResponse{OperationResult}}}, string, Action{string})" />, a refusal other than "VM busy" being handed back to the form.</summary>
    public Task<OperationResult?> RunInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, Action<string> onBusy, Action<ErrorDetail?> onError) =>
        InFormAsync(call, label, onBusy: Required(onBusy), onError: Required(onError));

    /// <summary>
    ///     Like <see cref="RunInFormAsync(Func{Task{ApiResponse{OperationResult}}}, string, string, Action{ErrorDetail?})" />, for an action that returns
    ///     a value to the form (backup codes of root's 2FA, shown only once): refusal handed back to the form, success toast.
    /// </summary>
    public async Task<T?> RunValueInFormAsync<T>(Func<Task<ApiResponse<T>>> call, string label, string done, Action<ErrorDetail?> onError) where T : class
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(onError);
        using var sending = await EnterFormAsync(label);
        if (sending is null)
            return null;
        var response = await call();
        if (!response.Success || response.Data is null)
        {
            onError(response.Error);
            return null;
        }

        await ExecuteAsync(() => Task.FromResult(ApiResponse<OperationResult>.Ok(new OperationResult())), label, canAsk: false, done: done);
        return response.Data;
    }

    /// <summary>Like <see cref="RunQueuedInFormAsync(Func{Task{ApiResponse{OperationResult}}}, string)" />, a refusal being handed back to the form.</summary>
    public Task<OperationResult?> RunQueuedInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, Action<ErrorDetail?> onError) =>
        InFormAsync(call, label, onError: Required(onError), queued: true);

    /// <summary>Like <see cref="RunJobsInFormAsync(IReadOnlyList{ValueTuple{string, int, Func{Task{ApiResponse{JobDto}}}}}, string)" />, refusals being handed back to the form.</summary>
    public async Task<(int Succeeded, int Failed)?> RunJobsInFormAsync(IReadOnlyList<(string Name, int Count, Func<Task<ApiResponse<JobDto>>> Call)> calls,
        string label, Action<ErrorDetail?> onError)
    {
        ArgumentNullException.ThrowIfNull(calls);
        ArgumentNullException.ThrowIfNull(onError);
        using var sending = await EnterFormAsync(label);
        if (sending is null)
            return null;

        var failures = new List<string>();
        var (succeeded, failed) = await RunJobCallsAsync(calls, failures);
        // Nothing started: the refusal stays in the window, which stays open; otherwise the window closes and the summary goes out as a toast.
        if (failures.Count > 0 && succeeded == 0)
            onError(ErrorDetail.FromMessage(InventoryBulkRules.Summary(succeeded, failed), string.Join("\n", failures)));
        else
            Summarize(succeeded, failed, failures, label);
        return (succeeded, failed);
    }

    /// <summary>"Add after" from the footer of a form: the call is sent again with the agreement (a single pending action per VM).</summary>
    public Task<OperationResult?> RunQueuedInFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label) =>
        InFormAsync(call, label, queued: true);

    /// <summary>
    ///     One-click action, without a window (Start or Auto start on a test datacenter, item 13): call, toast and tracking like
    ///     <see cref="RunAsync(ConfirmDialogRequest, Func{Task{ApiResponse{OperationResult}}}, string)" />.
    /// </summary>
    public async Task<OperationResult?> RunNowAsync(Func<Task<ApiResponse<OperationResult>>> call, string label)
    {
        // Double-click: the second click leaves before the button is disabled on screen; the same action still in progress is not run again
        // (otherwise two starts of the same VM, the second one failing).
        if (RefusedWhileViewingAs())
            return null;
        using var sending = _Sending.TryEnter(label);
        return sending is null ? null : await ExecuteAsync(call, label);
    }

    /// <summary>Actions being sent in this circuit, in one click or from a form: a double-click does not run them again.</summary>
    private readonly RunningGestures _Sending = new();

    /// <summary>
    ///     Client operation run from a form that already carries the target and the arming: like <see cref="RunClientAsync{T}" />;
    ///     <paramref name="done" />: success message instead of "task started" (immediate save).
    /// </summary>
    public async Task<T?> RunClientInFormAsync<T>(Func<Task<ApiResponse<T>>> call, string label, string? done = null) where T : class
    {
        using var sending = await EnterFormAsync(label);
        return sending is null ? null : await ExecuteClientAsync(call, label, done);
    }

    /// <summary>
    ///     Like <see cref="RunClientInFormAsync{T}(Func{Task{ApiResponse{T}}}, string, string?, Action{ErrorDetail?})" />, but the success message
    ///     is taken from the result (<paramref name="doneOf" />); null: no toast (partial success, said in the window).
    /// </summary>
    public async Task<T?> RunClientInFormWithResultAsync<T>(Func<Task<ApiResponse<T>>> call, string label, Func<T, string?> doneOf, Action<ErrorDetail?> onError) where T : class
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(doneOf);
        ArgumentNullException.ThrowIfNull(onError);
        using var sending = await EnterFormAsync(label);
        if (sending is null)
            return null;
        var response = await call();
        if (!response.Success || response.Data is null)
        {
            onError(response.Error);
            return null;
        }

        if (doneOf(response.Data) is { } message)
            toasts.ShowSuccess(message);
        return response.Data;
    }

    /// <summary>
    ///     Like <see cref="RunClientInFormAsync{T}(Func{Task{ApiResponse{T}}}, string, string?)" />, but a refusal is handed back to the form
    ///     (<paramref name="onError" />, shown under the editor) instead of a toast that an open window would hide.
    /// </summary>
    public async Task<T?> RunClientInFormAsync<T>(Func<Task<ApiResponse<T>>> call, string label, string? done, Action<ErrorDetail?> onError) where T : class
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(onError);
        using var sending = await EnterFormAsync(label);
        if (sending is null)
            return null;
        var response = await call();
        if (!response.Success || response.Data is null)
        {
            onError(response.Error);
            return null;
        }

        // Job started (VM deletion, PBS groups…): tracked in the banner; the no. follows the message.
        if (response.Data is JobDto job)
            hub.TrackJob(job);
        ShowUntracked(response.Data, label, done);
        return response.Data;
    }

    /// <summary>
    ///     Message of an action that is not a task: "Restart — compta2: task started" or "…: done".
    /// </summary>
    private static string LaunchMessage(string label, bool started) =>
        string.Format(CultureInfo.CurrentCulture, started ? Messages.Ui_ActionStarted : Messages.Ui_ActionDone, label);

    /// <summary>
    ///     Result that My tasks does not show (neither job nor task: save, client operation tracked in its page): the given success
    ///     message, otherwise "started". A job never has a toast.
    /// </summary>
    private void ShowUntracked(object data, string label, string? done)
    {
        if (done is not null)
            toasts.ShowSuccess(done);
        else if (data is not JobDto)
            toasts.ShowSuccess(LaunchMessage(label, started: true));
    }

    /// <summary>
    ///     Action that starts a job (Docker): a confirmation, the call, tracking in the banner; a single toast per action, that of the end
    ///     of the job (or of the refusal), no extra "started".
    /// </summary>
    public async Task<JobDto?> RunJobAsync(ConfirmDialogRequest confirm, Func<Task<ApiResponse<JobDto>>> call, string label)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (RefusedWhileViewingAs() || !await dialogs.ConfirmAsync(confirm))
            return null;
        var response = await call();
        if (!response.Success || response.Data is null)
        {
            toasts.ShowError(response.Error, Failed(label), null, () => RunJobAsync(confirm, call, label));
            return null;
        }

        hub.TrackJob(response.Data);
        return response.Data;
    }

    /// <summary>Bulk action run from a form that already carries the target and the arming: like <see cref="RunBulkAsync" />.</summary>
    public async Task<BulkPowerResult?> RunBulkInFormAsync(Func<Task<ApiResponse<BulkPowerResult>>> call, string label, Func<BulkPowerItemResult, string> nameOf)
    {
        using var sending = await EnterFormAsync(label);
        return sending is null ? null : await ExecuteBulkAsync(call, label, nameOf);
    }

    /// <param name="call">API call.</param>
    /// <param name="label">Label of the action (toasts).</param>
    /// <param name="canAsk">
    ///     VM busy: offer to add the action after; false from a form that is still open (never a window
    ///     on top), the refusal then says what the VM is running.
    /// </param>
    /// <param name="done">Success message of a modification without a task ("compta2 renamed to compta3"); null: the usual message.</param>
    /// <param name="doneTitle">Title of this success message ("Resources changed"); null: the usual title.</param>
    /// <param name="doneLink">Action offered in this success message ("Restart now"); null: none.</param>
    /// <param name="onError">Refusal handed back to the open form instead of a toast; null: the usual toast.</param>
    /// <param name="retry">
    ///     "Retry" of the failure toast: the same action reopened through its confirmation window (target, arming); null: no
    ///     "Retry" (window still open, or action without a window: never a direct replay of a write).
    /// </param>
    private async Task<OperationResult?> ExecuteAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, bool canAsk = true, string? done = null,
        string? doneTitle = null, ToastLink? doneLink = null, Action<ErrorDetail?>? onError = null, Func<Task>? retry = null)
    {
        var response = await call();
        // VM busy: "the VM is already running X, add this action after it?"; accepted, the call is sent again with the agreement (only one pending).
        if (canAsk && response is { Success: false, Error.Code: ApiErrorCodes.GuestBusy } busy)
        {
            // The "add after" question replaces the delay and the retyped name of the first window: they are put back before the second call.
            var (typed, shutdown) = (dialogs.Typed, dialogs.Shutdown);
            if (!await dialogs.ConfirmAsync(new ConfirmDialogRequest(Messages.Ui_Queue_Title, $"{busy.Error!.Message} {Messages.Ui_Queue_Question}",
                    Messages.Ui_Queue_Confirm, Icon: "bi-hourglass-split")))
                return null;
            dialogs.SetConfirmResult(true, typed, shutdown);
            using (QueueConsent.Grant())
                response = await call();
        }

        if (!response.Success || response.Data is null)
        {
            // From a window: the refusal is rendered in the window (a toast would be under it, "Details" not clickable).
            if (onError is not null)
                onError(response.Error);
            else
                ShowFailure(response.Error, label, retry);
            return null;
        }

        // Operation started as a job (snapshots deleted then migration): tracked in the banner, start toast with its no.
        if (response.Data is { Job: { } job, Waiting: null })
        {
            hub.TrackJob(job);
            // My tasks shows the operation: no toast.
            return response.Data;
        }

        // VM locked: the operation waits for its release in a job (banner, in yellow, with its no.); a warning, not a success.
        if (response.Data is { Job: { } waiting })
        {
            hub.TrackJob(waiting);
            return response.Data;
        }

        hub.Track(response.Data.Task);
        // Done with a reservation: the warning instead of the success message.
        if (response.Data is { Task: null, Warning: { } warning })
        {
            toasts.ShowWarning(warning);
            return response.Data;
        }

        // Task tracked by My tasks: no toast. Without a task (configuration): the success message given by the form, if there is one.
        if (done is not null && response.Data.Task is null && doneLink is not null)
            toasts.Show(ToastType.Success, done, doneLink, doneTitle);
        else if (response.Data.Task is null)
            toasts.ShowSuccess(response.Data.Done ?? done ?? LaunchMessage(label, started: false), doneTitle);
        return response.Data;
    }

    /// <summary>
    ///     Client operation (catalog, destruction, deployment): same confirmation (client and datacenter recalled, code to retype,
    ///     arming depending on the operation), API call, toast. Tracking is done in the client page (Semaphore task), not in the banner.
    /// </summary>
    /// <returns>The result if the operation was started, null if it was cancelled or refused (error toast).</returns>
    /// <remarks>
    ///     <paramref name="done" />: success message instead of "task started" (immediate save); <paramref name="retryable" />
    ///     false: no "Retry" on a refusal (replaying an API refusal cannot succeed).
    /// </remarks>
    public async Task<T?> RunClientAsync<T>(ConfirmDialogRequest confirm, Func<Task<ApiResponse<T>>> call, string label, string? done = null, bool retryable = true) where T : class
    {
        if (RefusedWhileViewingAs() || !await dialogs.ConfirmAsync(confirm))
            return null;
        return await ExecuteClientAsync(call, label, done, retryable ? () => RunClientAsync(confirm, call, label, done, retryable) : null);
    }

    private async Task<T?> ExecuteClientAsync<T>(Func<Task<ApiResponse<T>>> call, string label, string? done = null, Func<Task>? retry = null) where T : class
    {
        var response = await call();
        if (!response.Success || response.Data is null)
        {
            ShowFailure(response.Error, label, retry);
            return null;
        }

        // Job started (tool, OSD…): counted as a launch, the banner opens for it; its no. follows the message.
        if (response.Data is JobDto job)
            hub.TrackJob(job);
        ShowUntracked(response.Data, label, done);
        return response.Data;
    }

    /// <summary>
    ///     Lab operation. Without confirmation (start, stop, snapshot…), unless the lab datacenter is locked: the
    ///     confirmation then opens to arm it (lab route), then the operation is run again. <paramref name="icon" />: icon of the
    ///     button of this arming confirmation (that of the page button, <see cref="Entities.Services.CommandIcons" />).
    /// </summary>
    /// <remarks><paramref name="started" />: action that starts Proxmox tasks (start, shut down): "task started" toast, never "done".</remarks>
    public async Task<LaboEnvironmentDto?> RunLaboAsync(ConfirmDialogRequest? confirm, OperationTarget target,
        Func<Task<ApiResponse<LaboEnvironmentDto>>> call, string label, string? icon = null, bool started = false)
    {
        if (RefusedWhileViewingAs() || (confirm is not null && !await dialogs.ConfirmAsync(confirm with { Target = target })))
            return null;

        // Without a window, nothing protects against a double-click: only one submission at a time.
        using var sending = confirm is null ? _Sending.TryEnter(label) : null;
        if (confirm is null && sending is null)
            return null;

        var response = await call();
        if (!response.Success && response.Error?.Code == ApiErrorCodes.DatacenterLocked && confirm is null)
        {
            if (!await dialogs.ConfirmAsync(new ConfirmDialogRequest(label, Messages.Ui_Labo_ArmFirst, label, Target: target, Icon: icon)))
                return null;
            response = await call();
        }

        // "Retry" only when the action has a window: otherwise it would be a direct replay of a write.
        return LaboResult(response, label, started, confirm is null ? null : () => RunLaboAsync(confirm, target, call, label, icon, started));
    }

    /// <summary>
    ///     Lab operation run from a form that already carries the target and the arming (New environment): no confirmation
    ///     on top, then toast like <see cref="RunLaboAsync" />.
    /// </summary>
    public async Task<LaboEnvironmentDto?> RunLaboInFormAsync(Func<Task<ApiResponse<LaboEnvironmentDto>>> call, string label)
    {
        using var sending = await EnterFormAsync(label);
        return sending is null ? null : LaboResult(await call(), label);
    }

    private LaboEnvironmentDto? LaboResult(ApiResponse<LaboEnvironmentDto> response, string label, bool started = false, Func<Task>? retry = null)
    {
        if (!response.Success || response.Data is null)
        {
            // Final refusal (state, cap): replaying would give the same refusal, no "Retry".
            ShowFailure(response.Error, label, response.Error?.Code == ApiErrorCodes.InvalidState ? null : retry);
            return null;
        }

        // Operation as a job: My tasks shows it. Otherwise (immediate save), the success toast.
        if (response.Data.JobId is null)
        {
            if (response.Data.Warning is { Length: > 0 } warning)
                toasts.ShowWarning(warning, label);
            else
                toasts.ShowSuccess(LaunchMessage(label, started));
        }

        return response.Data;
    }

    /// <summary>
    ///     Bulk action: same confirmation, then a summary toast (details of the failed VMs) and tracking of each task.
    ///     <paramref name="nameOf" /> gives the displayed name of a VM of the result.
    /// </summary>
    public async Task<BulkPowerResult?> RunBulkAsync(ConfirmDialogRequest confirm, Func<Task<ApiResponse<BulkPowerResult>>> call, string label,
        Func<BulkPowerItemResult, string> nameOf)
    {
        if (RefusedWhileViewingAs() || !await dialogs.ConfirmAsync(confirm))
            return null;
        return await ExecuteBulkAsync(call, label, nameOf, () => RunBulkAsync(confirm, call, label, nameOf));
    }

    /// <remarks><paramref name="retry" />: only when the whole action is refused; a partial failure is not replayed (the successful ones would be sent again).</remarks>
    private async Task<BulkPowerResult?> ExecuteBulkAsync(Func<Task<ApiResponse<BulkPowerResult>>> call, string label, Func<BulkPowerItemResult, string> nameOf,
        Func<Task>? retry = null)
    {
        var response = await call();
        if (!response.Success || response.Data is null)
        {
            ShowFailure(response.Error, label, retry);
            return null;
        }

        // A single summary toast: the successful end of each task does not make another one (a failure does).
        var result = response.Data;
        foreach (var item in result.Items)
            hub.Track(item.Task);

        // One bulk action, one no.: that of the launch, in short form after the summary.
        var summary = InventoryBulkRules.Summary(result.Succeeded, result.Failed);
        if (result.Failed > 0)
        {
            // Refusal before any task: the only toast kept; the started tasks are read in My tasks.
            var failures = string.Join("\n", result.Items.Where(i => !i.Success).Select(i => Text.T("{0} : {1}", nameOf(i), i.Error?.Message)));
            toasts.ShowError(ErrorDetail.FromMessage(summary, failures), label);
        }
        else if (result.Items.All(i => i.Task is null))
            toasts.ShowSuccess(summary);

        return result;
    }

    /// <summary>
    ///     Bulk action run in batches (Docker: one job per host, one step per container): a single confirmation (targets and arming),
    ///     then each call, each job tracked in the banner without a toast on successful end, and a single summary toast (details of the failed
    ///     batches). <c>Count</c>: items of the batch, counted in the summary.
    /// </summary>
    /// <returns>Items started and failed, or null if the action was cancelled or refused.</returns>
    public async Task<(int Succeeded, int Failed)?> RunJobsAsync(ConfirmDialogRequest confirm,
        IReadOnlyList<(string Name, int Count, Func<Task<ApiResponse<JobDto>>> Call)> calls, string label)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (RefusedWhileViewingAs() || !await dialogs.ConfirmAsync(confirm))
            return null;

        var failures = new List<string>();
        var (succeeded, failed) = await RunJobCallsAsync(calls, failures);
        return Summarize(succeeded, failed, failures, label, () => RunJobsAsync(confirm, calls, label));
    }

    /// <summary>
    ///     Bulk action as jobs run from a form that already carries the targets and the arming (bulk snapshot): like
    ///     <see cref="RunJobsAsync" />, without a confirmation on top; one job per datacenter, a single summary toast.
    /// </summary>
    /// <returns>Items started and failed, or null if the action was refused.</returns>
    public async Task<(int Succeeded, int Failed)?> RunJobsInFormAsync(IReadOnlyList<(string Name, int Count, Func<Task<ApiResponse<JobDto>>> Call)> calls,
        string label)
    {
        ArgumentNullException.ThrowIfNull(calls);
        using var sending = await EnterFormAsync(label);
        if (sending is null)
            return null;

        var failures = new List<string>();
        var (succeeded, failed) = await RunJobCallsAsync(calls, failures);
        return Summarize(succeeded, failed, failures, label);
    }

    /// <summary>
    ///     Mixed bulk action of the inventory (checked VMs and Docker containers): a single confirmation (cards of the datacenters of the VMs and
    ///     of the Docker hosts, arming), then the bulk action of the VMs (<paramref name="guestCall" />, tasks tracked) and one job per Docker
    ///     host, and a single summary toast. <paramref name="guestCount" />: VMs of the batch, counted as failed if the API refuses the whole batch.
    /// </summary>
    /// <returns>Items started and failed, or null if the action was cancelled or refused.</returns>
    public async Task<(int Succeeded, int Failed)?> RunMixedAsync(ConfirmDialogRequest confirm, Func<Task<ApiResponse<BulkPowerResult>>>? guestCall,
        int guestCount, Func<BulkPowerItemResult, string> nameOf, IReadOnlyList<(string Name, int Count, Func<Task<ApiResponse<JobDto>>> Call)> calls, string label)
    {
        ArgumentNullException.ThrowIfNull(nameOf);
        ArgumentNullException.ThrowIfNull(calls);
        if (RefusedWhileViewingAs() || !await dialogs.ConfirmAsync(confirm))
            return null;

        var failures = new List<string>();
        var (succeeded, failed) = (0, 0);
        if (guestCall is not null)
        {
            var response = await guestCall();
            if (response is { Success: true, Data: { } result })
            {
                foreach (var item in result.Items)
                    hub.Track(item.Task);
                succeeded += result.Succeeded;
                failed += result.Failed;
                failures.AddRange(result.Items.Where(i => !i.Success).Select(i => Text.T("{0} : {1}", nameOf(i), i.Error?.Message)));
            }
            else
            {
                failures.Add(response.Error?.Message ?? label);
                failed += guestCount;
            }
        }

        var (jobs, jobFailures) = await RunJobCallsAsync(calls, failures);
        return Summarize(succeeded + jobs, failed + jobFailures, failures, label, () => RunMixedAsync(confirm, guestCall, guestCount, nameOf, calls, label));
    }

    /// <summary>Each batch (one job per Docker host), tracked in the banner without a toast on successful end; a refused batch is noted.</summary>
    private async Task<(int Succeeded, int Failed)> RunJobCallsAsync(IReadOnlyList<(string Name, int Count, Func<Task<ApiResponse<JobDto>>> Call)> calls,
        List<string> failures)
    {
        var (succeeded, failed) = (0, 0);
        foreach (var (name, count, call) in calls)
        {
            var response = await call();
            if (response is { Success: true, Data: { } job })
            {
                hub.TrackJob(job);
                succeeded += count;
            }
            else
            {
                failures.Add(Text.T("{0} : {1}", name, response.Error?.Message));
                failed += count;
            }
        }

        return (succeeded, failed);
    }

    /// <summary>Summary of a batch: only a refusal (no task started) makes a toast, with the details; the rest is read in My tasks.</summary>
    /// <remarks><paramref name="retry" />: "Retry" only if nothing was sent (a replay would run the successful batches again).</remarks>
    private (int Succeeded, int Failed) Summarize(int succeeded, int failed, List<string> failures, string label, Func<Task>? retry = null)
    {
        var summary = InventoryBulkRules.Summary(succeeded, failed);
        // The started operations are read in My tasks; only refusals (no task) keep a toast.
        if (failures.Count == 0)
            return (succeeded, failed);
        var error = ErrorDetail.FromMessage(summary, string.Join("\n", failures));
        if (retry is not null && succeeded == 0)
            toasts.ShowError(error, label, null, retry);
        else
            toasts.ShowError(error, label);
        return (succeeded, failed);
    }

    private static string Failed(string label) => string.Format(CultureInfo.CurrentCulture, Messages.Ui_ActionFailed, label);

    /// <summary>Failure toast; with <paramref name="retry" />, the "Retry" button that reopens the action window.</summary>
    private void ShowFailure(ErrorDetail? error, string label, Func<Task>? retry)
    {
        if (retry is null)
            toasts.ShowError(error, Failed(label));
        else
            toasts.ShowError(error, Failed(label), null, retry);
    }

    /// <summary>
    ///     Core of the actions run from a window: arming of the window, call (with the "add after" agreement if <paramref name="queued" />),
    ///     busy VM handed to <paramref name="onBusy" />, then toast, tracking and refusal like <see cref="ExecuteAsync" />, never with any question.
    /// </summary>
    private async Task<OperationResult?> InFormAsync(Func<Task<ApiResponse<OperationResult>>> call, string label, string? done = null,
        Action<string>? onBusy = null, Action<ErrorDetail?>? onError = null, bool queued = false)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var sending = await EnterFormAsync(label);
        if (sending is null)
            return null;
        using var consent = queued ? QueueConsent.Grant() : null;
        var response = await call();
        if (onBusy is not null && response is { Success: false, Error.Code: ApiErrorCodes.GuestBusy } busy)
        {
            onBusy(busy.Error!.Message);
            return null;
        }

        return await ExecuteAsync(() => Task.FromResult(response), label, canAsk: false, done: done, onError: onError);
    }

    private static T Required<T>(T callback) where T : Delegate => callback ?? throw new ArgumentNullException(nameof(callback));

    /// <summary>
    ///     Action of a form: refused in "view as", otherwise the targets whose arming code is typed are armed first ("Confirm:
    ///     action" arms and runs in one go); a refused code is said in the target and the action is not run.
    /// </summary>
    /// <returns>The action taken (to give back at the end of the submission), or null if it is refused or already being sent (double-click).</returns>
    private async Task<IDisposable?> EnterFormAsync(string label)
    {
        if (RefusedWhileViewingAs())
            return null;
        var sending = _Sending.TryEnter(label);
        if (sending is null || await gate.ArmPendingAsync())
            return sending;
        sending.Dispose();
        return null;
    }

    /// <summary>"View as": read-only, the operation is not offered (the API would refuse it anyway).</summary>
    private bool RefusedWhileViewingAs()
    {
        if (!access.IsViewingAs)
            return false;
        toasts.ShowWarning(Messages.Error_ViewAs_ReadOnly);
        return true;
    }
}
