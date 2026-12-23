using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Launch of a job by a key under mandate: the mandate is only consulted; each write of the job then counts it, once.</summary>
[TestFixture]
public sealed class TokenArmingGrantsTests
{
    [Test]
    public async Task Covers_ShouldNotConsumeTheMandate()
    {
        var mandates = Substitute.For<IApiTokenMandates>();
        mandates.CoversAsync(Arg.Any<AppUser>(), Arg.Any<DatacenterRecord>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(true);
        mandates.UseAsync(Arg.Any<AppUser>(), Arg.Any<DatacenterRecord>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>()).Returns(1L);
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IApiTokenMandates)).Returns(mandates);
        var grants = new TokenArmingGrants(Substitute.For<IDbContextFactory<WilcoDbContext>>(), TimeProvider.System, NullLogger<TokenArmingGrants>.Instance, services);
        var datacenter = new DatacenterRecord { Id = "dc1", Name = "prod", ApiUrl = "https://203.0.113.10:8006", TokenId = "wilco@pve!wilco", TokenSecret = "s", Kind = EndpointKind.Pve };

        var covered = await grants.CoversAsync(new AppUser("u1", "u1@example.com", [], null, null), datacenter,
            [new TokenArmingWrite("migrate", 101, "pve2"), new TokenArmingWrite("migrate", 102, "pve2")], CancellationToken.None);

        Assert.That(covered, Is.True);
        await mandates.DidNotReceive().UseAsync(Arg.Any<AppUser>(), Arg.Any<DatacenterRecord>(), Arg.Any<string>(), Arg.Any<int?>(), Arg.Any<CancellationToken>());
        await mandates.Received(2).CoversAsync(Arg.Any<AppUser>(), datacenter, "migrate", Arg.Any<int?>(), Arg.Any<CancellationToken>());
    }
}
