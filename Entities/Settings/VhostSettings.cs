using Entities.Models;

namespace Entities.Settings;

/// <summary>Health: "vhost max_mem_regions" advice, value read through the maintenance SSH key; nothing is applied.</summary>
public static class VhostSettings
{
    public static readonly SettingDefinition Enabled = new(
        "sante.vhost.actif", SettingGroups.Health, "Régions mémoire vhost",
        "Signale les nœuds dont vhost max_mem_regions est sous la valeur conseillée pour leur RAM et leur nombre de VM.",
        SettingType.Boolean, "true", Order: 340);
}
