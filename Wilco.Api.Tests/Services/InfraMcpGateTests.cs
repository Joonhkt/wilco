using Entities.Constants;
using Entities.Models;
using Entities.Resources;
using Entities.Settings;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Mcp;
using Wilco.Api.Services;
using Wilco.Api.Services.PublicAddress;

namespace Wilco.Api.Tests.Services;

/// <summary>Gate of the MCP tools: an action whose controller is closed to tokens is refused with the API's message.</summary>
[TestFixture]
public sealed class InfraMcpGateTests
{
    [Test]
    public void CheckOf_WhenTheMirroredActionChecksANode_ShouldCheckTheWholeDatacenterAsBefore()
    {
        // An MCP tool does not carry the node; it keeps the previous check (whole datacenter), never more open.
        var rrd = typeof(NodesController).GetMethod(nameof(NodesController.GetRrdAsync))!
            .GetCustomAttributes(typeof(FunctionAttribute), false).OfType<FunctionAttribute>().Single();

        var check = InfraMcpGate.CheckOf(rrd, new McpTarget("dc1"));

        Assert.Multiple(() =>
        {
            Assert.That(rrd.Check, Is.EqualTo(FunctionCheck.Node));
            Assert.That(check.Check, Is.EqualTo(FunctionCheck.Datacenter));
            Assert.That(check.Function, Is.EqualTo(rrd.Function));
        });
    }

    /// <summary>
    ///     Actions reserved to people: any write of rights (accounts, profiles, assignments, object groups, linked
    ///     groups, access requests, computation of rights, sign-in methods), of keys (scope, mandates) and any arming decision. A key
    ///     does none of them: the gate refuses a tool that would reuse one of these actions, with the API's message, and traces it.
    /// </summary>
    private static IEnumerable<TestCaseData> HumanOnlyWrites()
    {
        Type[] closed =
        [
            typeof(RightsController), typeof(ObjectGroupsController), typeof(SignInMethodsController), typeof(ConnexionRightsController),
            typeof(ApiTokensController), typeof(ApiTokensAdminController), typeof(ApiTokenMandatesController),
            typeof(TokenArmingController), typeof(PbsArmingRequestsController), typeof(ClientArmingRequestsController)
        ];
        // "Test an account": a preview (directory, Graph), nothing is changed; the only write of these controllers open to the key
        // (preview_sign_in_rights).
        var writes = closed.SelectMany(c => ApiTokenScopeMap.Actions(c).Where(ApiTokenScopeMap.IsWrite).Select(m => (Controller: c, m.Name)))
            .Where(a => a.Controller != typeof(ConnexionRightsController) || a.Name != nameof(ConnexionRightsController.PreviewAsync))
            // An arming request is created by the key (it is the one asking); deciding it remains reserved to people.
            .Where(a => a.Controller != typeof(TokenArmingController) || a.Name != nameof(TokenArmingController.CreateAsync));
        (Type, string)[] arming =
        [
            (typeof(DatacentersController), nameof(DatacentersController.ArmingChallengeAsync)), (typeof(DatacentersController), nameof(DatacentersController.ArmAsync)),
            (typeof(PbsController), nameof(PbsController.ArmingChallengeAsync)), (typeof(PbsController), nameof(PbsController.ArmAsync)),
            (typeof(ClientsController), nameof(ClientsController.ArmingChallengeAsync)), (typeof(ClientsController), nameof(ClientsController.ArmAsync))
        ];
        return writes.Concat(arming).Select(a => new TestCaseData(a.Item1, a.Item2).SetArgDisplayNames(a.Item1.Name + "." + a.Item2));
    }

    [TestCaseSource(nameof(HumanOnlyWrites))]
    public async Task CheckAsync_WhenTheMirroredActionIsClosedToTokens_ShouldRefuseWithItsMessageAndAudit(Type controller, string action)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.GetBoolean(ApiTokenSettings.McpEnabled).Returns(true);
        var users = Substitute.For<ICurrentUserAccessor>();
        var user = new AppUser("user:jules", "jules@example.com", [UserRoles.DevOps], null, null);
        users.Current.Returns(user);
        var audit = Substitute.For<IAuditService>();
        using var limits = new McpRateLimits(settings);
        var gate = new InfraMcpGate(null!, users, Substitute.For<IArmingService>(), null!, Substitute.For<IInventoryService>(),
            Substitute.For<IDatacenterService>(), Substitute.For<IHealthService>(), settings, audit, Substitute.For<IHttpContextAccessor>(),
            Substitute.For<IPublicAddress>(), limits, TimeProvider.System);
        var mirror = new McpMirrorAttribute(controller, action);
        var expected = Messages.ResourceManager.GetString(mirror.TokenRefusal?.Message ?? "", Messages.Culture);
        Assert.That(expected, Is.Not.Null, "action ouverte à une clé : " + action);

        string? refusal = null;
        try
        {
            await gate.CheckAsync(mirror, new McpTarget("dc1"), "create_user", true, CancellationToken.None);
        }
        catch (McpException ex)
        {
            refusal = ex.Message;
        }

        Assert.That(refusal, Is.EqualTo(expected));
        await audit.Received(1).LogAsync(user, AuditActions.AccessDenied, AuditEntityTypes.Security, "MCP create_user",
            Arg.Is<AuditContext>(c => !c.Success && c.Detail!.Render(null).Contains(expected!)));
    }
}
