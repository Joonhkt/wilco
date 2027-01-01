using System.Reflection;
using System.Security.Claims;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Auth;

/// <summary>
///     The paths to root inside the guest (cloud-init account, password, SSH keys and free-form user-data, password set by the agent, Docker stack and its
///     terminal, "Run" an AI read) require the "VM command" function; "Configuration" or "Console" are no longer enough.
/// </summary>
[TestFixture]
public sealed class GuestRootNeedsCommandTests
{
    [TestCase(typeof(DockerHostController), nameof(DockerHostController.CreateStackAsync))]
    [TestCase(typeof(DockerHostController), nameof(DockerHostController.ComposeUrlAsync))]
    [TestCase(typeof(DockerHostController), nameof(DockerHostController.SaveFilesAsync))]
    [TestCase(typeof(DockerHostController), nameof(DockerHostController.ApplyAsync))]
    [TestCase(typeof(DockerHostController), nameof(DockerHostController.TerminalAsync))]
    [TestCase(typeof(AiCommandController), nameof(AiCommandController.RunAsync))]
    [TestCase(typeof(GuestsController), nameof(GuestsController.SetUserPasswordAsync))]
    public void Action_WhenItGivesRootInTheGuest_ShouldNeedGuestCommand(Type controller, string action)
    {
        var method = controller.GetMethod(action)!;
        var authorize = method.GetCustomAttribute<AuthorizeAttribute>() ?? controller.GetCustomAttribute<AuthorizeAttribute>();
        var function = method.GetCustomAttribute<FunctionAttribute>() ?? controller.GetCustomAttribute<FunctionAttribute>();

        Assert.Multiple(() =>
        {
            Assert.That(authorize?.Roles, Is.EqualTo(UserRoles.GuestCommand));
            Assert.That(function?.Function, Is.EqualTo(Capabilities.VmCommand));
            Assert.That(function?.Check, Is.EqualTo(FunctionCheck.Guest));
        });
    }

    [Test]
    public async Task SetAsync_WhenFreeUserDataIsSentWithoutGuestCommand_ShouldBeRefusedBeforeAnyWrite()
    {
        var (controller, newVms) = Controller(scope: AccessScope.Nothing, UserRoles.Proxmox);

        var refusal = await Assert.ThrowsAsync<ApiException>(() =>
            controller.SetAsync("dc1", 101, new CloudInitUpdateRequest { UserData = "#cloud-config\nruncmd: [id]" }, CancellationToken.None));

        Assert.Multiple(async () =>
        {
            Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
            Assert.That(refusal?.Message, Does.Contain(FunctionCatalog.Find(Capabilities.VmCommand)!.Label));
            await newVms.DidNotReceiveWithAnyArgs().EnsureCloudInitIpsFreeAsync(default!, default, default!, default);
        });
    }

    [TestCase("root", null)]
    [TestCase("ops", "")]
    public async Task SetAsync_WhenTheAccountOrThePasswordChangesWithoutGuestCommand_ShouldBeRefused(string user, string? password)
    {
        var (controller, _) = Controller(scope: AccessScope.Nothing, UserRoles.Proxmox);

        var refusal = await Assert.ThrowsAsync<ApiException>(() =>
            controller.SetAsync("dc1", 101, new CloudInitUpdateRequest { User = user, Password = password }, CancellationToken.None));

        Assert.That(refusal?.StatusCode, Is.EqualTo(StatusCodes.Status403Forbidden));
    }

    [Test]
    public async Task SetAsync_WhenOnlyTheNetworkChanges_ShouldNotAskForGuestCommand()
    {
        var (controller, newVms) = Controller(scope: AccessScope.Nothing, UserRoles.Proxmox);

        await controller.SetAsync("dc1", 101, new CloudInitUpdateRequest { User = "ops", Dns = "192.0.2.53" }, CancellationToken.None);

        await newVms.Received(1).EnsureCloudInitIpsFreeAsync("dc1", 101, Arg.Any<CloudInitUpdateRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task SetAsync_WhenFreeUserDataIsSentWithGuestCommand_ShouldGoOn()
    {
        var (controller, newVms) = Controller(scope: AccessScope.Everything, UserRoles.DevOps);

        await controller.SetAsync("dc1", 101, new CloudInitUpdateRequest { UserData = "#cloud-config" }, CancellationToken.None);

        await newVms.Received(1).EnsureCloudInitIpsFreeAsync("dc1", 101, Arg.Any<CloudInitUpdateRequest>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public void ContainerMenu_WhenTheTerminalIsNotAllowed_ShouldKeepTheLogsOnly()
    {
        var container = new DockerContainerDto { Id = "c1", Name = "web", State = "running" };

        var menu = DockerViewRules.ContainerMenu(container, null, null, canConsole: true, canPower: false, canConfigure: false, canTerminal: false);

        Assert.That(menu.Items.Select(i => i.Command), Is.EqualTo(new[] { DockerViewRules.MenuLogs }));
    }

    private static (CloudInitController Controller, INewVmService NewVms) Controller(AccessScope scope, string role)
    {
        var newVms = Substitute.For<INewVmService>();
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.VmCommand).Returns(scope);
        var inventory = Substitute.For<IInventoryService>();
        inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(TestData.Datacenter("dc1"),
            new GuestSummary { DatacenterId = "dc1", DatacenterName = "dc1", VmId = 101, Type = GuestType.Qemu, Name = "vm101", Node = "pve1" }));
        var guests = Substitute.For<IGuestOperationsService>();
        guests.GetCloudInitAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new CloudInitDto { User = "ops" });
        var controller = new CloudInitController(guests, newVms, Substitute.For<IGuestLockWaiter>(),
            Substitute.For<ICurrentUserAccessor>(), Substitute.For<ICloudInitUserDataService>(), access, inventory)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice"), new Claim(ClaimTypes.Role, role)], "Cookies"))
                }
            }
        };
        return (controller, newVms);
    }
}
