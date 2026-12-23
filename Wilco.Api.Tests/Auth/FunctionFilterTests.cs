using System.Globalization;
using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>Function check on PBS routes: a PBS server out of scope or unknown answers like a PBS server not found.</summary>
[TestFixture]
public sealed class FunctionFilterTests
{
    [Test]
    public async Task PbsInconnuRendLeMessageServeurPbsIntrouvable()
    {
        AccessGrant[] grants = [new(Capabilities.Pbs, ScopeType.PbsServer, "pbs-a", null)];
        var access = Substitute.For<IAccessContext>();
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "u1", Grants = grants });
        var scope = Substitute.For<IPbsScope>();
        scope.ReachAsync(Capabilities.Pbs, Arg.Any<CancellationToken>()).Returns(PbsReach.Of(grants, Capabilities.Pbs, []));
        var guard = new FunctionGuard(access, Substitute.For<IInventoryService>(), Substitute.For<IAuditService>(), Substitute.For<ICurrentUserAccessor>(), scope,
            Substitute.For<IPbsServerRepository>());
        var attribute = new FunctionAttribute(Capabilities.Pbs) { Check = FunctionCheck.Pbs };

        var refusal = await Assert.ThrowsAsync<ApiException>(() => guard.CheckAsync(attribute, _ => "pbs-b", "GET test", CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(refusal!.StatusCode, Is.EqualTo(Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound));
            Assert.That(refusal.Message, Is.EqualTo(string.Format(CultureInfo.CurrentCulture, Messages.Error_Pbs_NotFound, "pbs-b")));
        });
    }
}
