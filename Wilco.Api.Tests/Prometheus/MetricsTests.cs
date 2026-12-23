using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.AspNetCore.Mvc;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Modules.Prometheus;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Prometheus;

[TestFixture]
public sealed class MetricsTests
{
    private static readonly DateTimeOffset _Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    [Test]
    public void Write_WhenSamples_ShouldGroupUnderOneHelpAndTypeLine()
    {
        var text = MetricsExposition.Write(
        [
            MetricsExposition.Of("wilco_a", "Aide A.", 1, ("datacenter", "prod")),
            MetricsExposition.Of("wilco_b", "Aide B.", 2.5),
            MetricsExposition.Of("wilco_a", "Aide A.", 3, ("datacenter", "labo"))
        ]);

        Assert.That(text, Is.EqualTo("# HELP wilco_a Aide A.\n# TYPE wilco_a gauge\nwilco_a{datacenter=\"prod\"} 1\nwilco_a{datacenter=\"labo\"} 3\n"
                                     + "# HELP wilco_b Aide B.\n# TYPE wilco_b gauge\nwilco_b 2.5\n"));
    }

    [Test]
    public void Write_WhenLabelValueHasQuoteBackslashNewline_ShouldEscapeIt() =>
        Assert.That(MetricsExposition.Write([MetricsExposition.Of("wilco_a", "h", 1, ("node", "a\"b\\c\nd"))]), Does.Contain("node=\"a\\\"b\\\\c\\nd\""));

    [Test]
    public void Write_WhenHelpHasNewline_ShouldKeepOneLine() =>
        Assert.That(MetricsExposition.Write([MetricsExposition.Of("wilco_a", "ligne1\nligne2", 1)]), Does.StartWith("# HELP wilco_a ligne1\\nligne2\n"));

    [TestCase(double.NaN, "NaN")]
    [TestCase(double.PositiveInfinity, "+Inf")]
    [TestCase(double.NegativeInfinity, "-Inf")]
    [TestCase(-1536.5, "-1536.5")]
    [TestCase(1e21, "1E+21")]
    public void Number_WhenValue_ShouldUseInvariantPrometheusForm(double value, string expected) => Assert.That(MetricsExposition.Number(value), Is.EqualTo(expected));

    [Test]
    public void Findings_WhenMixedSeverities_ShouldCountPerDatacenterAndAlwaysWriteThreeSeverities()
    {
        var samples = MetricsRules.Findings(
        [
            Finding(HealthSeverity.Critical, "prod"), Finding(HealthSeverity.Warning, "prod"), Finding(HealthSeverity.Warning, "prod"), Finding(HealthSeverity.Info, null)
        ]);

        string Value(string datacenter, string severity) =>
            MetricsExposition.Number(samples.Single(s => s.Labels.Contains(("datacenter", datacenter)) && s.Labels.Contains(("severity", severity))).Value);

        Assert.Multiple(() =>
        {
            Assert.That(samples, Has.Count.EqualTo(6));
            Assert.That(Value("prod", "critical"), Is.EqualTo("1"));
            Assert.That(Value("prod", "warning"), Is.EqualTo("2"));
            Assert.That(Value("prod", "info"), Is.EqualTo("0"));
            Assert.That(Value("", "info"), Is.EqualTo("1"));
        });
    }

    [Test]
    public void Findings_WhenNone_ShouldWriteZerosOnce()
    {
        var samples = MetricsRules.Findings([]);

        Assert.That(samples.Select(s => s.Value), Is.EqualTo(new double[] { 0, 0, 0 }));
    }

    [Test]
    public void BackupFailures_WhenOldAndRecent_ShouldCountOnlyLast24Hours()
    {
        var samples = MetricsRules.BackupFailures(
        [
            Failure("prod", 100, _Now.AddHours(-1)), Failure("prod", 101, _Now.AddHours(-23)), Failure("prod", 102, _Now.AddHours(-25)), Failure("labo", 7, _Now.AddDays(-9))
        ], _Now);

        double Of(string datacenter) => samples.Single(s => s.Labels.Contains(("datacenter", datacenter))).Value;

        Assert.Multiple(() =>
        {
            Assert.That(samples.Single(s => s.Name == "wilco_backups_failed_24h_total").Value, Is.EqualTo(2));
            Assert.That(Of("prod"), Is.EqualTo(2));
            Assert.That(Of("labo"), Is.Zero);
        });
    }

