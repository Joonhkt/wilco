using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>Network report (Reports › Network): re-read, parallel reads, ports to check, jumps.</summary>
public static class ReseauSettings
{
    public static readonly SettingDefinition RefreshSeconds = new(
        "interface.rapports.reseau.relecture", SettingGroups.Interface, "Relecture du rapport Réseau",
        "Intervalle de relecture en fond du rapport Réseau (lu aussi au démarrage). « Relire maintenant » relit aussitôt.",
        SettingType.Integer, "600", Min: 60, Max: 86400, Unit: "s", Public: true, Order: 80);

    public static readonly SettingDefinition ParallelReads = new(
        "interface.rapports.reseau.lectures-paralleles", SettingGroups.Interface, "Lectures simultanées du rapport Réseau",
        "VM lues en même temps par datacenter pour le rapport Réseau.",
        SettingType.Integer, "8", Min: 1, Max: 32, Unit: "VM", Order: 81);

    public static readonly SettingDefinition ClientPrefixLength = new(
        "interface.rapports.reseau.prefixe-client", SettingGroups.Interface, "Lettres du nom de client dans les noms de VM",
        "Lettres communes aux noms de VM d'un VLAN qui donnent le client (ex. : 3). 0 : jamais.",
        SettingType.Integer, "0", Min: 0, Max: 10, Unit: "lettres", Order: 82);

    public static readonly SettingDefinition SensitivePorts = new(
        "interface.rapports.reseau.ports-sensibles", SettingGroups.Interface, "Ports à vérifier dans le rapport Réseau",
        "Ports signalés « à vérifier » quand le pare-feu PVE les ouvre à toutes les sources (séparés par des virgules).",
        SettingType.Text, "22, 3389, 8006", Max: 200, Order: 83);

    public static readonly SettingDefinition RoutesEnabled = new(
        "interface.rapports.reseau.rebonds.actifs", SettingGroups.Interface, "Rebonds du rapport Réseau",
        "Après chaque lecture du rapport Réseau, chaque nœud trace le chemin vers les autres sites (clé SSH).",
        SettingType.Boolean, "true", Order: 84);

    public static readonly SettingDefinition RouteHops = new(
        "interface.rapports.reseau.rebonds.sauts", SettingGroups.Interface, "Rebonds : sauts au plus",
        "Sauts au plus d'un traceroute (le script s'arrête à 30).",
        SettingType.Integer, "15", Min: 1, Max: NodeSshRules.RouteMaxHops, Unit: "sauts", Order: 85);

    public static readonly SettingDefinition RouteWaitSeconds = new(
        "interface.rapports.reseau.rebonds.attente", SettingGroups.Interface, "Rebonds : attente d'une réponse",
        "Attente de chaque saut ; un saut muet est noté « * ».",
        SettingType.Integer, "2", Min: 1, Max: NodeSshRules.RouteMaxWait, Unit: "s", Order: 86);

    public static readonly SettingDefinition RouteTargets = new(
        "interface.rapports.reseau.rebonds.cibles", SettingGroups.Interface, "Rebonds : cibles par nœud",
        "Cibles tracées par nœud (passerelles d'abord, puis PBS).",
        SettingType.Integer, "8", Min: 1, Max: NodeSshRules.RouteMaxTargets, Unit: "cibles", Order: 87);

    public static readonly SettingDefinition RouteTimeoutSeconds = new(
        "interface.rapports.reseau.rebonds.duree", SettingGroups.Interface, "Rebonds : durée maximale par nœud",
        "Au-delà, les rebonds d'un nœud sont gardés tels quels et la lecture passe au suivant.",
        SettingType.Integer, "120", Min: 10, Max: 900, Unit: "s", Order: 88);

    public static readonly SettingDefinition RouteParallelNodes = new(
        "interface.rapports.reseau.rebonds.paralleles", SettingGroups.Interface, "Rebonds : nœuds lus en même temps",
        "Nœuds qui tracent leurs rebonds en même temps.",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "nœuds", Order: 89);

    public static readonly SettingDefinition FirewallTimeoutSeconds = new(
        "interface.rapports.reseau.pare-feu.delai", SettingGroups.Interface, "Tunnels des pare-feu : délai d'une lecture",
        "Durée maximale de lecture des tunnels IPsec d'un pare-feu (API ou SSH) ; au-delà, « non lu ».",
        SettingType.Integer, "20", Min: 5, Max: 120, Unit: "s", Order: 90);

    public static readonly SettingDefinition FirewallParallel = new(
        "interface.rapports.reseau.pare-feu.paralleles", SettingGroups.Interface, "Tunnels des pare-feu : pare-feu lus en même temps",
        "Pare-feu lus en même temps après chaque lecture du rapport Réseau.",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "pare-feu", Order: 91);

    public static readonly SettingDefinition FirewallLogLines = new(
        "interface.pare-feu.journal.lignes", SettingGroups.Interface, "Pare-feu : lignes du journal",
        "Dernières lignes du journal du pare-feu lues pour un nœud ou une VM (onglet Pare-feu).",
        SettingType.Integer, "50", Min: 10, Max: 1000, Unit: "lignes", Order: 94);

    public static readonly SettingDefinition UnifiTimeoutSeconds = new(
        "interface.rapports.reseau.unifi.delai", SettingGroups.Interface, "UniFi : délai d'un appel",
        "Durée maximale d'un appel à un contrôleur UniFi.",
        SettingType.Integer, "20", Min: 5, Max: 120, Unit: "s", Order: 92);

    public static readonly SettingDefinition UnifiMaxClients = new(
        "interface.rapports.reseau.unifi.clients", SettingGroups.Interface, "UniFi : clients lus au plus",
        "Clients lus au plus par contrôleur UniFi (pages de 200) pour trouver le port de chaque hôte.",
        SettingType.Integer, "2000", Min: 200, Max: 20000, Unit: "clients", Order: 93);
}
