using Entities.Localization;
using Entities.Models;

namespace Entities.Settings;

/// <summary>UI: periods and refresh rates of the display.</summary>
public static class InterfaceSettings
{
    // Public: the UI needs it for the person who has not chosen their language.
    public static readonly SettingDefinition Language = new(
        "interface.langue", SettingGroups.Interface, "Langue par défaut",
        "Langue de l'interface pour qui n'a pas choisi la sienne ; chacun la change pour lui-même.",
        SettingType.Choice, Languages.French,
        Choices: [new SettingChoice(Languages.French, "Français"), new SettingChoice(Languages.English, "English")], Public: true, Order: 1);

    // Public: read with the person's rights (AccessState); hides the space, the API keeps its own checks.
    public static readonly SettingDefinition ClientsSpace = new(
        "interface.espace-clients", SettingGroups.Interface, "Espace Clients",
        "Affiche l'espace Clients (menu, recherche, aide, tuiles du tableau de bord) aux personnes qui y ont droit. Désactivé : il est masqué, rien n'est supprimé. Recharger la page après le changement.",
        SettingType.Boolean, "false", Public: true, Order: 2);

    // Bulk actions bar: that of whoever has not chosen their own (api/me/bulk-bar gives it with the person's choice).
    public static readonly SettingDefinition BulkBarPosition = new(
        "interface.barre-groupee.position", SettingGroups.Interface, "Barre des actions groupées : en bas ou en haut",
        "Place de la barre des actions groupées pour qui n'a pas choisi la sienne : en bas de l'écran, ou en haut par-dessus les chiffres clés de la page ; chacun la change dans Mon compte.",
        SettingType.Choice, Entities.Services.BulkBarPositions.Bottom,
        Choices: [new SettingChoice(Entities.Services.BulkBarPositions.Bottom, "En bas"), new SettingChoice(Entities.Services.BulkBarPositions.Top, "En haut")],
        Order: 3);

    // Public: the sign-in page and whoever has not chosen a theme use it. Value: identifier of a theme from the list.
    public static readonly SettingDefinition Theme = new(
        "interface.theme", SettingGroups.Interface, "Apparence : thème par défaut",
        "Page de connexion, mails, et qui n'a pas choisi le sien ; chacun le change pour lui-même.",
        SettingType.Text, Services.ThemeTokens.BaseId, Max: 40, Public: true, Order: -2);

    // Loading indicator: "Follow the theme" by default (the theme gives spinnerMotion, Bascule without it); read by the theme stylesheet (Public).
    public static readonly SettingDefinition SpinnerMotion = new(
        "apparence.chargement.mouvement", SettingGroups.Interface, "Apparence : mouvement de l'indicateur de chargement",
        "Mouvement de l'indicateur de chargement : Bascule (il balance de 30° au plus, de moins en moins, puis se stabilise), Tour complet (il tourne sur lui-même) ou Immobile. « Suivre le thème » laisse le thème choisi décider (Bascule sans réglage de sa part). Un système en mouvement réduit le garde toujours immobile.",
        SettingType.Choice, Entities.Services.SpinnerMotions.Skin,
        Choices: [new SettingChoice(Entities.Services.SpinnerMotions.Skin, "Suivre le thème"), new SettingChoice(Entities.Services.SpinnerMotions.Roll, "Bascule"),
                  new SettingChoice(Entities.Services.SpinnerMotions.Spin, "Tour complet"), new SettingChoice(Entities.Services.SpinnerMotions.Still, "Immobile")],
        Public: true, Order: -1);

    public static readonly SettingDefinition PeakHours = new(
        "interface.dashboard.periode-max", SettingGroups.Interface, "Période des maxima (« max 24 h »)",
        "Période du maximum en pointillé sur chaque barre d'usage (« max 24 h »). Proxmox garde 35 h.",
        SettingType.Integer, "24", Min: 1, Max: 35, Unit: "h", Public: true, Order: 10);

