using Entities.Models;

namespace Entities.Settings;

/// <summary>UI: drop-down lists (checkbox filters and single-choice lists).</summary>
public static class ListSettings
{
    public static readonly SettingDefinition SearchThreshold = new(
        "interface.listes.recherche", SettingGroups.Interface, "Recherche dans les listes déroulantes",
        "Valeurs au-delà desquelles une liste déroulante a une recherche. 0 : toujours.",
        SettingType.Integer, "8", Min: 0, Max: 1000, Unit: "valeurs", Public: true, Order: 100);
}
