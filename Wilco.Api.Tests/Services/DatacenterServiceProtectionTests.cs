using Wilco.Api.Tests.Support;
using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.EntityFrameworkCore;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Exceptions;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Protection of a datacenter changed from its page: taking a production out of production arms it automatically, so only someone who has
///     armed it can (audited refusal otherwise); entering production forgets the current armings.
/// </summary>
[TestFixture]
public sealed class DatacenterServiceProtectionTests
{
    private static readonly AppUser _User = new("u1", "u1@x", [], null, null);

    private IDatacenterRepository _Repository = null!;
    private IArmingService _Arming = null!;
    private IAuditService _Audit = null!;
    private IAccessContext _Access = null!;
    private IPbsServerRepository _PbsServers = null!;
    private DatacenterService _Service = null!;

    [SetUp]
    public void SetUp()
    {
        _Repository = Substitute.For<IDatacenterRepository>();
        _Arming = Substitute.For<IArmingService>();
        _Arming.Status(Arg.Any<string>(), Arg.Any<DatacenterRecord>()).Returns(new ArmingStatusDto());
        _Audit = Substitute.For<IAuditService>();
        _Access = Substitute.For<IAccessContext>();
        _PbsServers = Substitute.For<IPbsServerRepository>();
        _Service = new DatacenterService(_Repository, _PbsServers, Substitute.For<IProxmoxClientFactory>(), _Arming,
            _Audit, Substitute.For<IHubNotifier>(), Substitute.For<IInventoryService>(), _Access,
            Substitute.For<IDbContextFactory<WilcoDbContext>>(), Substitute.For<IWebLinksStore>(), Substitute.For<ISettingsService>(),
            TimeProvider.System, new HealthAfterChange(Substitute.For<IServiceProvider>()), new EndpointUrlRules(false),
            new NoClusterIdentityGuard());
    }

    [Test]
    public async Task UpdateAsync_WhenLeavingProductionUnarmed_ShouldRefuseAndAuditFailure()
    {
        Existing(DatacenterProtection.Production);
        _Arming.IsArmed(_User.Id, Arg.Any<DatacenterRecord>()).Returns(false);

        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.UpdateAsync("dc1", Request(DatacenterProtection.Test), _User, CancellationToken.None));

