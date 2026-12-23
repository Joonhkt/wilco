using Entities.Models;

namespace Entities.Settings;

/// <summary>Pending config changes (at next restart): background reading for the inventory, tooltip.</summary>
public static class ConfigAttenteSettings
{
    public static readonly SettingDefinition RefreshMinutes = new(
        "interface.inventaire.config-attente", SettingGroups.Interface, "Relecture des changements de config en attente",
        "Intervalle de lecture en fond des changements de config en attente des VM en marche (inventaire). La fiche relit à l'ouverture.",
        SettingType.Integer, "5", Min: 1, Max: 120, Unit: "min", Public: true, Order: 65);

    public static readonly SettingDefinition ParallelReads = new(
        "interface.inventaire.config-attente-lectures", SettingGroups.Interface, "Lectures simultanées de la config en attente",
        "VM lues en même temps par datacenter pour les changements de config en attente.",
        SettingType.Integer, "4", Min: 1, Max: 32, Unit: "lectures", Order: 66);

    public static readonly SettingDefinition TooltipMax = new(
        "interface.inventaire.config-attente-infobulle", SettingGroups.Interface, "Changements montrés dans l'infobulle de la config en attente",
        "Changements de config en attente listés au survol (inventaire, fiche VM) ; au-delà, « et N autres ».",
        SettingType.Integer, "5", Min: 1, Max: 50, Unit: "changements", Public: true, Order: 67);
}
