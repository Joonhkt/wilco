using Entities.Constants;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Auth;

/// <summary>Recomputed roles of a person (scheduled maintenance started at the set time).</summary>
[TestFixture]
public sealed class AccessInputsTests
{
    [Test]
    public void RolesWith_WhenTheAccountIsLocal_ShouldKeepOnlyTheRolesFromTheDatabase()
    {
        var inputs = new AccessInputs("user:amartin", "amartin@example.com", [UserRoles.DevOps], []);

        Assert.That(inputs.RolesWith([UserRoles.WilcoLabo]), Is.EqualTo(new[] { UserRoles.WilcoLabo }));
    }

    [Test]
    public void RolesWith_WhenTheRoleWasWithdrawnFromTheDatabase_ShouldNotKeepIt()
    {
        var inputs = new AccessInputs("user:amartin", "amartin@example.com", [], []);

        Assert.That(inputs.RolesWith([]), Is.Empty);
    }

    [Test]
    public void RolesWith_WhenTheIdentityComesFromAToken_ShouldAddItsRolesOnce()
    {
        var inputs = new AccessInputs("entra-id", "amartin@example.com", [UserRoles.DevOps], []);

        Assert.That(inputs.RolesWith([UserRoles.DevOps, UserRoles.WilcoLabo]), Is.EquivalentTo(new[] { UserRoles.DevOps, UserRoles.WilcoLabo }));
    }

    [Test]
    public void RolesWith_WhenBlocked_ShouldDropEvenTheTokenRoles()
    {
        var inputs = new AccessInputs("entra-id", "amartin@example.com", [UserRoles.DevOps], []);

        Assert.That(inputs.RolesWith([], blocked: true), Is.Empty);
    }
}
