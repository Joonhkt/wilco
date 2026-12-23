using Entities.Models;

namespace Entities.Settings;

/// <summary>Permissions: computation of effective rights.</summary>
public static class RightsSettings
{
    public static readonly SettingDefinition AccessCacheSeconds = new(
        "securite.droits.cache", SettingGroups.Security, "Mémoire des droits effectifs",
        "Mémoire des droits calculés d'une personne (groupes venus du fournisseur).",
        SettingType.Integer, "30", Min: 1, Max: 600, Unit: "s", Order: 40);

    // Read at each request: applies to the following requests.
    public static readonly SettingDefinition AdminRevocationHours = new(
        "securite.droits.retrait-admin", SettingGroups.Security, "Validité d'une demande de retrait d'admin",
        "Temps laissé à un autre admin pour confirmer le retrait d'un rôle d'admin ; au-delà, la demande expire et le rôle reste. Une demande d'accès n'expire pas : seul le lien de son mail cesse de servir.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 41);

    // Read at each request: applies to the following requests.
    public static readonly SettingDefinition AssistantMaxVms = new(
        "securite.droits.assistant-vm", SettingGroups.Security, "VM lues par l'assistant des droits",
        "Nombre de VM d'un pool dont l'assistant « Donner des droits » lit la configuration (stockages, réseaux, ISO) pour proposer ce qu'il lui faut ; au-delà, les autres sont ignorées.",
        SettingType.Integer, "40", Min: 1, Max: 500, Order: 42);
    // Read at each search.
    public static readonly SettingDefinition ObjectSearchLimit = new(
        "securite.droits.objets-recherche", SettingGroups.Security, "Objets montrés par la recherche",
        "Droits › Objets : objets montrés au plus par une recherche du sélecteur ; au-delà, préciser le nom ou la nature.",
        SettingType.Integer, "200", Min: 20, Max: 2000, Order: 43);

    // Read at each reading: applies to the following ones.
    public static readonly SettingDefinition ObjectReadCacheSeconds = new(
        "securite.droits.objets-cache", SettingGroups.Security, "Objets d'un datacenter gardés",
        "Droits › Objets : objets d'un datacenter (VM, pools, stockages, nœuds, ISO, réseaux) relus au plus une fois pendant ce temps pour marquer un membre « introuvable ».",
        SettingType.Integer, "60", Min: 0, Max: 600, Unit: "s", Order: 45);

    public static readonly SettingDefinition PoolChangeAlertDays = new(
        "securite.droits.perimetre-jours", SettingGroups.Security, "VM changées de pool : alerte gardée",
        "Santé et cloche : jours pendant lesquels une VM passée d'un pool à un autre, qui retire l'accès à des personnes ou des clés par un groupe d'objets, reste signalée.",
        SettingType.Integer, "7", Min: 1, Max: 90, Unit: "jours", Order: 44);
}
