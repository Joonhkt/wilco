using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>"Add a node" assistant (new host): network rollback, default NTP servers.</summary>
public static class NouvelHoteSettings
{
    public static readonly SettingDefinition NetworkRevertSeconds = new(
        "hotes.nouveau.reseau.retour", SettingGroups.Operations, "Nouveau nœud : retour arrière du réseau",
        "Sans « Garder » dans ce délai (ou si l'accès est perdu), le nouveau nœud revient seul à son ancienne configuration réseau.",
        SettingType.Integer, "120", Min: NodeSshRules.NetRevertMinSeconds, Max: NodeSshRules.NetRevertMaxSeconds, Unit: "s", Order: 225);

    public static readonly SettingDefinition NtpServers = new(
        "hotes.nouveau.ntp", SettingGroups.Operations, "Nouveau nœud : serveurs NTP par défaut",
        "Serveurs NTP posés quand ceux des autres nœuds ne se lisent pas (séparés par des virgules).",
        SettingType.Text, "pool.ntp.org", Max: 200, Order: 226);

    public static readonly SettingDefinition Dns = new(
        "hotes.nouveau.dns", SettingGroups.Operations, "Nouveau nœud : DNS par défaut",
        "Domaine de recherche puis un à trois serveurs DNS (« domaine,serveur,serveur »), posés quand aucun nœud n'a de DNS à copier. Vide : aucun DNS proposé.",
        SettingType.Text, "", Max: 200, Order: 227);
}
