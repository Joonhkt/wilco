using Entities.Models;

namespace Entities.Settings;

/// <summary>Node hardware read again for the Load report and the MCP tool <c>list_nodes</c>: retention time and nodes read at the same time.</summary>
public static class MaterielCacheSettings
{
    public static readonly SettingDefinition CacheMinutes = new(
        "operations.materiel.cache", SettingGroups.Operations, "Matériel des nœuds : durée de garde",
        "Rapport Charge et outil list_nodes de Claude : le matériel d'un nœud (processeur, mémoire, disques, KSM) est gardé ce temps avant d'être relu. 0 : toujours relu.",
        SettingType.Integer, "60", Min: 0, Max: 1440, Unit: "min", Order: 509);

    public static readonly SettingDefinition ParallelNodes = new(
        "operations.materiel.noeuds-paralleles", SettingGroups.Operations, "Rapport Charge : nœuds lus en même temps",
        "Nœuds dont le matériel et le KSM sont lus en même temps pour le rapport Charge.",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "nœuds", Order: 510);
}
