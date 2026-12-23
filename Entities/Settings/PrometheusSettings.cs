using Entities.Models;

namespace Entities.Settings;

/// <summary>
///     Prometheus: optional reading of the fine history of the charts (prometheus-pve-exporter exporter), and <c>/metrics</c> metrics page
///     of {app} read by Prometheus. Without an address, the charts remain those of the Proxmox history.
/// </summary>
public static class PrometheusSettings
{
    public static readonly SettingDefinition Url = new(
        "prometheus.url", SettingGroups.Observabilite, "Adresse de Prometheus",
        "Adresse de l'API de Prometheus (ex. http://prometheus:9090). Vide : les graphiques de la fiche VM et de la fiche nœud viennent de l'historique de Proxmox.",
        SettingType.Text, "", Max: 300, Order: 110);

    public static readonly SettingDefinition TimeoutSeconds = new(
        "prometheus.delai", SettingGroups.Observabilite, "Délai d'une lecture de Prometheus",
        "Temps laissé à Prometheus pour répondre ; au-delà, le graphique retombe sur l'historique de Proxmox.",
        SettingType.Integer, "10", Min: 2, Max: 60, Unit: "s", Order: 120);

    public static readonly SettingDefinition LabelFilter = new(
        "prometheus.filtre", SettingGroups.Observabilite, "Filtre d'étiquettes",
        "Étiquettes ajoutées à chaque requête, pour plusieurs clusters dans le même Prometheus (ex. cluster=\"{datacenter}\" : {datacenter} devient l'identifiant du datacenter). Vide : aucun filtre.",
        SettingType.Text, "", Max: 200, Order: 130);

    public static readonly SettingDefinition MetricsEnabled = new(
        "metrics.actif", SettingGroups.Observabilite, "Page de mesures /metrics",
        "Publie les mesures de {app} au format Prometheus, pour une clé API/MCP portant le droit « Mesures ». Coupée par défaut.",
        SettingType.Boolean, "false", Order: 140);

    public static readonly SettingDefinition MetricsCacheSeconds = new(
        "metrics.cache", SettingGroups.Observabilite, "Mesures : durée de garde",
        "Les mesures coûteuses (marge de perte d'un nœud, sauvegardes en échec) sont relues au plus souvent à cet intervalle, quelle que soit la fréquence de Prometheus.",
        SettingType.Integer, "120", Min: 0, Max: 3600, Unit: "s", Order: 150);
}
