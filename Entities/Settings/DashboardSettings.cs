using Entities.Models;

namespace Entities.Settings;

/// <summary>Editable dashboard: refreshes, RAM threshold of the load cards, number of widgets; header badges.</summary>
public static class DashboardSettings
{
    public static readonly SettingDefinition RefreshSeconds = new(
        "interface.dashboard.rafraichissement", SettingGroups.Interface, "Rafraîchissement du dashboard",
        "Intervalle de relecture automatique des widgets du dashboard.",
        SettingType.Integer, "30", Min: 10, Max: 600, Unit: "s", Public: true, Order: 30);

    public static readonly SettingDefinition LoadTimeoutSeconds = new(
        "interface.dashboard.delai-lecture", SettingGroups.Interface, "Délai de lecture du dashboard",
        "Au-delà, le dashboard montre la dernière lecture avec « Données du … » au lieu d'attendre une source injoignable.",
        SettingType.Integer, "8", Min: 3, Max: 120, Unit: "s", Public: true, Order: 35);

    public static readonly SettingDefinition SlowRefreshMinutes = new(
        "interface.dashboard.relecture-lente", SettingGroups.Interface, "Relecture des widgets coûteux",
        "Intervalle de relecture des widgets coûteux (Santé, Ceph, N+1, PBS, pilotage).",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Public: true, Order: 40);

    public static readonly SettingDefinition RamThresholdPercent = new(
        "interface.dashboard.seuil-ram", SettingGroups.Interface, "Seuil RAM du dashboard",
        "Repère des barres de RAM, de la tendance et des seuils.",
        SettingType.Integer, "80", Min: 50, Max: 99, Unit: "%", Public: true, Order: 50);

    public static readonly SettingDefinition CriticalPercent = new(
        "interface.dashboard.seuil-critique", SettingGroups.Interface, "Seuil critique du dashboard",
        "Second repère de « Face aux seuils ».",
        SettingType.Integer, "90", Min: 50, Max: 100, Unit: "%", Public: true, Order: 51);

    public static readonly SettingDefinition IdleCpuPercent = new(
        "interface.dashboard.vcpu-peu-utilises", SettingGroups.Interface, "VM aux vCPU peu utilisés",
        "CPU max 24 h sous lequel une VM est signalée « trop de vCPU ? ».",
        SettingType.Integer, "10", Min: 1, Max: 50, Unit: "%", Public: true, Order: 52);

    public static readonly SettingDefinition TrendMinDays = new(
        "interface.dashboard.tendance-min", SettingGroups.Interface, "Historique minimal de la tendance",
        "En dessous, la tendance ne projette rien.",
        SettingType.Integer, "14", Min: 3, Max: 180, Unit: "jours", Public: true, Order: 53);

    public static readonly SettingDefinition TrendRecentDays = new(
        "interface.dashboard.tendance-jours", SettingGroups.Interface, "Tendance : rythme calculé sur les N derniers jours",
        "Le rythme de la tendance RAM est la pente la plus raide entre les 30 derniers jours et ce nombre de jours (maxima de chaque jour).",
        SettingType.Integer, "90", Min: 30, Max: 365, Unit: "jours", Public: true, Order: 54);

    public static readonly SettingDefinition MaxWidgets = new(
        "interface.dashboard.max-widgets", SettingGroups.Interface, "Widgets au plus sur un dashboard",
        "Widgets au plus par mise en page (personnelle ou d'un rôle) : chacun ajoute des lectures.",
        SettingType.Integer, "30", Min: 5, Max: 60, Unit: "widgets", Public: true, Order: 60);

    public static readonly SettingDefinition WallLinkDays = new(
        "interface.murs.lien-jours", SettingGroups.Interface, "Validité d'un lien d'affichage",
        "Jours pendant lesquels le lien d'un écran mural ouvre le mur sans connexion ; un lien révoqué s'arrête aussitôt.",
        SettingType.Integer, "90", Min: 1, Max: 365, Unit: "jours", Public: true, Order: 61);

    public static readonly SettingDefinition WallLinkCreatorIdleDays = new(
        "interface.murs.lien-createur-jours", SettingGroups.Interface, "Lien d'affichage : créateur inactif",
        "Un lien créé par un compte Entra ID ou de configuration (droits tenus du jeton, inconnus de la base) est signalé dans la Santé quand ce compte n'a rien fait dans l'application depuis ce délai.",
        SettingType.Integer, "30", Min: 1, Max: 365, Unit: "jours", Order: 61);

    public static readonly SettingDefinition WallTvCacheSeconds = new(
        "interface.murs.tele-cache", SettingGroups.Interface, "Lien d'affichage : vue gardée",
        "Une même vue d'écran mural est resservie ce délai aux écrans du même lien (mur inchangé) ; une révocation vaut toujours tout de suite ; 0 : recalculée à chaque affichage.",
        SettingType.Integer, "5", Min: 0, Max: 60, Unit: "s", Order: 61);

