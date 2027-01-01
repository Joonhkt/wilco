using Entities.Models;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connexion;

/// <summary>Links datacenter ↔ datastore of the PBS identities: a datacenter that does not answer never looks like one without storage.</summary>
[TestFixture]
public sealed class PbsIdentityLinksTests
{
    [Test]
    public async Task LinksAsync_WhenADatacenterDoesNotAnswer_ShouldKeepItsLastReadStorages()
    {
        var links = Links(new PbsWriterSet([Writer("dc1")], ["dc2"]) { Unread = [new PbsUnreadDatacenter("dc2", "dc2", [Writer("dc2")])] });

        var read = await links.LinksAsync(CancellationToken.None);

        Assert.That(read.Select(l => l.DatacenterId), Is.EquivalentTo(new[] { "dc1", "dc2" }));
    }

    [Test]
    public async Task LinksAsync_WhenADatacenterWasNeverRead_ShouldStopThePass()
    {
        var links = Links(new PbsWriterSet([Writer("dc1")], ["dc2"]) { Unread = [new PbsUnreadDatacenter("dc2", "dc2", null)] });

        await Assert.ThatAsync(async () => await links.LinksAsync(CancellationToken.None), Throws.InstanceOf<ApiException>());
    }

    private static PbsIdentityLinks Links(PbsWriterSet set)
    {
        var writers = Substitute.For<IPbsWriterService>();
        writers.GetWritersAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(set);
        var servers = Substitute.For<IPbsServerRepository>();
        servers.GetAllAsync(Arg.Any<CancellationToken>())
            .Returns([new DatacenterRecord { Id = "pbs1", Name = "PBS", ApiUrl = "https://pbs.example.test:8007", TokenId = "t@pbs!x", TokenSecret = "s" }]);
        return new PbsIdentityLinks(writers, servers);
    }

    private static PbsWriterSource Writer(string datacenter) =>
        new(new PbsWriterDto { DatacenterId = datacenter, DatacenterName = datacenter, Storage = "pbs", Datastore = "backups", Server = "pbs.example.test" }, null, null);
}
