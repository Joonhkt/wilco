using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Wilco.Api.Auth;
using Wilco.Api.Services;

namespace Wilco.Api.Modules.Prometheus;

/// <summary>Metrics of {app} for the <c>/metrics</c> page, limited to what the token's owner sees; reads only.</summary>
public interface IMetricsService
{
    /// <summary>Text in Prometheus format. An unreadable part does not prevent the others: <c>wilco_metrics_part_up</c> reports it at 0.</summary>
    Task<string> RenderAsync(AppUser user, CancellationToken ct);
}

/// <summary>
///     Gathers the metrics: Health items by severity, backup failures of the last 24 hours, RAM headroom if the largest node
///     goes down (Load report computation), reachable datacenters, state of the components and connectors. No call to Proxmox is made for
///     Health and Status; the headroom and the backups are kept for <see cref="PrometheusSettings.MetricsCacheSeconds" /> seconds per person.
/// </summary>
internal sealed class MetricsService(
    IHealthService health,
    IPbsWriterService backups,
    ILoadReportService load,
    IEtatWilcoService state,
    ISettingsService settings,
    TimeProvider time,
    ILogger<MetricsService> logger,
    IAccessContext? access = null) : IMetricsService
{
    private readonly AsyncTtlCache<IReadOnlyList<MetricSample>> _Slow = new(time);

    public async Task<string> RenderAsync(AppUser user, CancellationToken ct)
    {
        var samples = new List<MetricSample>();
        await PartAsync("health", samples, c => HealthAsync(user, c), ct);
        await PartAsync("state", samples, StateAsync, ct);
        var ttl = TimeSpan.FromSeconds(settings.GetInteger(PrometheusSettings.MetricsCacheSeconds));
        await PartAsync("backups", samples, c => _Slow.GetOrAddAsync("backups|" + user.Id, ttl, BackupsAsync, c), ct);
        await PartAsync("node_loss", samples, c => _Slow.GetOrAddAsync("loss|" + user.Id, ttl, LossAsync, c), ct);
        return MetricsExposition.Write(samples);
    }

    private async Task PartAsync(string name, List<MetricSample> samples, Func<CancellationToken, Task<IReadOnlyList<MetricSample>>> read, CancellationToken ct)
    {
        var up = 1;
        try
        {
            samples.AddRange(await read(ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            up = 0;
            logger.LogInformation("Mesures « {Part} » illisibles : {Message}", name, ex.Message);
        }

        samples.Add(MetricsExposition.Of("wilco_metrics_part_up", "1 si cette partie des mesures a pu être lue.", up, ("part", name)));
    }

    private async Task<IReadOnlyList<MetricSample>> HealthAsync(AppUser user, CancellationToken ct)
    {
        var report = await health.GetLastAsync(user, ct);
        var sections = report.Sections.Where(s => s.Kind == HealthSectionKind.Datacenter).ToList();
        var unreachable = report.Findings.Concat(sections.SelectMany(s => s.Findings))
            .Where(f => f.Check == HealthCheckIds.DatacenterUnreachable)
            .Select(f => f.DatacenterName).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return
        [
            .. MetricsRules.Findings(report.Findings),
            .. sections.Select(s => MetricsExposition.Of("wilco_datacenter_up", "1 si le datacenter répond à la dernière vérification de la Santé.",
                unreachable.Contains(s.Name) || s.Findings.Any(f => f.Check == HealthCheckIds.DatacenterUnreachable) ? 0 : 1, ("datacenter", s.Name))),
            MetricsExposition.Of("wilco_health_checked_timestamp_seconds", "Fin de la dernière vérification complète de la Santé (secondes Unix).",
                report.CheckedAt.ToUnixTimeSeconds())
        ];
    }

    private async Task<IReadOnlyList<MetricSample>> StateAsync(CancellationToken ct)
    {
        var etat = await state.GetAsync(ct);
        return
        [
            .. etat.Pieces.Select(p => MetricsExposition.Of("wilco_piece_up", "1 si la pièce (cœur, base, portail, connecteur) répond sans lenteur ni coupure.",
                p.Level == EtatNiveau.Down ? 0 : 1, ("kind", p.Kind.ToString().ToLowerInvariant()), ("piece", p.Name))),
            .. etat.Pieces.Where(p => p.LastContact is not null).Select(p => MetricsExposition.Of("wilco_piece_last_contact_timestamp_seconds",
                "Dernier contact de la pièce (secondes Unix).", p.LastContact!.Value.ToUnixTimeSeconds(), ("kind", p.Kind.ToString().ToLowerInvariant()), ("piece", p.Name))),
            MetricsExposition.Of("wilco_state_alerts", Entities.Localization.AppIdentity.Apply("Alertes ouvertes de la page État de {app}."), etat.Alerts.Count)
        ];
    }

    private async Task<IReadOnlyList<MetricSample>> BackupsAsync(CancellationToken ct)
    {
        // Limited reader (token of a person with a scope): only the datacenters it covers in full count, as for Health.
        // Without an access context, no scope is assumed: nothing is counted.
        var scope = access?.Scope(Capabilities.Infrastructure) ?? AccessScope.Nothing;
        var failures = (await backups.GetVzdumpFailuresAsync(false, ct)).Where(f => scope.CoversDatacenter(f.DatacenterId)).ToList();
        return MetricsRules.BackupFailures(failures, time.GetUtcNow());
    }

    private async Task<IReadOnlyList<MetricSample>> LossAsync(CancellationToken ct)
    {
        // Same computation as the Load report (period "day", maxima); only the N-1 of each datacenter is taken.
        var report = await load.GetAsync(null, null, "day", "MAX", ct);
        return MetricsRules.NodeLoss(report.Datacenters);
    }
}

/// <summary>Pure core of the metrics: counts by severity, backup failures over 24 h, RAM headroom for the loss of a node.</summary>
internal static class MetricsRules
{
    public static readonly TimeSpan BackupWindow = TimeSpan.FromHours(24);

    /// <summary>Health items by datacenter (empty: item without a datacenter) and severity; the three severities are always written.</summary>
    public static IReadOnlyList<MetricSample> Findings(IReadOnlyList<HealthFindingDto> findings)
    {
        var scopes = findings.Select(f => f.DatacenterName ?? "").Append("").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return
        [
            .. scopes.SelectMany(scope => new[] { HealthSeverity.Critical, HealthSeverity.Warning, HealthSeverity.Info }.Select(severity => MetricsExposition.Of(
                "wilco_health_findings", "Points à traiter de la Santé, par gravité (critical, warning, info) et datacenter.",
                findings.Count(f => f.Severity == severity && (f.DatacenterName ?? "") == scope), ("severity", severity.ToString().ToLowerInvariant()),
                ("datacenter", scope))))
        ];
    }

    /// <summary>Failed vzdump backups of the last 24 hours, per datacenter (a count of 0 for each datacenter that had some).</summary>
    public static IReadOnlyList<MetricSample> BackupFailures(IReadOnlyList<PbsBackupFailureDto> failures, DateTimeOffset now)
    {
        var recent = failures.Where(f => f.Time >= now - BackupWindow).ToList();
        var names = failures.Select(f => f.DatacenterName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return
        [
            MetricsExposition.Of("wilco_backups_failed_24h_total", "Sauvegardes vzdump en échec sur les dernières 24 heures, tous datacenters.", recent.Count),
            .. names.Select(name => MetricsExposition.Of("wilco_backups_failed_24h", "Sauvegardes vzdump en échec sur les dernières 24 heures, par datacenter.",
                recent.Count(f => f.DatacenterName == name), ("datacenter", name)))
        ];
    }

    /// <summary>
    ///     RAM headroom if the largest node goes down: remaining RAM minus RAM used by the running guests, in bytes (negative: shortfall).
    ///     Only the datacenters read with an N-1 (at least two nodes) are there.
    /// </summary>
    public static IReadOnlyList<MetricSample> NodeLoss(IReadOnlyList<LoadDatacenterDto> datacenters) =>
    [
        .. datacenters.Where(d => d.Capacity?.N1 is not null).SelectMany(d =>
        {
            var n1 = d.Capacity!.N1!;
            var labels = new[] { ("datacenter", d.DatacenterName), ("node", n1.Node) };
            return new[]
            {
                MetricsExposition.Of("wilco_node_loss_ram_margin_bytes",
                    "RAM de marge si le plus gros nœud tombe (restante moins utilisée par les invités en marche ; négatif : manque).",
                    n1.RamLeft - n1.RamAllocatedRunning, labels),
                MetricsExposition.Of("wilco_node_loss_fits", "1 si ce qui tourne tient sur les autres nœuds quand le plus gros tombe.", n1.Fits ? 1 : 0, labels)
            };
        })
    ];
}
