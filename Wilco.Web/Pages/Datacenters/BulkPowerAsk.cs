using System.Globalization;
using Entities.Localization;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Services;

namespace Wilco.Pages.Datacenters;

/// <summary>
///     Start, restart or stop several VMs of a datacenter (datacenter page, node page): the label, the confirmation
///     (title, named VMs, target and arming, color of the action) and the request sent to the API, written only once.
/// </summary>
public static class BulkPowerAsk
{
    /// <summary>Names cited in the confirmation: beyond that, "…".</summary>
    private const int NamedGuests = 10;

    /// <summary>Label of an action on "all the VMs of the node": the singular sentence for a single VM, never "the 1 VMs".</summary>
    public static string AllOf(int count, string one, string many) => count == 1 ? one : many;

    public static string Label(PowerAction action) => action switch
    {
        PowerAction.Start => Messages.Power_Start,
        PowerAction.Reboot => Messages.Power_Reboot,
        _ => Messages.Power_Shutdown
    };

    /// <summary>"Stop 3 VMs: a, b, c": the confirmation sentence, with the first ten names.</summary>
    public static string Sentence(PowerAction action, IReadOnlyList<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var names = ObjectList.Block(InventoryBulkRules.Names([.. guests.Select(g => g.Name)], NamedGuests));
        return Text.AgreeWithCount(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Confirm, Label(action), guests.Count, names));
    }

    /// <summary>Confirmation of the action; <paramref name="message" /> replaces the sentence alone ("Start all" adds its notes to it).</summary>
    public static ConfirmDialogRequest Confirm(DatacenterRef datacenter, PowerAction action, IReadOnlyList<GuestSummary> guests, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        var label = Label(action);
        var target = new OperationTarget(datacenter, Text.AgreeWithCount(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Scope, guests.Count)),
            Passkey: Passkey(action, guests));
        return new ConfirmDialogRequest(string.Format(CultureInfo.CurrentCulture, Messages.Ui_Bulk_Title, label), message ?? Sentence(action, guests), label,
            Danger: action != PowerAction.Start, Target: target, Icon: CommandIcons.Power(action), Tone: ActionTones.Of(action),
            ShutdownChoice: action == PowerAction.Shutdown);
    }

    /// <summary>What the passkey signs: each of these VMs. "Start" is a job that follows their order, the other actions leave without a job.</summary>
    public static PasskeyPlan Passkey(PowerAction action, IReadOnlyList<GuestSummary> guests)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return PasskeyPlan.ForBulkPower([.. guests.Select(g => (g.Type, g.VmId))], asJob: action == PowerAction.Start);
    }

    /// <summary>The request sent; <paramref name="shutdown" />: the delay and forced power-off chosen in the "Shut down" confirmation.</summary>
    public static BulkPowerRequest Request(PowerAction action, IReadOnlyList<GuestSummary> guests, ShutdownOptions? shutdown = null)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return new BulkPowerRequest
        {
            Action = action, Targets = [.. guests.Select(g => new GuestTarget { DatacenterId = g.DatacenterId, VmId = g.VmId, Name = g.Name })],
            TimeoutSeconds = shutdown?.TimeoutSeconds, ForceStop = shutdown?.ForceStop ?? false
        };
    }

    /// <summary>VM name of a line of the report, its number if it is no longer in the list.</summary>
    public static string NameOf(IReadOnlyList<GuestSummary> guests, int vmId)
    {
        ArgumentNullException.ThrowIfNull(guests);
        return guests.FirstOrDefault(g => g.VmId == vmId)?.Name ?? vmId.ToString(CultureInfo.InvariantCulture);
    }
}
