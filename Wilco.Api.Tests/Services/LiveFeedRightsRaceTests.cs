using Entities.Constants;
using Entities.Models;
using Entities.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Auth;
using Wilco.Api.Data;
using Wilco.Api.Hubs;
using Wilco.Api.Proxmox;
using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>
///     Live: rights removed during the check of a subscription do not let the target through. Before: the check
///     made with the previous rights added the target after the removal, and measures went out until the next right change.
/// </summary>
[TestFixture]
public sealed class LiveFeedRightsRaceTests
{
    [Test]
    public async Task SubscribeAsync_WhenRightsAreRemovedDuringTheCheck_ShouldRefuseTheTarget()
    {
        var datacenter = new DatacenterRecord { Id = "dc", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        var resolver = Substitute.For<IAccessResolver>();
        resolver.ResolveAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(new EffectiveAccessDto { PrincipalId = "u" });
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IAccessResolver)).Returns(resolver);
        var inventory = Substitute.For<IInventoryService>();
        using var feed = new LiveFeed(Substitute.For<IHubContext<ProxmoxHub, IProxmoxHubClient>>(), inventory, Substitute.For<IProxmoxClientFactory>(),
            Substitute.For<ISettingsService>(), services, new NoStorage(), TimeProvider.System, NullLogger<LiveFeed>.Instance);
        var removed = false;
        inventory.GetDatacenterAsync("dc", Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            // The rights drop during the inventory read, between the check and the addition of the target.
            if (!removed)
            {
                removed = true;
                await feed.RevalidateAsync();
            }

            return datacenter;
        });
        feed.Connect("c1", new LiveViewer(null, true, new AccessInputs("u", "U", [], [])));
        var target = new LiveTarget { Kind = LiveTargetKind.Datacenter, DatacenterId = "dc" };

        var result = await feed.SubscribeAsync("c1", [target], CancellationToken.None);
        feed.Forget("c1");

        Assert.Multiple(() =>
        {
            Assert.That(removed, Is.True);
            Assert.That(result.Accepted, Is.Empty, "cible vérifiée avec les droits d'avant : refusée");
            Assert.That(result.Refused, Is.EqualTo(new[] { target }));
        });
    }

    [Test]
    public async Task RevalidateAsync_WhenATargetIsSubscribedDuringTheCheck_ShouldCheckItToo()
    {
        var datacenter = new DatacenterRecord { Id = "dc", Name = "DC", ApiUrl = "https://pve:8006", TokenId = "t@pve!x", TokenSecret = "s" };
        // New rights: datacenter "dc" only; "dc2" is no longer covered.
        var resolver = Substitute.For<IAccessResolver>();
        resolver.ResolveAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(new EffectiveAccessDto
        {
            PrincipalId = "u", Grants = [new AccessGrant(Capabilities.Infrastructure, ScopeType.Datacenter, "dc", null)]
        });
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IAccessResolver)).Returns(resolver);
        var inventory = Substitute.For<IInventoryService>();
        using var feed = new LiveFeed(Substitute.For<IHubContext<ProxmoxHub, IProxmoxHubClient>>(), inventory, Substitute.For<IProxmoxClientFactory>(),
            Substitute.For<ISettingsService>(), services, new NoStorage(), TimeProvider.System, NullLogger<LiveFeed>.Instance);
        var kept = new LiveTarget { Kind = LiveTargetKind.Node, DatacenterId = "dc", Node = "n1" };
        var late = new LiveTarget { Kind = LiveTargetKind.Node, DatacenterId = "dc2", Node = "n2" };
        // True only in the execution thread of the recheck: the background read of "dc" (launched by the first subscription) reads the
        // same inventory from its own thread, and must not subscribe "dc2" in its place (under load, it did so after the
        // recheck: "dc2" was then refused, and the test failed).
        var revalidating = new AsyncLocal<bool>();
        var subscribed = 0;
        IReadOnlyList<LiveTarget> accepted = [];
        inventory.GetDatacenterAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            // During the recheck of "n1", the page subscribes to "dc2" with the previous rights (everything).
            if (revalidating.Value && Interlocked.Exchange(ref subscribed, 1) == 0)
            {
                // On another thread, like another hub request (and the fake inventory is not called back from its own response).
                accepted = (await Task.Run(() => feed.SubscribeAsync("c1", [late], CancellationToken.None))).Accepted;
            }

            return datacenter;
        });
        feed.Connect("c1", new LiveViewer(null, true, new AccessInputs("u", "U", [], [])));
        await feed.SubscribeAsync("c1", [kept], CancellationToken.None);

        revalidating.Value = true;
        await feed.RevalidateAsync();
        var targets = feed.TargetsOf("c1");
        feed.Forget("c1");

        Assert.Multiple(() =>
        {
            Assert.That(subscribed, Is.EqualTo(1));
            Assert.That(accepted, Is.EqualTo(new[] { late }), "abonnée avec les droits d'avant, pendant la vérification");
            Assert.That(targets, Is.EqualTo(new[] { kept }), "« dc2 », abonné pendant la vérification, est revérifié avec les nouveaux droits");
        });
    }

    private sealed class NoStorage : IStorageIoReader
    {
        public Task<StorageIoReading?> ReadAsync(DatacenterRecord datacenter, string node, int seconds, CancellationToken ct) => Task.FromResult<StorageIoReading?>(null);
    }
}
