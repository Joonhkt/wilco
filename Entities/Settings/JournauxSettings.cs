using Entities.Models;
using Entities.Services;

namespace Entities.Settings;

/// <summary>Logs (Infrastructure › Logs): period, lines read per source, pattern alerts.</summary>
public static class JournauxSettings
{
    public static readonly SettingDefinition DefaultHours = new(
        "operations.journaux.periode", SettingGroups.Operations, "Journaux : période par défaut",
        "Période lue à l'ouverture de la page Journaux.",
        SettingType.Integer, "24", Min: 1, Max: 168, Unit: "heures", Public: true, Order: 701);

    public static readonly SettingDefinition MaxHours = new(
        "operations.journaux.periode-max", SettingGroups.Operations, "Journaux : période au plus",
        "Au-delà, la période demandée est ramenée à cette durée.",
        SettingType.Integer, "168", Min: 1, Max: 720, Unit: "heures", Order: 702);

    public static readonly SettingDefinition MaxLines = new(
        "operations.journaux.lignes", SettingGroups.Operations, "Journaux : lignes lues par source",
        "Dernières lignes lues sur chaque nœud, VM ou conteneur ; les plus anciennes sont laissées.",
        SettingType.Integer, "500", Min: 50, Max: 5000, Unit: "lignes", Order: 703);

    public static readonly SettingDefinition ParallelReads = new(
        "operations.journaux.lectures-paralleles", SettingGroups.Operations, "Journaux : sources lues en même temps",
        "Nombre de nœuds, VM et conteneurs lus à la fois ; les autres attendent leur tour.",
        SettingType.Integer, "16", Min: 1, Max: 32, Unit: "sources", Order: 708);

    public static readonly SettingDefinition ParallelAnalyses = new(
        "operations.journaux.analyses-paralleles", SettingGroups.Operations, "Journaux : analyses en même temps",
        "Lectures dont les lignes sont analysées à la fois (découpe, niveau, filtre, motifs), pour tout le serveur ; les autres attendent leur tour sans occuper un fil de l'API. 0 : la moitié des cœurs du serveur (au moins 1).",
        SettingType.Integer, "0", Min: 0, Max: 16, Unit: "analyses", Order: 708);

    public static readonly SettingDefinition SourceSeconds = new(
        "operations.journaux.delai-source", SettingGroups.Operations, "Journaux : délai de lecture d'une source",
        "Au-delà, la source est notée « trop lente » et les autres s'affichent sans l'attendre.",
        SettingType.Integer, "20", Min: 5, Max: 120, Unit: "s", Order: 709);

    public static readonly SettingDefinition ReuseSeconds = new(
        "operations.journaux.reutilisation", SettingGroups.Operations, "Journaux : réutilisation d'une lecture des VM",
        "Un filtre (niveau, recherche, barre) relit dans ce délai les lignes déjà lues des nœuds, VM et conteneurs sans relancer de commande ; « Actualiser » relit tout. 0 = jamais.",
        SettingType.Integer, "120", Min: 0, Max: 600, Unit: "s", Order: 710);

    public static readonly SettingDefinition OpenKeepSeconds = new(
        "operations.journaux.garde-ouverture", SettingGroups.Operations, "Journaux : dernière lecture montrée à l'ouverture",
        "À l'ouverture, les lignes lues dans ce délai s'affichent aussitôt avec leur heure de lecture, le temps de tout relire. 0 = jamais.",
        SettingType.Integer, "900", Min: 0, Max: 3600, Unit: "s", Order: 712);

    public static readonly SettingDefinition AlertSeconds = new(
        "operations.journaux.alertes-intervalle", SettingGroups.Operations, "Journaux : relecture des alertes sur motif",
        "Intervalle entre deux relectures des nœuds par les alertes sur motif actives.",
        SettingType.Integer, "300", Min: 60, Max: 3600, Unit: "s", Order: 704);

    public static readonly SettingDefinition AlertThreshold = new(
        "operations.journaux.alertes-seuil", SettingGroups.Operations, "Journaux : seuil proposé d'une alerte",
        "Nombre de lignes proposé à la création d'une alerte sur motif.",
        SettingType.Integer, "5", Min: 1, Max: LogAlertRules.MaxThreshold, Unit: "lignes", Public: true, Order: 705);

    public static readonly SettingDefinition AlertMinutes = new(
        "operations.journaux.alertes-fenetre", SettingGroups.Operations, "Journaux : fenêtre proposée d'une alerte",
        "Durée proposée à la création d'une alerte sur motif : le seuil doit être atteint dans cette fenêtre.",
        SettingType.Integer, "10", Min: 1, Max: LogAlertRules.MaxMinutes, Unit: "minutes", Public: true, Order: 706);

    public static readonly SettingDefinition RegexMilliseconds = new(
        "operations.journaux.regex-delai", SettingGroups.Operations, "Journaux : délai d'une expression régulière",
        "Temps laissé à une expression régulière pour tester une ligne ; au-delà, la ligne ne correspond pas.",
        SettingType.Integer, "100", Min: 10, Max: 2000, Unit: "ms", Order: 707);

    public static readonly SettingDefinition AuditReadMinutes = new(
        "operations.journaux.audit-lecture", SettingGroups.Operations, "Journaux : une ligne d'audit de lecture par source",
        "Une même personne qui relit la même VM ou le même conteneur dans la page Journaux n'écrit qu'une ligne d'audit dans ce délai ; un échec est toujours écrit. 0 = une ligne à chaque lecture.",
        SettingType.Integer, "60", Min: 0, Max: 1440, Unit: "minutes", Order: 711);
}
