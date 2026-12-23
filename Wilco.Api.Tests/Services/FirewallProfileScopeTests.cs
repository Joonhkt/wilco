using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Security: an account limited to a pool could read, through GET /api/firewall-profiles/applications, the name and number of all the
///     VMs, nodes and datacenters that carry a profile. It now only reads those of its "See the infrastructure" scope.
/// </summary>
[TestFixture]
public sealed class FirewallProfileScopeTests
{
    [Test]
    public async Task ApplicationsAsync_WhenTheCallerSeesOnlyAPool_ShouldListOnlyItsVms()
    {
        var mine = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = "dc1", VmId = 101 };
        var other = new FirewallProfileTarget { Kind = FirewallTargetKind.Guest, DatacenterId = "dc1", VmId = 202 };
        var node = new FirewallProfileTarget { Kind = FirewallTargetKind.Node, DatacenterId = "dc1", Node = "pve1" };
        var store = new Store([Applied(mine), Applied(other), Applied(node)]);
        var inventory = Substitute.For<IInventoryService>();
        var datacenter = Support.TestData.Datacenter("dc1");
        inventory.FindGuestAsync("dc1", 101, Arg.Any<CancellationToken>()).Returns(new GuestContext(datacenter, Guest(101, "acme")));
        inventory.FindGuestAsync("dc1", 202, Arg.Any<CancellationToken>()).Returns(new GuestContext(datacenter, Guest(202, "autre")));
        var access = Substitute.For<IAccessContext>();
        access.Scope(Capabilities.Infrastructure).Returns(AccessScope.Of(
            [new AccessGrant(Capabilities.Infrastructure, ScopeType.Pool, AccessRules.PoolScopeId("dc1", "acme"), "acme")], Capabilities.Infrastructure));
        var service = new FirewallProfileService(store, inventory, Substitute.For<IGuestOperationsService>(), Substitute.For<IClusterFirewallService>(),
            Substitute.For<IJobRunner>(), Substitute.For<IAuditService>(), null, access);

        var list = await service.ApplicationsAsync(null, null, CancellationToken.None);

        Assert.That(list.Select(a => a.Target.Id), Is.EqualTo(new[] { mine.Id }));
    }

    private static FirewallProfileApplicationDto Applied(FirewallProfileTarget target) =>
        new() { Target = target, ProfileKey = "web", AppliedVersion = 1, AppliedAt = DateTimeOffset.UnixEpoch };

    private static GuestSummary Guest(int vmId, string pool) =>
        new() { DatacenterId = "dc1", DatacenterName = "dc1", VmId = vmId, Type = GuestType.Qemu, Name = "vm" + vmId, Node = "pve1", Pool = pool };

    /// <summary>Applications set, only read.</summary>
    private sealed class Store(IReadOnlyList<FirewallProfileApplicationDto> applications) : IFirewallProfileStore
    {
        public Task<IReadOnlyList<FirewallProfileDto>> ListAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<FirewallProfileDto>>([]);

        public Task<FirewallProfileDto?> GetAsync(string key, CancellationToken ct) => Task.FromResult<FirewallProfileDto?>(null);

        public Task<FirewallProfileDto> CreateAsync(FirewallProfileRequest request, string? builtinKey, string by, CancellationToken ct) => throw new NotSupportedException();

        public Task<FirewallProfileDto?> UpdateAsync(string key, FirewallProfileRequest request, string by, CancellationToken ct) => throw new NotSupportedException();

        public Task<FirewallProfileDto?> DeleteAsync(string key, AppUser user, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<FirewallProfileDto>> RestoreBuiltinsAsync(string by, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsAsync(string? profileKey, CancellationToken ct) => Task.FromResult(applications);

        public Task<IReadOnlyList<FirewallProfileApplicationDto>> ApplicationsOfAsync(IReadOnlyCollection<string> targetIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FirewallProfileApplicationDto>>([.. applications.Where(a => targetIds.Contains(a.Target.Id))]);

        public Task<bool> ForgetAsync(string targetId, string profileKey, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> RemoveTargetAsync(string targetId, CancellationToken ct) => throw new NotSupportedException();

        public Task RecordAsync(FirewallProfileTarget target, string profileKey, int version, IReadOnlyDictionary<string, string> values, string by,
            CancellationToken ct) => throw new NotSupportedException();

        public Task ForgetGuestsAsync(string datacenterId, IReadOnlyCollection<int> vmIds, DateTimeOffset before, CancellationToken ct) => Task.CompletedTask;

        public Task RetainGuestsAsync(string datacenterId, IReadOnlySet<int> alive, CancellationToken ct) => Task.CompletedTask;
    }
}
