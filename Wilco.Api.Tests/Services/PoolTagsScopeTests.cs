using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>"pool-tags-options" flaw: pools, clients and tags limited to the person's scope.</summary>
[TestFixture]
public sealed class PoolTagsScopeTests
{
    private static readonly string[] _Pools = ["acme", "globex", "initech"];
    private static readonly Dictionary<string, string> _Clients = new(StringComparer.Ordinal) { ["acme"] = "ACME", ["globex"] = "Globex" };

    private static readonly GuestSummary[] _Guests =
    [
        Guest(100, "acme", "web"), Guest(101, "acme", "prod"), Guest(200, "globex", "secret-globex"), Guest(300, null, "hors-pool")
    ];

    private static GuestSummary Guest(int vmId, string? pool, string tag) =>
        new() { DatacenterId = "dc", DatacenterName = "DC", VmId = vmId, Name = $"vm{vmId}", Pool = pool, Tags = [tag] };

    private static AccessScope Scope(ScopeType type, string? id) =>
        AccessScope.Of([new AccessGrant(Capabilities.VmConfig, type, id, null)], Capabilities.VmConfig);

    private static GuestPoolTagsOptionsDto Options(AccessScope scope) => NewVmService.ScopedPoolTags("dc", scope, _Pools, _Clients, _Guests);

    [Test]
    public void ScopedPoolTags_WhenWholeDatacenter_ShouldListEverythingAndAllowNoPool()
    {
        var options = Options(Scope(ScopeType.Datacenter, "dc"));

        Assert.Multiple(() =>
        {
            Assert.That(options.Pools.Select(p => p.Id), Is.EqualTo(_Pools));
            Assert.That(options.Tags, Is.EquivalentTo(new[] { "web", "prod", "secret-globex", "hors-pool" }));
            Assert.That(options.CanClearPool, Is.True);
        });
    }

    [Test]
    public void ScopedPoolTags_WhenLimitedToAPool_ShouldListItsPoolAndItsVmTagsOnly()
    {
        var options = Options(Scope(ScopeType.Pool, "dc/acme"));

        Assert.Multiple(() =>
        {
            Assert.That(options.Pools, Is.EqualTo(new[] { new PoolChoiceDto("acme", "ACME") }), "ni globex ni son client");
            Assert.That(options.Tags, Is.EquivalentTo(new[] { "web", "prod" }));
            Assert.That(options.CanClearPool, Is.False, "« aucun pool » sortirait la VM du périmètre");
        });
    }

    [Test]
    public void ScopedPoolTags_WhenLimitedToOneVm_ShouldListNoPoolAndItsTagsOnly()
    {
        var options = Options(Scope(ScopeType.Vm, "dc/101"));

        Assert.Multiple(() =>
        {
            Assert.That(options.Pools, Is.Empty);
            Assert.That(options.Tags, Is.EqualTo(new[] { "prod" }));
            Assert.That(options.CanClearPool, Is.False);
        });
    }

    [Test]
    public void ScopedPoolTags_WhenOtherDatacenter_ShouldListNothing()
    {
        var options = Options(Scope(ScopeType.Datacenter, "autre"));

        Assert.Multiple(() =>
        {
            Assert.That(options.Pools, Is.Empty);
            Assert.That(options.Tags, Is.Empty);
            Assert.That(options.CanClearPool, Is.False);
        });
    }
}