    [Test]
    public void NodeLoss_WhenN1Present_ShouldGiveSignedMarginAndFit()
    {
        var samples = MetricsRules.NodeLoss(
        [
            Load("prod", new LoadN1Dto { Node = "pve3", Fits = true, RamLeft = 500, RamAllocatedRunning = 300 }),
            Load("labo", new LoadN1Dto { Node = "pve-demo2", Fits = false, RamLeft = 100, RamAllocatedRunning = 160 }),
            Load("solo", null)
        ]);

        Assert.Multiple(() =>
        {
            Assert.That(samples.Where(s => s.Name == "wilco_node_loss_ram_margin_bytes").Select(s => s.Value), Is.EqualTo(new double[] { 200, -60 }));
            Assert.That(samples.Where(s => s.Name == "wilco_node_loss_fits").Select(s => s.Value), Is.EqualTo(new double[] { 1, 0 }));
            Assert.That(samples.All(s => s.Labels.Any(l => l.Label == "node")), Is.True);
            Assert.That(samples.Any(s => s.Labels.Contains(("datacenter", "solo"))), Is.False);
        });
    }

    // --- Service: an unreadable part does not block the others.

    [Test]
    public async Task RenderAsync_WhenOnePartFails_ShouldSignalItAtZeroAndKeepTheOthers()
    {
        var health = Substitute.For<IHealthService>();
        health.GetLastAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new HealthReportDto { CheckedAt = _Now, Findings = [Finding(HealthSeverity.Critical, "prod")] });
        var backups = Substitute.For<IPbsWriterService>();
        backups.GetVzdumpFailuresAsync(false, Arg.Any<CancellationToken>()).Returns<IReadOnlyList<PbsBackupFailureDto>>(_ => throw new InvalidOperationException("pbs"));
        var load = Substitute.For<ILoadReportService>();
        load.GetAsync(null, null, "day", "MAX", Arg.Any<CancellationToken>()).Returns(new LoadReportDto { Datacenters = [Load("prod", new LoadN1Dto { Node = "pve3", Fits = true, RamLeft = 5, RamAllocatedRunning = 1 })] });
        var state = Substitute.For<IEtatWilcoService>();
        state.GetAsync(Arg.Any<CancellationToken>()).Returns(new EtatWilcoDto
        {
            At = _Now, Alerts = [],
            Pieces = [new EtatPieceDto { Id = "core", Kind = EtatPieceKind.Core, Name = "core" }, new EtatPieceDto { Id = "c1", Kind = EtatPieceKind.Connector, Name = "prod-1", Level = EtatNiveau.Down }]
        });
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(PrometheusSettings.MetricsCacheSeconds).Returns(0);
        var service = new MetricsService(health, backups, load, state, settings, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<MetricsService>.Instance);