        Assert.That(refusal!.Code, Is.EqualTo(ApiErrorCodes.DatacenterLocked));
        await _Repository.DidNotReceive().UpdateAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
        await _Audit.Received(1).LogAsync(_User, AuditActions.Update, Arg.Any<string>(), "dc1", Arg.Is<AuditContext>(c => !c.Success));
        _Arming.DidNotReceive().Forget(Arg.Any<string>());
    }

    [Test]
    public async Task UpdateAsync_WhenLeavingProductionArmed_ShouldSaveAndAuditLowered()
    {
        Existing(DatacenterProtection.Production);
        _Arming.IsArmed(_User.Id, Arg.Any<DatacenterRecord>()).Returns(true);

        await _Service.UpdateAsync("dc1", Request(DatacenterProtection.Test), _User, CancellationToken.None);

        await _Repository.Received(1).UpdateAsync(Arg.Is<DatacenterRecord>(r => r.Protection == DatacenterProtection.Test), Arg.Any<CancellationToken>());
        await _Audit.Received(1).LogAsync(_User, AuditActions.Update, Arg.Any<string>(), "dc1",
            Arg.Is<AuditContext>(c => c.Success && c.CurrentDetail!.Render(null).StartsWith("Protection abaissée : Production → Test", StringComparison.Ordinal)));
    }

    [Test]
    public async Task UpdateAsync_WhenEnteringProduction_ShouldForgetArming()
    {
        Existing(DatacenterProtection.Test);

        await _Service.UpdateAsync("dc1", Request(DatacenterProtection.Production), _User, CancellationToken.None);

        _Arming.Received(1).Forget("dc1");
        _Arming.DidNotReceive().IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>());
        await _Audit.Received(1).LogAsync(_User, AuditActions.Update, Arg.Any<string>(), "dc1",
            Arg.Is<AuditContext>(c => c.CurrentDetail!.Render(null).StartsWith("Protection relevée : Test → Production", StringComparison.Ordinal)));
    }

    [Test]
    public async Task UpdateAsync_WhenStayingInTest_ShouldNotAskArming()
    {
        Existing(DatacenterProtection.Test);

        await _Service.UpdateAsync("dc1", Request(DatacenterProtection.Test), _User, CancellationToken.None);

        _Arming.DidNotReceive().IsArmed(Arg.Any<string>(), Arg.Any<DatacenterRecord>());
        _Arming.DidNotReceive().Forget(Arg.Any<string>());
        await _Repository.Received(1).UpdateAsync(Arg.Any<DatacenterRecord>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task PairArmingChallengeAsync_WhenSeveralDatacenters_ShouldGiveOneCodeForAllOrRefuseIfOneIsOutOfReach()
    {
        foreach (var id in new[] { "dc1", "dc2", "dc3" })
            _Repository.GetAsync(id, Arg.Any<CancellationToken>()).Returns(new DatacenterRecord
            {
                Id = id, Name = id, ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", TokenSecret = "s", Protection = DatacenterProtection.Production
            });
        _Arming.Challenge(_User.Id, Arg.Any<IReadOnlyList<DatacenterRecord>>()).Returns(new ArmingChallengeDto { Required = true, Code = "1234" });
        _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Everything);

        var challenge = await _Service.PairArmingChallengeAsync("dc1", ["dc2", "dc3", "dc2"], _User, CancellationToken.None);

        _Access.Scope(Arg.Any<string>()).Returns(AccessScope.Nothing);
        var hidden = await Assert.ThrowsAsync<ApiException>(() => _Service.PairArmingChallengeAsync("dc1", ["dc2", "dc3"], _User, CancellationToken.None));
        _PbsServers.GetAsync("pbs1", Arg.Any<CancellationToken>()).Returns(new DatacenterRecord
        {
            Id = "pbs1", Name = "PBS secret", ApiUrl = "https://pbs.test:8007", TokenId = "wilco@pbs!t", TokenSecret = "s"
        });
        var hiddenPbs = await Assert.ThrowsAsync<ApiException>(() => _Service.PairArmingChallengeAsync("dc1", ["pbs1"], _User, CancellationToken.None));
        _Access.Scope(Capabilities.Pbs).Returns(AccessScope.Everything);
        var refusedPbs = await Assert.ThrowsAsync<ApiException>(() => _Service.PairArmingChallengeAsync("dc1", ["pbs1"], _User, CancellationToken.None));
        _Access.Scope(Capabilities.Infrastructure).Returns(AccessScope.Everything);
        var refusal = await Assert.ThrowsAsync<ApiException>(() => _Service.PairArmingChallengeAsync("dc1", ["dc2", "dc3"], _User, CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(challenge.Code, Is.EqualTo("1234"));
            // Out of their view: same response as an unknown identifier, without the name (no oracle); seen without the arming right: refused.
            Assert.That(hidden!.Code, Is.EqualTo(ApiErrorCodes.NotFound));
            Assert.That(refusal!.Code, Is.EqualTo(ApiErrorCodes.Forbidden));
            // Same rule for a PBS server passed with the code (scheduler).
            Assert.That(hiddenPbs!.Code, Is.EqualTo(ApiErrorCodes.NotFound));
            Assert.That(hiddenPbs.Message, Does.Not.Contain("PBS secret"));
            Assert.That(refusedPbs!.Code, Is.EqualTo(ApiErrorCodes.Forbidden));
        });
        _Arming.Received(1).Challenge(_User.Id, Arg.Is<IReadOnlyList<DatacenterRecord>>(r => r.Select(d => d.Id).SequenceEqual(new[] { "dc1", "dc2", "dc3" })));
    }

    private void Existing(DatacenterProtection protection) =>
        _Repository.GetAsync("dc1", Arg.Any<CancellationToken>()).Returns(new DatacenterRecord
        {
            Id = "dc1", Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", TokenSecret = "s", Protection = protection
        });

    private static DatacenterUpsertRequest Request(DatacenterProtection protection) => new()
    {
        Name = "Labo", ApiUrl = "https://pve.test:8006", TokenId = "wilco@pve!t", Protection = protection
    };
}
