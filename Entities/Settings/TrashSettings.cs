using Entities.Models;

namespace Entities.Settings;

/// <summary>Bin: how long a deleted object stays restorable.</summary>
public static class TrashSettings
{
    // An item that has not been restored after this delay is erased.
    public static readonly SettingDefinition RetentionDays = new(
        "interface.corbeille.duree", SettingGroups.Interface, "Corbeille : durée",
        "Jours pendant lesquels un objet supprimé (mur, profil de pare-feu, programmation, thème, sonde) reste dans la corbeille ; passé ce délai, il est effacé pour de bon.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 64);
}
