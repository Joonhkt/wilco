using System.Globalization;
using Entities.Localization;
using Entities.Models;

namespace Entities.Services;

/// <summary>Pure core of observability: state of a Grafana dashboard, Prometheus configuration block.</summary>
public static class ObservabiliteRules
{
    /// <summary>Color of the Loki badge; "" as long as the state is not read (the header renders before the reading).</summary>
    public static string LokiTone(LokiStatusDto? status, bool tested) =>
        status is null || !status.Configured ? "" : !tested ? "act-grey" : status.TestError is null ? "act-green" : "act-red";

    /// <summary>Color of the Prometheus badge; "" as long as the state is not read.</summary>
    public static string PromTone(PrometheusCollectDto? status, bool newToken, bool silent) =>
        status is null || !status.MetricsEnabled ? "" : !status.HasToken || newToken || silent ? "act-yellow" : "act-green";

    /// <summary>Color of the Grafana badge; "" as long as the state is not read.</summary>
    public static string GrafTone(GrafanaStatusDto? status) =>
        status is null || !status.Configured || !status.HasToken ? "" : status.Error is not null ? "act-red" : status.Reached ? "act-green" : "act-grey";

    /// <summary>
    ///     Fingerprint of the settings of a group (key and value of each): changes as soon as a setting of the card changes, wherever it
    ///     comes from (settings list of the page, card); the card then reads its state again.
    /// </summary>
    public static string SettingsSignature(IEnumerable<SettingDto> settings, string group)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return string.Join('\n', settings.Where(s => string.Equals(s.Group, group, StringComparison.Ordinal)).OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Key + "=" + s.Value));
    }

    /// <summary>Name of the Prometheus scrape token (personal API token, "Metrics" right only).</summary>
    public const string CollectTokenName = "Prometheus";

    /// <summary>Right of the scrape token: reading the metrics page, nothing else.</summary>
    public const string CollectScope = "metrics:r";

    /// <summary>Is an API token the scrape token (exact name and right)?</summary>
    public static bool IsCollectToken(string? name, string? scope) =>
        string.Equals(name?.Trim(), CollectTokenName, StringComparison.Ordinal) && string.Equals(scope, CollectScope, StringComparison.Ordinal);

    /// <summary>Grafana folder of the provided dashboards (fixed identifier: a second push finds it again).</summary>
    public static string GrafanaFolderTitle => AppIdentity.Name;

    public const string GrafanaFolderUid = "wilco";

    /// <summary>Fingerprint of a provided dashboard: changes as soon as its JSON changes.</summary>
    public static string Hash(string json) => TextRules.Sha256Hex(json)[..16];

    /// <summary>
    ///     State of a dashboard. <paramref name="reached" />: Grafana has been read (test, preview or push); otherwise only the local
    ///     states can be deduced. <paramref name="remoteVersion" />: version of the dashboard in Grafana, <c>null</c> if it is absent.
    /// </summary>
    public static GrafanaDashboardState State(string? pushedHash, long? pushedVersion, string currentHash, bool reached, long? remoteVersion)
    {
        if (reached)
        {
            if (remoteVersion is null)
                return GrafanaDashboardState.ToPush;
            if (pushedHash is null || pushedVersion != remoteVersion)
                return GrafanaDashboardState.ModifiedInGrafana;
        }
        else if (pushedHash is null)
            return GrafanaDashboardState.ToPush;

        return pushedHash == currentHash ? GrafanaDashboardState.UpToDate : GrafanaDashboardState.Update;
    }

    /// <summary>Label of the state (the screen translates it).</summary>
    public static string StateLabel(GrafanaDashboardState state) => state switch
    {
        GrafanaDashboardState.UpToDate => "À jour",
        GrafanaDashboardState.Update => "Nouvelle version",
        GrafanaDashboardState.ModifiedInGrafana => "Modifié dans Grafana",
        _ => "À pousser"
    };

    /// <summary>
    ///     Address of the metrics page to scrape, from the address of the API as the interface calls it ("http://api:8080/api" →
    ///     "http://api:8080/metrics"): the interface does not serve this page. <c>null</c> without an address.
    /// </summary>
    public static string? MetricsUrl(string? apiBaseUrl) =>
        Uri.TryCreate(apiBaseUrl?.Trim(), UriKind.Absolute, out var api) && api.Scheme is "http" or "https" ? $"{api.Scheme}://{api.Authority}/metrics" : null;

    /// <summary><c>scrape_configs</c> block ready to paste, with the address; the token stays in a file (never written here).</summary>
    public static string ScrapeBlock(string metricsUrl)
    {
        var uri = new Uri(metricsUrl);
        var target = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port.ToString(CultureInfo.InvariantCulture)}";
        return $"""
                scrape_configs:
                  - job_name: wilco
                    scheme: {uri.Scheme}
                    metrics_path: /metrics
                    authorization:
                      type: Bearer
                      credentials_file: /etc/prometheus/wilco.token
                    static_configs:
                      - targets: ["{target}"]
                """;
    }
}