    public static readonly SettingDefinition WallPageSeconds = new(
        "interface.murs.page-secondes", SettingGroups.Interface, "Durée d'une page d'un écran mural",
        "Secondes pendant lesquelles chaque page d'un écran mural reste affichée avant la suivante (un mur de plusieurs pages).",
        SettingType.Integer, "30", Min: 5, Max: 600, Unit: "s", Public: true, Order: 62);

    public static readonly SettingDefinition WallNewSeconds = new(
        "interface.murs.nouveau-secondes", SettingGroups.Interface, "Durée du « Nouveau » d'un écran mural",
        "Secondes pendant lesquelles une machine qui vient d'entrer en défaut reste sur fond bleu dans Machines à problème.",
        SettingType.Integer, "60", Min: 10, Max: 600, Unit: "s", Public: true, Order: 63);

    public static readonly SettingDefinition WallColumns = new(
        "interface.murs.colonnes", SettingGroups.Interface, "Colonnes d'une page d'un écran mural",
        "Colonnes d'une nouvelle page d'un écran mural, et d'un ancien mur sans colonnes, rangé en colonnes à sa première ouverture.",
        SettingType.Integer, "3", Min: 2, Max: 4, Unit: "colonnes", Public: true, Order: 65);

    public static readonly SettingDefinition UndoSeconds = new(
        "interface.annuler.secondes", SettingGroups.Interface, "Délai pour annuler un geste",
        "Secondes pendant lesquelles « Annuler » défait un geste sans confirmation (suppression d'un mur, rendu depuis la corbeille).",
        SettingType.Integer, "10", Min: 3, Max: 60, Unit: "s", Public: true, Order: 64);

    public static readonly SettingDefinition ConnectionRefreshSeconds = new(
        "interface.connexion.rafraichissement", SettingGroups.Interface, "Relecture des pastilles de connexion",
        "Intervalle de relecture des pastilles de l'en-tête, en plus du temps réel.",
        SettingType.Integer, "60", Min: 15, Max: 3600, Unit: "s", Public: true, Order: 80);

    public static readonly SettingDefinition PingSeconds = new(
        "proxmox.ping.intervalle", SettingGroups.Proxmox, "Vérification de la connexion (ping)",
        "Intervalle de vérification de chaque datacenter et PBS (GET /version, puis cluster ou datastores).",
        SettingType.Integer, "30", Min: 10, Max: 600, Unit: "s", Order: 110);

    public static readonly SettingDefinition PingSlowMs = new(
        "proxmox.ping.latence-lente", SettingGroups.Proxmox, "Ping jugé lent",
        "Au-delà de ce temps de réponse, la pastille passe en orange (« lent : 1450 ms »). 0 : latence ignorée.",
        SettingType.Integer, "1000", Min: 0, Max: 60000, Unit: "ms", Order: 120);

    public static readonly SettingDefinition PingFailuresBeforeDown = new(
        "proxmox.ping.echecs", SettingGroups.Proxmox, "Échecs avant « injoignable »",
        "Échecs d'affilée avant la pastille rouge (un échec isolé : orange).",
        SettingType.Integer, "2", Min: 1, Max: 10, Unit: "vérifications", Order: 130);

    public static readonly SettingDefinition PingAverageMinutes = new(
        "proxmox.ping.moyenne", SettingGroups.Proxmox, "Période du ping moyen",
        "Période du ping moyen montré au survol d'une pastille.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Order: 140);

    public static readonly SettingDefinition PingPeakHours = new(
        "proxmox.ping.max-heures", SettingGroups.Proxmox, "Période du ping maximum",
        "Période du ping maximum montré au survol d'une pastille (un relevé par minute).",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "h", Order: 145);

    public static readonly SettingDefinition PingLossWindow = new(
        "proxmox.ping.pertes-fenetre", SettingGroups.Proxmox, "Vérifications regardées pour les pertes",
        "Dernières vérifications sur lesquelles les échecs sont comptés (10 toutes les 30 s = 5 minutes).",
        SettingType.Integer, "10", Min: 2, Max: 100, Unit: "vérifications", Order: 150);

    public static readonly SettingDefinition PingLossFailures = new(
        "proxmox.ping.pertes-seuil", SettingGroups.Proxmox, "Pertes avant « intermittent »",
        "Échecs isolés (sur 10) qui passent une infrastructure en orange. 0 : ignorés.",
        SettingType.Integer, "2", Min: 0, Max: 100, Unit: "échecs", Order: 160);

    public static readonly SettingDefinition PingClockSkewSeconds = new(
        "proxmox.ping.horloge", SettingGroups.Proxmox, "Décalage d'horloge toléré",
        "Écart d'horloge toléré avec l'application ; au-delà, pastille orange. 0 : non vérifié.",
        SettingType.Integer, "30", Min: 0, Max: 3600, Unit: "s", Order: 170);
}
