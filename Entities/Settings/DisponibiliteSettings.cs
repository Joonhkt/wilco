using Entities.Models;

namespace Entities.Settings;

/// <summary>Availability (SLA) of hosts, clusters and PBS: target and color threshold, measurement gap, retention.</summary>
public static class DisponibiliteSettings
{
    // Target 99.9% by default, red below 99%.
    public static readonly SettingDefinition Objective = new(
        "interface.rapports.disponibilite.objectif", SettingGroups.Interface, "Disponibilité : objectif",
        "Disponibilité à partir de laquelle un nœud, un cluster ou un PBS est en vert (Rapports › Disponibilité, tuiles des fiches) ; en dessous, orange.",
        SettingType.Decimal, "99.9", Min: 50, Max: 100, Unit: "%", Public: true, Order: 79);

    public static readonly SettingDefinition Critical = new(
        "interface.rapports.disponibilite.rouge", SettingGroups.Interface, "Disponibilité : rouge sous",
        "Disponibilité sous laquelle un nœud, un cluster ou un PBS passe en rouge (au plus l'objectif).",
        SettingType.Decimal, "99", Min: 0, Max: 100, Unit: "%", Public: true, Order: 79);

    public static readonly SettingDefinition GapSeconds = new(
        "interface.rapports.disponibilite.trou", SettingGroups.Interface, "Disponibilité : sans mesure au-delà de",
        "Délai sans vérification de la connexion au-delà duquel la période n'est pas mesurée (application arrêtée) : ni pour ni contre.",
        SettingType.Integer, "300", Min: 60, Max: 86400, Unit: "s", Order: 79);

    public static readonly SettingDefinition RetentionDays = new(
        "interface.rapports.disponibilite.conservation", SettingGroups.Interface, "Disponibilité : conservation",
        "Historique de disponibilité gardé ; au-delà, il est supprimé (12 mois au moins pour le rapport complet).",
        SettingType.Integer, "365", Min: 30, Max: 3650, Unit: "jours", Order: 79);
}
