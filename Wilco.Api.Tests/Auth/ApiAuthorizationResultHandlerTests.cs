using System.Globalization;
using Entities.Constants;
using Entities.Resources;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Auth;

/// <summary>Message of a role refusal (403): the functions of the Permissions page that open the action, otherwise a general refusal.</summary>
[TestFixture]
public sealed class ApiAuthorizationResultHandlerTests
{
    private static AuthorizationFailure Failure(params string[] roles) =>
        AuthorizationFailure.Failed([new RolesAuthorizationRequirement(roles)]);

    [Test]
    public void Denied_WhenOneFunctionOpensTheAction_ShouldNameIt()
    {
        var message = ApiAuthorizationResultHandler.Denied(Failure(UserRoles.DevOps, UserRoles.FunctionPrefix + Capabilities.VmPower));

        Assert.That(message, Does.Contain(FunctionCatalog.Find(Capabilities.VmPower)!.Label));
    }

    [Test]
    public void Denied_WhenSeveralFunctionsOpenTheAction_ShouldNameEachOne()
    {
        var message = ApiAuthorizationResultHandler.Denied(Failure(UserRoles.FunctionPrefix + Capabilities.VmPower,
            UserRoles.FunctionPrefix + Capabilities.Arming));

        Assert.Multiple(() =>
        {
            Assert.That(message, Does.Contain(FunctionCatalog.Find(Capabilities.VmPower)!.Label));
            Assert.That(message, Does.Contain(FunctionCatalog.Find(Capabilities.Arming)!.Label));
        });
    }

    /// <summary>"Wilco.Labo" and "Wilco.Clients" are the roles of the LaboUse and ClientsView functions, named in the refusal.</summary>
    [TestCase(UserRoles.WilcoLabo, Capabilities.LaboUse)]
    [TestCase(UserRoles.WilcoClients, Capabilities.ClientsView)]
    public void Denied_WhenRoleKeepsItsOriginalName_ShouldNameItsFunction(string role, string function)
    {
        var message = ApiAuthorizationResultHandler.Denied(Failure(UserRoles.DevOps, UserRoles.IT, role));

        Assert.That(message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Roles_Error_FunctionMissing, FunctionCatalog.Find(function)!.Label)));
    }

    /// <summary>Limited key whose person has the function: the refusal says it is the key, not the person, that lacks it.</summary>
    [Test]
    public void Denied_WhenTheKeyLacksAFunctionThePersonHolds_ShouldBlameTheKey()
    {
        var failure = Failure(UserRoles.FunctionPrefix + Capabilities.LaboUse);

        Assert.Multiple(() =>
        {
            Assert.That(ApiAuthorizationResultHandler.Denied(failure, keyLacksIt: true), Is.EqualTo(Messages.Error_ApiToken_KeyLacksFunction));
            Assert.That(ApiAuthorizationResultHandler.Denied(failure), Does.Contain(FunctionCatalog.Find(Capabilities.LaboUse)!.Label));
        });
    }

    [Test]
    public void Denied_WhenNoFunctionOpensTheAction_ShouldSayTheRightsAreMissing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ApiAuthorizationResultHandler.Denied(Failure(UserRoles.WilcoWeb)), Is.EqualTo(Messages.Roles_Error_RoleDenied));
            Assert.That(ApiAuthorizationResultHandler.Denied(null), Is.EqualTo(Messages.Roles_Error_RoleDenied));
        });
    }
}
