using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Wilco.Api.Auth;
using Wilco.Api.Controllers;
using Wilco.Api.Exceptions;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

[TestFixture]
public sealed class BulkGuestsScopeTests
{
    private IGuestOperationsService _Guests = null!;
    private IInfraScope _Scope = null!;
    private IAuditService _Audit = null!;
    private IAccessContext _Access = null!;

    [SetUp]
    public void SetUp()
    {
        _Guests = Substitute.For<IGuestOperationsService>();
        _Scope = Substitute.For<IInfraScope>();
        _Audit = Substitute.For<IAuditService>();
        _Access = Substitute.For<IAccessContext>();
        // VM configuration on a pool of datacenter dc1 only.
        _Access.Scope(Capabilities.VmConfig).Returns(AccessScope.Of([new AccessGrant(Capabilities.VmConfig, ScopeType.Pool, "dc1/acme", "acme")], Capabilities.VmConfig));
        _Access.Scope(Capabilities.VmPower).Returns(AccessScope.Of([new AccessGrant(Capabilities.VmPower, ScopeType.Pool, "dc1/acme", "acme")], Capabilities.VmPower));
    }

    private BulkGuestsController Controller()
    {
        var users = Substitute.For<ICurrentUserAccessor>();
        users.Current.Returns(new AppUser("u1", "u1@test", [], null, null));
        return new BulkGuestsController(_Guests, Substitute.For<IGuestDeleteService>(), _Scope, _Audit, users, _Access)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static BulkPowerItemResult Refused(GuestTarget t) => new()
    {
        DatacenterId = t.DatacenterId, VmId = t.VmId, Error = new ErrorDetail { Code = ApiErrorCodes.NotFound, Message = "VM introuvable" }
    };

    [Test]
    public async Task GetRamReduction_WhenTheNodeIsInADatacenterOutsideTheScope_ShouldRefuseLikeASingleVm()
    {
        var other = new GuestTarget { DatacenterId = "dc2", VmId = 200 };
        _Guests.RunningTargetsAsync("dc2", "n1", Arg.Any<CancellationToken>()).Returns([other]);
        _Scope.SplitAsync(Capabilities.VmConfig, Arg.Any<IReadOnlyList<GuestTarget>>(), Arg.Any<CancellationToken>())
            .Returns(((IReadOnlyList<GuestTarget>)[], (IReadOnlyList<BulkPowerItemResult>)[Refused(other)]));

        int? status = null;
        try
        {
            await Controller().GetRamReductionAsync("dc2", "n1", CancellationToken.None);
        }
        catch (ApiException ex)
        {
            status = ex.StatusCode;
        }

        Assert.That(status, Is.EqualTo(StatusCodes.Status404NotFound));
        await _Guests.DidNotReceiveWithAnyArgs().GetRamReductionAsync(default!, default!, default, default);
    }

    [Test]
    public async Task GetNodeIoLoad_WhenTheNodeHasNoRunningVmOutsideTheScope_ShouldRefuse()
    {
        _Guests.RunningTargetsAsync("dc2", "n1", Arg.Any<CancellationToken>()).Returns([]);

        int? status = null;
        try
        {
            await Controller().GetNodeIoLoadAsync("dc2", "n1", CancellationToken.None);
        }
        catch (ApiException ex)
        {
            status = ex.StatusCode;
        }

        Assert.That(status, Is.EqualTo(StatusCodes.Status404NotFound));
    }

    [Test]
    public async Task GetRamReduction_WhenTheCallerConfiguresTheWholeDatacenter_ShouldCountTheWholeNode()
    {
        _Access.Scope(Capabilities.VmConfig).Returns(AccessScope.Everything);

        await Controller().GetRamReductionAsync("dc2", "n1", CancellationToken.None);

        await _Guests.Received(1).GetRamReductionAsync("dc2", "n1", null, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task BulkPower_WhenMoreTargetsThanTheLimit_ShouldRefuseBeforeAnyTrace()
    {
        var targets = Enumerable.Range(100, 500).Select(i => new GuestTarget { DatacenterId = "dc9", VmId = i }).ToList();
        _Guests.CheckBulkTargets(Arg.Any<IReadOnlyList<GuestTarget>>()).Returns(_ => throw ApiException.Validation("trop de VM"));

        int? status = null;
        try
        {
            await Controller().BulkPowerAsync(new BulkPowerRequest { Targets = targets, Action = PowerAction.Start }, CancellationToken.None);
        }
        catch (ApiException ex)
        {
            status = ex.StatusCode;
        }

        Assert.That(status, Is.EqualTo(StatusCodes.Status400BadRequest));
        await _Scope.DidNotReceiveWithAnyArgs().SplitAsync(default!, default!, default);
        Assert.That(_Audit.ReceivedCalls(), Is.Empty);
    }
}
