using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Client management: checks read in the background for each client (VPN, Uptime Kuma services, certificate, firewall
///     rules, Semaphore configuration, version, disks), variables read in the Semaphore environments, thresholds.
/// </summary>
public static class ClientChecksSettings
{
    public static readonly SettingDefinition RefreshMinutes = new(
        "clients.controles.intervalle", SettingGroups.Clients, "Relecture des contrôles des clients",
        "Intervalle de relecture en fond des contrôles de chaque client actif.",
        SettingType.Integer, "30", Min: 5, Max: 1440, Unit: "min", Order: 200);

    public static readonly SettingDefinition VpnTemplate = new(
        "clients.controles.template-vpn", SettingGroups.Clients, "Template Semaphore de vérification du VPN",
        "Template qui vérifie le VPN d'un client (tunnel, ping), lancé par « Vérifier le VPN ». Vide : non vérifié.",
        SettingType.Text, "", Max: 100, Order: 210);

    public static readonly SettingDefinition FirewallTemplate = new(
        "clients.controles.template-pare-feu", SettingGroups.Clients, "Template Semaphore de lecture des règles du pare-feu",
        "Template qui affiche les règles du pare-feu (repères BEGIN / END), lancé par « Relire les règles ». Vide : non lues.",
        SettingType.Text, "", Max: 100, Order: 220);

    public static readonly SettingDefinition RestoreTemplate = new(
        "clients.controles.template-restauration", SettingGroups.Clients, "Template Semaphore du test de restauration",
        "Template du test de restauration (jamais lancé ici) : date de sa dernière réussite. Vide : non suivi.",
        SettingType.Text, "", Max: 100, Order: 225);

    public static readonly SettingDefinition RestoreWarningDays = new(
        "clients.controles.restauration-orange", SettingGroups.Clients, "Test de restauration trop ancien : orange",
        "Jours depuis le dernier test de restauration réussi au-delà desquels il passe en orange.",
        SettingType.Integer, "90", Min: 1, Max: 3650, Unit: "jours", Public: true, Order: 226);

    public static readonly SettingDefinition ModelEnvironment = new(
        "clients.controles.environnement-modele", SettingGroups.Clients, "Environnement Semaphore modèle",
        "Environnement Semaphore modèle, comparé à chaque client (onglet Contrôles). Lu, jamais modifié.",
        SettingType.Text, "", Max: 100, Order: 230);

    public static readonly SettingDefinition IgnoredVariables = new(
        "clients.controles.variables-ignorees", SettingGroups.Clients, "Variables propres à chaque client",
        "Variables jamais comparées au modèle (« * » = joker, ex. « vpn_* »).",
        SettingType.Text, "", Max: 600, Order: 240);

    public static readonly SettingDefinition LatestVersion = new(
        "clients.controles.derniere-version", SettingGroups.Clients, "Dernière version de l'application",
        "Version proposée aux clients de son canal (« 1.2.0 »). Vide : la plus haute connue du canal (registre, labo, modèle).",
        SettingType.Text, "", Max: 40, Order: 250);

    public static readonly SettingDefinition CertificateWarningDays = new(
        "clients.controles.certificat-orange", SettingGroups.Clients, "Certificat qui expire : orange",
        "Jours avant l'expiration du certificat TLS d'un client (lu par Uptime Kuma) sous lesquels il passe en orange.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 260);

    public static readonly SettingDefinition CertificateCriticalDays = new(
        "clients.controles.certificat-rouge", SettingGroups.Clients, "Certificat qui expire : rouge",
        "Jours avant l'expiration sous lesquels il passe en rouge (au plus le seuil orange).",
        SettingType.Integer, "7", Min: 0, Max: 365, Unit: "jours", Public: true, Order: 262);

    public static readonly SettingDefinition DiskWarningPercent = new(
        "clients.controles.disque-orange", SettingGroups.Clients, "Disque d'une VM client : orange",
        "Occupation d'un volume d'une VM client (agent QEMU) à partir de laquelle il passe en orange.",
        SettingType.Integer, "85", Min: 1, Max: 100, Unit: "%", Public: true, Order: 270);

    public static readonly SettingDefinition DiskCriticalPercent = new(
        "clients.controles.disque-rouge", SettingGroups.Clients, "Disque d'une VM client : rouge",
        "Occupation à partir de laquelle il passe en rouge (au moins le seuil orange).",
        SettingType.Integer, "95", Min: 1, Max: 100, Unit: "%", Public: true, Order: 272);

    public static readonly SettingDefinition MonitorTag = new(
        "clients.controles.etiquette-kuma", SettingGroups.Clients, "Étiquette Uptime Kuma du client",
        "Étiquette Uptime Kuma qui porte le code du client (« client » = « acme »). Vide : filtre seul.",
        SettingType.Text, "client", Max: 60, Order: 280);

    public static readonly SettingDefinition ServiceFamilies = new(
        "clients.controles.familles-services", SettingGroups.Clients, "Familles des services",
        "Famille d'un service selon le nom de sa sonde : « Famille=mot,mot ; … » (la première qui correspond).",
        SettingType.Text, "API=api;Base=mariadb,mysql,sql,base,db;Web=web,http", Max: 400, Order: 282);

    public static readonly SettingDefinition Uptime30dCacheMinutes = new(
        "clients.controles.disponibilite-30j", SettingGroups.Clients, "Relecture de la disponibilité sur 30 jours",
        "Durée de réutilisation de la disponibilité sur 30 jours d'une sonde (badge Uptime Kuma) avant relecture.",
        SettingType.Integer, "60", Min: 1, Max: 1440, Unit: "min", Order: 284);

    public static readonly SettingDefinition UrlVariable = new(
        "clients.controles.variable-adresse", SettingGroups.Clients, "Variable de l'adresse de l'application du client",
        "Variable Semaphore de l'adresse de l'application du client : certificat et DNS vérifiés.",
        SettingType.Text, "app_url", Max: 60, Order: 290);

    // Variable that carries the installed version: read at import and by the checks, written by the page (the name specific to an installation
    // is in its presets file).
    public static readonly SettingDefinition VersionVariable = new(
        "clients.controles.variable-version", SettingGroups.Clients, "Variable de la version de l'application du client",
        "Variable Semaphore du client qui porte la version de l'application installée : lue à l'import, tenue à jour par la fiche.",
        SettingType.Text, "app_version", Max: 60, Order: 291);

    public static readonly SettingDefinition PublicIpsVariable = new(
        "clients.controles.variable-ip-publiques", SettingGroups.Clients, "Variable des IP publiques du client",
        "Variable Semaphore des IP publiques du client (liste ou texte) : réseau et DNS attendus.",
        SettingType.Text, "public_ips", Max: 60, Order: 292);

    public static readonly SettingDefinition NatVariable = new(
        "clients.controles.variable-nat", SettingGroups.Clients, "Variable des règles NAT du client",
        "Variable Semaphore des règles NAT du client (« 203.0.113.24:443 → 10.20.30.11:443 »).",
        SettingType.Text, "nat_rules", Max: 60, Order: 294);

    public static readonly SettingDefinition WhitelistVariable = new(
        "clients.controles.variable-liste-blanche", SettingGroups.Clients, "Variable de la liste blanche du client",
        "Variable Semaphore du client qui donne les IP ou réseaux autorisés à joindre son application.",
        SettingType.Text, "whitelist", Max: 60, Order: 296);

    public static readonly SettingDefinition VpnPeersVariable = new(
        "clients.controles.variable-pairs-vpn", SettingGroups.Clients, "Variable des pairs VPN du client",
        "Variable Semaphore des pairs VPN du client (première adresse pingée).",
        SettingType.Text, "vpn_peers", Max: 60, Order: 298);

    public static readonly SettingDefinition MaintenanceWindowVariable = new(
        "clients.controles.variable-fenetre", SettingGroups.Clients, "Variable de la fenêtre de maintenance",
        "Variable Semaphore lue si la fiche n'a pas de fenêtre de maintenance (« mar,jeu 20:00-23:00 »).",
        SettingType.Text, "maintenance_window", Max: 60, Order: 300);

    public static readonly SettingDefinition ContactsVariable = new(
        "clients.controles.variable-contacts", SettingGroups.Clients, "Variable des contacts du client",
        "Variable Semaphore lue si la fiche n'a pas de contact (texte ou liste de textes).",
        SettingType.Text, "contacts", Max: 60, Order: 302);
}
