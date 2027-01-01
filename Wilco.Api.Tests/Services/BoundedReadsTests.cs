using System.Net;
using Entities.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Wilco.Api.Data;
using Wilco.Api.Services;
using Wilco.Api.Tests.Support;

namespace Wilco.Api.Tests.Services;

/// <summary>Reads run a few at a time, in the order asked.</summary>
[TestFixture]
public sealed class BoundedReadsTests
{
    private int _Now;
    private int _Most;

    private async Task CountAsync()
    {
        var now = Interlocked.Increment(ref _Now);
        InterlockedMax(ref _Most, now);
        await Task.Delay(20);
        Interlocked.Decrement(ref _Now);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        for (var seen = Volatile.Read(ref target); seen < value; seen = Volatile.Read(ref target))
            Interlocked.CompareExchange(ref target, value, seen);
    }

    [SetUp]
    public void SetUp() => (_Now, _Most) = (0, 0);

    [Test]
    public async Task WhenAllAsync_WhenThereAreMoreItemsThanAllowed_ShouldKeepToTheLimitAndTheOrder()
    {
        var read = await BoundedReads.WhenAllAsync(Enumerable.Range(0, 20).ToList(), 3, async i =>
        {
            await CountAsync();
            return i * 2;
        }, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(read, Is.EqualTo(Enumerable.Range(0, 20).Select(i => i * 2)));
            Assert.That(_Most, Is.LessThanOrEqualTo(3));
        });
    }

    [Test]
    public async Task UnifiRefresh_WhenThereAreManyControllers_ShouldNotAskThemAllAtOnce()
    {
        var store = new TargetsStore
        {
            Unifi = [.. Enumerable.Range(1, 12).Select(i => new UnifiTarget($"c{i}", $"Controleur {i}", $"https://198.51.100.{i}", "default", "cle", false))]
        };
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(new Refusing(CountAsync)));
        using var service = new UnifiService(store, new NetworkApplianceHttp(factory, TimeProvider.System), CatalogSettings.With((ReseauSettings.ParallelReads, 2)),
            TimeProvider.System, NullLogger<UnifiService>.Instance);

        await service.RefreshAsync(CancellationToken.None);

        Assert.That(_Most, Is.InRange(1, 2));
    }

    private sealed class Refusing(Func<Task> seen) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await seen();
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }
}
