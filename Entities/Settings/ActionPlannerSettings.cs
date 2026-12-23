using Entities.Models;

namespace Entities.Settings;

/// <summary>Scheduled actions: polling of the schedules, VMs handled at the same time, tolerated delay, bounds of a schedule.</summary>
public static class ActionPlannerSettings
{
    public static readonly SettingDefinition CheckSeconds = new(
        "planificateur.actions.intervalle", SettingGroups.Operations, "Actions programmées : vérification des programmations",
        "Temps entre deux recherches des programmations dont l'heure est venue.",
        SettingType.Integer, "30", Min: 10, Max: 600, Unit: "s", Order: 297);

    public static readonly SettingDefinition Parallelism = new(
        "planificateur.actions.paralleles", SettingGroups.Operations, "Actions programmées : VM menées en même temps",
        "VM dont la suite d'actions avance en parallèle dans un même passage ; chaque VM enchaîne ses actions l'une après l'autre.",
        SettingType.Integer, "4", Min: 1, Max: 32, Unit: "VM", Public: true, Order: 298);

    public static readonly SettingDefinition MaxLateMinutes = new(
        "planificateur.actions.retard", SettingGroups.Operations, "Actions programmées : retard toléré",
        "Passé ce délai après l'heure prévue (API arrêtée), le passage n'est pas lancé : il est noté refusé.",
        SettingType.Integer, "30", Min: 1, Max: 1440, Unit: "min", Order: 299);

    public static readonly SettingDefinition RunHistoryDays = new(
        "planificateur.actions.historique", SettingGroups.Operations, "Actions programmées : historique des passages",
        "Durée pendant laquelle les passages (lancés ou refusés) sont gardés pour l'agenda ; les plus anciens sont supprimés.",
        SettingType.Integer, "90", Min: 7, Max: 3650, Unit: "jours", Order: 298);

    public static readonly SettingDefinition MaxSteps = new(
        "planificateur.actions.max-actions", SettingGroups.Operations, "Actions programmées : actions par programmation",
        "Nombre maximal d'actions dans la suite d'une programmation.",
        SettingType.Integer, "10", Min: 1, Max: 30, Unit: "actions", Order: 300);

    public static readonly SettingDefinition MaxVms = new(
        "planificateur.actions.max-vm", SettingGroups.Operations, "Actions programmées : VM par programmation",
        "Nombre maximal de VM visées par une programmation.",
        SettingType.Integer, "200", Min: 1, Max: 500, Unit: "VM", Order: 301);

    public static readonly SettingDefinition NodeStartMinutes = new(
        "planificateur.actions.demarrage-noeud", SettingGroups.Operations, "Actions programmées : attente d'un nœud démarré",
        "Après « Démarrer le nœud », temps laissé au nœud pour revenir en ligne avant l'action suivante ; au-delà, la suite s'arrête.",
        SettingType.Integer, "15", Min: 1, Max: 120, Unit: "min", Order: 302);
}
