using Entities.Models;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Passkeys;

[TestFixture]
public sealed class PasskeysControllerTests
{
    [Test]
    public async Task ListAsync_WhenAnAdminViewsAsAnotherPerson_ShouldListThePasskeysOfThePersonSeen()
    {
        var passkeys = Substitute.For<IPasskeyService>();
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(new AppUser("oid-admin", "admin@example.com", ["Support"], null, null));
        var access = Substitute.For<IAccessContext>();
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "oid-alice", ViewAs = true });
        passkeys.ListAsync(Arg.Any<AppUser>(), Arg.Any<CancellationToken>()).Returns(new PasskeysDto());

        await new PasskeysController(passkeys, users, access).ListAsync(CancellationToken.None);

        await passkeys.Received(1).ListAsync(Arg.Is<AppUser>(u => u.Id == "oid-alice"), Arg.Any<CancellationToken>());
    }
}
