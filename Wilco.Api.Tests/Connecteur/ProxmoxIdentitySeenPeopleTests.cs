using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Data;
using Wilco.Api.Services.Connexion;

namespace Wilco.Api.Tests.Connecteur;

/// <summary>A person seen at a sign-in whom their source no longer knows loses their Proxmox identity (departure).</summary>
[TestFixture]
public sealed class ProxmoxIdentitySeenPeopleTests
{
    [Test]
    public void SeenPerson_WhenADirectoryPersonIsNoLongerInTheDirectory_ShouldBeInactive()
    {
        var person = new ExternalPersonRow { Id = "ldap:bob", Source = SignInRules.DirectorySource, Login = "bob" };

        Assert.That(ProxmoxIdentityService.SeenPerson(person, entra: false, present: false, [])?.Person.Active, Is.False);
    }

    [Test]
    public void SeenPerson_WhenAnEntraPersonWithDirectRightsIsStillThere_ShouldStayActive()
    {
        var person = new ExternalPersonRow { Id = "oidc:bob", Source = "entra-1", Login = "bob@example.com" };

        Assert.That(ProxmoxIdentityService.SeenPerson(person, entra: true, present: true, [])?.Person.Active, Is.True);
    }

    [Test]
    public void AppRoleAssignments_WhenEntraPersonKeptTheDevOpsAppRole_ShouldGiveAdminInfraEverywhere()
    {
        var person = new ExternalPersonRow { Id = "oid-1", Source = SignInRules.ConfigurationProviderId, AppRoles = [UserRoles.DevOps] };

        var assignment = ProxmoxIdentityService.AppRoleAssignments(person, entra: true).Single();

        Assert.Multiple(() =>
        {
            Assert.That(assignment.PrincipalType, Is.EqualTo(PrincipalType.User));
            Assert.That(assignment.PrincipalId, Is.EqualTo("oid-1"));
            Assert.That(assignment.Profile, Is.EqualTo(Profiles.AdminInfra));
            Assert.That(assignment.ScopeType, Is.EqualTo(ScopeType.All));
        });
    }

    [Test]
    public void AppRoleAssignments_WhenDirectoryPerson_ShouldGiveNone()
    {
        var person = new ExternalPersonRow { Id = "ldap:bob", Source = SignInRules.DirectorySource, AppRoles = [UserRoles.DevOps] };

        Assert.That(ProxmoxIdentityService.AppRoleAssignments(person, entra: false), Is.Empty);
    }
}
