using System.Text.Json;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Controllers;
using Wilco.Api.Modules.Grafana;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Prometheus;

/// <summary>Observability: state of the Grafana dashboards, Prometheus block, supplied dashboards, secrets never displayed.</summary>
[TestFixture]
public sealed class ObservabiliteTests
{
    [TestCase(null, null, "h2", false, null, GrafanaDashboardState.ToPush)]
    [TestCase("h1", 3L, "h1", false, null, GrafanaDashboardState.UpToDate)]
    [TestCase("h1", 3L, "h2", false, null, GrafanaDashboardState.Update)]
    [TestCase("h1", 3L, "h1", true, 3L, GrafanaDashboardState.UpToDate)]
    [TestCase("h1", 3L, "h1", true, 4L, GrafanaDashboardState.ModifiedInGrafana)]
    [TestCase("h1", 3L, "h1", true, null, GrafanaDashboardState.ToPush)]
    [TestCase(null, null, "h1", true, 1L, GrafanaDashboardState.ModifiedInGrafana)]
    public void State_WhenPushedAndRemoteKnown_ShouldTellWhatThePushDoes(string? pushed, long? pushedVersion, string current, bool reached, long? remote, GrafanaDashboardState expected) =>
        Assert.That(ObservabiliteRules.State(pushed, pushedVersion, current, reached, remote), Is.EqualTo(expected));

    [Test]
    public void Tones_WhenStatusNotYetRead_ShouldBeEmptyWithoutThrowing() =>
        Assert.Multiple(() =>
        {
            Assert.That(ObservabiliteRules.LokiTone(null, tested: true), Is.Empty);
            Assert.That(ObservabiliteRules.PromTone(null, newToken: false, silent: true), Is.Empty);
            Assert.That(ObservabiliteRules.GrafTone(null), Is.Empty);
            Assert.That(ObservabiliteRules.LokiTone(new LokiStatusDto { Configured = true, TestError = "x" }, tested: true), Is.EqualTo("act-red"));
            Assert.That(ObservabiliteRules.GrafTone(new GrafanaStatusDto { Configured = true, HasToken = true, Reached = true }), Is.EqualTo("act-green"));
        });

    [Test]
    public void ScrapeBlock_WhenHttpsHost_ShouldNamePathSchemeAndTargetButNoToken()
    {
        var block = ObservabiliteRules.ScrapeBlock("https://wilco.exemple.lan:8443/metrics");

        Assert.Multiple(() =>
        {
            Assert.That(block, Does.Contain("scheme: https").And.Contain("targets: [\"wilco.exemple.lan:8443\"]").And.Contain("credentials_file: /etc/prometheus/wilco.token"));
            Assert.That(block, Does.Not.Contain("wlc_"));
            Assert.That(ObservabiliteRules.MetricsUrl("http", "wilco.lan"), Is.EqualTo("http://wilco.lan/metrics"));
            Assert.That(ObservabiliteRules.MetricsUrl("https", " "), Is.Null);
        });
    }

    [Test]
    public void IsCollectToken_WhenNameAndScopeMatchExactly_ShouldBeTheCollectToken() =>
        Assert.Multiple(() =>
        {
            Assert.That(ObservabiliteRules.IsCollectToken("Prometheus", "metrics:r"), Is.True);
            Assert.That(ObservabiliteRules.IsCollectToken("Prometheus", "*:r"), Is.False);
            Assert.That(ObservabiliteRules.IsCollectToken("Autre", "metrics:r"), Is.False);
        });

    [Test]
    public void Dashboards_WhenLoaded_ShouldBeFourWithFixedUidsAndNoHardCodedDatasource()
    {
        var all = GrafanaDashboards.All;

        Assert.Multiple(() =>
        {
            Assert.That(all.Select(d => d.Uid), Is.EqualTo(new[] { "wilco-problemes", "wilco-sante", "wilco-sauvegardes", "wilco-marge" }));
            foreach (var dashboard in all)
            {
                using var document = JsonDocument.Parse(dashboard.Json);
                Assert.That(document.RootElement.GetProperty("panels").GetArrayLength(), Is.GreaterThan(2), dashboard.Uid);
                Assert.That(dashboard.Json, Does.Contain("${datasource}"), dashboard.Uid);
                Assert.That(dashboard.Hash, Has.Length.EqualTo(16), dashboard.Uid);
            }
        });
    }

    [Test]
    public void Dashboards_WhenQueried_ShouldOnlyUseMetricsTheMetricsPageExposes()
    {
        var exposed = new[]
        {
            "wilco_health_findings", "wilco_health_checked_timestamp_seconds", "wilco_datacenter_up", "wilco_backups_failed_24h", "wilco_backups_failed_24h_total",
            "wilco_node_loss_ram_margin_bytes", "wilco_node_loss_fits", "wilco_piece_up", "wilco_state_alerts", "wilco_metrics_part_up"
        };
        var used = GrafanaDashboards.All.SelectMany(d => System.Text.RegularExpressions.Regex.Matches(d.Json, "wilco_[a-z0-9_]+").Select(m => m.Value))
            .Where(name => name != "wilco_sante" && !name.StartsWith("wilco_probl", StringComparison.Ordinal)).Distinct().ToList();

        Assert.That(used.Except(exposed), Is.Empty);
    }

    [Test]
    public void Requests_WhenPrinted_ShouldNotShowTheSecret() =>
        Assert.Multiple(() =>
        {
            Assert.That(new GrafanaTokenRequest { Token = "glsa_super-secret" }.ToString(), Does.Not.Contain("super-secret"));
            Assert.That(new PrometheusCollectCreatedDto { Token = "wlc_mt_secret" }.ToString(), Does.Not.Contain("secret"));
        });

    [Test]
    public void Controllers_WhenMappedToTokenDomains_ShouldNotBeOpenedByTheMetricsRight()
    {
        var push = typeof(GrafanaController).GetMethod(nameof(GrafanaController.PushAsync))!;
        var create = typeof(PrometheusCollectController).GetMethod(nameof(PrometheusCollectController.CreateAsync))!;

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopeMap.AllowsAction(["metrics:r"], typeof(GrafanaController), push, null), Is.False);
            Assert.That(ApiTokenScopeMap.AllowsAction(["metrics:r"], typeof(PrometheusCollectController), create, null), Is.False);
            Assert.That(ApiTokenScopeMap.AllowsAction(["integrations:w"], typeof(GrafanaController), push, null), Is.True);
        });
    }
}
