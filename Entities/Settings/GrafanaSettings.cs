using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Grafana (optional): address and timeout; the service account token (Editor role) is not set here, it goes to the vault.
///     The four provided dashboards are pushed with "Push to Grafana" (folder "Wilco", fixed identifiers).
/// </summary>
public static class GrafanaSettings
{
    public static readonly SettingDefinition Url = new(
        "observabilite.grafana.adresse", SettingGroups.Observabilite, "Grafana : adresse",
        "Adresse de base de Grafana, en https seulement (« https://grafana.example.com ») : son jeton part à chaque appel. Vide : aucune poussée des tableaux fournis.",
        SettingType.Text, "", Max: 256, Order: 210);

    public static readonly SettingDefinition TimeoutSeconds = new(
        "observabilite.grafana.delai", SettingGroups.Observabilite, "Grafana : délai de réponse",
        "Temps laissé à Grafana pour répondre à chaque appel de la poussée ou du test.",
        SettingType.Integer, "15", Min: 2, Max: 120, Unit: "s", Order: 220);
}
