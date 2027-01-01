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

    /// <summary>A pool whose members cannot be read is not an empty pool: nothing is deleted nor changed from it.</summary>
    [Test]
    public async Task DeletePool_WhenItsMembersCannotBeRead_ShouldNotSendTheDeletion()
    {
        var deletions = 0;
        _Factory.Network.Tamper("/pools", uri => uri.AbsolutePath.EndsWith("/pools", StringComparison.Ordinal) ? """{"data":[{"poolid":"pool-a"}]}""" : null);
        _Factory.FakePveState.UnreadablePath = "/pools/pool-a";
        _Factory.FakePveState.OnWrite = (method, path) =>
        {
            if (method == "DELETE" && path.Contains("/pools", StringComparison.Ordinal))
                Interlocked.Increment(ref deletions);
            return Wilco.FakePve.WriteFault.Refused;
        };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/datacenters/{_Datacenter.Id}/pools/pool-a?confirm=pool-a");
            using var response = await _Client.SendAsync(request);

            Assert.Multiple(() =>
            {
                Assert.That(response.IsSuccessStatusCode, Is.False);
                Assert.That(deletions, Is.Zero, "rien n'est envoyé");
            });
        }
        finally
        {
            _Factory.Network.Untamper("/pools");
            _Factory.FakePveState.UnreadablePath = null;
            _Factory.FakePveState.OnWrite = null;
        }
    }

    [Test]
    public async Task SavePool_WhenAVmJoinedSinceThePoolWasShown_ShouldKeepIt()
    {
        _Factory.FakePveState.CreatePool("pool-c", "");
        using (await _Client.PutAsJsonAsync($"{Guest(107)}/pool", new GuestPoolRequest { Pool = "pool-c" }))
        using (await _Client.PutAsJsonAsync($"{Guest(108)}/pool", new GuestPoolRequest { Pool = "pool-c" }))
        {
        }

        // The window was opened when the pool held 107 only.
        var url = $"/api/datacenters/{_Datacenter.Id}/pools/pool-c";
        using var stale = await _Client.PutAsJsonAsync(url, new { Id = "pool-c", Comment = "note", VmIds = new[] { 107 }, SeenVmIds = new[] { 107 }, SeenStorages = Array.Empty<string>() }, ApiFactory.Json);
        var kept = await SummaryAsync(108);
        using var fresh = await _Client.PutAsJsonAsync(url, new { Id = "pool-c", Comment = "note", VmIds = new[] { 107 }, SeenVmIds = new[] { 107, 108 }, SeenStorages = Array.Empty<string>() }, ApiFactory.Json);
        var removed = await SummaryAsync(108);
        using (await _Client.PutAsJsonAsync($"{Guest(107)}/pool", new GuestPoolRequest { Pool = "" }))
        {
        }

        Assert.Multiple(() =>
        {
            Assert.That(stale.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(kept.Pool, Is.EqualTo("pool-c"), "nobody asked to take it out");
            Assert.That(fresh.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(removed.Pool, Is.Null.Or.Empty, "taken out on purpose");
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
