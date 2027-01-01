using Entities.Models;
using Microsoft.AspNetCore.Mvc;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>Caller's rights (GET /api/me/access): "address to check" banner only if a code can be sent.</summary>
[TestFixture]
public sealed class MeControllerTests
{
    [TestCase(false, false)]
    [TestCase(true, true)]
    public async Task GetAccess_WhenAddressIsUnverified_ShouldInviteOnlyIfACodeCanBeSent(bool mailReady, bool invited)
    {
        // New installation without messaging: "Send a code" fails, the banner could never go away.
        var access = Substitute.For<IAccessContext>();
        access.Current.Returns(new EffectiveAccessDto { PrincipalId = "user:1", MailToVerify = true });
        var sender = Substitute.For<IVerificationCodeSender>();
        sender.ReadyAsync(Arg.Any<CancellationToken>()).Returns(mailReady);

        var result = await new MeController(access, [sender], Substitute.For<IAccessExplainService>(), Substitute.For<IAccessResolver>(),
            Substitute.For<ISignOutStore>()).GetAccessAsync(CancellationToken.None);

        var body = (ApiResponse<EffectiveAccessDto>)((OkObjectResult)result.Result!).Value!;
        Assert.That(body.Data!.MailToVerify, Is.EqualTo(invited));
    }
}
