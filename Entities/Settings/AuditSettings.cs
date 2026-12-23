using Entities.Models;

namespace Entities.Settings;

/// <summary>Security: audit log (size of a page read and loaded, ceiling of the count and of a CSV export, summary of the Administration page).</summary>
public static class AuditSettings
{
    public static readonly SettingDefinition PageMaxEntries = new(
        "securite.audit.page-max", SettingGroups.Security, "Journal d'audit : entrées par page (maximum)",
        "Plafond d'une page du journal d'audit renvoyée par l'API ; « charger plus » lit la suite.",
        SettingType.Integer, "500", Min: 10, Max: 5000, Unit: "entrées", Order: 100);

    public static readonly SettingDefinition ExportMaxEntries = new(
        "securite.audit.export-max", SettingGroups.Security, "Journal d'audit : entrées exportées au plus",
        "Plafond d'un export CSV du journal (entrées les plus récentes) ; au-delà, resserrer la période ou les filtres.",
        SettingType.Integer, "10000", Min: 100, Max: 100000, Unit: "entrées", Order: 110);

    public static readonly SettingDefinition PageSize = new(
        "securite.audit.page", SettingGroups.Security, "Journal d'audit : entrées chargées à la fois",
        "Entrées lues à l'ouverture de la page Journal d'audit et à chaque « charger plus ».",
        SettingType.Integer, "100", Min: 10, Max: 5000, Unit: "entrées", Public: true, Order: 105);

    public static readonly SettingDefinition CountMaxEntries = new(
        "securite.audit.count-max", SettingGroups.Security, "Journal d'audit : entrées comptées au plus",
        "Plafond du compte du pied de page de l'audit (« 100 / 10 000+ »).",
        SettingType.Integer, "10000", Min: 100, Max: 1000000, Unit: "entrées", Order: 107);

    public static readonly SettingDefinition HeadSaveEvery = new(
        "securite.audit.tete-coffre", SettingGroups.Security, "Journal d'audit : tête gardée au coffre",
        "La dernière ligne écrite du journal est gardée au coffre toutes les N lignes et à l'arrêt : une fin de journal supprimée se voit.",
        SettingType.Integer, "10", Min: 1, Max: 1000, Unit: "lignes", Order: 108);

    public static readonly SettingDefinition ChainBreaksListed = new(
        "securite.audit.ruptures-max", SettingGroups.Security, "Journal d'audit : ruptures de la chaîne listées",
        "La vérification de la chaîne lit tout le journal et liste chaque rupture jusqu'à ce nombre ; au-delà, elles sont seulement comptées.",
        SettingType.Integer, "200", Min: 10, Max: 5000, Unit: "ruptures", Order: 109);

    public static readonly SettingDefinition SummaryDays = new(
        "securite.audit.resume-jours", SettingGroups.Security, "Administration : période des entrées d'audit comptées",
        "Période comptée par la tuile Journal d'audit de la page Administration.",
        SettingType.Integer, "7", Min: 1, Max: 90, Unit: "jours", Order: 120);

    public static readonly SettingDefinition SummaryHours = new(
        "securite.audit.resume-heures", SettingGroups.Security, "Administration : période des alertes « À traiter »",
        "Période des refus et notifications en échec signalés par la page Administration.",
        SettingType.Integer, "24", Min: 1, Max: 720, Unit: "heures", Public: true, Order: 130);

    public static readonly SettingDefinition SummaryChanges = new(
        "securite.audit.resume-changements", SettingGroups.Security, "Administration : derniers changements affichés",
        "Changements montrés par « Derniers changements » (page Administration).",
        SettingType.Integer, "5", Min: 1, Max: 20, Unit: "changements", Order: 140);
}