    // CPU / RAM indicator of the Inventory: thin bar by default, whatever the theme; read by the page (Public).
    public static readonly SettingDefinition InventoryMeterShape = new(
        "interface.inventaire.indicateur", SettingGroups.Interface, "Inventaire : forme de l'indicateur CPU et RAM",
        "Forme du remplissage sous la valeur configurée (vCPU, Go de RAM) : barre fine, anneau ou demi-anneau ; le remplissage dit l'usage lu avec l'inventaire.",
        SettingType.Choice, Entities.Services.MeterShapes.Bar,
        Choices: [new SettingChoice(Entities.Services.MeterShapes.Bar, "Barre fine"), new SettingChoice(Entities.Services.MeterShapes.Ring, "Anneau"),
                  new SettingChoice(Entities.Services.MeterShapes.Half, "Demi-anneau")],
        Public: true, Order: 17);

    // My tasks: how long the row of a finished operation stays shown in the collapsed menu; a failure stays until clicked.
    public static readonly SettingDefinition TrayEndOkSeconds = new(
        "interface.mestaches.fin-reussie", SettingGroups.Interface, "Bandeau des tâches : ligne d'une opération réussie",
        "Temps pendant lequel la ligne verte d'une opération réussie reste montrée dans le bandeau des tâches replié, avant qu'il se referme.",
        SettingType.Integer, "5", Min: 1, Max: 120, Unit: "s", Public: true, Order: 31);

    public static readonly SettingDefinition TrayEndWarningSeconds = new(
        "interface.mestaches.fin-alerte", SettingGroups.Interface, "Bandeau des tâches : ligne d'une opération avec alerte",
        "Temps pendant lequel la ligne jaune d'une opération finie avec une alerte reste montrée dans le bandeau des tâches replié ; un échec (ligne rouge) reste jusqu'au clic.",
        SettingType.Integer, "15", Min: 1, Max: 600, Unit: "s", Public: true, Order: 32);

    public static readonly SettingDefinition InventoryCheckSeconds = new(
        "interface.inventaire.verification", SettingGroups.Interface, "Vérification de l'inventaire",
        "Intervalle de vérification en fond de la liste des VM ; la page n'est mise à jour que si elle a changé.",
        SettingType.Integer, "60", Min: 15, Max: 600, Unit: "s", Order: 18);

    public static readonly SettingDefinition InventoryStatsMinutes = new(
        "interface.inventaire.chiffres", SettingGroups.Interface, "Mise à jour des chiffres de l'inventaire",
        "Intervalle de mise à jour du CPU, de la RAM et de l'uptime affichés par l'inventaire, liste inchangée.",
        SettingType.Integer, "10", Min: 1, Max: 60, Unit: "min", Order: 19);

    // Public: the hover card of a Docker host VM (inventory) keeps its 24 h curves for that long.
    public static readonly SettingDefinition PeakCacheMinutes = new(
        "interface.dashboard.cache-max", SettingGroups.Interface, "Relecture des maxima",
        "Intervalle de lecture en fond de l'historique Proxmox pour les maxima.",
        SettingType.Integer, "5", Min: 1, Max: 60, Unit: "min", Public: true, Order: 20);

    public static readonly SettingDefinition PeakParallelReads = new(
        "interface.max.lectures-paralleles", SettingGroups.Interface, "Lectures simultanées des maxima",
        "Historiques lus en même temps par datacenter pour les maxima.",
        SettingType.Integer, "4", Min: 1, Max: 32, Unit: "lectures", Order: 21);

    public static readonly SettingDefinition ReloadDebounceMilliseconds = new(
        "interface.relecture.regroupement", SettingGroups.Interface, "Regroupement des relectures après un changement",
        "Délai de regroupement des relectures après un changement : une rafale, une relecture.",
        SettingType.Integer, "800", Min: 100, Max: 10000, Unit: "ms", Public: true, Order: 25);

    public static readonly SettingDefinition CephMarkerPercent = new(
        "interface.ceph.repere", SettingGroups.Interface, "Repère de la capacité Ceph",
        "Repère sur la capacité brute de Ceph : jusqu'où remplir sans s'inquiéter.",
        SettingType.Integer, "80", Min: 50, Max: 99, Unit: "%", Public: true, Order: 28);

    public static readonly SettingDefinition VmTaskCount = new(
        "interface.vm.taches", SettingGroups.Interface, "Tâches récentes sur la fiche d'une VM",
        "Tâches Proxmox montrées dans l'onglet Tâches de la fiche d'une VM (celles d'avant une migration comprises).",
        SettingType.Integer, "100", Min: 10, Max: 500, Unit: "tâches", Order: 56);

