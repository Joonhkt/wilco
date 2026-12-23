extern alias WilcoWeb;

using System.Security.Claims;
using Entities.Constants;
using Entities.Interfaces;
using Entities.Models;
using Microsoft.AspNetCore.Components.Authorization;
using WilcoWeb::Wilco.Services;

namespace Wilco.Api.Tests.Web;

/// <summary>"Log" link and audit tile: shown only to whoever reads the log (a single rule for HA, Backups and Reports).</summary>
[TestFixture]
public sealed class AccessStateAuditRightTests
{
    private static AccessState State()
    {
        var api = Substitute.For<IProxmoxApiClient>();
        api.GetMyAccessAsync(Arg.Any<CancellationToken>()).Returns(ApiResponse<EffectiveAccessDto>.Ok(new EffectiveAccessDto { PrincipalId = "user:7" }));
        return new AccessState(api, new ViewAsState());
    }

    private static Task<AuthenticationState> Session(params string[] roles) =>
        Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(roles.Select(r => new Claim(ClaimTypes.Role, r)), "test"))));

    [Test]
    public async Task CanReadAuditAsync_WhenTheSessionHoldsAnAuditRole_ShouldSayYes()
    {
        Assert.That(await State().CanReadAuditAsync(Session(UserRoles.ReadAudit.Split(',')[0])), Is.True);
    }

    [Test]
    public async Task CanReadAuditAsync_WhenTheSessionHasNoAuditRoleOrIsUnknown_ShouldSayNo()
    {
        Assert.Multiple(async () =>
        {
            Assert.That(await State().CanReadAuditAsync(Session("Support")), Is.False);
            Assert.That(await State().CanReadAuditAsync(null), Is.False);
        });
    }
}
