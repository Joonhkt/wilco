using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Web links, "Regenerate": the caller's scope comes before the reread from Proxmox.</summary>
[TestFixture]
public sealed class WebLinksServiceTests
{
    private static readonly AppUser _User = new("user:bob", "bob@example.com", [], null, null);
    private static readonly DatacenterRecord _Record = new() { Id = "dc", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };

    private readonly IDatacenterService _Datacenters = Substitute.For<IDatacenterService>();
    private readonly IDatacenterRepository _Records = Substitute.For<IDatacenterRepository>();
    private readonly IWebLinksStore _Store = Substitute.For<IWebLinksStore>();

    private WebLinksService Service()
    {
        _Records.GetAsync("dc", Arg.Any<CancellationToken>()).Returns(_Record);
        return new WebLinksService(_Datacenters, Substitute.For<IPbsServerService>(), _Records, Substitute.For<IPbsServerRepository>(), _Store);
    }

    [Test]
    public async Task RegenerateAsync_WhenTheCallerDoesNotSeeTheDatacenter_ShouldRefuseBeforeReadingProxmox()
    {
        _Datacenters.GetAsync("dc", _User, Arg.Any<CancellationToken>()).Returns<DatacenterDto>(_ => throw ApiException.NotFound("hors portée"));

        await Assert.ThrowsAsync<ApiException>(() => Service().RegenerateAsync("dc", _User, CancellationToken.None));
        await _Store.DidNotReceiveWithAnyArgs().GenerateAsync(default!, default);
    }

    [Test]
    public async Task RegenerateAsync_WhenTheCallerSeesTheDatacenter_ShouldReturnTheNewLinks()
    {
        var generated = new StoredWebLinks(DateTimeOffset.UnixEpoch, [new WebLinkTargetDto("pve1", "10.0.0.1")]);
        _Datacenters.GetAsync("dc", _User, Arg.Any<CancellationToken>()).Returns(new DatacenterDto { Id = "dc", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x" });
        _Store.GenerateAsync(_Record, Arg.Any<CancellationToken>()).Returns(generated);

        var result = await Service().RegenerateAsync("dc", _User, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.Endpoint.Id, Is.EqualTo("dc"));
            Assert.That(result.GeneratedAt, Is.EqualTo(generated.GeneratedAt));
            Assert.That(result.Targets, Is.EqualTo(generated.Targets));
        });
    }
}
