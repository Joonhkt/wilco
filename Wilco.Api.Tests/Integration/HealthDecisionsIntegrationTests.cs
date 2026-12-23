using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Localization;
using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health, ignored alerts: ignoring an alert takes it out of the counters and lists it in "Ignored"; reactivating, expiry and
///     worsening bring it back; each decision is traced; an operations role is required. Alert used: the certificate of the last
///     node of the fake Proxmox, which expires in 12 days (warning under 30 days).
/// </summary>
[TestFixture]
public sealed class HealthDecisionsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Dc = null!;

    [OneTimeSetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Ignore_ShouldTakeTheAlertOutOfTheCountsUntilItIsReactivated()
    {
        var before = await RefreshAsync();
        var certificate = Certificate(before);
        var warnings = Section(before).Warnings;

        var decision = await IgnoreAsync(new HealthIgnoreRequest
        {
            Key = certificate.Key!, Reason = HealthIgnoreReason.Planned, Comment = "ticket 4242", Days = 7
        });
        var ignored = await GetAsync<HealthReportDto>("/api/health");
        var summary = await GetAsync<IReadOnlyList<HealthSummaryDto>>("/api/health/summary");
        var listed = await GetAsync<IReadOnlyList<HealthDecisionDto>>("/api/health/decisions");

        var reactivated = await SendAsync<HealthDecisionDto>(HttpMethod.Delete, $"/api/health/decisions/{decision.Id}");
        var after = await GetAsync<HealthReportDto>("/api/health");
        var again = await _Client.DeleteAsync($"/api/health/decisions/{decision.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(decision.Severity, Is.EqualTo(HealthSeverity.Warning), "gravité notée au moment de la décision");
            Assert.That(decision.ExpiresAt, Is.Not.Null);
            Assert.That(ignored.Findings.Select(f => f.Key), Does.Not.Contain(certificate.Key));
            Assert.That(Section(ignored).Warnings, Is.EqualTo(warnings - 1), "compteurs du bloc");
            Assert.That(summary.Single(s => s.Id == _Dc.Id).Warnings, Is.EqualTo(warnings - 1), "synthèse des autres écrans (dashboard, Datacenters)");
            Assert.That(ignored.Ignored.Single().Decision.Id, Is.EqualTo(decision.Id));
            Assert.That(ignored.Ignored.Single().Findings.Single().Key, Is.EqualTo(certificate.Key));
            Assert.That(ignored.Ignored.Single().Decision.Comment, Is.EqualTo("ticket 4242"));
            Assert.That(listed.Single(d => d.Id == decision.Id).Active, Is.True);
            Assert.That(reactivated.End, Is.EqualTo(HealthDecisionEnd.Reactivated));
            Assert.That(after.Findings.Select(f => f.Key), Does.Contain(certificate.Key));
            Assert.That(after.Ignored, Is.Empty);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "déjà réactivée");
        });

        var audits = await AuditAsync();
        Assert.Multiple(() =>
        {
            Assert.That(audits.Any(a => a.Action == AuditActions.HealthIgnore && a.EntityId == certificate.Key && a.Details!.Contains("ticket 4242", StringComparison.Ordinal)), Is.True);
            Assert.That(audits.Any(a => a.Action == AuditActions.HealthReactivate && a.EntityId == certificate.Key && a.Details!.Contains("à la main", StringComparison.Ordinal)), Is.True);
        });
    }

    [Test]
    public async Task Ignore_WhenTheBellKeepsTheNotificationOfTheAlert_ShouldHideItAtOnceAndShowItAgainOnReactivate()
    {
        var certificate = Certificate(await RefreshAsync());
        var posts = _Factory.Services.GetRequiredService<IBellPosts>();
        var nodes = new HashSet<BellFamily> { BellFamily.Nodes };
        var viewer = new BellViewer("user:x", "x@example.org", nodes, false, new ConnectivityViewer(false, new HashSet<string>(), false),
            new EffectiveAccessDto { PrincipalId = "user:x", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, _Dc.Id, null)] },
            new AppUser("user:x", "x@example.org", [], null, null));
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        await posts.PostEventAsync(new NotificationOccurrence(NotificationCatalog.Certificate, _Dc.Name, NotificationEngineRules.FindingSubject("certificate", certificate.Subject), null,
            new LocalText(() => certificate.Title), certificate.Link));

        var shown = await posts.ForAsync(viewer, nodes, since, CancellationToken.None);
        var decision = await IgnoreAsync(new HealthIgnoreRequest { Key = certificate.Key!, Reason = HealthIgnoreReason.Planned, Days = 7 });
        var ignored = await posts.ForAsync(viewer, nodes, since, CancellationToken.None);
        await SendAsync<HealthDecisionDto>(HttpMethod.Delete, $"/api/health/decisions/{decision.Id}");
        var back = await posts.ForAsync(viewer, nodes, since, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(shown, Is.Not.Empty, "la notification gardée est dans la cloche");
            Assert.That(ignored, Is.Empty, "alerte ignorée : plus comptée dans la cloche");
            Assert.That(back, Is.Not.Empty, "réactivée : la ligne revient");
        });
    }

    [Test]
    public async Task Ignore_WhenEveryWarningIsIgnored_ShouldCountNoWarningAnywhereRightAwayAndBringThemBackOnReactivate()
    {
        var before = await RefreshAsync();
        var counted = Section(before).Findings.Where(f => f.Severity != HealthSeverity.Info).ToList();
        var (critical, warnings) = (Section(before).Critical, Section(before).Warnings);
        var decisions = new List<HealthDecisionDto>();
        foreach (var finding in counted.Where(f => f.Key is not null).DistinctBy(f => f.Key))
            decisions.Add(await IgnoreAsync(new HealthIgnoreRequest { Key = finding.Key!, Reason = HealthIgnoreReason.Planned, Days = 7 }));

        var report = await GetAsync<HealthReportDto>("/api/health");
        var summary = (await GetAsync<IReadOnlyList<HealthSummaryDto>>("/api/health/summary")).Single(s => s.Id == _Dc.Id);
        var revisionIgnored = report.Status.Revision;
        var current = await _Factory.Services.GetRequiredService<IHealthService>().CurrentFindingsAsync(CancellationToken.None);
        foreach (var decision in decisions)
            await SendAsync<HealthDecisionDto>(HttpMethod.Delete, $"/api/health/decisions/{decision.Id}");
        var back = await GetAsync<HealthReportDto>("/api/health");
        var backSummary = (await GetAsync<IReadOnlyList<HealthSummaryDto>>("/api/health/summary")).Single(s => s.Id == _Dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(counted.Where(f => f.Key is null), Is.Empty, "toute alerte jaune ou rouge peut être ignorée");
            Assert.That(Section(report).Critical + Section(report).Warnings, Is.Zero, "compteurs du bloc (anneau de la page)");
            Assert.That(report.Findings.Count(f => f.Severity != HealthSeverity.Info && f.DatacenterName == _Dc.Name), Is.Zero, "liste de la page");
            Assert.That(summary.Critical + summary.Warnings, Is.Zero, "synthèse des autres écrans (dashboard, Datacenters)");
            Assert.That(current.Count(f => f.Severity != HealthSeverity.Info && f.DatacenterName == _Dc.Name), Is.Zero, "cloche, rapports, mails, MCP");
            Assert.That(revisionIgnored, Is.GreaterThan(before.Status.Revision), "les écrans ouverts se relisent aussitôt (numéro d'état)");
            Assert.That(back.Status.Revision, Is.GreaterThan(revisionIgnored));
            Assert.That(Section(back).Critical, Is.EqualTo(critical));
            Assert.That(Section(back).Warnings, Is.EqualTo(warnings));
            Assert.That(backSummary.Warnings, Is.EqualTo(warnings));
        });
    }

    [Test]
    public async Task Ignore_WhenTheDurationIsOver_ShouldBringTheAlertBackAndAuditTheExpiry()
    {
        var certificate = Certificate(await RefreshAsync());
        var decision = await IgnoreAsync(new HealthIgnoreRequest { Key = certificate.Key!, Reason = HealthIgnoreReason.FalsePositive, Days = 7 });

        // The expiry passes (as 7 days later): the next reading notes it.
        await using (var db = await Contexts().CreateDbContextAsync())
            await db.HealthDecisions.Where(d => d.Id == decision.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        var report = await GetAsync<HealthReportDto>("/api/health");
        var listed = await GetAsync<IReadOnlyList<HealthDecisionDto>>("/api/health/decisions");

        Assert.Multiple(() =>
        {
            Assert.That(report.Findings.Select(f => f.Key), Does.Contain(certificate.Key));
            Assert.That(listed.Single(d => d.Id == decision.Id).End, Is.EqualTo(HealthDecisionEnd.Expired), "gardée en historique");
        });
        Assert.That((await AuditAsync()).Count(a => a.Action == AuditActions.HealthReactivate && a.EntityId == certificate.Key && a.Details!.Contains("durée écoulée", StringComparison.Ordinal)),
            Is.EqualTo(1), "tracée une seule fois");
    }

    [Test]
    public async Task Ignore_WhenTheAlertWorsens_ShouldLiftTheDecisionAndAuditWhy()
    {
        var certificate = Certificate(await RefreshAsync());
        var decision = await IgnoreAsync(new HealthIgnoreRequest
        {
            Key = certificate.Key!, Reason = HealthIgnoreReason.AcceptedRisk, Comment = "renouvelé le mois prochain", Days = null
        });
        try
        {
            // Critical threshold raised above 12 days: the same certificate turns critical on the next pass.
            await SendAsync<SettingDto>(HttpMethod.Put, $"/api/settings/{HealthSettings.CertificateCriticalDays.Key}", new SettingUpdateRequest { Value = "20" });
            var report = await RefreshAsync();
            var listed = await GetAsync<IReadOnlyList<HealthDecisionDto>>("/api/health/decisions");

            Assert.Multiple(() =>
            {
                Assert.That(decision.ExpiresAt, Is.Null, "jusqu'à nouvel ordre");
                Assert.That(report.Findings.Single(f => f.Key == certificate.Key).Severity, Is.EqualTo(HealthSeverity.Critical), "l'alerte compte de nouveau");
                Assert.That(report.Ignored.Select(i => i.Decision.Id), Does.Not.Contain(decision.Id));
                Assert.That(listed.Single(d => d.Id == decision.Id).End, Is.EqualTo(HealthDecisionEnd.Aggravated));
            });
            Assert.That((await AuditAsync()).Any(a => a.Action == AuditActions.HealthReactivate && a.EntityId == certificate.Key
                                                     && a.Details!.Contains("avertissement → critique", StringComparison.Ordinal)), Is.True);
        }
        finally
        {
            await SendAsync<SettingDto>(HttpMethod.Put, $"/api/settings/{HealthSettings.CertificateCriticalDays.Key}",
                new SettingUpdateRequest { Value = HealthSettings.CertificateCriticalDays.Default });
            await RefreshAsync();
        }
    }

    [Test]
    public async Task Ignore_WhenTheCheckIsIgnoredEverywhere_ShouldCoverItsAlertsOfEveryBlock()
    {
        var certificate = Certificate(await RefreshAsync());

        var decision = await IgnoreAsync(new HealthIgnoreRequest
        {
            Key = certificate.Key!, Scope = HealthIgnoreScope.Check, Reason = HealthIgnoreReason.NotApplicable, Days = 30
        });
        var report = await GetAsync<HealthReportDto>("/api/health");
        await SendAsync<HealthDecisionDto>(HttpMethod.Delete, $"/api/health/decisions/{decision.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(decision.Key, Is.Null);
            Assert.That(decision.SectionId, Is.Null);
            Assert.That(report.Findings.Where(f => f.Check == certificate.Check), Is.Empty);
            Assert.That(report.Ignored.Single(i => i.Decision.Id == decision.Id).Findings, Is.Not.Empty);
        });
    }

    [Test]
    public async Task Ignore_WhenTheRequestIsInvalidOrTheAlertUnknown_ShouldRefuseWithoutRecording()
    {
        var certificate = Certificate(await RefreshAsync());

        var noComment = await _Client.PostAsJsonAsync("/api/health/decisions",
            new HealthIgnoreRequest { Key = certificate.Key!, Reason = HealthIgnoreReason.AcceptedRisk, Days = 7 }, ApiFactory.Json);
        var oddDuration = await _Client.PostAsJsonAsync("/api/health/decisions",
            new HealthIgnoreRequest { Key = certificate.Key!, Reason = HealthIgnoreReason.Planned, Days = 12 }, ApiFactory.Json);
        var unknown = await _Client.PostAsJsonAsync("/api/health/decisions",
            new HealthIgnoreRequest { Key = "inconnu/node-ram/pve1", Reason = HealthIgnoreReason.Planned, Days = 7 }, ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(noComment.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(oddDuration.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task Ignore_WithoutAnOperatingRole_ShouldBeRefused()
    {
        await using var support = new ApiFactory("Support");
        using var client = support.CreateClient();

        var ignore = await client.PostAsJsonAsync("/api/health/decisions",
            new HealthIgnoreRequest { Key = "dc/node-ram/pve1", Reason = HealthIgnoreReason.Planned, Days = 7 }, ApiFactory.Json);
        var reactivate = await client.DeleteAsync("/api/health/decisions/1");
        var read = await client.GetAsync("/api/health/decisions");

        Assert.Multiple(() =>
        {
            Assert.That(ignore.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(reactivate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK), "la lecture reste ouverte aux lecteurs de la Santé");
        });
    }

    private HealthSectionDto Section(HealthReportDto report) => report.Sections.Single(s => s.Id == _Dc.Id);

    private HealthFindingDto Certificate(HealthReportDto report) => Section(report).Findings.First(f => f.Check == "certificate");

    private IDbContextFactory<WilcoDbContext> Contexts() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync()
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditRepository>()
            .QueryAsync(new AuditQuery { EntityType = AuditEntityTypes.HealthAlert, PageSize = 500 }, CancellationToken.None);
        return page.Items;
    }

    private Task<HealthDecisionDto> IgnoreAsync(HealthIgnoreRequest request) => SendAsync<HealthDecisionDto>(HttpMethod.Post, "/api/health/decisions", request);

    private async Task<HealthReportDto> RefreshAsync() => await SendAsync<HealthReportDto>(HttpMethod.Post, "/api/health/refresh");

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? payload = null)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json)
        };
        var response = await _Client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
