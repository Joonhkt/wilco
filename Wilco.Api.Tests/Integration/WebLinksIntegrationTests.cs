using System.Net;
using System.Net.Http.Json;
using Entities.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Integration;

/// <summary>
///     Web links against the fake Proxmox and the fake PBS: generated when a datacenter or PBS server is added (nodes and their IP,
///     datastores), kept in the database, never read again when the page is opened; regenerated at an administrator's request; caught up for an
///     access point that has none yet, as soon as it answers.
/// </summary>
[TestFixture]
public sealed class WebLinksIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUpAsync()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDownAsync()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    [Test]
    public async Task GetLinks_WhenDatacenterAndPbsWereAdded_ShouldGiveTheLinksGeneratedAtTheirAdditionWithoutCallingProxmox()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var pbs = await CreatePbsAsync();
        var requests = _Factory.Network.Requests;

        var links = (await GetLinksAsync()).ToList();
        var again = await GetLinksAsync();

        var dcLinks = links.Single(l => l.Endpoint.Id == dc.Id);
        var pbsLinks = links.Single(l => l.Endpoint.Id == pbs.Id);
        Assert.Multiple(() =>
        {
            Assert.That(_Factory.Network.Requests, Is.EqualTo(requests), "ouvrir la page ne relit pas Proxmox");
            Assert.That(dcLinks.GeneratedAt, Is.Not.Null);
            Assert.That(dcLinks.Targets, Has.Count.EqualTo(3), "les nœuds du faux cluster");
            Assert.That(dcLinks.Targets.Select(t => t.Address), Is.All.StartsWith("10.0.100."), "IP de chaque nœud (interface directe)");
            Assert.That(dcLinks.Endpoint.ActiveUrl, Is.EqualTo("http://fake-pve.test:8006"));
            Assert.That(pbsLinks.Endpoint.Kind, Is.EqualTo(EndpointKind.Pbs));
            Assert.That(pbsLinks.Targets, Is.EqualTo(new[] { new WebLinkTargetDto("archive"), new WebLinkTargetDto("backups") }));
            Assert.That(links.IndexOf(dcLinks), Is.LessThan(links.IndexOf(pbsLinks)), "les datacenters, puis les serveurs PBS");
            Assert.That(again.Single(l => l.Endpoint.Id == dc.Id).GeneratedAt, Is.EqualTo(dcLinks.GeneratedAt), "jamais régénérés à la lecture");
        });
    }

    [Test]
    public async Task Regenerate_WhenAdministratorAsks_ShouldReadTheNodesAgainAndKeepThem()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var old = DateTimeOffset.UtcNow.AddDays(-30);
        await using (var db = await Contexts().CreateDbContextAsync())
        {
            // Links from before a node was added to the cluster: no known node any more.
            await db.WebLinks.Where(l => l.EndpointId == dc.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.TargetsJson, "[]").SetProperty(l => l.GeneratedAt, old));
        }

        var stale = (await GetLinksAsync()).Single(l => l.Endpoint.Id == dc.Id);
        using var response = await _Client.PostAsync($"/api/links/{dc.Id}/generate", null);
        var regenerated = (await response.Content.ReadFromJsonAsync<ApiResponse<EndpointLinksDto>>(ApiFactory.Json))!;
        var reread = (await GetLinksAsync()).Single(l => l.Endpoint.Id == dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(stale.Targets, Is.Empty);
            Assert.That(regenerated.Success, Is.True, regenerated.Error?.Message);
            Assert.That(regenerated.Data!.Targets, Has.Count.EqualTo(3));
            Assert.That(regenerated.Data.GeneratedAt, Is.GreaterThan(old));
            Assert.That(reread.Targets, Is.EqualTo(regenerated.Data.Targets), "gardés en base");
        });
    }

    [Test]
    public async Task Regenerate_WhenEndpointIsUnknown_ShouldAnswerNotFound()
    {
        using var response = await _Client.PostAsync("/api/links/inconnu/generate", null);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task Regenerate_WhenReaderOnly_ShouldBeForbiddenButLinksReadable()
    {
        await using var support = new ApiFactory("Support");
        using var client = support.CreateClient();

        using var regenerate = await client.PostAsync("/api/links/dc/generate", null);
        using var read = await client.GetAsync("/api/links");

        Assert.Multiple(() =>
        {
            Assert.That(regenerate.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task GenerateMissing_WhenEndpointHasNoLinks_ShouldGenerateThemOnceItAnswers()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);
        var store = _Factory.Services.GetRequiredService<IWebLinksStore>();
        // Unreachable first: the background catch-up cannot regenerate the links between their deletion and the check.
        _Factory.Network.Kill("fake-pve.test");
        EndpointLinksDto pending;
        try
        {
            await using (var db = await Contexts().CreateDbContextAsync())
            {
                // Datacenter added before web links (or unreachable when added): no link kept.
                await db.WebLinks.Where(l => l.EndpointId == dc.Id).ExecuteDeleteAsync();
            }

            await store.GenerateMissingAsync(CancellationToken.None);
            pending = (await GetLinksAsync()).Single(l => l.Endpoint.Id == dc.Id);
        }
        finally
        {
            _Factory.Network.Revive("fake-pve.test");
        }

        await store.GenerateMissingAsync(CancellationToken.None);
        var generated = (await GetLinksAsync()).Single(l => l.Endpoint.Id == dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(pending.GeneratedAt, Is.Null, "injoignable : rien n'est gardé, le rattrapage réessaiera");
            Assert.That(pending.Targets, Is.Empty);
            Assert.That(generated.GeneratedAt, Is.Not.Null);
            Assert.That(generated.Targets, Has.Count.EqualTo(3));
        });
    }

    [Test]
    public async Task DeleteDatacenter_ShouldDeleteItsLinks()
    {
        var dc = await ApiFactory.CreateDatacenterAsync(_Client, DatacenterProtection.Test);

        using var deleted = await _Client.DeleteAsync($"/api/datacenters/{dc.Id}");
        await using var db = await Contexts().CreateDbContextAsync();
        var remaining = await db.WebLinks.CountAsync(l => l.EndpointId == dc.Id);

        Assert.Multiple(() =>
        {
            Assert.That(deleted.IsSuccessStatusCode, Is.True);
            Assert.That(remaining, Is.Zero);
        });
    }

    private IDbContextFactory<WilcoDbContext> Contexts() => _Factory.Services.GetRequiredService<IDbContextFactory<WilcoDbContext>>();

    private async Task<DatacenterDto> CreatePbsAsync()
    {
        var response = await _Client.PostAsJsonAsync("/api/pbs", ApiFactory.FakePbsServer("PBS " + Guid.NewGuid().ToString("N")[..6]));
        var body = (await response.Content.ReadFromJsonAsync<ApiResponse<DatacenterDto>>(ApiFactory.Json))!;
        Assert.That(body.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }

    private async Task<IReadOnlyList<EndpointLinksDto>> GetLinksAsync()
    {
        var body = await _Client.GetFromJsonAsync<ApiResponse<IReadOnlyList<EndpointLinksDto>>>("/api/links", ApiFactory.Json);
        Assert.That(body!.Success, Is.True, body.Error?.Message);
        return body.Data!;
    }
}
