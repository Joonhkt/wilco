using System.Net;
using System.Net.Http.Json;
using Entities.Models;

namespace Wilco.Api.Tests.Integration;

/// <summary>Tags and pool of a VM changed from its page, against the fake Proxmox.</summary>
[TestFixture]
public sealed class GuestPoolTagsIntegrationTests
{
    private ApiFactory _Factory = null!;
    private HttpClient _Client = null!;
    private DatacenterDto _Datacenter = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakePveAsync();
        _Client = _Factory.CreateClient();
        _Datacenter = await ApiFactory.CreateDatacenterAsync(_Client);
        await _Client.ArmAsync(_Datacenter.Id);
        _Factory.FakePveState.CreatePool("pool-a", "");
        _Factory.FakePveState.CreatePool("pool-b", "");
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        _Client.Dispose();
        await _Factory.DisposeAsync();
    }

    private string Guest(int vmId) => $"/api/datacenters/{_Datacenter.Id}/guests/{vmId}";

    private async Task<GuestSummary> SummaryAsync(int vmId) =>
        (await _Client.GetFromJsonAsync<ApiResponse<GuestDetailDto>>(Guest(vmId), ApiFactory.Json))!.Data!.Summary;

    [Test]
    public async Task SetTags_WhenWrittenThenEmptied_ShouldSetThenRemoveTheTags()
    {
        var written = await _Client.PutAsJsonAsync($"{Guest(107)}/tags", new GuestTagsRequest { Tags = ["prod", "web-1"] });
        var withTags = await SummaryAsync(107);
        var emptied = await _Client.PutAsJsonAsync($"{Guest(107)}/tags", new GuestTagsRequest { Tags = [] });
        var withoutTags = await SummaryAsync(107);
        var invalid = await _Client.PutAsJsonAsync($"{Guest(107)}/tags", new GuestTagsRequest { Tags = ["Pas Valide"] });

        Assert.Multiple(() =>
        {
            Assert.That(written.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(withTags.Tags, Is.EqualTo(new[] { "prod", "web-1" }));
            Assert.That(emptied.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(withoutTags.Tags, Is.Empty);
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task SetPool_WhenChangedThenRemoved_ShouldAddToTheNewPoolAndLeaveTheOldOne()
    {
        var first = await _Client.PutAsJsonAsync($"{Guest(108)}/pool", new GuestPoolRequest { Pool = "pool-a" });
        var inA = await SummaryAsync(108);
        var moved = await _Client.PutAsJsonAsync($"{Guest(108)}/pool", new GuestPoolRequest { Pool = "pool-b" });
        var inB = await SummaryAsync(108);
        var removed = await _Client.PutAsJsonAsync($"{Guest(108)}/pool", new GuestPoolRequest { Pool = "" });
        var none = await SummaryAsync(108);
        var invalid = await _Client.PutAsJsonAsync($"{Guest(108)}/pool", new GuestPoolRequest { Pool = "a b;c" });

        Assert.Multiple(() =>
        {
            Assert.That(new[] { first, moved, removed }.Select(r => r.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
            Assert.That(inA.Pool, Is.EqualTo("pool-a"));
            Assert.That(inB.Pool, Is.EqualTo("pool-b"), "retirée de pool-a, ajoutée à pool-b");
            Assert.That(none.Pool, Is.Null.Or.Empty);
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        });
    }

    [Test]
    public async Task PoolTagsOptions_ShouldListThePoolsAndTheExistingTags()
    {
        var body = (await _Client.GetFromJsonAsync<ApiResponse<GuestPoolTagsOptionsDto>>($"{Guest(107)}/pool-tags-options", ApiFactory.Json))!.Data!;

        Assert.Multiple(() =>
        {
            Assert.That(body.Pools.Select(p => p.Id), Does.Contain("pool-a").And.Contain("pool-b"));
            Assert.That(body.Tags, Is.Not.Empty);
        });
    }
}
