using Entities.Models;

namespace Entities.Settings;

/// <summary>VM services (inventory, VM page, Reports › Services): datacenters read, background re-read, new or gone, nodes at once.</summary>
public static class ServicesSettings
{
    public static readonly SettingDefinition Datacenters = new(
        "operations.services.datacenters", SettingGroups.Operations, "Services : datacenters lus",
        "Datacenters dont les services des VM sont lus (noms séparés par des virgules, * pour tous, vide : aucun).",
        SettingType.Text, "*", Max: 400, Order: 99);

    public static readonly SettingDefinition RefreshHours = new(
        "operations.services.intervalle", SettingGroups.Operations, "Services : relecture",
        "Intervalle de la lecture de toutes les VM, en fond ; une nouvelle VM est lue dès qu'elle apparaît.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Public: true, Order: 100);

    public static readonly SettingDefinition IdlePollSeconds = new(
        "operations.services.avancement.repos", SettingGroups.Operations, "Services : suivi hors lecture",
        "Intervalle auquel le rapport Services demande l'avancement quand aucune lecture ne tourne (2 s pendant une lecture).",
        SettingType.Integer, "30", Min: 5, Max: 300, Unit: "s", Public: true, Order: 100);

    public static readonly SettingDefinition RetryMinutes = new(
        "operations.services.nouvel-essai", SettingGroups.Operations, "Services : nouvel essai",
        "Délai avant de relire une VM restée illisible (agent absent, script du nœud à mettre à jour…).",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Order: 100);

    public static readonly SettingDefinition NewHours = new(
        "operations.services.nouveau", SettingGroups.Operations, "Services : nouveau ou disparu",
        "Durée pendant laquelle un service apparu est dit « nouveau », et un service qui n'écoute plus « disparu ».",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Order: 100);

    // No type by default.
    public static readonly SettingDefinition CustomTypes = new(
        "operations.services.types", SettingGroups.Operations, "Services : types personnalisés",
        "Types rangés en tête de Rapports › Services, chacun dans sa carte : « Nom : ports ou mots du nom », séparés par « ; » (« Supervision : 9100, 9090 »). Vide : aucun.",
        SettingType.Text, "", Max: 1000, Public: true, Order: 100);

    public static readonly SettingDefinition Parallel = new(
        "operations.services.simultanees", SettingGroups.Operations, "Services : nœuds lus à la fois",
        "Nœuds lus en même temps ; chacun lit ses VM l'une après l'autre.",
        SettingType.Integer, "4", Min: 1, Max: 20, Unit: "nœuds", Order: 101);

    public static readonly SettingDefinition LinksForgetDays = new(
        "operations.liens.oubli", SettingGroups.Operations, "Liens : délai d'oubli",
        "Un lien entre services non revu depuis ce délai disparaît de la vue Liens et de la fiche VM.",
        SettingType.Integer, "7", Min: 1, Max: 90, Unit: "j", Order: 102);

    public static readonly SettingDefinition LinksNamedAddresses = new(
        "operations.liens.adresses", SettingGroups.Operations, "Liens : adresses nommées",
        "Adresses hors VM montrées par leur nom dans les liens (« Guacamole=172.21.3.5, Supervision=172.21.3.8 »).",
        SettingType.Text, "", Max: 1000, Order: 102);

    public static readonly SettingDefinition LinksWilcoAddress = new(
        "operations.liens.wilco-adresse", SettingGroups.Operations, "Liens : adresse de {app} (forcée)",
        "Adresse montrée sous « {app} » dans les liens. Vide : lue sur un nœud par la clé SSH (script à jour).",
        SettingType.Text, "", Max: 45, Order: 102);

    public static readonly SettingDefinition LinksWilcoMinutes = new(
        "operations.liens.wilco-lecture", SettingGroups.Operations, "Liens : lecture de l'adresse de {app}",
        "Intervalle de la lecture, sur un nœud joint par la clé SSH, de l'adresse d'où se connecte {app} ; 0 : jamais.",
        SettingType.Integer, "60", Min: 0, Max: 1440, Unit: "min", Order: 102);

    public static readonly SettingDefinition LinksFirewallMinutes = new(
        "operations.liens.pare-feu", SettingGroups.Operations, "Liens : lecture des pare-feu",
        "Intervalle de la lecture des connexions en cours sur les pare-feu (Stormshield, pfSense, Shorewall) ; 0 : jamais.",
        SettingType.Integer, "15", Min: 0, Max: 1440, Unit: "min", Order: 102);

    public static readonly SettingDefinition LinksFirewallMax = new(
        "operations.liens.pare-feu-max", SettingGroups.Operations, "Liens : connexions lues par pare-feu",
        "Nombre de connexions lues au plus à chaque lecture d'un pare-feu.",
        SettingType.Integer, "5000", Min: 100, Max: 50000, Unit: "connexions", Order: 102);
}
