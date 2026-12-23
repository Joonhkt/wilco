using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Clients space: datacenters of the clients, dashboard, last update, history of a client, tracking of launched operations,
///     rules of the deployment assistant.
/// </summary>
public static class ClientsSettings
{
    public static readonly SettingDefinition Datacenters = new(
        "clients.datacenters", SettingGroups.Clients, "Datacenters des clients",
        "Datacenters des clients, séparés par des virgules ; seuls leurs pools entrent au registre. Vide : aucun.",
        SettingType.Text, "", Max: 400, Order: 5);

    public static readonly SettingDefinition StateCacheSeconds = new(
        "clients.app.cache", SettingGroups.Clients, "Relecture des sauvegardes et des tâches Semaphore des clients",
        "Intervalle minimal entre deux lectures des sauvegardes et tâches Semaphore des pages clients. 0 : toujours.",
        SettingType.Integer, "60", Min: 0, Max: 3600, Unit: "s", Order: 50);

    public static readonly SettingDefinition UpdateTemplatePrefix = new(
        "clients.maj.modele", SettingGroups.Clients, "Début du nom des templates Semaphore de mise à jour",
        "Début du nom des templates de mise à jour (colonne « Dernière mise à jour »). Vide : non calculée.",
        SettingType.Text, "", Max: 60, Order: 60);

    public static readonly SettingDefinition ApplicationTag = new(
        "clients.etiquette-application", SettingGroups.Clients, "Étiquette de la VM de l'application",
        "Étiquette Proxmox qui désigne la VM de l'application d'un client, en plus de « app » et « application ».",
        SettingType.Text, "app", Max: 40, Order: 63);

    public static readonly SettingDefinition UpdateVersionVariable = new(
        "clients.maj.variable-version", SettingGroups.Clients, "Variable de la version cible des mises à jour",
        "Paramètre d'une « Mise à jour » qui porte la version, reprise par la fiche après réussite. Vide : jamais.",
        SettingType.Text, "version_cible", Max: 60, Order: 65);

    public static readonly SettingDefinition Channels = new(
        "clients.versions.canaux", SettingGroups.Clients, "Canaux de versions : Liste des canaux",
        "Nom, couleur et majeure de chaque canal, dans l'ordre d'affichage ; une version plus ancienne va à la plus petite majeure.",
        SettingType.Text, "", Max: 1000, Public: true, Order: 66);

    public static readonly SettingDefinition SemaphoreTasks = new(
        "clients.semaphore.taches", SettingGroups.Clients, "Tâches Semaphore lues pour les clients",
        "Tâches Semaphore les plus récentes lues pour la dernière mise à jour et l'historique des clients.",
        SettingType.Integer, "200", Min: 20, Max: 200, Order: 70);

    public static readonly SettingDefinition HistoryLines = new(
        "clients.historique.lignes", SettingGroups.Clients, "Lignes de l'historique d'un client",
        "Lignes au plus de l'onglet Historique d'une fiche client (audit, tâches Proxmox et Semaphore).",
        SettingType.Integer, "150", Min: 20, Max: 1000, Order: 80);

    public static readonly SettingDefinition AutomaticAccounts = new(
        "clients.historique.automatiques", SettingGroups.Clients, "Comptes automatiques",
        "Comptes affichés « Automatique » dans l'historique d'un client, séparés par des virgules.",
        SettingType.Text, "system, " + Entities.Constants.Product.Id + ", semaphore", Max: 400, Order: 82);

    public static readonly SettingDefinition SummaryLines = new(
        "clients.fiche.lignes", SettingGroups.Clients, "Lignes par bloc de la synthèse d'un client",
        "Lignes au plus de « Dernières opérations » dans la synthèse d'une fiche client.",
        SettingType.Integer, "5", Min: 1, Max: 20, Public: true, Order: 85);

    public static readonly SettingDefinition RunWatchSeconds = new(
        "clients.operations.suivi", SettingGroups.Clients, "Suivi des tâches lancées pour les clients",
        "Intervalle de relecture des tâches Semaphore des clients, même sans page ouverte.",
        SettingType.Integer, "5", Min: 2, Max: 300, Unit: "s", Order: 90);

    public static readonly SettingDefinition RunsShown = new(
        "clients.operations.lancements", SettingGroups.Clients, "Tâches montrées dans l'onglet Opérations d'un client",
        "Tâches lancées depuis l'application listées dans l'onglet Opérations d'une fiche client, en cours d'abord.",
        SettingType.Integer, "20", Min: 5, Max: 200, Order: 100);

