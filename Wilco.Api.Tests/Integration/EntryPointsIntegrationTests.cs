using Wilco.Connecteur.Proxmox;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using Entities.Models;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Several entry nodes and pinned cluster CA, end to end: real API, fake Proxmox behind a simulated network (dead host,
///     certificates presented over https and validated by the real TLS policy).
/// </summary>
[TestFixture]
public sealed class EntryPointsIntegrationTests
{
    private const string Live = "http://fake-pve.test:8006";
    private const string Dead = "http://dead-pve.test:8006";

    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task Inventory_WhenFirstUrlDead_ShouldWorkThroughFallbackAndShowWhichUrlIsDown()
    {
        var dc = await CreateAsync(Datacenter() with { ApiUrl = Dead, FallbackUrls = [Live] });

        var overview = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json))!.Data!;
        var dashboard = (await _Client.GetFromJsonAsync<ApiResponse<DashboardDto>>($"/api/dashboard?datacenterId={dc.Id}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(overview.Health.Reachable, Is.True, overview.Health.Error?.Message);
            Assert.That(overview.Nodes, Is.Not.Empty);
            Assert.That(dashboard.Guests.Where(g => g.DatacenterId == dc.Id), Is.Not.Empty, "inventaire lu par l'URL de secours");
            Assert.That(overview.Datacenter.ActiveUrl, Is.EqualTo(Live));
            Assert.That(overview.Datacenter.EntryPoints.Select(e => e.Url), Is.EqualTo(new[] { Dead, Live }));
            Assert.That(overview.Datacenter.EntryPoints[0].DownSince, Is.Not.Null);
            Assert.That(overview.Datacenter.EntryPoints[0].LastError, Does.StartWith("connexion impossible"));
            Assert.That(overview.Datacenter.EntryPoints[1].Active, Is.True);
        });
    }

    [Test]
    public async Task PbsOverview_WhenFirstUrlDead_ShouldWorkThroughFallback()
    {
        var request = ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6]) with
        {
            ApiUrl = "http://dead-pbs.test:8007", FallbackUrls = ["http://fake-pbs.test:8007"]
        };
        var created = await _Client.PostAsJsonAsync("/api/pbs", request);
        var server = (await created.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(server.Success, Is.True, server.Error?.Message);

        var overview = (await _Client.GetFromJsonAsync<ApiResponse<PbsOverviewDto>>($"/api/pbs/{server.Data!.Id}/overview", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(overview.Reachable, Is.True, overview.Error?.Message);
            Assert.That(overview.Datastores, Is.Not.Empty);
            Assert.That(overview.Server.ActiveUrl, Is.EqualTo("http://fake-pbs.test:8007"));
            Assert.That(overview.Server.EntryPoints[0].DownSince, Is.Not.Null);
        });
    }

    [Test]
    public async Task TestConnection_ShouldTestEachUrlAndSayWhichOneIsUnreachable()
    {
        var result = await TestAsync(Datacenter() with { ApiUrl = Live, FallbackUrls = [Dead, "http://fake-pve-2.test:8006"] });

        Assert.Multiple(() =>
        {
            Assert.That(result.Success, Is.True, result.ErrorMessage);
            Assert.That(result.Version, Is.Not.Null);
            Assert.That(result.EntryPoints.Select(e => e.Success), Is.EqualTo(new[] { true, false, true }));
            Assert.That(result.EntryPoints[1].Url, Is.EqualTo(Dead));
            Assert.That(result.EntryPoints[1].ErrorMessage, Does.Contain("injoignable"));
        });
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>("/api/audit?action=TestConnection", ApiFactory.Json);
        Assert.That(audit!.Data!.Items.Select(i => i.Details), Has.Some.Contains($"Proxmox {result.Version}, nœuds : ").And.None.Contains("nœud(s)"));
    }

    [Test]
    public async Task CreateDatacenter_WhenEveryUrlUnreachable_ShouldRefuse()
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters", Datacenter() with { ApiUrl = Dead, FallbackUrls = ["http://dead-pve-2.test:8006"] });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.Contain("injoignable"));
        });
    }

    [Test]
    public async Task CreateDatacenter_WhenFallbackRepeatsPrimary_ShouldRefuseValidation()
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters", Datacenter() with { FallbackUrls = [Live + "/"] });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(body.Error.Message, Does.Contain("double"));
        });
    }

    [Test]
    public async Task CreateDatacenter_WhenClusterCaPinned_ShouldAcceptEveryNodeItSigned()
    {
        using var ca = TestCertificates.Authority();
        var node2 = TestCertificates.Node(ca, "pve-ca2.test");
        _Factory.Network.Present("pve-ca1.test", TestCertificates.Node(ca, "pve-ca1.test"));
        _Factory.Network.Present("pve-ca2.test", node2);

        var dc = await CreateAsync(Datacenter() with
        {
            ApiUrl = "https://pve-ca1.test:8006", FallbackUrls = ["https://pve-ca2.test:8006"], TlsCaCertificate = "Copié du nœud :\n" + TestCertificates.Pem(ca)
        });
        var test = await TestAsync(Settings(dc), dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(dc.TlsCaCertificate, Does.StartWith("-----BEGIN CERTIFICATE-----"), "PEM normalisé, texte autour retiré");
            Assert.That(dc.TlsFingerprint, Is.Null);
            Assert.That(test.EntryPoints.Select(e => e.Success), Is.EqualTo(new[] { true, true }), "deux nœuds, deux certificats, une seule CA");
            Assert.That(test.EntryPoints[1].ObservedFingerprint, Is.EqualTo(ProxmoxHttpHandlerFactory.Fingerprint(node2)));
        });
    }

    [Test]
    public async Task CreateDatacenter_WhenCertificateRenewedUnderClusterCa_ShouldStayConnected()
    {
        using var ca = TestCertificates.Authority();
        _Factory.Network.Present("pve-renew.test", TestCertificates.Node(ca, "pve-renew.test"));
        var dc = await CreateAsync(Datacenter() with { ApiUrl = "https://pve-renew.test:8006", TlsCaCertificate = TestCertificates.Pem(ca) });

        _Factory.Network.Present("pve-renew.test", TestCertificates.Node(ca, "pve-renew.test"));
        var overview = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterOverviewDto>>($"/api/datacenters/{dc.Id}/overview", ApiFactory.Json))!.Data!;

        Assert.That(overview.Health.Reachable, Is.True, overview.Health.Error?.Message);
    }

    [Test]
    public async Task CreateDatacenter_WhenNodeCertificateSignedByAnotherCa_ShouldRefuseTls()
    {
        using var clusterCa = TestCertificates.Authority("CA du cluster");
        using var otherCa = TestCertificates.Authority("Proxmox Virtual Environment");
        var impostor = TestCertificates.Node(otherCa, "pve-mitm.test");
        _Factory.Network.Present("pve-mitm.test", impostor);
        var request = Datacenter() with { ApiUrl = "https://pve-mitm.test:8006", TlsCaCertificate = TestCertificates.Pem(clusterCa) };

        var response = await _Client.PostAsJsonAsync("/api/datacenters", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        var test = await TestAsync(request);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body!.Error!.Message, Does.Contain("CA épinglée"));
            Assert.That(test.Success, Is.False);
            Assert.That(test.ErrorMessage, Does.Contain("CA épinglée"));
            Assert.That(test.ObservedFingerprint, Is.EqualTo(ProxmoxHttpHandlerFactory.Fingerprint(impostor)), "empreinte relevée pour le diagnostic");
        });
    }

    [Test]
    public async Task CreateDatacenter_WhenPrivateKeyPastedAsCa_ShouldRefuseBeforeAnyConnection()
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters", Datacenter() with
        {
            TlsCaCertificate = "-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA\n-----END RSA PRIVATE KEY-----"
        });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(body!.Error!.Code, Is.EqualTo(ApiErrorCodes.ValidationError));
            Assert.That(body.Error.Message, Does.Contain("clé privée"));
        });
    }

    [Test]
    public async Task UpdateDatacenter_ShouldPersistFallbacksAndCaAndAuditTheChange()
    {
        using var ca = TestCertificates.Authority();
        var node = TestCertificates.Node(ca, "pve-upd.test");
        _Factory.Network.Present("pve-upd.test", node);
        _Factory.Network.Present("pve-upd2.test", TestCertificates.Node(ca, "pve-upd2.test"));
        var dc = await CreateAsync(Datacenter() with { ApiUrl = "https://pve-upd.test:8006", TlsFingerprint = ProxmoxHttpHandlerFactory.Fingerprint(node) });

        // Destination changed (fallback URL, TLS policy): the secret is typed again.
        var update = Settings(dc) with
        {
            FallbackUrls = ["https://pve-upd2.test:8006"], TlsFingerprint = null, TlsCaCertificate = TestCertificates.Pem(ca), TokenSecret = ApiFactory.FakeSecret
        };
        var response = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", update);
        var saved = (await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        var reread = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterDto>>($"/api/datacenters/{dc.Id}", ApiFactory.Json))!.Data!;
        var audit = await _Client.GetFromJsonAsync<ApiResponse<AuditPage>>($"/api/audit?datacenterId={dc.Id}&action={AuditActions.Update}", ApiFactory.Json);

        Assert.Multiple(() =>
        {
            Assert.That(saved.Success, Is.True, saved.Error?.Message);
            Assert.That(reread.FallbackUrls, Is.EqualTo(new[] { "https://pve-upd2.test:8006" }));
            Assert.That(reread.TlsCaCertificate, Is.Not.Null);
            Assert.That(reread.TlsFingerprint, Is.Null);
            Assert.That(audit!.Data!.Items.Single().Details, Does.Contain("URL de secours : aucune → https://pve-upd2.test:8006")
                .And.Contain("Politique TLS : empreinte → CA épinglée"));
        });
    }

    [Test]
    public async Task StoredSecret_WhenDestinationChanges_ShouldBeRequiredAgainAndNeverSentToTheNewUrl()
    {
        var dc = await CreateAsync(Datacenter());
        var pbsCreated = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6]));
        var pbs = (await pbsCreated.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(pbs.Success, Is.True, pbs.Error?.Message);
        var pbsSettings = Settings(pbs.Data!);
        var requests = _Factory.Network.Requests;

        var responses = new[]
        {
            await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", Settings(dc) with { ApiUrl = "http://elsewhere-pve.test:8006" }),
            await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", Settings(dc) with { FallbackUrls = ["http://elsewhere-pve.test:8006"] }),
            await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", Settings(dc) with { VerifyTls = false }),
            await _Client.PostAsJsonAsync("/api/datacenters/test",
                new ConnectionTestRequest { DatacenterId = dc.Id, Settings = Settings(dc) with { ApiUrl = "http://elsewhere-pve.test:8006" } }),
            await _Client.PutAsJsonAsync($"/api/pbs/{pbs.Data!.Id}", pbsSettings with { ApiUrl = "http://elsewhere-pbs.test:8007" }),
            await _Client.PostAsJsonAsync("/api/pbs/test",
                new ConnectionTestRequest { DatacenterId = pbs.Data!.Id, Settings = pbsSettings with { FallbackUrls = ["http://elsewhere-pbs.test:8007"] } })
        };
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadFromJsonAsync<ApiResponse<object>>(ApiFactory.Json)));
        var sent = _Factory.Network.Requests - requests;
        var same = await _Client.PostAsJsonAsync("/api/datacenters/test", new ConnectionTestRequest { DatacenterId = dc.Id, Settings = Settings(dc) with { Name = "Renommé" } });
        var retyped = await _Client.PutAsJsonAsync($"/api/datacenters/{dc.Id}", Settings(dc) with { VerifyTls = false, TokenSecret = ApiFactory.FakeSecret });
        var reread = (await _Client.GetFromJsonAsync<ApiResponse<DatacenterDto>>($"/api/datacenters/{dc.Id}", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(responses.Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(bodies.Select(b => b!.Error!.Message), Is.All.EqualTo(global::Entities.Resources.Messages.Validation_TokenSecretNewDestination));
            Assert.That(sent, Is.Zero, "rien n'est parti vers la nouvelle adresse");
            Assert.That(same.StatusCode, Is.EqualTo(HttpStatusCode.OK), "même destination : le secret enregistré sert au test");
            Assert.That(retyped.StatusCode, Is.EqualTo(HttpStatusCode.OK), "secret ressaisi : la modification passe");
            Assert.That(reread.VerifyTls, Is.False);
        });
    }

    [Test]
    public async Task Health_WhenFallbackUrlDead_ShouldWarnAboutThatUrl()
    {
        var dc = await CreateAsync(Datacenter() with { FallbackUrls = ["http://dead-pve-health.test:8006"] });

        var raw = await _Client.GetAsync("/api/health?refresh=true");
        Assert.That(raw.IsSuccessStatusCode, Is.True, await raw.Content.ReadAsStringAsync());
        var report = (await raw.Content.ReadFromJsonAsync<ApiResponse<HealthReportDto>>(ApiFactory.Json))!.Data!;
        var finding = report.Findings.SingleOrDefault(f => f.DatacenterName == dc.Name && f.Category == "Nœud d'entrée");

        Assert.Multiple(() =>
        {
            Assert.That(finding, Is.Not.Null, string.Join(" | ", report.Findings.Select(f => $"{f.DatacenterName} {f.Category} {f.Title}")));
            Assert.That(finding!.Severity, Is.EqualTo(HealthSeverity.Warning));
            Assert.That(finding.Title, Does.Contain("URL de secours http://dead-pve-health.test:8006 injoignable"));
            Assert.That(finding.Detail, Does.StartWith("connexion impossible"));
            Assert.That(finding.Link, Is.EqualTo($"/datacenters/{dc.Id}"));
        });
    }

    [Test]
    public async Task Console_WhenPrimaryDead_ShouldOpenThroughTheActiveFallback()
    {
        var dc = await CreateAsync(Datacenter(DatacenterProtection.Test) with { ApiUrl = "http://dead-pve-console.test:8006", FallbackUrls = [Live] });

        var opened = await _Client.PostAsync($"/api/datacenters/{dc.Id}/guests/100/console", null);
        var ticket = (await opened.Content.ReadFromJsonAsync<ApiResponse<ConsoleTicketDto>>(ApiFactory.Json))!;
        Assert.That(ticket.Success, Is.True, ticket.Error?.Message);

        var client = _Factory.Server.CreateWebSocketClient();
        client.SubProtocols.Add("binary");
        using var socket = await client.ConnectAsync(new Uri(_Factory.Server.BaseAddress, $"api/console/{ticket.Data!.SessionId}"), CancellationToken.None);
        var buffer = new byte[64];
        var received = await socket.ReceiveAsync(buffer, CancellationToken.None);

        Assert.That(Encoding.ASCII.GetString(buffer, 0, received.Count), Is.EqualTo("RFB 003.008\n"), "WebSocket ouvert sur l'URL active, pas sur la principale morte");
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
    }

    private static DatacenterUpsertRequest Datacenter(DatacenterProtection protection = DatacenterProtection.Production) =>
        ApiFactory.FakeDatacenter("DC " + Guid.NewGuid().ToString("N")[..6], protection);

    /// <summary>Saved configuration of a datacenter, to retest or modify it (empty secret = keep).</summary>
    private static DatacenterUpsertRequest Settings(DatacenterDto dc) => new()
    {
        Name = dc.Name, ApiUrl = dc.ApiUrl, FallbackUrls = dc.FallbackUrls, TokenId = dc.TokenId, VerifyTls = dc.VerifyTls, TlsFingerprint = dc.TlsFingerprint,
        TlsCaCertificate = dc.TlsCaCertificate, Protection = dc.Protection
    };

    private async Task<DatacenterDto> CreateAsync(DatacenterUpsertRequest request)
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters", request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message + "\n" + body?.Error?.TechnicalDetails);
        return body!.Data!;
    }

    private async Task<ConnectionTestResult> TestAsync(DatacenterUpsertRequest settings, string? datacenterId = null)
    {
        var response = await _Client.PostAsJsonAsync("/api/datacenters/test", new ConnectionTestRequest { DatacenterId = datacenterId, Settings = settings });
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<ConnectionTestResult>>(ApiFactory.Json);
        Assert.That(body?.Success, Is.True, body?.Error?.Message);
        return body!.Data!;
    }
}
