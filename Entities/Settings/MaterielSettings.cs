using Entities.Models;

namespace Entities.Settings;

/// <summary>Hardware of a host through its IPMI (iDRAC, iLO, Redfish): timeouts, attempts, certificate, firmware catalog.</summary>
public static class MaterielSettings
{
    public static readonly SettingDefinition CallSeconds = new(
        "operations.materiel.delai", SettingGroups.Operations, "IPMI : délai d'un appel",
        "Au-delà, l'IPMI (iDRAC, iLO, Redfish) est dit injoignable.",
        SettingType.Integer, "20", Min: 2, Max: 120, Unit: "s", Order: 500);

    public static readonly SettingDefinition ReadAttempts = new(
        "operations.materiel.essais", SettingGroups.Operations, "IPMI : essais d'une lecture",
        "Lectures tentées avant de dire la carte injoignable ; une action (démarrage, mise à jour) n'est jamais refaite seule.",
        SettingType.Integer, "2", Min: 1, Max: 5, Unit: "essais", Order: 501);

    public static readonly SettingDefinition EventCount = new(
        "operations.materiel.journal-entrees", SettingGroups.Operations, "IPMI : entrées du journal lues",
        "Dernières entrées du journal d'événements de la carte montrées par « Journal de la carte ».",
        SettingType.Integer, "10", Min: 1, Max: 100, Unit: "entrées", Order: 514);

    public static readonly SettingDefinition ParallelReads = new(
        "operations.materiel.lectures-paralleles", SettingGroups.Operations, "IPMI : lectures en parallèle",
        "Firmwares de l'inventaire lus en même temps sur une carte.",
        SettingType.Integer, "4", Min: 1, Max: 16, Unit: "lectures", Order: 507);

    public static readonly SettingDefinition SpecsParallelReads = new(
        "operations.materiel.specs-lectures-paralleles", SettingGroups.Operations, "Matériel d'un nœud : lectures en parallèle",
        "Barrettes de mémoire et disques d'un nœud lus en même temps sur son IPMI (Redfish).",
        SettingType.Integer, "8", Min: 1, Max: 32, Unit: "lectures", Order: 508);

    public static readonly SettingDefinition AcceptInternalCertificate = new(
        "operations.materiel.certificat-interne", SettingGroups.Operations, "IPMI : certificat interne accepté",
        "Les IPMI ont presque toujours un certificat autosigné. Désactivé : seul un certificat reconnu par le système est accepté.",
        SettingType.Boolean, "true", Order: 502);

    public static readonly SettingDefinition FirmwareCatalog = new(
        "operations.materiel.firmwares", SettingGroups.Operations, "Mise à jour d'un firmware : catalogue",
        "Une ligne par firmware : texte cherché dans son nom, dernière version et, pour le mettre à jour, adresse http(s) de l'image, séparés par une barre verticale.",
        SettingType.Text, "", Max: 2000, Order: 503);

    public static readonly SettingDefinition TaskPollSeconds = new(
        "operations.materiel.intervalle", SettingGroups.Operations, "Mise à jour d'un firmware : intervalle de relecture",
        "Intervalle entre deux lectures de la tâche de la carte pendant une mise à jour.",
        SettingType.Integer, "10", Min: 1, Max: 300, Unit: "s", Order: 504);

    public static readonly SettingDefinition UpdateMinutes = new(
        "operations.materiel.duree-max", SettingGroups.Operations, "Mise à jour d'un firmware : durée maximale",
        "Au-delà, l'étape échoue (la carte peut encore finir seule : relire le matériel).",
        SettingType.Integer, "60", Min: 5, Max: 240, Unit: "min", Order: 505);

    public static readonly SettingDefinition RestartMinutes = new(
        "operations.materiel.redemarrage-max", SettingGroups.Operations, "Mise à jour d'un firmware : redémarrage, durée maximale",
        "Attente des mises à jour appliquées au redémarrage du nœud (BIOS), au-delà de quoi l'étape échoue.",
        SettingType.Integer, "30", Min: 5, Max: 120, Unit: "min", Order: 506);
}
