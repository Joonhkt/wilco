using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Retention of histories in the database: each table bounded by its duration, purged once a day with the operations
///     history; 0: keep everything. A row still useful (evacuation not returned, pending request, test not cleaned up) is never erased.
/// </summary>
public static class RetentionSettings
{
    public static readonly SettingDefinition NotificationsDays = new(
        "historique.envois.retention", SettingGroups.Jobs, "Conservation des envois (e-mails, Teams, webhooks)",
        "Jours de conservation d'un envoi dans l'historique des intégrations. 0 : tout garder.",
        SettingType.Integer, "90", Min: 0, Max: Services.JobRules.MaxRetentionDays, Unit: "jours", Order: 151);

    public static readonly SettingDefinition EvacuationsDays = new(
        "historique.evacuations.retention", SettingGroups.Jobs, "Conservation des évacuations revenues",
        "Jours de conservation d'une VM évacuée par une maintenance, après son retour. Une VM pas encore revenue est toujours gardée. 0 : tout garder.",
        SettingType.Integer, "90", Min: 0, Max: Services.JobRules.MaxRetentionDays, Unit: "jours", Order: 152);

    public static readonly SettingDefinition RestoreTestsDays = new(
        "historique.tests-restauration.retention", SettingGroups.Jobs, "Conservation des tests de restauration",
        "Jours de conservation d'un test de restauration PBS fini et nettoyé. 0 : tout garder.",
        SettingType.Integer, "365", Min: 0, Max: Services.JobRules.MaxRetentionDays, Unit: "jours", Order: 153);

    public static readonly SettingDefinition TokenArmingDays = new(
        "historique.armement-jetons.retention", SettingGroups.Jobs, "Conservation des demandes d'armement des clés",
        "Jours de conservation d'une demande d'armement d'une clé API/MCP, après sa fin (refus, expiration, fin de l'accord). 0 : tout garder.",
        SettingType.Integer, "90", Min: 0, Max: Services.JobRules.MaxRetentionDays, Unit: "jours", Order: 154);

    public static readonly SettingDefinition ReportMailDays = new(
        "historique.mail-rapport.retention", SettingGroups.Jobs, "Conservation des envois du mail de rapport",
        "Jours de conservation d'un envoi programmé du mail de rapport ; le dernier est toujours gardé (« Ce qui a changé »). 0 : tout garder.",
        SettingType.Integer, "365", Min: 0, Max: Services.JobRules.MaxRetentionDays, Unit: "jours", Order: 155);
}