    public static readonly SettingDefinition VmSummaryTaskCount = new(
        "interface.vm.taches-resume", SettingGroups.Interface, "Dernières tâches du résumé d'une VM",
        "Tâches listées sous « Dernières tâches » dans le résumé d'une VM ; l'onglet Tâches les montre toutes.",
        SettingType.Integer, "5", Min: 1, Max: 20, Unit: "tâches", Public: true, Order: 57);

    public static readonly SettingDefinition VmOperationCount = new(
        "interface.vm.operations", SettingGroups.Interface, "Opérations sur la fiche d'une VM",
        "Dernières opérations numérotées montrées par « … » › Opérations de la fiche d'une VM ; « Tout voir » ouvre Tâches.",
        SettingType.Integer, "50", Min: 10, Max: 500, Unit: "opérations", Order: 58);

    public static readonly SettingDefinition TeamLinks = new(
        "interface.liens.outils", SettingGroups.Interface, "Liens web : outils d'équipe",
        "Outils montrés en tête de la page Liens web (« Semaphore=https://semaphore.example.com, Grafana=https://grafana.example.com »).",
        SettingType.Text, "", Max: 1000, Public: true, Order: 30);

    // Help: search in the text and "On this page"; read by the help page (Public).
    public static readonly SettingDefinition HelpMaxTextHits = new(
        "interface.aide.recherche-resultats", SettingGroups.Interface, "Aide : résultats de la recherche dans le texte",
        "Résultats « dans le texte » au plus dans la recherche de l'aide (une ligne par section où figurent les mots saisis).",
        SettingType.Integer, "30", Min: 5, Max: 200, Unit: "résultats", Public: true, Order: 59);

    public static readonly SettingDefinition HelpOutlineSections = new(
        "interface.aide.sommaire-sections", SettingGroups.Interface, "Aide : sections pour « Sur cette page »",
        "Nombre de sections « ## » à partir duquel une page d'aide est « longue » et reçoit le sommaire « Sur cette page ».",
        SettingType.Integer, "4", Min: 2, Max: 20, Unit: "sections", Public: true, Order: 60);

    // Responsiveness: one hover area per point made 3.6 MB when opening a node page; read by the curves (Public).
    public static readonly SettingDefinition ChartHitZones = new(
        "interface.graphiques.zones-survol", SettingGroups.Interface, "Courbes : zones de survol",
        "Nombre de zones de survol au plus par courbe (la bulle de valeur) ; une courbe plus dense est survolée par zones réparties également.",
        SettingType.Integer, "240", Min: 20, Max: 2000, Unit: "zones", Public: true, Order: 61);

    // A data gap (VM stopped, silent database) is not drawn as a straight line; read by the curves (Public).
    public static readonly SettingDefinition ChartGapSteps = new(
        "interface.graphiques.trou-pas", SettingGroups.Interface, "Courbes : trou qui coupe le trait",
        "Deux points d'une courbe plus éloignés que ce nombre de pas (l'écart habituel entre deux points) ne sont pas reliés : le trait est coupé au-dessus du trou.",
        SettingType.Integer, "3", Min: 1, Max: 100, Unit: "pas", Public: true, Order: 61);

    public static readonly SettingDefinition VmLifeEntries = new(
        "interface.vm.vie", SettingGroups.Interface, "« Sa vie » d'une VM : événements lus",
        "Tâches Proxmox et opérations de {app} lues au plus pour « Sa vie » d'une VM (fiche d'une VM, VM supprimée), les plus récentes d'abord.",
        SettingType.Integer, "1000", Min: 100, Max: 5000, Unit: "événements", Order: 62);

    public static readonly SettingDefinition VmLifeCacheSeconds = new(
        "interface.vm.vie-cache", SettingGroups.Interface, "« Sa vie » d'une VM : gardée",
        "Durée pendant laquelle « Sa vie » d'une VM reste en mémoire : une page rouverte ne relit ni Proxmox ni le journal (0 : relue à chaque ouverture).",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 63);

    // Instance banner: read by every browser, therefore public.
    public static readonly SettingDefinition InstanceBanner = new(
        "interface.bandeau-instance", SettingGroups.Interface, "Bandeau d'instance",
        "Texte montré en haut de chaque page d'une instance qui n'est pas la production (Labo, essai). Vide : pas de bandeau.",
        SettingType.Text, "", Max: 120, Public: true, Order: 70);
}
