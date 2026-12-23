using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>The erasing of a VM's system never goes after the write that follows it.</summary>
[TestFixture]
public sealed class SerialWorkTests
{
    [Test]
    public async Task Enqueue_WhenFirstWorkIsSlow_ShouldStillRunItBeforeTheNext()
    {
        var work = new SerialWork();
        var order = new List<string>();
        var gate = new TaskCompletionSource();
        var forget = work.Enqueue(async () =>
        {
            await gate.Task;
            lock (order)
                order.Add("efface");
        });
        var remember = work.Enqueue(() =>
        {
            lock (order)
                order.Add("écrit");
            return Task.CompletedTask;
        });

        await Task.Delay(100);
        lock (order)
            Assert.That(order, Is.Empty, "l'écriture attend la fin de l'effacement");
        gate.SetResult();
        await Task.WhenAll(forget, remember);

        Assert.That(order, Is.EqualTo(new[] { "efface", "écrit" }));
    }

    [Test]
    public async Task Enqueue_WhenAWorkFails_ShouldStillRunTheNext()
    {
        var work = new SerialWork();
        var ran = false;
        var failing = work.Enqueue(() => throw new InvalidOperationException("base absente"));
        var next = work.Enqueue(() =>
        {
            ran = true;
            return Task.CompletedTask;
        });

        await next;

        Assert.Multiple(() =>
        {
            Assert.That(ran, Is.True);
            Assert.That(failing.IsFaulted, Is.True);
        });
    }
}
