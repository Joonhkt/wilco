using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Connection to Proxmox (datacenters and PBS servers): call timeouts, failover between entry nodes, memory of shared
///     reads.
/// </summary>
public static class ProxmoxSettings
{
    public static readonly SettingDefinition CallTimeoutSeconds = new(
        "proxmox.delai.appel", SettingGroups.Proxmox, "Délai d'un appel à Proxmox",
        "Temps de réponse laissé à un datacenter ou un PBS pour un appel ordinaire.",
        SettingType.Integer, "20", Min: 5, Max: 300, Unit: "s", Order: 10);

    /// <summary>
    ///     Reads covering several datacenters: beyond this, the datacenter is called "slow, not read" and the others are displayed without
    ///     waiting for it (<c>SlowReads</c>). Never a write. Same default for every installation.
    /// </summary>
    public static readonly SettingDefinition SlowSeconds = new(
        "proxmox.delai.lent", SettingGroups.Proxmox, "Délai d'un datacenter avant de le dire lent",
        "Lectures de plusieurs datacenters à la fois (accueil, Inventaire, rapports, MCP) : au-delà, le datacenter est dit « lent, non lu » et les autres s'affichent sans l'attendre. Une écriture n'est jamais coupée.",
        SettingType.Integer, "10", Min: 1, Max: 300, Unit: "s", Order: 15);

    // A 12 s call would only leave a Debug line.
    public static readonly SettingDefinition SlowCallSeconds = new(
        "proxmox.journal.appel-lent", SettingGroups.Proxmox, "Appel à Proxmox noté lent",
        "Au-delà, l'appel (chemin, nœud d'entrée, durée) est écrit en avertissement dans le journal de l'API.",
        SettingType.Integer, "5", Min: 1, Max: 300, Unit: "s", Order: 16);

    public static readonly SettingDefinition TestTimeoutSeconds = new(
        "proxmox.delai.test", SettingGroups.Proxmox, "Délai du test de connexion",
        "Temps laissé au bouton Tester d'un datacenter ou d'un PBS.",
        SettingType.Integer, "15", Min: 2, Max: 120, Unit: "s", Order: 20);

    public static readonly SettingDefinition OtherWilcoHours = new(
        "proxmox.ajout.autre-wilco", SettingGroups.Proxmox, "Ajout d'un Proxmox : autre {app} actif",
        "Un autre {app} y a agi depuis moins de temps : l'ajout demande une confirmation. Au-delà, un avertissement.",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "h", Order: 25);

    public static readonly SettingDefinition ConnectTimeoutSeconds = new(
        "proxmox.connexion.delai", SettingGroups.Proxmox, "Délai d'ouverture d'une connexion",
        "Temps laissé à un nœud pour accepter une connexion.",
        SettingType.Integer, "10", Min: 1, Max: 60, Unit: "s", RequiresRestart: true, Order: 30);

    public static readonly SettingDefinition FallbackConnectTimeoutSeconds = new(
        "proxmox.connexion.delai-secours", SettingGroups.Proxmox, "Délai d'ouverture d'une connexion (avec URL de secours)",
        "Avec des URL de secours : délai de connexion avant de passer au nœud suivant.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "s", RequiresRestart: true, Order: 40);

    public static readonly SettingDefinition EntryCooldownSeconds = new(
        "proxmox.secours.mise-a-l-ecart", SettingGroups.Proxmox, "Nœud d'entrée en panne mis à l'écart",
        "Durée pendant laquelle une URL qui refuse la connexion n'est plus essayée (sauf si toutes le sont).",
        SettingType.Integer, "30", Min: 5, Max: 3600, Unit: "s", Order: 50);

    // Public: the "the main URL does not answer" banner of a datacenter page says when it is retried.
    public static readonly SettingDefinition PrimaryRetrySeconds = new(
        "proxmox.secours.retour-principale", SettingGroups.Proxmox, "Retour à l'URL principale",
        "Intervalle auquel l'URL principale est retentée quand une URL de secours sert.",
        SettingType.Integer, "120", Min: 10, Max: 3600, Unit: "s", Public: true, Order: 60);

    public static readonly SettingDefinition ResourcesCacheSeconds = new(
        "proxmox.cache.ressources", SettingGroups.Proxmox, "Inventaire d'un datacenter gardé",
        "Réutilisation de l'inventaire d'un datacenter entre pages ; toute modification le relit.",
        SettingType.Integer, "4", Min: 1, Max: 60, Unit: "s", Order: 70);

    // A 12 s cluster/resources would freeze all the pages waiting for it.
    public static readonly SettingDefinition DisplayPatienceSeconds = new(
        "proxmox.cache.patience", SettingGroups.Proxmox, "Attente d'un inventaire relu",
        "Une page attend la relecture de l'inventaire au plus ce délai, puis affiche le précédent pendant qu'elle continue ; une modification attend toujours le frais.",
        SettingType.Integer, "2", Min: 1, Max: 20, Unit: "s", Order: 75);

    public static readonly SettingDefinition ClusterStatusCacheSeconds = new(
        "proxmox.cache.etat-cluster", SettingGroups.Proxmox, "État du cluster et de Ceph gardé",
        "Durée de réutilisation de l'état du cluster, de sa version et de Ceph (dashboard, Datacenters, Ceph).",
        SettingType.Integer, "30", Min: 1, Max: 600, Unit: "s", Order: 80);

    public static readonly SettingDefinition SdnCacheSeconds = new(
        "proxmox.cache.reseaux-sdn", SettingGroups.Proxmox, "Réseaux SDN gardés",
        "Durée de réutilisation des VNets SDN proposés pour la carte réseau d'une VM.",
        SettingType.Integer, "60", Min: 1, Max: 600, Unit: "s", Order: 85);

    public static readonly SettingDefinition TokenRightsTimeoutSeconds = new(
        "proxmox.droits.delai", SettingGroups.Proxmox, "Droits du jeton : délai d'une lecture",
        "Temps laissé à chaque lecture de « Vérifier les droits » ; au-delà, le droit est affiché « Non vérifié » sans bloquer les autres.",
        SettingType.Integer, "6", Min: 2, Max: 60, Unit: "s", Order: 90);

    public static readonly SettingDefinition TokenRightsParallel = new(
        "proxmox.droits.lectures-paralleles", SettingGroups.Proxmox, "Droits du jeton : lectures en parallèle",
        "Chemins lus en même temps par « Vérifier les droits » (quelques processus seulement répondent sur un nœud Proxmox).",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "lectures", Order: 91);

    public static readonly SettingDefinition TokenRightsMaxPaths = new(
        "proxmox.droits.chemins-max", SettingGroups.Proxmox, "Droits du jeton : chemins profonds lus",
        "Chemins plus profonds que les nœuds et stockages (VM, zones SDN, pools) où une ACL existe, lus par « Vérifier les droits ».",
        SettingType.Integer, "40", Min: 0, Max: 500, Unit: "chemins", Order: 92);

    public static readonly SettingDefinition CertificateRestartSeconds = new(
        "proxmox.certificat.attente", SettingGroups.Proxmox, "Attente du nouveau certificat d'un nœud",
        "Après l'import d'un certificat sur le nœud dont l'empreinte est épinglée : temps laissé au nœud pour le servir avant de réépingler.",
        SettingType.Integer, "20", Min: 5, Max: 120, Unit: "s", Order: 93);
}
