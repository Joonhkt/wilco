using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     New LXC from a Helper-Scripts script: address of the community-scripts catalog, time of its night re-read, new
///     attempt after a failure, pages read at most, maximum duration of a script.
/// </summary>
public static class HelperScriptsSettings
{
    public static readonly SettingDefinition Source = new(
        "operations.helper-scripts.source", SettingGroups.Operations, "Helper-Scripts : adresse du catalogue",
        "Catalogue des scripts de community-scripts (format PocketBase), relu chaque nuit et gardé.",
        SettingType.Text, "https://db.community-scripts.org/api/collections/script_scripts/records", Max: 500, Order: 99);

    public static readonly SettingDefinition Hour = new(
        "operations.helper-scripts.heure", SettingGroups.Operations, "Helper-Scripts : heure de relecture",
        "Heure de la relecture du catalogue, chaque nuit (heure du serveur).",
        SettingType.Integer, "3", Min: 0, Max: 23, Unit: "h", Order: 99);

    public static readonly SettingDefinition RetryMinutes = new(
        "operations.helper-scripts.nouvel-essai", SettingGroups.Operations, "Helper-Scripts : nouvel essai",
        "Délai avant de relire le catalogue après un échec (adresse injoignable, réponse illisible).",
        SettingType.Integer, "60", Min: 5, Max: 1440, Unit: "min", Order: 99);

    public static readonly SettingDefinition MaxPages = new(
        "operations.helper-scripts.pages-max", SettingGroups.Operations, "Helper-Scripts : pages lues au plus",
        "Pages du catalogue lues à chaque relecture (200 scripts par page).",
        SettingType.Integer, "10", Min: 1, Max: 50, Unit: "pages", Order: 99);

    public static readonly SettingDefinition MaxMinutes = new(
        "operations.helper-scripts.duree-max", SettingGroups.Operations, "Helper-Scripts : durée maximale d'un script",
        "Au-delà, le script est arrêté sur le nœud et l'opération finit en échec.",
        SettingType.Integer, "30", Min: 5, Max: 240, Unit: "min", Order: 99);
}
