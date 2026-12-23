using System.Reflection;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Authorization;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Auth;

/// <summary>Rights for "Last errors" and "Delete after".</summary>
[TestFixture]
public sealed class GuestErrorsAndSnapshotRightsTests
{
    private static MethodInfo Read => typeof(GuestErrorsController).GetMethod(nameof(GuestErrorsController.ReadAsync))!;

    [Test]
    public void GuestErrorsController_WhenRead_ShouldRequireTheGuestCommandRight() =>
        Assert.Multiple(() =>
        {
            Assert.That(typeof(GuestErrorsController).GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(UserRoles.GuestCommand));
            var function = typeof(GuestErrorsController).GetCustomAttribute<FunctionAttribute>()!;
            Assert.That(function.Function, Is.EqualTo(Capabilities.VmCommand));
            Assert.That(function.Check, Is.EqualTo(FunctionCheck.Guest));
            Assert.That(function.WholeDatacenterReaders, Is.False, "un lecteur du datacenter ne joue pas de commande");
        });

    [Test]
    public void GuestErrorsController_WhenTokenIsUsed_ShouldNeedTheCommandsGrantLikeTheCommand() =>
        Assert.Multiple(() =>
        {
            Assert.That(ApiTokenScopes.DomainOfController(nameof(GuestErrorsController)), Is.EqualTo(ApiTokenScopes.Commands));
            Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.ReadAll, "vms:w"], typeof(GuestErrorsController), Read, null), Is.False);
            Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.WriteAll], typeof(GuestErrorsController), Read, null), Is.False);
            Assert.That(ApiTokenScopeMap.AllowsAction([ApiTokenScopes.CommandsGrant], typeof(GuestErrorsController), Read, null), Is.True);
        });

    [Test]
    public async Task CreateSnapshotAsync_WhenAutoDeleteWithoutTheDeleteRight_ShouldRefuseBeforeCreating()
    {
        var guests = Substitute.For<IGuestOperationsService>();
        var scope = Substitute.For<IInfraScope>();
        scope.SplitAsync(Capabilities.VmSnapshotsDelete, Arg.Any<IReadOnlyList<GuestTarget>>(), Arg.Any<CancellationToken>())
            .Returns((Array.Empty<GuestTarget>() as IReadOnlyList<GuestTarget>, new[] { new BulkPowerItemResult { VmId = 101 } } as IReadOnlyList<BulkPowerItemResult>));
        var controller = new GuestsController(guests, null!, null!, scope, null!, null!, null!, Substitute.For<ISnapshotExpiryService>(), null!);
        var request = new SnapshotCreateRequest { Name = "avant", AutoDelete = SnapshotAutoDelete.Day };
        var thrown = await Assert.ThrowsAsync<ApiException>(() => controller.CreateSnapshotAsync("dc1", 101, request, CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(thrown!.StatusCode, Is.EqualTo(403));
            _ = guests.DidNotReceiveWithAnyArgs().CreateSnapshotAsync(default!, default, default!, default!, default);
        });
    }

    [Test]
    public void DisarmAll_WhenAnErrorOccurs_ShouldResetTheBusyStateInAFinally()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages/Datacenters/DatacentersPage.razor"));
        var method = markup[markup.IndexOf("private async Task DisarmAllAsync()", StringComparison.Ordinal)..];
        method = method[..method.IndexOf("private void OnDatacentersChanged", StringComparison.Ordinal)];
        Assert.That(System.Text.RegularExpressions.Regex.IsMatch(method, @"finally\s*\{[^}]*_Disarming = false;"), Is.True);
    }

    [Test]
    public void ReadErrorsButton_WhenTheCommandRightIsMissing_ShouldBeHidden()
    {
        var markup = ReadSource(Path.Combine(RepositoryRoot(), "Wilco.Web", "Pages/Vms/VmDetail.razor.cs"));
        Assert.That(markup, Does.Contain("guest.Allows(Capabilities.VmCommand) && (g.Type == GuestType.Lxc"));
    }
}
