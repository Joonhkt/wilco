using Wilco.Api.Tests.Support;
using Entities.Models;
using Entities.Resources;
using Entities.Validation;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     URL of a datacenter or a PBS in http: the token would go in clear text. Refused outside the demo, at save time as at connection
///     test; the demo (fake Proxmox) keeps it. An access point already saved in http is still read; only modifying it requires https.
/// </summary>
[TestFixture]
public sealed class EndpointPlainHttpTests
{
    private const string Http = "http://pve.test:8006";
    private static readonly AppUser _User = new("u1", "u1@x", [], null, null);

    [Test]
    public void ApiUrl_WhenHttpOutsideTheDemo_ShouldRefuse()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ProxmoxValidator.ApiUrl(Http, allowHttp: false), Is.EqualTo(Messages.Validation_ApiUrl));
            Assert.That(ProxmoxValidator.ApiUrl("https://pve.test:8006", allowHttp: false), Is.Null);
            Assert.That(ProxmoxValidator.ApiUrl(Http, allowHttp: true), Is.Null);
            Assert.That(ProxmoxValidator.Datacenter(Request(Http, "s"), isCreate: true, allowHttp: false), Is.EqualTo(Messages.Validation_ApiUrl));
            Assert.That(ProxmoxValidator.Datacenter(Request("https://pve.test:8006", "s"), isCreate: true, allowHttp: false), Is.Null);
            Assert.That(ProxmoxValidator.Datacenter(Request(Http, "s"), isCreate: true, allowHttp: true), Is.Null);
            Assert.That(ProxmoxValidator.FallbackUrls(Http, [Http.Replace("pve", "pve2", StringComparison.Ordinal)], allowHttp: false), Is.Not.Null);
        });
    }

    [Test]
    public async Task CreateAsync_WhenHttpOutsideTheDemo_ShouldRefuseDatacenterAndPbs()
    {
        var (datacenters, dcRepository) = Datacenters(demo: false);
        var (pbs, pbsRepository) = PbsServers(demo: false);

        var dc = await Assert.ThrowsAsync<ApiException>(() => datacenters.CreateAsync(Request(Http, "s"), _User, CancellationToken.None));
        var server = await Assert.ThrowsAsync<ApiException>(() => pbs.CreateAsync(Request("http://pbs.test:8007", "s"), _User, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(dc!.Message, Is.EqualTo(Messages.Validation_ApiUrl));
            Assert.That(server!.Message, Is.EqualTo(Messages.Validation_ApiUrl));
        });
        await dcRepository.DidNotReceive().InsertAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
        await pbsRepository.DidNotReceive().InsertAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task UpdateAsync_WhenSavedInHttpOutsideTheDemo_ShouldRefuseTheEditButNotTheReading()
    {
        var (datacenters, dcRepository) = Datacenters(demo: false);
        var (pbs, pbsRepository) = PbsServers(demo: false);
        Saved(dcRepository, Http);
        Saved(pbsRepository, Http);

        var dc = await Assert.ThrowsAsync<ApiException>(() => datacenters.UpdateAsync("dc1", Request(Http, null), _User, CancellationToken.None));
        var server = await Assert.ThrowsAsync<ApiException>(() => pbs.UpdateAsync("dc1", Request(Http, null), _User, CancellationToken.None));
        var test = await Assert.ThrowsAsync<ApiException>(() => datacenters.TestConnectionAsync(
            new ConnectionTestRequest { DatacenterId = "dc1", Settings = Request(Http, null) }, _User, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(dc!.Message, Is.EqualTo(Messages.Validation_ApiUrl));
            Assert.That(server!.Message, Is.EqualTo(Messages.Validation_ApiUrl));
            Assert.That(test!.Message, Is.EqualTo(Messages.Validation_ApiUrl));
            Assert.That((await datacenters.GetRecordAsync("dc1", CancellationToken.None)).ApiUrl, Is.EqualTo(Http));
        });
        await dcRepository.DidNotReceive().UpdateAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task UpdateAsync_WhenHttpInTheDemoOrHttpsOutside_ShouldSave()
    {
        var (demo, demoRepository) = Datacenters(demo: true);
        var (pbsDemo, pbsDemoRepository) = PbsServers(demo: true);
        var (prod, prodRepository) = Datacenters(demo: false);
        Saved(demoRepository, Http);
        Saved(pbsDemoRepository, Http);
        Saved(prodRepository, "https://pve.test:8006");

        await demo.UpdateAsync("dc1", Request(Http, null), _User, CancellationToken.None);
        await pbsDemo.UpdateAsync("dc1", Request(Http, null), _User, CancellationToken.None);
        await prod.UpdateAsync("dc1", Request("https://pve.test:8006", null), _User, CancellationToken.None);

        await demoRepository.Received(1).UpdateAsync(Arg.Is<DatacenterRecord>(r => r.ApiUrl == Http), Arg.Any<CancellationToken>());
        await pbsDemoRepository.Received(1).UpdateAsync(Arg.Is<DatacenterRecord>(r => r.ApiUrl == Http), Arg.Any<CancellationToken>());
        await prodRepository.Received(1).UpdateAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
    }

    private static DatacenterUpsertRequest Request(string url, string? secret) => new()
    {
        Name = "Labo", ApiUrl = url, TokenId = "wilco@pve!t", TokenSecret = secret, Protection = DatacenterProtection.Test
    };

    private static void Saved(IEndpointRepository repository, string url) =>
        repository.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(new DatacenterRecord
        {
            Id = "dc1", Name = "Labo", ApiUrl = url, TokenId = "wilco@pve!t", TokenSecret = "s", Protection = DatacenterProtection.Test
        });

    private static IArmingService Arming()
    {
        var arming = Substitute.For<IArmingService>();
        arming.Status(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(new ArmingStatusDto());
        return arming;
    }

    private static (DatacenterService, IDatacenterRepository) Datacenters(bool demo)
    {
        var repository = Substitute.For<IDatacenterRepository>();
        return (new DatacenterService(repository, Substitute.For<IPbsServerRepository>(), Substitute.For<IProxmoxClientFactory>(), Arming(),
            Substitute.For<IAuditService>(), Substitute.For<IHubNotifier>(), Substitute.For<IInventoryService>(), Substitute.For<IAccessContext>(),
            Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IWebLinksStore>(), Substitute.For<ISettingsService>(),
            TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()), new EndpointUrlRules(demo), new NoClusterIdentityGuard()), repository);
    }

    private static (PbsServerService, IPbsServerRepository) PbsServers(bool demo)
    {
        var repository = Substitute.For<IPbsServerRepository>();
        return (new PbsServerService(repository, Substitute.For<IProxmoxClientFactory>(), Arming(), Substitute.For<IAuditService>(),
            Substitute.For<IHubNotifier>(), Substitute.For<IInventoryService>(), Substitute.For<ISettingsService>(), Substitute.For<IAccessContext>(),
            Substitute.For<IWebLinksStore>(), TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()), new EndpointUrlRules(demo),
            Substitute.For<IPbsScope>()), repository);
    }
}