        var text = await service.RenderAsync(AppUser.System, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("wilco_metrics_part_up{part=\"backups\"} 0"));
            Assert.That(text, Does.Contain("wilco_metrics_part_up{part=\"health\"} 1"));
            Assert.That(text, Does.Contain("wilco_health_findings{severity=\"critical\",datacenter=\"prod\"} 1"));
            Assert.That(text, Does.Contain("wilco_node_loss_ram_margin_bytes{datacenter=\"prod\",node=\"pve3\"} 4"));
            Assert.That(text, Does.Contain("wilco_piece_up{kind=\"connector\",piece=\"prod-1\"} 0"));
            Assert.That(text, Does.Contain("wilco_piece_up{kind=\"core\",piece=\"core\"} 1"));
            Assert.That(text, Does.Not.Contain("wilco_backups_failed_24h"));
        });
    }

    // --- Page: off by default, dedicated right.

    [Test]
    public async Task GetAsync_WhenDisabled_ShouldBeNotFoundWithoutReadingAnything()
    {
        var metrics = Substitute.For<IMetricsService>();
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(PrometheusSettings.MetricsEnabled).Returns(false);

        var result = await new MetricsController(metrics, settings, Substitute.For<ICurrentUserAccessor>()).GetAsync(CancellationToken.None);

        Assert.That(result, Is.TypeOf<NotFoundResult>());
        await metrics.DidNotReceiveWithAnyArgs().RenderAsync(default!, default);
    }

    [Test]
    public async Task GetAsync_WhenEnabled_ShouldServePrometheusTextFormat()
    {
        var metrics = Substitute.For<IMetricsService>();
        metrics.RenderAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns("# HELP a h\n");
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(PrometheusSettings.MetricsEnabled).Returns(true);
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(AppUser.System);

        var result = await new MetricsController(metrics, settings, users).GetAsync(CancellationToken.None);

        Assert.That(result, Is.TypeOf<ContentResult>().With.Property("ContentType").EqualTo(MetricsExposition.ContentType));
    }

    [Test]
    public void MetricsToken_WhenAuditReadCoversOneDatacenterOnly_ShouldBeNeitherOfferedNorAccepted()
    {
        // Same rule as /metrics ([Authorize] + "Audit log" on everything): a function on a single datacenter does not open it.
        IReadOnlyList<AccessGrant> oneDatacenter = [new(Capabilities.AuditRead, ScopeType.Datacenter, "dc-1", "DC 1")];
        IReadOnlyList<AccessGrant> everything = [new(Capabilities.AuditRead, ScopeType.All, null, null)];

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopeMap.Offered(oneDatacenter, []), Does.Not.Contain("metrics:r"));
            Assert.That(ApiTokenScopeMap.RolesAllow("metrics:r", [], oneDatacenter), Is.False);
            Assert.That(ApiTokenScopeMap.RolesAllow("metrics:r", [], []), Is.False, "droits inconnus : refusé");
            Assert.That(ApiTokenScopeMap.Offered(everything, []), Does.Contain("metrics:r"));
            Assert.That(ApiTokenScopeMap.RolesAllow("metrics:r", [], everything), Is.True);
        });
    }

    [Test]
    public void MetricsDomain_WhenControllerMapped_ShouldBeItsOwnScope()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopes.DomainOfController("MetricsController"), Is.EqualTo("metrics"));
            Assert.That(ApiTokenScopes.IsValidGrant("metrics:r"), Is.True);
            Assert.That(ApiTokenScopes.Allows(["metrics:r"], "metrics", ApiTokenLevel.Read), Is.True);
            Assert.That(ApiTokenScopes.Allows(["datacenters:w", "vms:r"], "metrics", ApiTokenLevel.Read), Is.False, "un autre droit n'ouvre pas les mesures");
            Assert.That(ApiTokenScopes.Allows(["metrics:r"], "datacenters", ApiTokenLevel.Read), Is.False, "le droit des mesures n'ouvre rien d'autre");
        });
    }

    [Test]
    public void MetricsAction_WhenTokenLacksMetricsScope_ShouldBeRefused()
    {
        var controller = typeof(MetricsController);
        var action = controller.GetMethod(nameof(MetricsController.GetAsync))!;

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopeMap.AllowsAction(["metrics:r"], controller, action, null), Is.True);
            Assert.That(ApiTokenScopeMap.AllowsAction(["datacenters:r"], controller, action, null), Is.False);
            Assert.That(ApiTokenScopeMap.AllowsAction(["vms:w", "nodes:w"], controller, action, null), Is.False);
            Assert.That(ApiTokenScopeMap.AllowsAction(["*:r"], controller, action, null), Is.True);
        });
    }

    [Test]
    public void KeyRequest_WhenPrinted_ShouldNotShowTheToken() =>
        Assert.That(new PrometheusKeyRequest { Key = "super-secret-token" }.ToString(), Does.Not.Contain("super-secret"));

    private static HealthFindingDto Finding(HealthSeverity severity, string? datacenter) =>
        new() { Severity = severity, Category = "Nœud", Title = "t", DatacenterName = datacenter };

    private static PbsBackupFailureDto Failure(string datacenter, int vmId, DateTimeOffset at) =>
        new() { DatacenterId = datacenter, DatacenterName = datacenter, VmId = vmId, Message = "x", Time = at };

    private static LoadDatacenterDto Load(string name, LoadN1Dto? n1) =>
        new() { DatacenterId = name, DatacenterName = name, Capacity = new LoadCapacityDto { N1 = n1 } };
}
