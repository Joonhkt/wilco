using Entities.Models;

namespace Entities.Settings;

/// <summary>Windows Defender of a VM: state read again when the QEMU agent does not answer in time during the change.</summary>
public static class DefenderSettings
{
    public static readonly SettingDefinition RereadDelaySeconds = new(
        "operations.defender.relecture-delai", SettingGroups.Operations, "Windows Defender : attente avant de relire l'état",
        "Si l'agent QEMU ne répond pas à temps pendant le changement de la protection en temps réel, l'état est relu après ce délai pour savoir si le changement a bien été appliqué.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "s", Order: 511);

    public static readonly SettingDefinition RereadAttempts = new(
        "operations.defender.relecture-essais", SettingGroups.Operations, "Windows Defender : relectures de l'état",
        "Nombre de relectures de l'état après un délai de l'agent QEMU pendant le changement, avant de répondre que le délai a été trop long. 0 : aucune relecture.",
        SettingType.Integer, "3", Min: 0, Max: 10, Unit: "relectures", Order: 513);
}
