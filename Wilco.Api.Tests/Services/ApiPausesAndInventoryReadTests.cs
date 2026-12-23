using Entities.Models;
using Entities.Services;
using Entities.Settings;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Diagnostics;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>API pauses named in the log, group objects kept despite actions on VMs.</summary>
[TestFixture]
public sealed class ApiPausesAndInventoryReadTests
{
    [TestCase(1600, 1500, 0, 500, true, "gc")]
    [TestCase(1600, 100, 40, 500, true, "fils")]
    [TestCase(1600, 100, 0, 500, true, "inconnue")]
    [TestCase(300, 0, 0, 500, false, "inconnue")]
    public void PauseSample_WhenTheTimerIsLate_ShouldNameTheCause(int lagMs, int gcMs, long pending, int threshold, bool pause, string cause)
    {
        var sample = new PauseSample(TimeSpan.FromMilliseconds(lagMs), TimeSpan.FromMilliseconds(gcMs), 1, pending);
        Assert.That((sample.IsPause(threshold), sample.Cause), Is.EqualTo((pause, cause)));
    }

    /// <summary>Lag of an interval = the greater of the dedicated thread running late (process stopped) and the probe waiting for a pool
    /// thread.</summary>
    [Test]
    public void LagOf_WhenThePoolOrTheProcessStalls_ShouldKeepTheLongestDelay()
    {
        static TimeSpan Ms(int ms) => TimeSpan.FromMilliseconds(ms);

        Assert.Multiple(() =>
        {
            Assert.That(PauseSample.LagOf(Ms(1010), Ms(1000), Ms(2000)), Is.EqualTo(Ms(2000)), "témoin bloqué 2 s, fil dédié à l'heure");
            Assert.That(PauseSample.LagOf(Ms(1800), Ms(1000), Ms(5)), Is.EqualTo(Ms(800)), "processus arrêté");
            Assert.That(PauseSample.LagOf(Ms(990), Ms(1000), TimeSpan.Zero), Is.EqualTo(TimeSpan.Zero));
            Assert.That(new PauseSample(Ms(2000), Ms(0), 0, 0, Ms(2000)).Cause, Is.EqualTo("fils"), "file vidée depuis, témoin en retard");
        });
    }

    [Test]
    public async Task MissingAsync_WhenTheInventoryChangesBetweenTwoReads_ShouldReadIsosOnceButVmsAgain()
    {
        var datacenter = new DatacenterRecord { Id = "dc", Name = "Lyon", ApiUrl = "https://pve", TokenId = "t", TokenSecret = "s" };
        var datacenters = Substitute.For<IDatacenterRepository>();
        datacenters.GetAllAsync(Arg.Any<CancellationToken>()).Returns([datacenter]);
        var inventory = Substitute.For<IInventoryService>();
        inventory.Generation("dc").Returns(1L, 2L);
        inventory.GetGuestsAsync(datacenter, Arg.Any<CancellationToken>()).Returns([]);
        var isos = Substitute.For<IIsoService>();
        isos.GetFilesAsync("dc", Arg.Any<CancellationToken>()).Returns([new IsoFileDto { VolId = "local:iso/a.iso", Name = "a.iso" }]);
        var settings = Substitute.For<ISettingsService>();
        settings.GetInteger(RightsSettings.ObjectReadCacheSeconds).Returns(60);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var objects = new ObjectInventory(datacenters, inventory, Substitute.For<IProxmoxClientFactory>(), isos, Substitute.For<ISdnService>(), cache, settings,
            NullLogger<ObjectInventory>.Instance);
        ObjectGroupMemberDto[] members =
        [
            new() { Type = ObjectMemberType.Iso, Id = AccessRules.IsoScopeId("dc", "local:iso/a.iso") },
            new() { Type = ObjectMemberType.Vm, Id = AccessRules.VmScopeId("dc", 100) }
        ];

        await objects.MissingAsync(members, new Dictionary<string, ObjectGroupDto>(), CancellationToken.None);
        var missing = await objects.MissingAsync(members, new Dictionary<string, ObjectGroupDto>(), CancellationToken.None);

        // ISOs without the VM drives (not the library, which rereads the configuration of each VM).
        await isos.Received(1).GetFilesAsync("dc", Arg.Any<CancellationToken>());
        await isos.DidNotReceiveWithAnyArgs().GetLibraryAsync(default!, default);
        await inventory.Received(2).GetGuestsAsync(datacenter, Arg.Any<CancellationToken>());
        Assert.That(missing, Is.EquivalentTo(new[] { (ObjectMemberType.Vm, AccessRules.VmScopeId("dc", 100)) }));
    }
}
