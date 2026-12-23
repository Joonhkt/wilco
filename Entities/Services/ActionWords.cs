using Entities.Models;
using Entities.Resources;

namespace Entities.Services;

/// <summary>
///     Name of a power action, the same everywhere (button, menu, confirmation, log), next to its color
///     (<see cref="ActionTones.Of(PowerAction)" />) and its icon (<see cref="CommandIcons.Power" />).
/// </summary>
public static class ActionWords
{
    /// <summary>"Start", "Shut down", "Force stop", "Reboot", "Reset", "Suspend", "Resume".</summary>
    public static string Of(PowerAction action) => action switch
    {
        PowerAction.Start => Messages.Power_Start,
        PowerAction.Shutdown => Messages.Power_Shutdown,
        PowerAction.Stop => Messages.Power_Stop,
        PowerAction.Reboot => Messages.Power_Reboot,
        PowerAction.Reset => Messages.Power_Reset,
        PowerAction.Suspend => Messages.Power_Suspend,
        PowerAction.Resume => Messages.Power_Resume,
        _ => action.ToString()
    };

    /// <summary>
    ///     Warning or detail of a power confirmation (empty if the action has none): forced stop, reset, clean shutdown and, for a
    ///     single VM, suspend. The inventory bulk bar says nothing about suspend (<paramref name="group" />).
    /// </summary>
    public static string Warning(PowerAction action, bool group = false) => action switch
    {
        PowerAction.Stop => Messages.Ui_Power_StopWarning,
        PowerAction.Reset => Messages.Ui_Power_ResetWarning,
        PowerAction.Shutdown => Messages.Ui_Power_ShutdownInfo,
        PowerAction.Suspend when !group => Messages.Ui_Power_SuspendInfo,
        _ => ""
    };

    /// <summary>
    ///     Confirmation in red: for a single VM, everything except start, suspend and resume; for a bulk action (<paramref name="group" />),
    ///     everything except start.
    /// </summary>
    public static bool Danger(PowerAction action, bool group = false) => group
        ? action != PowerAction.Start
        : GuestPowerRules.IsDestructive(action) || action is PowerAction.Shutdown or PowerAction.Reboot;

    /// <summary>Tone of the confirmation button for a single VM: red for a forced stop or a reset, otherwise the tone of the action.</summary>
    public static ActionTone Tone(PowerAction action) => GuestPowerRules.IsDestructive(action) ? ActionTone.Red : ActionTones.Of(action);

    /// <summary>Icon of the action (the same on the button, the menu and the confirmation).</summary>
    public static string Icon(PowerAction action) => CommandIcons.Power(action);
}
