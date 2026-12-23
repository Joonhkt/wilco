namespace Entities.Models;

/// <summary>State of a supplied Grafana dashboard, as seen from Settings.</summary>
public enum GrafanaDashboardState
{
    /// <summary>Never pushed, or missing from Grafana.</summary>
    ToPush,

    /// <summary>Pushed, identical to the one supplied.</summary>
    UpToDate,

    /// <summary>Pushed, but {app} now supplies a more recent version.</summary>
    Update,

    /// <summary>Present in Grafana and changed there since the last push (or never pushed by {app}): the push replaces it.</summary>
    ModifiedInGrafana
}

public sealed record GrafanaDashboardDto
{
    /// <summary>Fixed identifier ("wilco-sante").</summary>
    public string Uid { get; init; } = "";

    public string Title { get; init; } = "";
    public GrafanaDashboardState State { get; init; }
    public DateTimeOffset? PushedAt { get; init; }

    /// <summary>Result of the last push for this dashboard: null if pushed or not tried, otherwise the reason.</summary>
    public string? Error { get; init; }
}

/// <summary>Grafana in Settings: configured or not, token in the vault or not (never the token), dashboards supplied.</summary>
public sealed record GrafanaStatusDto
{
    public bool Configured { get; init; }
    public bool HasToken { get; init; }
    public string FolderTitle { get; init; } = "";
    public DateTimeOffset? LastPushAt { get; init; }
    public IReadOnlyList<GrafanaDashboardDto> Dashboards { get; init; } = [];

    /// <summary>Reason for the last refused test or push; null if all is well (or not tried).</summary>
    public string? Error { get; init; }

    /// <summary>True if Grafana answered the test or the push of this call (the "modified" states are then read from Grafana).</summary>
    public bool Reached { get; init; }
}

/// <summary>Token of the Grafana service account entered in Settings.</summary>
public sealed record GrafanaTokenRequest
{
    public required string Token { get; init; }

    /// <summary>Never the token in a log.</summary>
    public override string ToString() => "GrafanaTokenRequest { Token = *** }";
}

/// <summary>Prometheus scrape token ("Metrics" right only): never the token, only what is needed to recognize it.</summary>
public sealed record PrometheusCollectDto
{
    /// <summary>/metrics page open ("metrics.actif" setting).</summary>
    public bool MetricsEnabled { get; init; }

    public bool HasToken { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }
    public DateTimeOffset? LastCallAt { get; init; }

    /// <summary>Start of the token ("wlc_AbCd"), to recognize it.</summary>
    public string? Hint { get; init; }
}

/// <summary>New scrape token: the secret is only returned here, a single time.</summary>
public sealed record PrometheusCollectCreatedDto
{
    public string Token { get; init; } = "";
    public PrometheusCollectDto Status { get; init; } = new();

    /// <summary>Never the token in a log.</summary>
    public override string ToString() => "PrometheusCollectCreatedDto { Token = *** }";
}
