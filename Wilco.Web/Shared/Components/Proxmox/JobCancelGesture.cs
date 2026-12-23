using System.Globalization;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Services;

namespace Wilco.Shared.Components.Proxmox;

/// <summary>
///     "Stop" a job: the same confirmation everywhere (operation page, My tasks, step tree), which names the target datacenter
///     and its protection (TEST, production); stopping writes nothing to Proxmox, hence no arming.
/// </summary>
internal static class JobCancelGesture
{
    /// <summary>Confirmation of a job; without a datacenter read, the window has no target.</summary>
    public static ConfirmDialogRequest Request(JobDto job, DatacenterDto? datacenter)
    {
        ArgumentNullException.ThrowIfNull(job);
        var target = datacenter is null ? null
            : new OperationTarget(new DatacenterRef(datacenter.Id, datacenter.Name, datacenter.Protection), job.Title, ArmingRequired: false);
        return new ConfirmDialogRequest(Messages.Ui_SousTaches_CancelTitle, string.Format(CultureInfo.CurrentCulture, Messages.Ui_SousTaches_CancelMessage, job.Title),
            Messages.Ui_SousTaches_CancelConfirm, Danger: true, Target: target, Icon: CommandIcons.Interrupt);
    }

    /// <summary>Confirms then stops; refused: failure toast; succeeded: toast only if <paramref name="toastOnSuccess" /> (a line that changes already says it).</summary>
    public static async Task RunAsync(IProxmoxApiClient api, IDialogService dialogs, IToastService toasts, JobDto job, bool toastOnSuccess)
    {
        var datacenter = (await api.GetDatacenterAsync(job.DatacenterId)).Data;
        if (!await dialogs.ConfirmAsync(Request(job, datacenter)))
            return;
        var response = await api.CancelJobAsync(job.Id);
        if (!response.Success)
            toasts.ShowError(response.Error, Messages.Ui_SousTaches_CancelFailed);
        else if (toastOnSuccess)
            toasts.ShowInfo(string.Format(CultureInfo.CurrentCulture, Messages.Ui_SousTaches_Cancelled, job.Title));
    }
}
