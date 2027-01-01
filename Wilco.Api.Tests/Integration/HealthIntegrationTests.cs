using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Health computed at startup, at the interval or on demand, never on read: reading without a call to Proxmox, full run
///     or a single block, runs that join each other, isolation of an unexpected answer, SignalR, history in the database, basis of the N+1.
/// </summary>
[TestFixture]
public sealed class HealthIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _First = null!;
    private DatacenterDto _Second = null!;

    [OneTimeSetUp]
    public async Task SetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _First = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        _Second = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Get_ShouldReadTheLastResultWithoutCallingProxmox()
    {
        var refreshed = await RefreshAsync();
        var requests = _Factory.Network.Requests;

        var first = await GetAsync<HealthReportDto>("/api/health");
        var second = await GetAsync<HealthReportDto>("/api/health");
        var summary = await GetAsync<IReadOnlyList<HealthSummaryDto>>("/api/health/summary");

        Assert.Multiple(() =>
        {
            Assert.That(_Factory.Network.Requests, Is.EqualTo(requests), "ouvrir la page ne relance rien");
            Assert.That(first.CheckedAt, Is.EqualTo(refreshed.CheckedAt));
            Assert.That(second.Sections.Select(s => s.FinishedAt), Is.EqualTo(refreshed.Sections.Select(s => s.FinishedAt)));
            Assert.That(first.Findings, Is.Not.Empty);
            Assert.That(first.Sections.Select(s => s.Id), Is.SupersetOf(new[] { _First.Id, _Second.Id }));
            Assert.That(first.Status.Running, Is.False);
            Assert.That(summary.Single(s => s.Id == _First.Id).Warnings, Is.EqualTo(first.Sections.Single(s => s.Id == _First.Id).Warnings));
            Assert.That(summary.Single(s => s.Id == _First.Id).Link, Is.EqualTo($"/health?dc={_First.Id}"));
        });
    }

    [Test]
    public async Task Refresh_WhenANodeCertificateExpiresSoon_ShouldLeadToTheNodePage()
    {
        // The fake Proxmox gives the last node a certificate that expires in 12 days (under the 30-day warning).
        var report = await RefreshAsync();

        var certificate = report.Sections.Single(s => s.Id == _First.Id).Findings.First(f => f.Category == "Certificats");

        Assert.That(certificate.Link, Does.StartWith($"/datacenters/{_First.Id}/nodes/"), "la fiche du nœud, où le certificat est affiché");
    }

    [Test]
    public async Task Refresh_ShouldRecomputeAndRecordTheManualRunWithItsRequester()
    {
        var before = await RefreshAsync();
        var requests = _Factory.Network.Requests;
        await Task.Delay(20);

        var after = await RefreshAsync();
        var history = await GetAsync<IReadOnlyList<HealthRunDto>>("/api/health/history");
        var status = await GetAsync<HealthStatusDto>("/api/health/status");

        Assert.Multiple(() =>
        {
            Assert.That(_Factory.Network.Requests, Is.GreaterThan(requests), "la relance rappelle Proxmox");
            Assert.That(after.Status.LastFull!.StartedAt, Is.GreaterThan(before.Status.LastFull!.StartedAt));
            Assert.That(after.CheckedAt, Is.EqualTo(after.Status.LastFull.FinishedAt));
            Assert.That(after.Status.LastFull.Trigger, Is.EqualTo(HealthTrigger.Manual));
            Assert.That(after.Status.LastFull.RequestedBy, Is.EqualTo("tester@example.com"));
            Assert.That(history[0].StartedAt, Is.EqualTo(after.Status.LastFull.StartedAt), "historique : le plus récent d'abord");
            Assert.That(history[0].Id, Is.GreaterThan(0), "gardée en base");
            Assert.That(history[0].IsFull, Is.True);
            Assert.That(history[0].Critical + history[0].Warnings + history[0].Infos, Is.EqualTo(after.Findings.Count));
            Assert.That(status.NextRunAt, Is.EqualTo(after.Status.LastFull.StartedAt.AddHours(24)), "intervalle par défaut : 24 h");
        });
    }

    [Test]
    public async Task RefreshTarget_ShouldOnlyRecheckThatDatacenter()
    {
        var full = await RefreshAsync();
        await Task.Delay(20);

        var response = await _Client.PostAsync($"/api/health/{_First.Id}/refresh", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json);
        var history = await GetAsync<IReadOnlyList<HealthRunDto>>("/api/health/history?count=1");

        Assert.That(body!.Success, Is.True, body.Error?.Message);
        var one = body.Data!;
        Assert.Multiple(() =>
        {
            Assert.That(one.Sections.Single(s => s.Id == _First.Id).FinishedAt, Is.GreaterThan(full.Sections.Single(s => s.Id == _First.Id).FinishedAt));
            Assert.That(one.Sections.Single(s => s.Id == _Second.Id).FinishedAt, Is.EqualTo(full.Sections.Single(s => s.Id == _Second.Id).FinishedAt));
            Assert.That(one.Status.LastFull!.StartedAt, Is.EqualTo(full.Status.LastFull!.StartedAt), "un seul bloc n'est pas une vérification complète");
            Assert.That(history.Single().Targets!.Single().Id, Is.EqualTo(_First.Id));
            Assert.That(history.Single().IsFull, Is.False);
        });
    }

    [Test]
    public async Task RefreshTarget_WhenUnknown_ShouldAnswerNotFound()
    {
        var response = await _Client.PostAsync("/api/health/inconnu/refresh", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body!.Error!.Message, Does.Contain("introuvable"));
        });
    }

    [Test]
    public async Task Refresh_WhenViewingAsSomeoneElse_ShouldOnlyReadTheLastResult()
    {
        await RefreshAsync();
        var group = (await (await _Client.PostAsJsonAsync("/api/rights/groups", new GroupUpsertRequest { Name = "Exploitation santé" }))
            .Content.ReadFromJsonAsync<ApiResponse<GroupDto>>(ApiFactory.Json))!.Data!;
        using var grant = await _Client.PostAsJsonAsync("/api/rights/assignments", new AssignmentRequest
        {
            PrincipalType = PrincipalType.Group, PrincipalId = group.Id, Profile = Profiles.AdminInfra, ScopeType = ScopeType.All
        });
        Assert.That(grant.IsSuccessStatusCode, Is.True);
        var requests = _Factory.Network.Requests;

        using var read = new HttpRequestMessage(HttpMethod.Get, "/api/health?refresh=true");
        read.Headers.Add("X-Wilco-View-As", "group:" + group.Id);
        using var readResponse = await _Client.SendAsync(read);
        using var refresh = new HttpRequestMessage(HttpMethod.Post, "/api/health/refresh");
        refresh.Headers.Add("X-Wilco-View-As", "group:" + group.Id);
        using var refreshResponse = await _Client.SendAsync(refresh);

        Assert.Multiple(() =>
        {
            Assert.That(readResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK), "« voir comme » lit le dernier résultat");
            Assert.That(refreshResponse.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "lecture seule");
            Assert.That(_Factory.Network.Requests, Is.EqualTo(requests), "aucune vérification relancée en « voir comme »");
        });
    }

    [Test]
    public async Task Refresh_WhenTwoRequestsArriveTogether_ShouldRunOnlyOnce()
    {
        var before = (await GetAsync<IReadOnlyList<HealthRunDto>>("/api/health/history")).Count;

        var responses = await Task.WhenAll(_Client.PostAsync("/api/health/refresh", null), _Client.PostAsync("/api/health/refresh", null));
        var reports = await Task.WhenAll(responses.Select(r => r.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json)));
        var after = (await GetAsync<IReadOnlyList<HealthRunDto>>("/api/health/history")).Count;

        Assert.Multiple(() =>
        {
            Assert.That(reports.Select(r => r!.Data!.Status.LastFull!.StartedAt).Distinct().Count(), Is.EqualTo(1), "la seconde demande rejoint la première");
            Assert.That(after, Is.EqualTo(before + 1));
        });
    }

    [Test]
    public async Task Hub_ShouldPushTheRunThenItsEndToTheOtherViewers()
    {
        var statuses = new ConcurrentQueue<HealthStatusDto>();
        await using var hub = new HubConnectionBuilder()
            .WithUrl(new Uri(_Client.BaseAddress!, HubMethods.HubPath), options =>
            {
                options.HttpMessageHandlerFactory = _ => _Factory.Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling;
            })
            .Build();
        hub.On<HealthStatusDto>(HubMethods.HealthUpdated, statuses.Enqueue);
        await hub.StartAsync();

        var report = await RefreshAsync();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline && !statuses.Any(s => s.Current is null && s.LastFinishedAt == report.Status.LastFull!.FinishedAt))
            await Task.Delay(100);

        Assert.Multiple(() =>
        {
            Assert.That(statuses.First().Current, Is.Not.Null, "lancement poussé");
            Assert.That(statuses.First().Current!.Total, Is.EqualTo(report.Sections.Count));
            Assert.That(statuses.Where(s => s.Current is not null).Select(s => s.Current!.Done), Is.Ordered, "progression");
            Assert.That(statuses.Last().Current, Is.Null, "fin poussée");
            Assert.That(statuses.Last().LastFinishedAt, Is.EqualTo(report.Status.LastFull!.FinishedAt));
        });
    }

    [Test]
    public async Task Capacity_ShouldCountTheHostFootprintByDefaultAndUsedRamWhenSet()
    {
        var configured = await GetAsync<CapacityReportDto>($"/api/datacenters/{_First.Id}/capacity");
        var put = await _Client.PutAsJsonAsync($"/api/settings/{HealthSettings.CapacityBasis.Key}", new SettingUpdateRequest { Value = "utilisee" });
        try
        {
            Assert.That(put.IsSuccessStatusCode, Is.True, await put.Content.ReadAsStringAsync());
            var used = await GetAsync<CapacityReportDto>($"/api/datacenters/{_First.Id}/capacity");

            Assert.Multiple(() =>
            {
                Assert.That(used.Basis, Is.EqualTo(CapacityBasis.Used));
                Assert.That(used.Nodes.Where(n => n.Online).Select(n => n.LossSummary), Has.Some.Contains("utilisés par ses VM"));
                Assert.That(used.Nodes.Where(n => n.Online).All(n => n.LossUsedMem <= n.LossToAbsorb), Is.True, "la RAM utilisée ne dépasse pas la configurée");
                Assert.That(used.Nodes.Where(n => n.Online).All(n => n.Receivers.Count == used.Nodes.Count(o => o.Online) - 1), Is.True, "les autres nœuds en ligne");
                Assert.That(configured.Basis, Is.EqualTo(CapacityBasis.Configured));
                Assert.That(configured.Nodes.Where(n => n.Online).Select(n => n.LossSummary), Has.Some.Contains("d'empreinte de ses VM sur l'hôte").And.None.Contains("utilisés par ses VM"));
            });
        }
        finally
        {
            await _Client.DeleteAsync($"/api/settings/{HealthSettings.CapacityBasis.Key}");
        }
    }

    [Test]
    public async Task Refresh_WhenProxmoxAnswersUnexpectedly_ShouldReportTheCheckAsImpossibleWithoutFailing()
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        // Unreadable certificates (a string instead of a list): before, the whole Health page failed with a 500 error.
        factory.Network.Tamper("/certificates/info", "{\"data\":\"réponse inattendue\"}");

        var response = await client.PostAsync("/api/health/refresh", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), await response.Content.ReadAsStringAsync());
        var section = body!.Data!.Sections.Single(s => s.Id == dc.Id);
        Assert.Multiple(() =>
        {
            // Answer of an unexpected shape: a Proxmox error for each node ("Réponse illisible"), like a node that answers badly.
            Assert.That(section.Skipped, Has.Some.StartsWith($"{dc.Name} — certificat de "));
            Assert.That(section.Skipped, Has.Some.Contains($"Réponse illisible de Proxmox « {dc.Name} »"));
            Assert.That(section.Findings.Select(f => f.Category), Does.Contain("Tâches").And.Contain("Sauvegardes"), "les autres vérifications ont tourné");
            Assert.That(section.Error, Is.Null);
        });
    }

    /// <summary>
    ///     The datacenter answers to the overview, then its connections are refused in the middle of the checks: still cut at the second reading,
    ///     or already back.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Refresh_WhenTheDatacenterStopsAnsweringDuringItsChecks_ShouldSayItUnreachableOrGiveACompleteResult(bool back)
    {
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();
        var dc = await ApiFactory.CreateDatacenterAsync(client, DatacenterProtection.Test);
        var before = await SectionAsync();
        int cuts = 0, down = 0;
        // Empty fragment: every request to the fake Proxmox goes through here.
        factory.Network.Tamper("", uri =>
        {
            if (uri.AbsolutePath.EndsWith("/certificates/info", StringComparison.Ordinal) && Interlocked.CompareExchange(ref cuts, 1, 0) == 0)
                Volatile.Write(ref down, 1);
            else if (back && uri.AbsolutePath.EndsWith("/cluster/resources", StringComparison.Ordinal))
                Volatile.Write(ref down, 0);
            return Volatile.Read(ref down) == 1 ? throw FakeNetwork.Refused(uri) : null;
        });

        var section = await SectionAsync();

        var unreachable = section.Findings.Where(f => f.Check == HealthCheckIds.DatacenterUnreachable).ToList();
        var kept = section.Findings.Except(unreachable).Where(f => f.DataAt is not null).Select(f => f.Key).ToList();
        var saidAt = factory.Services.GetRequiredService<IHealthService>().UnreachableAt(dc.Id);
        Assert.Multiple(() =>
        {
            Assert.That(cuts, Is.EqualTo(1), "cut during the checks");
            Assert.That(before.Findings, Is.Not.Empty);
            Assert.That(section.Error, Is.Null);
            Assert.That(section.Skipped, Has.None.Contains(string.Format(CultureInfo.CurrentCulture, Messages.Error_Proxmox_Unreachable, dc.Name)));
            if (back)
            {
                Assert.That(unreachable, Is.Empty);
                Assert.That(kept, Is.Empty, "everything was read again");
                Assert.That(section.Findings.Select(f => f.Key), Is.EquivalentTo(before.Findings.Select(f => f.Key)));
                Assert.That(saidAt, Is.Null);
            }
            else
            {
                Assert.That(unreachable.Select(f => f.Severity), Is.EqualTo(new[] { HealthSeverity.Critical }));
                Assert.That(kept, Is.Not.Empty, "the points already known are kept, with the time of their data");
                Assert.That(before.Findings.Select(f => f.Key), Is.SupersetOf(kept));
                Assert.That(saidAt, Is.EqualTo(section.FinishedAt), "what the connection checks read to run Health again");
            }
        });

        async Task<HealthSectionDto> SectionAsync()
        {
            var response = await client.PostAsync("/api/health/refresh", null);
            var body = await response.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json);
            Assert.That(body!.Success, Is.True, body.Error?.Message);
            return body.Data!.Sections.Single(s => s.Id == dc.Id);
        }
    }

    [Test]
    public async Task Startup_ShouldRunTheChecksOnceTheApiIsReady()
    {
        await using var factory = new ApiFactory(settings: new Dictionary<string, string> { [HealthSettings.RunOnStartup.Key] = "true" });
        await factory.InitializeFakePveAsync();
        using var client = factory.CreateClient();

        HealthStatusDto? status = null;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && status?.LastFull is null)
        {
            status = (await client.GetFromJsonAsync<ApiResponse<HealthStatusDto>>("/api/health/status", ApiFactory.Json))!.Data;
            if (status?.LastFull is null)
                await Task.Delay(100);
        }

        Assert.Multiple(() =>
        {
            Assert.That(status?.LastFull, Is.Not.Null, "vérification du démarrage jamais faite");
            Assert.That(status!.LastFull!.Trigger, Is.EqualTo(HealthTrigger.Startup));
            Assert.That(status.LastFull.RequestedBy, Is.Null);
            Assert.That(status.NextRunAt, Is.EqualTo(status.LastFull.StartedAt.AddHours(24)));
        });
    }

    [Test]
    public async Task Repository_ShouldRestoreTheLastResultAndPurgeWithoutLosingTheLastFullRun()
    {
        // Without the scheduler: an automatic check (at startup, or due for lack of a full run in the database) would be recorded
        // in the middle of the runs written here.
        await using var baseFactory = new ApiFactory();
        var factory = baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            foreach (var scheduler in services.Where(d => d.ImplementationType == typeof(HealthScheduler)).ToList())
                services.Remove(scheduler);
        }));
        using var client = factory.CreateClient();
        var repository = factory.Services.GetRequiredService<IHealthRunRepository>();
        var t0 = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
        HealthRunDto Run(int hours, bool full) => new()
        {
            StartedAt = t0.AddHours(hours), FinishedAt = t0.AddHours(hours).AddSeconds(40), Trigger = full ? HealthTrigger.Scheduled : HealthTrigger.Manual,
            RequestedBy = full ? null : "amartin@example.com", Targets = full ? null : [new HealthTargetDto { Id = "dc-1", Name = "Cobalt" }], Total = 1
        };
        HealthSectionDto Section(string title, int hours) => new()
        {
            Id = "dc-1", Name = "Cobalt", StartedAt = t0.AddHours(hours), FinishedAt = t0.AddHours(hours).AddSeconds(40),
            Findings = [new HealthFindingDto { Severity = HealthSeverity.Warning, Category = "Nœud", Title = title, DatacenterName = "Cobalt" }]
        };

        await repository.AddAsync(Run(0, true), [Section("t0", 0)], CancellationToken.None);
        await repository.AddAsync(Run(1, false), [Section("t1", 1)], CancellationToken.None);
        await repository.AddAsync(Run(24, true), [Section("t24", 24)], CancellationToken.None);
        await repository.AddAsync(Run(25, false), [Section("t25", 25)], CancellationToken.None);
        await repository.AddAsync(Run(26, false), [Section("t26", 26)], CancellationToken.None);

        var purged = await repository.PurgeAsync(2, CancellationToken.None);
        var latest = await repository.LoadLatestAsync(CancellationToken.None);
        var history = await repository.GetHistoryAsync(10, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(purged, Is.EqualTo(2), "les 2 plus récentes, et la dernière complète qui les précède");
            Assert.That(latest.Select(r => r.Run.StartedAt), Is.EqualTo(new[] { t0.AddHours(24), t0.AddHours(25), t0.AddHours(26) }));
            Assert.That(latest[^1].Sections.Single().Findings.Single().Title, Is.EqualTo("t26"));
            Assert.That(history.Select(r => r.StartedAt), Is.EqualTo(new[] { t0.AddHours(26), t0.AddHours(25), t0.AddHours(24) }));
            Assert.That(history[0].Targets!.Single().Name, Is.EqualTo("Cobalt"));
            Assert.That(history[2].IsFull, Is.True);
        });
    }

    private async Task<HealthReportDto> RefreshAsync()
    {
        var response = await _Client.PostAsync("/api/health/refresh", null);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private Task<T> GetAsync<T>(string url) => _Client.GetDataAsync<T>(url);
}
