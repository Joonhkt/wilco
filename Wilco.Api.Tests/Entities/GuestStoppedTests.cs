using Entities.Models;

namespace Wilco.Api.Tests.Entities;

/// <summary>A single rule: a paused VM keeps its memory, it is not stopped (cluster shutdown, maintenance, deletion).</summary>
[TestFixture]
public sealed class GuestStoppedTests
{
    [TestCase("stopped", true)]
    [TestCase("running", false)]
    [TestCase("paused", false)]
    public void IsStopped_ShouldNeverCountAPausedVm(string status, bool stopped) =>
        Assert.That(new GuestSummary { DatacenterId = "dc", DatacenterName = "DC", Status = status }.IsStopped, Is.EqualTo(stopped));
}
