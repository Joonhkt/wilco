using NUnit.Framework.Internal;

namespace Wilco.Api.Tests;

/// <summary>Behavior of the common loop of the merged tests: an ignored scenario is not a failure.</summary>
[TestFixture]
public class ScenariosTests
{
    [Test]
    public void Run_WhenAScenarioIgnores_ShouldEndIgnoredNotFailed()
    {
        var ran = new List<string>();
        Assert.Throws<IgnoreException>(() => Scenarios.Run(
            ("a", () => ran.Add("a")),
            ("b", () => Assert.Ignore("pas de /bin/sh")),
            ("c", () => ran.Add("c"))));
        Assert.That(ran, Is.EqualTo(new[] { "a", "c" }), "les autres scénarios tournent quand même");
    }

    [Test]
    public void Run_WhenAScenarioIgnoresAndAnotherFails_ShouldFailNamingTheFaultyOne()
    {
        var e = Assert.Throws<AssertionException>(() => Scenarios.Run(
            ("ignoré", () => Assert.Ignore("x")),
            ("fautif", () => Assert.Fail("boum"))))!;
        Assert.That(e.Message, Does.Contain("fautif").And.Not.Contain("ignoré"));
    }

    [Test]
    public void Run_WhenAScenarioIsInconclusive_ShouldEndInconclusive() =>
        Assert.Throws<InconclusiveException>(() => Scenarios.Run(("a", () => Assert.Inconclusive("?"))));

    [Test]
    public async Task RunAsync_WhenAScenarioIgnores_ShouldEndIgnoredNotFailed() =>
        await Assert.ThatAsync(async () => await Scenarios.RunAsync(
            ("a", () => Task.CompletedTask),
            ("b", () =>
            {
                Assert.Ignore("pas de /bin/sh");
                return Task.CompletedTask;
            })), Throws.TypeOf<IgnoreException>());

    [Test]
    public void EstUneFaute_ShouldOnlyAcceptAssertionFailures()
    {
        Assert.That(Scenarios.EstUneFaute(new AssertionException("x")), Is.True);
        Assert.That(Scenarios.EstUneFaute(new IgnoreException("x")), Is.False);
        Assert.That(Scenarios.EstUneFaute(new InconclusiveException("x")), Is.False);
        Assert.That(Scenarios.EstUneFaute(new SuccessException("x")), Is.False);
    }
}
