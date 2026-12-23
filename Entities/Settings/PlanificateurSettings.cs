using Entities.Models;

namespace Entities.Settings;

/// <summary>Backup planner (Tools): history read, estimated duration, calendar.</summary>
public static class PlanificateurSettings
{
    public static readonly SettingDefinition HistoryDays = new(
        "planificateur.historique.jours", SettingGroups.Backups, "Planificateur : historique lu",
        "Jours de tâches vzdump lus sur chaque nœud pour l'historique et les durées estimées.",
        SettingType.Integer, "30", Min: 1, Max: 90, Unit: "jours", Order: 200);

    public static readonly SettingDefinition TasksPerNode = new(
        "planificateur.taches.nombre", SettingGroups.Backups, "Planificateur : tâches lues par nœud",
        "Tâches vzdump lues au plus sur chaque nœud (les plus récentes).",
        SettingType.Integer, "500", Min: 10, Max: 5000, Unit: "tâches", Order: 205);

    public static readonly SettingDefinition EstimateRuns = new(
        "planificateur.estimation.passages", SettingGroups.Backups, "Planificateur : passages de la durée estimée",
        "Derniers passages dont la moyenne donne la durée estimée d'une sauvegarde (le tout premier, complet, écarté).",
        SettingType.Integer, "5", Min: 1, Max: 30, Unit: "passages", Order: 210);

    public static readonly SettingDefinition ToleranceSeconds = new(
        "planificateur.tolerance", SettingGroups.Backups, "Planificateur : retard toléré au départ",
        "Une tâche vzdump partie au plus ce délai après l'heure prévue d'une sauvegarde lui est rattachée.",
        SettingType.Integer, "180", Min: 10, Max: 3600, Unit: "s", Order: 215);

    public static readonly SettingDefinition HistoryLogs = new(
        "planificateur.journaux", SettingGroups.Backups, "Planificateur : journaux lus pour l'historique",
        "Passages les plus récents dont le journal est lu (volume écrit, raison d'un échec). 0 : aucun.",
        SettingType.Integer, "40", Min: 0, Max: 500, Unit: "passages", Order: 220);

    public static readonly SettingDefinition LogsParallel = new(
        "planificateur.journaux.paralleles", SettingGroups.Backups, "Planificateur : journaux lus en même temps",
        "Journaux de tâches vzdump lus en parallèle sur un datacenter.",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "journaux", Order: 222);

    public static readonly SettingDefinition MaxOccurrences = new(
        "planificateur.passages.max", SettingGroups.Backups, "Planificateur : passages prévus gardés par sauvegarde",
        "Au-delà (horaire toutes les quelques minutes), les plus récents sont gardés.",
        SettingType.Integer, "500", Min: 50, Max: 5000, Unit: "passages", Order: 224);

    public static readonly SettingDefinition RefreshSeconds = new(
        "planificateur.relecture.min", SettingGroups.Backups, "Planificateur : « Rafraîchir » au plus toutes les",
        "Un clic sur « Rafraîchir » plus tôt reprend la dernière lecture.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 226);

    public static readonly SettingDefinition CacheSeconds = new(
        "planificateur.cache", SettingGroups.Backups, "Planificateur : lecture gardée",
        "Durée de réutilisation des sauvegardes et des tâches lues ; « Rafraîchir » relit.",
        SettingType.Integer, "120", Min: 0, Max: 3600, Unit: "s", Order: 225);

    public static readonly SettingDefinition DayStartHour = new(
        "planificateur.agenda.debut", SettingGroups.Backups, "Planificateur : début d'une ligne de l'agenda",
        "Heure où commence chaque ligne (une nuit) : 12 = de midi à midi, une sauvegarde de 01:00 reste sur la ligne de la veille.",
        SettingType.Integer, "12", Min: 0, Max: 23, Unit: "h", Order: 230);

    public static readonly SettingDefinition DeadlineHour = new(
        "planificateur.heure-limite", SettingGroups.Backups, "Planificateur : heure limite de fin d'une sauvegarde",
        "Heure avant laquelle les sauvegardes de nuit doivent être finies. Dans l'Historique, la « Fin moyenne » d'une sauvegarde passe en orange si ses derniers passages (nombre réglé ci-dessous) ont fini après.",
        SettingType.Integer, "7", Min: 0, Max: 23, Unit: "h", Order: 232);

    public static readonly SettingDefinition LateRuns = new(
        "planificateur.passages-tardifs", SettingGroups.Backups, "Planificateur : passages tardifs avant l'orange",
        "Nombre de derniers passages d'une sauvegarde qui doivent tous avoir fini après l'heure limite pour que sa « Fin moyenne » passe en orange.",
        SettingType.Integer, "3", Min: 1, Max: 30, Unit: "passages", Public: true, Order: 233);

    public static readonly SettingDefinition UnknownMinutes = new(
        "planificateur.agenda.inconnue", SettingGroups.Backups, "Planificateur : bloc d'une première fois",
        "Largeur du bloc gris d'une sauvegarde sans passage connu.",
        SettingType.Integer, "30", Min: 5, Max: 600, Unit: "min", Order: 235);

    public static readonly SettingDefinition SnapMinutes = new(
        "planificateur.agenda.pas", SettingGroups.Backups, "Planificateur : pas du glisser",
        "Arrondi de l'heure d'un bloc glissé dans l'agenda.",
        SettingType.Integer, "15", Min: 10, Max: 60, Unit: "min", Order: 240);

    public static readonly SettingDefinition FleecingMinFreeGb = new(
        "sauvegarde.fleecing.place", SettingGroups.Backups, "Fleecing : place libre conseillée",
        "Sous ce seuil, un nœud est marqué « peu de place » dans le choix du dossier du fleecing d'une sauvegarde programmée.",
        SettingType.Integer, "100", Min: 1, Max: 100000, Unit: "Go", Order: 245);
}
