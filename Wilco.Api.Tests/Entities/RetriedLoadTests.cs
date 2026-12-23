using Entities.Services;

namespace Wilco.Api.Tests.Entities;

[TestFixture]
public sealed class RetriedLoadTests
{
    [Test]
    public async Task AllRules()
    {
        await Scenarios.RunAsync(
            ("GetAsync_WhenTheFirstLoadFailed_ShouldRetryThenKeepTheSuccess", GetAsync_WhenTheFirstLoadFailed_ShouldRetryThenKeepTheSuccess),
            ("ReloadAsync_WhenAlreadyLoaded_ShouldReadAgain", ReloadAsync_WhenAlreadyLoaded_ShouldReadAgain));

        async Task GetAsync_WhenTheFirstLoadFailed_ShouldRetryThenKeepTheSuccess()
        {
            var calls = 0;
            var load = new RetriedLoad<string>(() =>
            {
                calls++;
                return Task.FromResult(calls == 1 ? (false, (string?)null) : (true, "droits"));
            });

            var first = await load.GetAsync();
            var second = await load.GetAsync();
            var third = await load.GetAsync();

            Assert.Multiple(() =>
            {
                Assert.That(first, Is.Null);
                Assert.That(second, Is.EqualTo("droits"), "retentée après l'échec");
                Assert.That(third, Is.EqualTo("droits"));
                Assert.That(calls, Is.EqualTo(2), "une réussite n'est pas relue");
            });
        }

        async Task ReloadAsync_WhenAlreadyLoaded_ShouldReadAgain()
        {
            var calls = 0;
            var load = new RetriedLoad<string>(() => Task.FromResult((true, (string?)$"lecture {++calls}")));

            await load.GetAsync();
            var reloaded = await load.ReloadAsync();

            Assert.That(reloaded, Is.EqualTo("lecture 2"));
        }
    }
}