    public static readonly SettingDefinition DeployEnvironment = new(
        "clients.deploiement.environnement", SettingGroups.Clients, "Environnement Semaphore des règles de déploiement",
        "Environnement Semaphore des règles de l'assistant de déploiement. Lu, jamais modifié.",
        SettingType.Text, "", Max: 100, Order: 110);

    public static readonly SettingDefinition NetworkZone = new(
        "clients.reseau.zone", SettingGroups.Clients, "Réseau des clients : zone SDN",
        "Zone SDN de Proxmox où OpenTofu crée les VLAN des zones d'un nouveau client.",
        SettingType.Text, "clients", Max: 8, Order: 111);

    public static readonly SettingDefinition NetworkZones = new(
        "clients.reseau.zones", SettingGroups.Clients, "Réseau des clients : zones",
        "Les 3 zones du réseau d'un client, « nom:suffixe » séparés par « ; », dans l'ordre : la première reçoit le pare-feu, la deuxième l'application, la troisième la base. Le suffixe (6 lettres ou chiffres au plus) suivi du n° du client nomme le VNet de la zone.",
        SettingType.Text, "Security:sec;Front:front;Back:back", Max: 200, Order: 133);

    public static readonly SettingDefinition NetworkVlanBase = new(
        "clients.reseau.base-vlan", SettingGroups.Clients, "Réseau des clients : base des VLAN",
        "VLAN d'une zone : base + 10 × n° du client + rang de la zone (1 à 3).",
        SettingType.Integer, "2000", Min: 0, Max: 3101, Order: 134);

    public static readonly SettingDefinition NetworkPrefix = new(
        "clients.reseau.prefixe", SettingGroups.Clients, "Réseau des clients : préfixe des plages",
        "Deux premiers octets « A.B » des plages : la zone Z du client n° N a la plage A.(B + Z).N.0/24, passerelle en .1.",
        SettingType.Text, "172.16", Max: 7, Order: 135);

    public static readonly SettingDefinition NetworkSemaphoreTemplate = new(
        "clients.reseau.template-semaphore", SettingGroups.Clients, "Réseau des clients : template Semaphore",
        "Template OpenTofu de Semaphore qui déploie le réseau d'un client ; il doit attendre la confirmation du plan avant d'appliquer.",
        SettingType.Text, "", Max: 100, Order: 112);

    public static readonly SettingDefinition NetworkTerrakubeOrganization = new(
        "clients.reseau.organisation-terrakube", SettingGroups.Clients, "Réseau des clients : organisation Terrakube",
        "Organisation Terrakube qui garde l'espace de travail de chaque client (« cl- » suivi de son n°).",
        SettingType.Text, "", Max: 100, Order: 113);

    public static readonly SettingDefinition NetworkTerrakubeTemplate = new(
        "clients.reseau.modele-terrakube", SettingGroups.Clients, "Réseau des clients : modèle de job Terrakube",
        "Modèle de job Terrakube lancé pour le réseau d'un client : plan, approbation, puis application.",
        SettingType.Text, "", Max: 100, Order: 114);

    public static readonly SettingDefinition NetworkModuleRepository = new(
        "clients.reseau.depot-module", SettingGroups.Clients, "Réseau des clients : dépôt du module OpenTofu",
        "Dépôt git du module « réseau d'un client », donné à l'espace de travail Terrakube créé pour un nouveau client. Vide : Terrakube ne crée pas d'espace.",
        SettingType.Text, "", Max: 300, Order: 115);

    public static readonly SettingDefinition NetworkModuleFolder = new(
        "clients.reseau.dossier-module", SettingGroups.Clients, "Réseau des clients : dossier du module",
        "Dossier du module dans son dépôt.",
        SettingType.Text, "/", Max: 200, Order: 116);

    public static readonly SettingDefinition NetworkModuleBranch = new(
        "clients.reseau.branche-module", SettingGroups.Clients, "Réseau des clients : branche du module",
        "Branche (ou étiquette) du module, figée pour tous les clients.",
        SettingType.Text, "main", Max: 100, Order: 117);

    public static readonly SettingDefinition DeployRulesValidated = new(
        "clients.deploiement.regles-validees", SettingGroups.Clients, "Règles de déploiement validées",
        "Règles de Semaphore vérifiées : retire le bandeau « règles à valider » de l'assistant.",
        SettingType.Boolean, "false", Order: 120);

