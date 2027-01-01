using Wilco.Api.Services;

namespace Wilco.Api.Tests.Services;

/// <summary>Result of a node command written in a log or an exception: never its outputs.</summary>
[TestFixture]
public sealed class NodeSshRunTests
{
    [Test]
    public void ToString_WhenTheOutputsHoldASecret_ShouldNotShowThem()
    {
        var text = new NodeSshRun(false, "refusé : secret-1", "secret-2", "secret-3") { ExitCode = 3, Stderr = "secret-4" }.ToString();

        Assert.That(text, Does.Contain("ExitCode = 3").And.Not.Contain("secret"));
    }
}
