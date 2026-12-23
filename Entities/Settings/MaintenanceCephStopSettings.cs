using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Maintenance and Ceph: before stopping a node, the guard asks Ceph whether its OSDs and monitor
///     can stop ("ok-to-stop"), and the node's active MDS hands over to a standby.
/// </summary>
public static class MaintenanceCephStopSettings
{
    public static readonly SettingDefinition AskCeph = new(
        "maintenance.ceph.arret-sur", SettingGroups.Operations, "Maintenance : demander à Ceph avant d'arrêter un nœud",
        "Avant un redémarrage ou un arrêt, la garde demande à Ceph si les OSD et le moniteur du nœud peuvent s'arrêter (ok-to-stop, par la clé SSH) ; un refus fait attendre comme un PG dégradé. Sans la clé, les contrôles habituels décident seuls.",
        SettingType.Boolean, "true", Order: 239);

    public static readonly SettingDefinition MdsHandOver = new(
        "maintenance.ceph.mds-bascule", SettingGroups.Operations, "Maintenance : passer le MDS actif à un secours",
        "Avant un redémarrage ou un arrêt, le MDS actif du nœud passe la main à un MDS de secours (par la clé SSH) : CephFS ne se met pas en pause. Sans secours, la maintenance le dit et continue.",
        SettingType.Boolean, "true", Order: 239);
}