    public static readonly SettingDefinition MachineSizeS = new(
        "clients.machines.taille-s", SettingGroups.Clients, "Machines des clients : taille S",
        "Cœurs, Go de RAM et Go de disque d'une machine S de « Composer un environnement », séparés par « / ».",
        SettingType.Text, "1/2/20", Max: 20, Order: 121);

    public static readonly SettingDefinition MachineSizeM = new(
        "clients.machines.taille-m", SettingGroups.Clients, "Machines des clients : taille M",
        "Cœurs, Go de RAM et Go de disque d'une machine M, séparés par « / ».",
        SettingType.Text, "2/4/40", Max: 20, Order: 122);

    public static readonly SettingDefinition MachineSizeL = new(
        "clients.machines.taille-l", SettingGroups.Clients, "Machines des clients : taille L",
        "Cœurs, Go de RAM et Go de disque d'une machine L, séparés par « / ».",
        SettingType.Text, "4/8/80", Max: 20, Order: 123);

    public static readonly SettingDefinition PackageSemaphoreTemplate = new(
        "clients.paquets.template-semaphore", SettingGroups.Clients, "Paquets d'application : template Semaphore",
        "Playbook Ansible de Semaphore qui télécharge un paquet, vérifie sa somme et lance la commande de sa fiche sur une machine du client.",
        SettingType.Text, "", Max: 100, Order: 124);

    public static readonly SettingDefinition PackageMaxMegabytes = new(
        "clients.paquets.taille-max", SettingGroups.Clients, "Paquets d'application : taille maximale",
        "Taille au-delà de laquelle une archive de paquet n'est pas téléchargée.",
        SettingType.Integer, "500", Min: 1, Max: 4096, Unit: "Mo", Order: 125);

    public static readonly SettingDefinition PackageCheckTemplate = new(
        "clients.paquets.template-verification", SettingGroups.Clients, "Paquets d'application : template de vérification",
        "Playbook Ansible de Semaphore qui télécharge un paquet sans l'installer et rend sa somme SHA-256 et sa fiche (marques WILCO_PAQUET_SHA256= et WILCO_PAQUET_FICHE=).",
        SettingType.Text, "", Max: 100, Order: 126);

    public static readonly SettingDefinition BackupStorage = new(
        "clients.sauvegarde.stockage", SettingGroups.Clients, "Sauvegardes des clients : stockage",
        "Stockage de sauvegarde (PBS ou NAS) de la sauvegarde programmée du pool d'un client composé ; vide : « Composer » ne propose pas de sauvegarde.",
        SettingType.Text, "", Max: 100, Order: 127);

    public static readonly SettingDefinition BackupTime = new(
        "clients.sauvegarde.heure", SettingGroups.Clients, "Sauvegardes des clients : heure",
        "Heure de la sauvegarde de chaque nuit proposée par « Composer un environnement », au format HH:mm.",
        SettingType.Text, "02:00", Max: 5, Order: 128);

    public static readonly SettingDefinition BackupKeepDays = new(
        "clients.sauvegarde.jours", SettingGroups.Clients, "Sauvegardes des clients : jours gardés",
        "Nombre de jours de sauvegardes gardés (rétention quotidienne) proposé par « Composer un environnement ».",
        SettingType.Integer, "14", Min: 1, Max: 365, Unit: "jours", Order: 129);

    public static readonly SettingDefinition ResourceCpu = new(
        "clients.ressources.cpu", SettingGroups.Clients, "Ressources des clients : seuil CPU",
        "Seuil proposé par « Composer un environnement » au-delà duquel le CPU d'une machine alerte.",
        SettingType.Integer, "90", Min: 1, Max: 100, Unit: "%", Order: 130);

    public static readonly SettingDefinition ResourceRam = new(
        "clients.ressources.ram", SettingGroups.Clients, "Ressources des clients : seuil RAM",
        "Seuil proposé par « Composer un environnement » au-delà duquel la RAM d'une machine alerte.",
        SettingType.Integer, "90", Min: 1, Max: 100, Unit: "%", Order: 131);

    public static readonly SettingDefinition ResourceDisk = new(
        "clients.ressources.disque", SettingGroups.Clients, "Ressources des clients : seuil disque",
        "Seuil proposé par « Composer un environnement » au-delà duquel le disque d'une machine alerte.",
        SettingType.Integer, "85", Min: 1, Max: 100, Unit: "%", Order: 132);
}
