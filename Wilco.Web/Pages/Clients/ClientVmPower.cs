using System.Globalization;
using Entities.Interfaces;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Components;
using Wilco.Services;
using static Entities.Localization.Text;

namespace Wilco.Pages.Clients;

/// <summary>
///     Restart (or start, if it is stopped) a client's VM from its card or from its console (Support): the same window
///     everywhere, with the client's datacenter, the targeted client and VM, the arming offered through the client's route and, under the
///     message, the client's contact and maintenance window when they are known. Null if nothing was launched.
/// </summary>
internal static class ClientVmPower
{
    public static async Task<OperationResult?> RunAsync(GuestActionRunner runner, IProxmoxApiClient api, ClientDetailDto detail, ClientVmDto vm, PowerAction action,
        RenderFragment? notice = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(detail);
        ArgumentNullException.ThrowIfNull(vm);
        var restart = action == PowerAction.Reboot;
        var label = restart ? T("Redémarrer") : T("Démarrer");
        var message = restart
            ? T("Redémarrage propre de {0} par l'OS : les utilisateurs {1} perdent la connexion le temps du redémarrage.", vm.Name, DisplayFormat.Of(detail.Client.Name))
            : "";
        return await runner.RunAsync(
            new ConfirmDialogRequest(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Power_Title, label, vm.Name), message, label, Danger: restart,
                Target: new OperationTarget(detail.Datacenter, $"VM {vm.VmId} « {vm.Name} » · {detail.Client.Name}", Client: detail.Client.Code,
                    Passkey: PasskeyPlan.ForPower(action, vm.Type, vm.VmId)),
                Icon: CommandIcons.Power(action), Tone: ActionTones.Of(action), Notice: notice),
            () => api.ClientPowerAsync(detail.Client.Code, vm.VmId, action),
            $"{label} — {vm.Name}");
    }
}
