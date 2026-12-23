using Entities.Models;

namespace Entities.Settings;

/// <summary>Connectors of the Clients space (Semaphore, Guacamole, Uptime Kuma): timeouts, token and re-reads.</summary>
public static class ConnectorsSettings
{
    public static readonly SettingDefinition TimeoutSeconds = new(
        "clients.connecteurs.delai", SettingGroups.Clients, "Délai d'un appel à Semaphore, Guacamole ou Uptime Kuma",
        "Temps laissé à un connecteur (et au bouton Tester) ; au-delà, l'appel échoue.",
        SettingType.Integer, "5", Min: 2, Max: 120, Unit: "s", Order: 10);

    public static readonly SettingDefinition GuacamoleTokenMinutes = new(
        "clients.guacamole.duree-jeton", SettingGroups.Clients, "Réutilisation du jeton Guacamole",
        "Réutilisation du jeton Guacamole du compte de service, sous le délai d'inactivité de Guacamole (60 min).",
        SettingType.Integer, "30", Min: 1, Max: 720, Unit: "min", Order: 20);

    public static readonly SettingDefinition UptimeKumaCacheSeconds = new(
        "clients.uptime-kuma.cache", SettingGroups.Clients, "Relecture des sondes Uptime Kuma",
        "Intervalle minimal entre deux lectures d'Uptime Kuma. 0 : à chaque affichage.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 30);

    public static readonly SettingDefinition GatusCacheSeconds = new(
        "clients.gatus.cache", SettingGroups.Clients, "Relecture des sondes Gatus",
        "Intervalle minimal entre deux lectures de l'API de Gatus. 0 : à chaque affichage.",
        SettingType.Integer, "30", Min: 0, Max: 600, Unit: "s", Order: 35);

    public static readonly SettingDefinition TerrakubeCacheSeconds = new(
        "clients.terrakube.cache", SettingGroups.Clients, "Relecture de Terrakube",
        "Intervalle minimal entre deux lectures des espaces de travail et des états OpenTofu dans Terrakube. 0 : à chaque affichage.",
        SettingType.Integer, "300", Min: 0, Max: 3600, Unit: "s", Order: 36);

    public static readonly SettingDefinition ProbeSourceChoice = new(
        "clients.sondes.source", SettingGroups.Clients, "Source des sondes",
        "Source lue pour la tuile des sondes en ligne, la fiche client et les contrôles. Automatique : Gatus s'il est réglé, sinon Uptime Kuma.",
        SettingType.Choice, Services.ProbeSourceRules.ChoiceAuto,
        Choices:
        [
            new SettingChoice(Services.ProbeSourceRules.ChoiceAuto, "Automatique"), new SettingChoice(Services.ProbeSourceRules.ChoiceGatus, "Gatus"),
            new SettingChoice(Services.ProbeSourceRules.ChoiceUptimeKuma, "Uptime Kuma")
        ], Order: 36);

    public static readonly SettingDefinition SemaphoreRefreshSeconds = new(
        "clients.semaphore.rafraichissement", SettingGroups.Clients, "Rafraîchissement du journal d'une tâche Semaphore",
        "Intervalle de relecture d'une tâche Semaphore en cours suivie en direct.",
        SettingType.Integer, "2", Min: 1, Max: 30, Unit: "s", Public: true, Order: 40);
}
