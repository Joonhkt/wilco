using System.Net.Http.Json;
using Entities.Models;
using Entities.Settings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.FakePve;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Import of clients from Semaphore against the fake Metz cluster and the fake Semaphore, as in production: environments named
///     differently from their pool (client_code, client_name), pools absent from the datacenter, an invalid code. Each row states its reason, the
///     pages created are attached to their environment, refusals come back with their reason; an empty preview says why.
/// </summary>
[TestFixture]
public sealed class ClientsSemaphoreImportIntegrationTests
{
    private const string SemaphoreToken = "jeton-semaphore-import";
    private WebApplication _Services = null!;
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Metz = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Services = FakeServicesApp.Build(new FakeServicesOptions
        {
            SmtpPort = -1, SemaphoreToken = SemaphoreToken, SemaphoreStep = TimeSpan.FromMilliseconds(20)
        }, configure: builder => builder.WebHost.UseTestServer());
        await _Services.StartAsync();
        _Factory = new ApiFactory { FakeServices = () => _Services.GetTestServer() };
        await _Factory.InitializeFakeMetzAsync();
        _Client = _Factory.CreateClient();
        _Metz = await SendAsync<DatacenterDto>(_Client, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));
        await SendAsync<IntegrationDto>(_Client, HttpMethod.Put, $"/api/integrations/{IntegrationType.Semaphore}", new IntegrationUpsertRequest
        {
            Enabled = true, Url = "http://fake-services.test/semaphore", Secret = SemaphoreToken, Options = new IntegrationOptions { ProjectId = 1 }
        });
        // The clients of the pools first: their environments become "already in the registry".
        await SendAsync<ClientImportResultDto>(_Client, HttpMethod.Post, "/api/clients-registry/import", new ClientImportRequest { DatacenterId = _Metz.Id });
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
        await _Services.DisposeAsync();
    }

    [Test]
    public async Task ImportFromSemaphore_WhenEnvironmentsAreNamedOtherwiseThanTheirPools_ShouldCreateLinkedRecordsAndGiveEachRefusalItsReason()
    {
        var preview = await GetAsync<ClientImportPreviewDto>(_Client, "/api/clients-registry/import-semaphore");
        var rows = preview.Items.ToDictionary(i => i.SemaphoreEnvironmentName!);
        var helios = rows["Hélios Énergie"];
        var jade = rows["Jade Conseil"];
        var acme = rows["acme"];

        var imported = await SendAsync<ClientImportResultDto>(_Client, HttpMethod.Post, "/api/clients-registry/import-semaphore",
            new ClientSemaphoreImportRequest { EnvironmentIds = [helios.SemaphoreEnvironmentId!.Value, jade.SemaphoreEnvironmentId!.Value, acme.SemaphoreEnvironmentId!.Value] });
        // Without a list: all the remaining importable rows (Iroise).
        var rest = await SendAsync<ClientImportResultDto>(_Client, HttpMethod.Post, "/api/clients-registry/import-semaphore", new ClientSemaphoreImportRequest());
        var after = await GetAsync<ClientImportPreviewDto>(_Client, "/api/clients-registry/import-semaphore");
        var registry = await GetAsync<IReadOnlyList<ClientDto>>(_Client, "/api/clients-registry");
        var audit = await AuditAsync(AuditActions.ClientImport);

        Assert.Multiple(() =>
        {
            Assert.That(preview is { Datacenter: null, SemaphoreConfigured: true, SemaphoreError: null, SemaphoreProjectId: 1, Hint: ClientImportHint.None }, Is.True);
            Assert.That(rows.Keys, Has.None.StartWith("."), "« .regles » et « .reference » écartés");
            Assert.That(rows.Keys, Does.Not.Contain("proxmox"), "projet par défaut seulement");
            Assert.That(acme is { Status: ClientImportStatus.Known, Reason: "déjà au registre" }, Is.True);
            Assert.That(helios is
            {
                Code: "helios", Name: "Hélios Énergie", Pool: "helios", AppVersion: "1.1.4", Status: ClientImportStatus.PoolMissing,
                Reason: "pool absent du datacenter"
            }, Is.True, "client_code et client_name lus, pool absent : fiche à compléter");
            Assert.That(helios.DatacenterId, Is.EqualTo(_Metz.Id));
            Assert.That(jade is { Status: ClientImportStatus.Invalid, Reason: "code invalide" }, Is.True);

            Assert.That(imported.Created.Single() is { Code: "helios", Name: "Hélios Énergie", Pool: "helios", AppVersion: "1.1.4", Active: true }, Is.True);
            Assert.That(imported.Created.Single() is { SemaphoreProjectId: 1, SemaphoreEnvironmentName: "Hélios Énergie" }, Is.True);
            Assert.That(imported.Created.Single().SemaphoreEnvironmentId, Is.EqualTo(helios.SemaphoreEnvironmentId), "rattachée à son environnement");
            Assert.That(imported.Skipped, Is.EquivalentTo(new[]
            {
                new ClientImportSkippedDto("Jade Conseil", "code invalide"), new ClientImportSkippedDto("acme", "déjà au registre")
            }), "refus listés avec leur raison");
            Assert.That(rest.Created.Select(c => c.Code), Is.EqualTo(new[] { "iroise" }));
            Assert.That(after.Items.Single(i => i.Code == "helios").Status, Is.EqualTo(ClientImportStatus.Known), "relancer ne crée rien de plus");
            Assert.That(registry.Select(c => c.Code), Is.SupersetOf(new[] { "acme", "helios", "iroise" }));
            Assert.That(audit.Single(a => a.EntityId == "helios").Details, Does.Contain("Hélios Énergie").And.Contain("absent du datacenter"), "import tracé");
        });
    }

    [Test]
    public async Task Previews_WhenTokenLacksPoolAuditOrNoDatacenterCarriesClients_ShouldSayWhyNothingIsProposed()
    {
        // Token without Pool.Audit: GET /pools empty without error, and the VMs no longer say their pool.
        await using var factory = new ApiFactory();
        await factory.InitializeFakePveAsync(o => o with { ClusterName = "pve-metz", NodePrefix = "metz-pve", DeniedPrivileges = ["Pool.Audit"] },
            seed: FakePveState.MetzSeed);
        using var client = factory.CreateClient();
        var metz = await SendAsync<DatacenterDto>(client, HttpMethod.Post, "/api/datacenters", ApiFactory.FakeDatacenter("Metz"));

        var pools = await GetAsync<ClientImportPreviewDto>(client, $"/api/clients-registry/import/{metz.Id}");
        var semaphore = await GetAsync<ClientImportPreviewDto>(client, "/api/clients-registry/import-semaphore");
        await SendAsync<SettingDto>(client, HttpMethod.Put, $"/api/settings/{ClientsSettings.Datacenters.Key}", new SettingUpdateRequest { Value = "Autre" });
        var noDatacenter = await GetAsync<ClientImportPreviewDto>(client, "/api/clients-registry/import-semaphore");

        Assert.Multiple(() =>
        {
            Assert.That(pools is { Items.Count: 0, Hint: ClientImportHint.NoPools }, Is.True, "« le jeton a-t-il le droit Pool.Audit ? »");
            Assert.That(semaphore is { SemaphoreConfigured: false, Items.Count: 0, Hint: ClientImportHint.None }, Is.True, "Semaphore non réglé : dit à part");
            Assert.That(noDatacenter.Hint, Is.EqualTo(ClientImportHint.NoClientDatacenter), "lien vers Paramètres");
        });
    }

    private async Task<IReadOnlyList<AuditEntryDto>> AuditAsync(string action)
    {
        await using var scope = _Factory.Services.CreateAsyncScope();
        var page = await scope.ServiceProvider.GetRequiredService<IAuditRepository>().QueryAsync(new AuditQuery { Action = action, PageSize = 500 }, CancellationToken.None);
        return page.Items;
    }

    private static Task<T> GetAsync<T>(HttpClient client, string url) => client.GetDataAsync<T>(url);

    private static async Task<T> SendAsync<T>(HttpClient client, HttpMethod method, string url, object? payload)
    {
        using var request = new HttpRequestMessage(method, url) { Content = payload is null ? null : JsonContent.Create(payload, payload.GetType(), options: ApiFactory.Json) };
        var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<ApiResponse<T>>(ApiFactory.Json);
        Assert.That(body!.Success, Is.True, $"{method} {url} : {body.Error?.Message}");
        return body.Data!;
    }
}
