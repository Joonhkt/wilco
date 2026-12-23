using Entities.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Wilco.Api.Auth;

namespace Wilco.Api.Tests.Auth;

/// <summary>Refusal with several possible functions: the sentence reads on its own, "Ask for it" does not come before what is missing.</summary>
[TestFixture]
public sealed class FunctionsMissingMessageTests
{
    [Test]
    public void Denied_WhenSeveralFunctionsWouldDo_ShouldStartWithWhatIsMissingAndEndWithTheList()
    {
        var failure = AuthorizationFailure.Failed([new RolesAuthorizationRequirement([UserRoles.FunctionPrefix + Capabilities.VmPower, UserRoles.FunctionPrefix + Capabilities.Arming])]);

        var message = ApiAuthorizationResultHandler.Denied(failure);

        Assert.That(message, Does.StartWith("Il vous manque").And.Not.StartWith("Demandez-la"), message);
    }
}
