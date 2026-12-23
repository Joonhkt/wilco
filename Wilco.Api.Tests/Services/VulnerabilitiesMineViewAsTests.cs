using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class VulnerabilitiesMineViewAsTests
{
    [Test]
    public async Task MyVms_WhenViewAs_ShouldUseSeenPrincipal()
    {
        var vulnerabilities = Substitute.For<IVulnerabilityService>();
        var audit = Substitute.For<IAuditRepository>();
        var users = Substitute.For<ICurrentUserAccessor>();
        var access = Substitute.For<IAccessContext>();
        var settings = Substitute.For<ISettingsService>();
        users.Current.Returns(new AppUser("oid-admin", "admin@example.com", ["Support"], null, null));
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "oid-alice", ViewAs = true });
        audit.GetGuestCreationsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(
        [
            new GuestCreationRow(1, AuditActions.VmCreate, "oid-alice", "dc", "101", null),
            new GuestCreationRow(2, AuditActions.VmCreate, "oid-admin", "dc", "102", null)
        ]);
        vulnerabilities.GetVisibleGuestsAsync(Arg.Any<CancellationToken>()).Returns(
        [
            new GuestRefDto { DatacenterId = "dc", VmId = 101, Name = "alice-vm" },
            new GuestRefDto { DatacenterId = "dc", VmId = 102, Name = "admin-vm" }
        ]);

        var result = await new VulnerabilitiesController(vulnerabilities, Substitute.For<IVulnerabilityScanService>(), Substitute.For<IJobRunner>(), users, settings, audit, access)
            .GetMineAsync(CancellationToken.None);

        var guests = ((ApiResponse<MyGuestsDto>)((Microsoft.AspNetCore.Mvc.OkObjectResult)result.Result!).Value!).Data!.Guests;
        Assert.That(guests.Select(g => g.VmId), Is.EqualTo(new[] { 101 }), "les VM de la personne vue, pas celles de l'administrateur");
    }

    [Test]
    public async Task MyVms_WhenNotViewAs_ShouldUseTheCaller()
    {
        var vulnerabilities = Substitute.For<IVulnerabilityService>();
        var audit = Substitute.For<IAuditRepository>();
        var users = Substitute.For<ICurrentUserAccessor>();
        var access = Substitute.For<IAccessContext>();
        users.Current.Returns(new AppUser("oid-admin", "admin@example.com", ["Support"], null, null));
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "oid-admin", ViewAs = false });
        audit.GetGuestCreationsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns([new GuestCreationRow(2, AuditActions.VmCreate, "oid-admin", "dc", "102", null)]);
        vulnerabilities.GetVisibleGuestsAsync(Arg.Any<CancellationToken>()).Returns([new GuestRefDto { DatacenterId = "dc", VmId = 102, Name = "admin-vm" }]);

        var result = await new VulnerabilitiesController(vulnerabilities, Substitute.For<IVulnerabilityScanService>(), Substitute.For<IJobRunner>(), users,
            Substitute.For<ISettingsService>(), audit, access).GetMineAsync(CancellationToken.None);

        var guests = ((ApiResponse<MyGuestsDto>)((Microsoft.AspNetCore.Mvc.OkObjectResult)result.Result!).Value!).Data!.Guests;
        Assert.That(guests.Select(g => g.VmId), Is.EqualTo(new[] { 102 }));
    }
}
