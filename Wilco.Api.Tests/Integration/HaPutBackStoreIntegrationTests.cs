using Entities.Models;
using Microsoft.Extensions.DependencyInjection;
using Wilco.Api.Data;

namespace Wilco.Api.Tests.Integration;

/// <summary>Registry of the VMs taken out of HA by Wilco: options kept in the database until the put-back.</summary>
[TestFixture]
public sealed class HaPutBackStoreIntegrationTests
{
    private ApiFactory _Factory = null!;
    private IHaPutBackStore _Store = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _Factory = new ApiFactory();
        await _Factory.InitializeFakeMetzAsync();
        _Store = _Factory.Services.GetRequiredService<IHaPutBackStore>();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _Factory.DisposeAsync();

    [Test]
    public async Task SaveAsync_WhenSavedBeforeRemoval_ShouldKeepEveryOptionUntilRemoved()
    {
        var datacenter = "dc-" + Guid.NewGuid().ToString("N")[..8];
        var options = new HaResourceOptions { Sid = "vm:150012", State = "started", Group = "g1", MaxRestart = 2, MaxRelocate = 1, Comment = "web 'prod' $X", Failback = 1 };

        await _Store.SaveAsync(datacenter, 150012, options, IHaPutBackStore.Repair, "jules@example.com", CancellationToken.None);
        var read = await _Store.GetAsync(datacenter, 150012, CancellationToken.None);
        var listed = await _Store.ListAsync(datacenter, CancellationToken.None);
        await _Store.RemoveAsync(datacenter, 150012, CancellationToken.None);

        Assert.That(read!.Options, Is.EqualTo(options));
        Assert.That(read.Origin, Is.EqualTo(IHaPutBackStore.Repair));
        Assert.That(listed.Select(p => p.VmId), Is.EqualTo(new[] { 150012 }));
        Assert.That(await _Store.GetAsync(datacenter, 150012, CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task SaveAsync_WhenSavedTwiceForTheSameVm_ShouldKeepOneRowWithTheLastOptions()
    {
        var datacenter = "dc-" + Guid.NewGuid().ToString("N")[..8];
        await _Store.SaveAsync(datacenter, 101, new HaResourceOptions { Sid = "vm:101", State = "started" }, IHaPutBackStore.Maintenance, "a@example.com", CancellationToken.None);
        await _Store.SaveAsync(datacenter, 101, new HaResourceOptions { Sid = "vm:101", State = "stopped" }, IHaPutBackStore.Repair, "b@example.com", CancellationToken.None);

        var listed = await _Store.ListAsync(datacenter, CancellationToken.None);

        Assert.That(listed, Has.Count.EqualTo(1));
        Assert.That(listed[0].Options.State, Is.EqualTo("stopped"));
        Assert.That(listed[0].Origin, Is.EqualTo(IHaPutBackStore.Repair));
    }

    [Test]
    public void Hold_WhenAlreadyHeld_ShouldRefuseUntilReleased()
    {
        var first = _Store.Hold("dc-hold", 7);
        var second = _Store.Hold("dc-hold", 7);
        var heldBefore = _Store.Held("dc-hold", 7);
        first!.Dispose();

        Assert.That(second, Is.Null);
        Assert.That(heldBefore, Is.True);
        Assert.That(_Store.Held("dc-hold", 7), Is.False);
    }
}
