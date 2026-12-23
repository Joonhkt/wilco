using System.Reflection;
using System.Security.Claims;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Mcp;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     Gate of API/MCP keys: an action that writes is never marked read-only, root inside the guest requires the "commands" right
///     even for a "Write everything" key, and the list of MCP tools follows the same rule as the call.
/// </summary>
[TestFixture]
public sealed class KeyGateTests
{
    [Test]
    public void ReadOnlyAction_WhenTheActionDeletes_ShouldNeverBeUsed()
    {
        var deletes = ApiTokenScopeMap.Controllers.SelectMany(c => ApiTokenScopeMap.Actions(c).Select(a => (c, a)))
            .Where(x => x.a.GetCustomAttribute<ReadOnlyActionAttribute>() is not null && x.a.GetCustomAttribute<NotByTokenAttribute>() is null
                        && x.a.GetCustomAttributes<HttpMethodAttribute>(true).SelectMany(h => h.HttpMethods).Any(m => m is "DELETE" or "PUT"))
            .Select(x => $"{x.c.Name}.{x.a.Name}")
            .ToList();

        Assert.That(deletes, Is.Empty);
    }

    [TestCase(nameof(AiController.DeleteAsync))]
    [TestCase(nameof(AiController.DeleteAllAsync))]
    [TestCase(nameof(AiController.ReportGestureAsync))]
    public void AllowsAction_WhenAReadAllKeyWritesTheAiHistory_ShouldRefuse(string action) =>
        Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.ReadAll], typeof(AiController), typeof(AiController).GetMethod(action)!, null), Is.False);

    [TestCase(nameof(DockerHostController.CreateStackAsync))]
    [TestCase(nameof(DockerHostController.ComposeUrlAsync))]
    [TestCase(nameof(DockerHostController.SaveFilesAsync))]
    [TestCase(nameof(DockerHostController.ApplyAsync))]
    public void AllowsAction_WhenAWriteAllKeyAppliesAPrivilegedStack_ShouldNeedTheCommandsGrant(string action)
    {
        var method = typeof(DockerHostController).GetMethod(action)!;

        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.WriteAll], typeof(DockerHostController), method, null), Is.False);
            Assert.That(ApiTokenScopeMap.AllowsAction(null, typeof(DockerHostController), method, null), Is.False, "jeton d'avant : jamais les commandes");
            Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.WriteAll, ApiTokenScopes.CommandsGrant], typeof(DockerHostController), method, null), Is.True);
        });
    }

    [Test]
    public void Actions_WhenTheyNeedGuestCommand_ShouldBeClosedToKeysWithoutTheCommandsGrant()
    {
        // "VM command" put on the action of a controller outside the "commands" domain: the key must carry commands:w.
        var open = ApiTokenScopeMap.Controllers.SelectMany(c => ApiTokenScopeMap.Actions(c).Select(a => (c, a)))
            .Where(x => x.a.GetCustomAttribute<FunctionAttribute>() is { Function: Capabilities.VmCommand }
                        && !ApiTokenScopes.IsExplicit(ApiTokenScopes.DomainOfController(x.c.Name))
                        && x.a.GetCustomAttribute<NotByTokenAttribute>() is null
                        && ApiTokenScopeMap.AllowsAction([ApiTokenScopes.WriteAll], x.c, x.a, null))
            .Select(x => $"{x.c.Name}.{x.a.Name}")
            .ToList();

        Assert.That(open, Is.Empty);
    }

    [Test]
    public async Task SetAsync_WhenAWriteAllKeySendsFreeUserData_ShouldBeRefused()
    {
        var controller = CloudInit(token: true, scope: ApiTokenScopes.WriteAll);

        var refusal = await Assert.ThrowsAsync<ApiException>(() =>
            controller.SetAsync("dc1", 101, new CloudInitUpdateRequest { UserData = "#cloud-config\nruncmd: [id]" }, CancellationToken.None));

        Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task SetAsync_WhenAKeyWithTheCommandsGrantSendsFreeUserData_ShouldGoOn()
    {
        var controller = CloudInit(token: true, scope: ApiTokenScopes.WriteAll + "," + ApiTokenScopes.CommandsGrant);

        await controller.SetAsync("dc1", 101, new CloudInitUpdateRequest { UserData = "#cloud-config" }, CancellationToken.None);
    }

    [Test]
    public void Visible_WhenAReadKeyListsThePreviewOfATool_ShouldFollowTheCall()
    {
        string[] roles = [UserRoles.Proxmox, UserRoles.DevOps];

        Assert.Multiple(() =>
        {
            Assert.That(McpToolVisibility.Visible("preview_tool", roles, [ApiTokenScopes.ReadAll]), Is.False, "l'appel le refuse");
            Assert.That(McpToolVisibility.Visible("preview_tool", roles, ["tools:r"]), Is.False);
            Assert.That(McpToolVisibility.Visible("preview_tool", roles, ["tool.ha:w"]), Is.True, "l'appel l'accepte pour cet outil");
            Assert.That(McpToolVisibility.Visible("preview_tool", roles, [ApiTokenScopes.WriteAll]), Is.True);
            Assert.That(McpToolVisibility.Visible("preview_tool", roles), Is.True, "clé sans restriction");
        });
    }

    [Test]
    public void DatacenterOf_WhenTheToolNamesTheDatacenterByNumberOrRouteName_ShouldFindItToMaskItsErrors()
    {
        IReadOnlyList<global::Wilco.Api.Data.DatacenterRecord> all = [TestData.Datacenter("dc-a") with { Name = "Lyon Lab", Number = 1 }, TestData.Datacenter("dc-b") with { Name = "Paris", Number = 2 }];

        Assert.Multiple(() =>
        {
            Assert.That(McpArgumentFilter.DatacenterOf(all, "2")?.Id, Is.EqualTo("dc-b"));
            Assert.That(McpArgumentFilter.DatacenterOf(all, "lyon-lab")?.Id, Is.EqualTo("dc-a"));
            Assert.That(McpArgumentFilter.DatacenterOf(all, "Lyon Lab")?.Id, Is.EqualTo("dc-a"));
        });
    }

    [Test]
    public void WhyHidden_WhenAStackNeedsTheCommandsGrant_ShouldNameIt()
    {
        var mirror = new McpMirrorAttribute(typeof(DockerHostController), nameof(DockerHostController.CreateStackAsync));

        var why = McpToolVisibility.WhyHidden("create_docker_stack", mirror, [UserRoles.DevOps], [ApiTokenScopes.WriteAll]);

        Assert.That(why, Is.EqualTo(string.Format(System.Globalization.CultureInfo.CurrentCulture, global::Entities.Resources.Messages.Mcp_Why_Commands, "create_docker_stack")));
    }

    private static CloudInitController CloudInit(bool token, string scope)
    {
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.VmCommand).Returns(AccessScope.Everything);
        var inventory = Substitute.For<IInventoryService>();
        inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(TestData.Datacenter("dc1"),
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "dc1", VmId = 101, Type = GuestType.Qemu, Name = "vm101", Node = "pve1" }));
        Claim[] claims = [new(ClaimTypes.NameIdentifier, "alice"), new(ClaimTypes.Role, UserRoles.DevOps), new(ApiTokenService.ScopeClaim, scope)];
        return new CloudInitController(Substitute.For<IGuestOperationsService>(), Substitute.For<INewVmService>(), Substitute.For<IGuestLockWaiter>(),
            Substitute.For<ICurrentUserAccessor>(), Substitute.For<ICloudInitUserDataService>(), access, inventory)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, token ? PersonalTokenAuthenticationHandler.SchemeName : "Cookies"))
                }
            }
        };
    }
}
